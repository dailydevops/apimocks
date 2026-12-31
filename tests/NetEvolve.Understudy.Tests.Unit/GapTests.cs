namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Linq;
using System.Threading.Tasks;

public class GapTests
{
    private static ApiDefinition Load(string version, string schema) =>
        OpenApiLoader.Load(
            "a.json",
            Specs.Json(
                version == "2.0"
                    ? "{ 'swagger': '2.0', 'info': { 'title': 't', 'version': '1' }, 'paths': {},"
                        + $" 'definitions': {{ 'A': {schema} }} }}"
                    : $"{{ 'openapi': '{version}', 'info': {{ 'title': 't', 'version': '1' }}, 'paths': {{}},"
                        + $" 'components': {{ 'schemas': {{ 'A': {schema} }} }} }}"
            )
        );

    [Test]
    [MatrixDataSource]
    public async Task Keyword_without_support_is_a_warning(
        [Matrix("2.0", "3.0.3", "3.1.0", "3.2.0")] string version,
        [Matrix("if", "then", "$dynamicRef", "patternProperties")] string keyword
    )
    {
        var value = keyword switch
        {
            "$dynamicRef" => "'#meta'",
            "patternProperties" => "{ '^x': { 'type': 'string' } }",
            _ => "{ 'type': 'string' }",
        };

        var definition = Load(version, $"{{ 'type': 'object', '{keyword}': {value} }}");

        var found = string.Join("\n", definition.Diagnostics.Select(d => $"{d.Id} {d.Pointer}"));
        var root = version == "2.0" ? "#/definitions/A/" : "#/components/schemas/A/";

        _ = await Assert.That(found).IsEqualTo("UST0003 " + root + keyword);
    }
}
