namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

public class GeneratorTests
{
    [Test]
    public async Task Diagnostics_carry_id_severity_file_and_pointer()
    {
        var file = new Spec(
            "/repo/orders.json",
            Specs.Document("", "'A': { 'allOf': [ {} ] }, 'B': { '$ref': 'b.json#/B' }")
        );

        var diagnostics = Harness.Driver([file]).RunGenerators(Harness.Compilation).GetRunResult().Diagnostics;
        var found = diagnostics.OrderBy(d => d.Id, StringComparer.Ordinal).ToArray();

        _ = await Assert
            .That(string.Join(",", found.Select(d => $"{d.Id} {d.Severity}")))
            .IsEqualTo("UST0002 Error,UST0003 Warning");
        _ = await Assert.That(found[1].GetMessage(CultureInfo.InvariantCulture)).Contains("orders.json");
        _ = await Assert
            .That(found[1].GetMessage(CultureInfo.InvariantCulture))
            .Contains("#/components/schemas/A/allOf");
    }

    [Test]
    public async Task Change_that_keeps_the_model_does_not_regenerate()
    {
        var spec = Specs.Document("'/a': { 'get': { 'responses': { '200': { 'description': 'ok' } } } }");
        var before = new Spec("orders.json", spec);
        var after = new Spec("orders.json", spec + "\n  ");

        var driver = Harness.Driver([before]).RunGenerators(Harness.Compilation);
        var result = driver
            .ReplaceAdditionalText(before, after)
            .RunGenerators(Harness.Compilation)
            .GetRunResult()
            .Results[0];

        var reasons = result
            .TrackedOutputSteps.SelectMany(s => s.Value)
            .SelectMany(s => s.Outputs)
            .Select(o => o.Reason);
        _ = await Assert.That(string.Join(",", reasons)).IsEqualTo("Cached");
    }
}
