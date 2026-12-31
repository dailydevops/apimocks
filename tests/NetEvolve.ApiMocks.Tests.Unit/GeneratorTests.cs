namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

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
            .Select(o => o.Reason);
        _ = await Assert.That(string.Join(",", reasons)).IsEqualTo("Cached");
    }
}
