namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

public class GeneratorTests
{
    [Test]
    public async Task Diagnostics_carry_id_severity_file_and_pointer(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var file = new Spec(
            "/repo/orders.json",
            Specs.Document("", "'A': { 'not': {} }, 'B': { '$ref': 'b.json#/B' }")
        );

        var diagnostics = Harness
            .Driver([file])
            .RunGenerators(Harness.Compilation, cancellationToken: cancellationToken)
            .GetRunResult()
            .Diagnostics;
        var found = diagnostics.OrderBy(d => d.Id, StringComparer.Ordinal).ToArray();

        _ = await Assert
            .That(string.Join(",", found.Select(d => $"{d.Id} {d.Severity}")))
            .IsEqualTo("NAM0002 Error,NAM0003 Warning");
        _ = await Assert.That(found[1].GetMessage(CultureInfo.InvariantCulture)).Contains("orders.json");
        _ = await Assert.That(found[1].GetMessage(CultureInfo.InvariantCulture)).Contains("#/components/schemas/A/not");
    }

    [Test]
    public async Task Unchecked_constraints_of_a_definition_are_reported_as_information(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var spec = Specs.Document("", "'A': { 'type': 'integer', 'minimum': 1 }");

        var diagnostics = Harness
            .Driver([new Spec("/repo/orders.json", spec)])
            .RunGenerators(Harness.Compilation, cancellationToken: cancellationToken)
            .GetRunResult()
            .Diagnostics;

        var found = diagnostics.Single(d => d.Id == "NAM0015");
        _ = await Assert.That(found.Severity).IsEqualTo(DiagnosticSeverity.Info);
        _ = await Assert
            .That(found.GetMessage(CultureInfo.InvariantCulture))
            .Contains("requests are not checked against 'minimum', only examples are");
    }

    [Test]
    public async Task Of_two_definitions_with_the_same_file_name_only_the_first_is_mocked()
    {
        var spec = Specs.Document("'/a': { 'get': { 'responses': { '200': { 'description': 'ok' } } } }");

        var (_, diagnostics, errors) = Harness.Run(
            "Container",
            new Spec("/repo/v1/openapi.json", spec),
            new Spec("/repo/v2/openapi.json", spec)
        );

        using var assert = Assert.Multiple();
        _ = await Assert.That(diagnostics).Contains("NAM0");
        _ = await Assert.That(diagnostics).DoesNotContain("CS8785");
        _ = await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task Change_of_a_scenario_does_not_emit_definitions_again(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var spec = Specs.Document("'/a': { 'get': { 'responses': { '200': { 'description': 'ok' } } } }");
        var driver = Harness
            .Driver([new Spec("orders.json", spec)])
            .RunGenerators(Harness.Compilation, cancellationToken: cancellationToken);
        var changed = Harness.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(
                "[NetEvolve.ApiMocks.Runtime.MockScenario(\"x\")] public class X { }",
                cancellationToken: cancellationToken
            )
        );

        var result = driver.RunGenerators(changed, cancellationToken: cancellationToken).GetRunResult().Results[0];

        var reasons = result.TrackedSteps["Emitted"].SelectMany(s => s.Outputs).Select(o => o.Reason);
        _ = await Assert.That(string.Join(",", reasons)).IsEqualTo("Cached");
    }

    [Test]
    public async Task Change_of_an_unrelated_file_does_not_load_the_definition_again(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var spec = Specs.Document("'/a': { 'get': { 'responses': { '200': { 'description': 'ok' } } } }");
        var before = new Spec("settings.json", "{}", isSpec: false);

        var driver = Harness
            .Driver([new Spec("orders.json", spec), before])
            .RunGenerators(Harness.Compilation, cancellationToken: cancellationToken);
        var result = driver
            .ReplaceAdditionalText(before, new Spec("settings.json", "[]", isSpec: false))
            .RunGenerators(Harness.Compilation, cancellationToken: cancellationToken)
            .GetRunResult()
            .Results[0];

        var reasons = result.TrackedSteps["Loaded"].SelectMany(s => s.Outputs).Select(o => o.Reason);
        _ = await Assert.That(string.Join(",", reasons)).IsEqualTo("Cached");
    }

    [Test]
    public async Task Change_that_keeps_the_model_does_not_regenerate(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var spec = Specs.Document("'/a': { 'get': { 'responses': { '200': { 'description': 'ok' } } } }");
        var before = new Spec("orders.json", spec);
        var after = new Spec("orders.json", spec + "\n  ");

        var driver = Harness.Driver([before]).RunGenerators(Harness.Compilation, cancellationToken: cancellationToken);
        var result = driver
            .ReplaceAdditionalText(before, after)
            .RunGenerators(Harness.Compilation, cancellationToken: cancellationToken)
            .GetRunResult()
            .Results[0];

        var reasons = result
            .TrackedOutputSteps.SelectMany(s => s.Value)
            .SelectMany(s => s.Outputs)
            .Select(o => o.Reason)
            .Distinct();
        _ = await Assert.That(string.Join(",", reasons)).IsEqualTo("Cached");
    }
}
