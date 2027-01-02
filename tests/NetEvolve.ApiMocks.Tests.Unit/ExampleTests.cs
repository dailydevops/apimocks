namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.Linq;
using System.Threading.Tasks;

public class ExampleTests
{
    private const string Components =
        "'Dog': { 'type': 'object', 'required': [ 'kind' ], 'properties': { 'kind': { 'type': 'string' } } },"
        + " 'Node': { 'type': 'object', 'properties': { 'next': { '$ref': '#/components/schemas/Node' } } },"
        + " 'Loop': { 'anyOf': [ { '$ref': '#/components/schemas/Loop' }, { '$ref': '#/components/schemas/Loop' } ] }";

    private static string Response(string media, string type = "application/json") =>
        $"'/a': {{ 'get': {{ 'responses': {{ '200': {{ 'description': 'ok', 'content': {{ '{type}': {{ {media} }} }} }} }} }} }}";

    private static string Contradictions(string paths) =>
        string.Join(
            "\n",
            Specs
                .Load(paths, Components)
                .Diagnostics.Where(d => d.Id == "NAM0013")
                .Select(d => d.Pointer.Replace("#/paths/~1a/get/", "", StringComparison.Ordinal))
        );

    [Test]
    [Arguments("{ 'type': 'string' }", "1")]
    [Arguments("{ 'type': 'string' }", "null")]
    [Arguments("{ 'type': 'integer' }", "1.5")]
    [Arguments("{ 'type': 'boolean' }", "'true'")]
    [Arguments("{ 'type': 'string', 'enum': [ 'a' ] }", "'b'")]
    [Arguments("{ 'type': 'string', 'minLength': 2 }", "'a'")]
    [Arguments("{ 'type': 'string', 'maxLength': 1 }", "'ab'")]
    [Arguments("{ 'type': 'string', 'pattern': '^[0-9]+$' }", "'a'")]
    [Arguments("{ 'type': 'integer', 'minimum': 2 }", "1")]
    [Arguments("{ 'type': 'integer', 'maximum': 2 }", "3")]
    [Arguments("{ 'type': 'integer', 'minimum': 2, 'exclusiveMinimum': true }", "2")]
    [Arguments("{ 'type': 'integer', 'maximum': 2, 'exclusiveMaximum': true }", "2")]
    [Arguments("{ 'type': 'array', 'items': { 'type': 'integer' } }", "[ 1, 'a' ]")]
    [Arguments("{ 'type': 'array', 'minItems': 2, 'items': {} }", "[ 1 ]")]
    [Arguments("{ 'type': 'object', 'required': [ 'a' ] }", "{}")]
    [Arguments("{ 'type': 'object', 'properties': { 'a': { 'type': 'string' } } }", "{ 'a': 1 }")]
    [Arguments("{ 'type': 'object', 'additionalProperties': false, 'properties': { 'a': {} } }", "{ 'b': 1 }")]
    [Arguments("{ 'type': 'object', 'additionalProperties': { 'type': 'string' } }", "{ 'b': 1 }")]
    [Arguments("{ 'oneOf': [ { 'type': 'string', 'enum': [ 'a' ] }, { 'type': 'integer', 'minimum': 2 } ] }", "true")]
    [Arguments(
        "{ 'oneOf': [ { '$ref': '#/components/schemas/Dog' } ], 'discriminator': { 'propertyName': 'kind' } }",
        "{ 'kind': 'Cat' }"
    )]
    [Arguments("{ '$ref': '#/components/schemas/Node' }", "{ 'next': { 'next': 1 } }")]
    public async Task Example_which_contradicts_its_schema_is_a_warning(string schema, string example)
    {
        var found = Contradictions(Response($"'schema': {schema}, 'example': {example}"));

        _ = await Assert.That(found).IsEqualTo("responses/200/content/application~1json");
    }

    [Test]
    [Arguments("{ 'type': 'string', 'nullable': true }", "null")]
    [Arguments("{ 'type': 'integer' }", "1.0")]
    [Arguments("{ 'type': 'integer', 'minimum': 2, 'maximum': 2 }", "2")]
    [Arguments("{ 'type': 'string', 'format': 'uuid', 'maxLength': 1 }", "'\\ud83d\\ude00'")]
    [Arguments("{ 'type': 'string', 'pattern': '[' }", "'a'")]
    [Arguments("{ 'type': 'object', 'required': [ 'a' ], 'properties': { 'a': { 'writeOnly': true } } }", "{}")]
    [Arguments("{ 'oneOf': [ { 'type': 'string' }, { 'type': 'boolean' } ] }", "true")]
    [Arguments(
        "{ 'oneOf': [ { '$ref': '#/components/schemas/Dog' } ], 'discriminator': { 'propertyName': 'kind' } }",
        "{ 'kind': 'Dog' }"
    )]
    [Arguments("{ '$ref': '#/components/schemas/Node' }", "{ 'next': { 'next': {} } }")]
    public async Task Example_which_fits_its_schema_is_silent(string schema, string example) =>
        _ = await Assert.That(Contradictions(Response($"'schema': {schema}, 'example': {example}"))).IsEqualTo("");

