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

    [Test]
    [Arguments("3.0.3")]
    [Arguments("3.1.0")]
    public async Task Discriminator_property_which_is_not_required_is_a_warning(string version)
    {
        var definition = Load(
            version,
            "{ 'oneOf': [ { '$ref': '#/components/schemas/B' } ], 'discriminator': { 'propertyName': 'kind' } },"
                + " 'B': { 'type': 'object', 'properties': { 'x': { 'type': 'string' } } }"
        );

        _ = await Assert.That(definition.HasErrors).IsFalse();
        _ = await Assert
            .That(string.Join("\n", definition.Diagnostics.Select(d => $"{d.Id} {d.Message}")))
            .Contains("UST0003 the discriminator property should be required");
    }
}
