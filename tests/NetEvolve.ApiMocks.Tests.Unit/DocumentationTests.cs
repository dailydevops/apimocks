namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

public class DocumentationTests
{
    [Test]
    public async Task Every_diagnostic_is_documented(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var root = new DirectoryInfo(AppContext.BaseDirectory);

        while (!File.Exists(Path.Combine(root!.FullName, "ApiMocks.slnx")))
        {
            root = root.Parent;
        }

        var sources = Path.Combine(root.FullName, "src", "NetEvolve.ApiMocks", "MSBuild");
        var ids = typeof(ApiMocksGenerator)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(DiagnosticDescriptor))
            .Select(field => ((DiagnosticDescriptor)field.GetValue(null)!).Id)
            .Concat(
                Directory
                    .EnumerateFiles(sources)
                    .SelectMany(file => Regex.Matches(File.ReadAllText(file), "NAM[0-9]{4}"))
                    .Select(match => match.Value)
            )
            .Distinct(StringComparer.Ordinal);
        var documentation = await File.ReadAllTextAsync(
            Path.Combine(root.FullName, "docs", "diagnostics.md"),
            cancellationToken: cancellationToken
        );

        var missing = ids.Where(id => !documentation.Contains($"## {id}", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

        _ = await Assert.That(string.Join(",", missing)).IsEqualTo("");
    }
}
