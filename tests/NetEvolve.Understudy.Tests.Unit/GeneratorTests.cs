namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

public class GeneratorTests
{
    private sealed class Text(string path, string content) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }

    private static CSharpGeneratorDriver Driver(AdditionalText file) =>
        (CSharpGeneratorDriver)
            CSharpGeneratorDriver.Create(
                [new UnderstudyGenerator().AsSourceGenerator()],
                [file],
                driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true)
            );

    private static readonly CSharpCompilation _compilation = CSharpCompilation.Create("tests");

    [Test]
    public async Task Diagnostics_carry_id_severity_file_and_pointer()
    {
        var file = new Text(
            "/repo/orders.json",
            Specs.Document("", "'A': { 'allOf': [ {} ] }, 'B': { '$ref': 'b.json#/B' }")
        );

        var diagnostics = Driver(file).RunGenerators(_compilation).GetRunResult().Diagnostics;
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
        var before = new Text("orders.json", spec);
        var after = new Text("orders.json", spec + "\n  ");

        var driver = Driver(before).RunGenerators(_compilation);
        var result = driver.ReplaceAdditionalText(before, after).RunGenerators(_compilation).GetRunResult().Results[0];

        var reasons = result
            .TrackedOutputSteps.SelectMany(s => s.Value)
            .SelectMany(s => s.Outputs)
            .Select(o => o.Reason);
        _ = await Assert.That(string.Join(",", reasons)).IsEqualTo("Cached");
    }
}
