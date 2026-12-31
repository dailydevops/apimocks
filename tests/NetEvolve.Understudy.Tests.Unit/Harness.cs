namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

/// <summary>An <c>AdditionalFiles</c> item with the metadata the package targets add to it.</summary>
internal sealed class Spec(string path, string content, string? name = null, string? port = null, bool isSpec = true)
    : AdditionalText
{
    public override string Path => path;

    public Dictionary<string, string> Metadata { get; } =
        new(StringComparer.Ordinal)
        {
            ["build_metadata.AdditionalFiles.UnderstudySpec"] = isSpec ? "true" : "",
            ["build_metadata.AdditionalFiles.Name"] = name ?? "",
            ["build_metadata.AdditionalFiles.Port"] = port ?? "",
        };

    public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
}

internal static class Harness
{
    private sealed class Options(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            var found = values.TryGetValue(key, out var result);
            value = result ?? "";
            return found;
        }
    }

    private sealed class Provider(Dictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions => new Options(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options([]);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
            new Options(((Spec)textFile).Metadata);
    }

    public static readonly CSharpCompilation Compilation = CSharpCompilation.Create(
        "tests",
        references: ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path)),
        options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
    );

    public static CSharpGeneratorDriver Driver(
        IEnumerable<AdditionalText> files,
        string hosting = "",
        string rootNamespace = "Shop.Mocks",
        string https = ""
    ) =>
        (CSharpGeneratorDriver)
            CSharpGeneratorDriver.Create(
                [new UnderstudyGenerator().AsSourceGenerator()],
                files,
                optionsProvider: new Provider(
                    new(StringComparer.Ordinal)
                    {
                        ["build_property.MockHosting"] = hosting,
                        ["build_property.MockHttps"] = https,
                        ["build_property.RootNamespace"] = rootNamespace,
                    }
                ),
                driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true)
            );

    /// <summary>Generated sources, diagnostic ids and the compile errors of the result.</summary>
    public static (string Sources, string Diagnostics, string Errors) Run(string hosting, params Spec[] files) =>
        Run(hosting, "Shop.Mocks", files);

    public static (string Sources, string Diagnostics, string Errors) Run(
        string hosting,
        string rootNamespace,
        Spec[] files,
        string https = ""
    )
    {
        var output = hosting is "Standalone" or "Container"
            ? Compilation.WithOptions(new CSharpCompilationOptions(OutputKind.ConsoleApplication))
            : Compilation;
        var driver = Driver(files, hosting, rootNamespace, https)
            .RunGeneratorsAndUpdateCompilation(output, out var compiled, out _);
        var result = driver.GetRunResult();

        return (
            string.Join("\n", result.GeneratedTrees.Select(tree => tree.ToString())),
            string.Join(",", result.Diagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal)),
            string.Join("\n", compiled.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
        );
    }
}