    [Test]
    [Arguments("oneOf", "{ 'type': 'string' }, { 'type': 'boolean' }", "1")]
    [Arguments("anyOf", "{ 'type': 'string' }, { 'type': 'boolean' }", "[ 1 ]")]
    [Arguments("oneOf", "{ 'type': 'string', 'maxLength': 1 }, { 'type': 'boolean' }", "'ab'")]
    [Arguments("oneOf", "{ 'type': 'integer' }, { 'type': 'boolean' }", "null")]
    public async Task Example_of_a_union_of_simple_types_is_checked_per_type(string union, string types, string example)
    {
        var media = $"'schema': {{ '{union}': [ {types} ] }}, 'example': {example}";

        _ = await Assert.That(Contradictions(Response(media))).IsEqualTo("responses/200/content/application~1json");
    }

    [Test]
    public async Task Default_of_a_union_of_simple_types_is_checked_per_type()
    {
        const string Union = "'oneOf': [ { 'type': 'string' }, { 'type': 'boolean' } ]";
        var found = Contradictions(Response($"'schema': {{ {Union}, 'default': 1 }}"));

        _ = await Assert.That(found).IsEqualTo("responses/200/content/application~1json/schema");
    }

    [Test]
    [Arguments("'a'", 0)]
    [Arguments("true", 0)]
    [Arguments("1", 1)]
    public async Task Example_of_several_types_of_3_1_is_checked_per_type(string example, int warnings)
    {
        var definition = OpenApiLoader.Load(
            "a.json",
            Specs.Json(
                "{ 'openapi': '3.1.0', 'info': { 'title': 't', 'version': '1' }, 'paths': {}, 'components': "
                    + $"{{ 'schemas': {{ 'A': {{ 'type': [ 'string', 'boolean' ], 'example': {example} }} }} }} }}"
            )
        );

        _ = await Assert.That(definition.Diagnostics.Count(d => d.Id == "NAM0013")).IsEqualTo(warnings);
    }

    [Test]
    public async Task Every_example_of_the_definition_is_checked()
    {
        const string Paths = """
            '/a': { 'get': {
              'parameters': [ { 'name': 'q', 'in': 'query', 'example': 'x', 'schema': { 'type': 'integer' } } ],
              'requestBody': { 'content': { 'application/json': {
                'schema': { 'type': 'integer' }, 'examples': { 'ok': { 'value': 1 }, 'bad': { 'value': 'x' } } } } },
              'responses': { '200': { 'description': 'ok', 'content': { 'application/json': {
                'schema': { 'type': 'object', 'properties': { 'a': { 'type': 'integer', 'default': 'x' } } } } } } }
            } }
            """;

        _ = await Assert
            .That(Contradictions(Paths))
            .IsEqualTo(
                "parameters/0\nrequestBody/content/application~1json\n"
                    + "responses/200/content/application~1json/schema/properties/a"
            );
    }

    [Test]
    public async Task Written_text_of_another_media_type_is_not_checked_as_JSON() =>
        _ = await Assert
            .That(Contradictions(Response("'schema': { 'type': 'object' }, 'example': '<a/>'", "text/xml")))
            .IsEqualTo("");

    [Test]
    public async Task A_check_which_would_not_end_is_cut_off_with_a_warning()
    {
        var found = Contradictions(Response("'schema': { '$ref': '#/components/schemas/Loop' }, 'example': 1"));

        _ = await Assert.That(found).IsNotEqualTo("");
    }

    [Test]
    public async Task Unchecked_constraints_of_a_definition_are_collected_once()
    {
        var definition = OpenApiLoader.Load(
            "a.json",
            Specs.Json(
                "{ 'openapi': '3.1.0', 'info': { 'title': 't', 'version': '1' }, 'paths': {}, 'components': "
                    + "{ 'schemas': { 'A': { 'type': 'integer', 'minimum': 1 }, 'B': { 'type': 'integer', 'minimum': 2 },"
                    + " 'C': { 'type': 'string', 'maxLength': 3 } } } }"
            )
        );

        _ = await Assert.That(definition.UncheckedConstraints).IsEqualTo("'maxLength', 'minimum'");
    }

    [Test]
    public async Task The_first_of_several_schema_examples_is_used_and_all_are_checked()
    {
        var definition = OpenApiLoader.Load(
            "a.json",
            Specs.Json(
                "{ 'openapi': '3.1.0', 'info': { 'title': 't', 'version': '1' }, 'paths': {},"
                    + " 'components': { 'schemas': { 'A': { 'type': 'string', 'examples': [ 'a', 2 ] } } } }"
            )
        );

        _ = await Assert.That(definition.Schemas[0].Schema.Example).IsEqualTo(Specs.Json("'a'"));
        _ = await Assert.That(definition.Diagnostics.Single().Id).IsEqualTo("NAM0013");
    }

    [Test]
    public async Task An_expensive_pattern_ends_the_matching()
    {
        var text = new string('a', 40) + "!";
        var media = $"'schema': {{ 'type': 'string', 'pattern': '^(a|a)*$' }}, 'example': '{text}'";

        _ = await Assert.That(Contradictions(Response(media))).IsNotEqualTo("");
    }

    [Test]
    public async Task Checking_ends_after_too_many_values()
    {
        var array = "[ " + string.Join(",", Enumerable.Repeat("1", 90_000)) + " ]";
        var responses = string.Join(
            ",",
            Enumerable
                .Range(200, 30)
                .Select(status =>
                    $"'{status}': {{ 'description': 'x', 'content': {{ 'application/json': "
                    + $"{{ 'schema': {{ 'type': 'array', 'items': {{}} }}, 'example': {array} }} }} }}"
                )
        );
        var definition = Specs.Load($"'/a': {{ 'get': {{ 'responses': {{ {responses} }} }} }}");

        _ = await Assert.That(definition.Diagnostics.Select(d => d.Pointer).Distinct()).Contains("#");
    }
}
