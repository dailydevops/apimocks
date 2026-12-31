namespace NetEvolve.ApiMocks.Tests.Unit;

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
            ["build_metadata.AdditionalFiles.ApiMocksSpec"] = isSpec ? "true" : "",
            ["build_metadata.AdditionalFiles.Name"] = name ?? "",
            ["build_metadata.AdditionalFiles.Port"] = port ?? "",
        };

    public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
}
