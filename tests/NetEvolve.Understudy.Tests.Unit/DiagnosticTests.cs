namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Linq;
using System.Threading.Tasks;

public class DiagnosticTests
{
    private static string Get(string operation) => $"'/a': {{ 'get': {{ {operation} }} }}";

    private const string Ok = "'responses': { '200': { 'description': 'ok' } }";

    private static string Content(string mediaType, string body) =>
        Get($"'responses': {{ '200': {{ 'description': 'ok', 'content': {{ '{mediaType}': {{ {body} }} }} }} }}");

    private static async Task HasSingle(ApiDefinition definition, string id, string pointer)
    {
        var found = string.Join("\n", definition.Diagnostics.Select(d => $"{d.Id} {d.Pointer}"));

        _ = await Assert.That(found).IsEqualTo($"{id} {pointer}");
    }

    [Test]
    [Arguments("https://example.invalid/s.json#/A")]
    [Arguments("other.json#/components/schemas/A")]
    public async Task External_reference_is_an_error(string reference)
    {
        var definition = Specs.Load("", $"'A': {{ '$ref': '{reference}' }}");

        await HasSingle(definition, "UST0002", "#/components/schemas/A/$ref");
        _ = await Assert.That(definition.HasErrors).IsTrue();
    }

    [Test]
    public async Task External_path_item_is_an_error() =>
        await HasSingle(Specs.Load("'/a': { '$ref': 'other.json#/a' }"), "UST0002", "#/paths/~1a/$ref");

    [Test]
    public async Task Reference_inside_example_data_is_not_a_reference() =>
        _ = await Assert
            .That(Specs.Load(Content("application/json", "'example': { '$ref': 'x.json' }")).Diagnostics.Count)
            .IsEqualTo(0);

    [Test]
    [Arguments("'$ref': '#/components/schemas/Missing'")]
    [Arguments("'$ref': '#/components/schemas/B'")]
    [Arguments("'$ref': '#/components/schemas/C/properties/x'")]
    public async Task Unresolvable_schema_reference_is_an_error(string schema)
    {
        var definition = Specs.Load(
            "",
            $"'A': {{ {schema} }}, 'B': {{ '$ref': '#/components/schemas/A' }},"
                + " 'C': { 'properties': { 'x': { 'type': 'string' } } }"
        );

        _ = await Assert.That(definition.HasErrors).IsTrue();
        _ = await Assert
            .That(
                definition.Diagnostics.Any(d =>
                    d.Pointer.StartsWith("#/components/schemas/A", StringComparison.Ordinal)
                )
            )
            .IsTrue();
    }

    [Test]
    [Arguments("parameters", "'parameters': [ { '$ref': '#/components/parameters/X' } ], " + Ok)]
    [Arguments("requestBodies", "'requestBody': { '$ref': '#/components/requestBodies/X' }, " + Ok)]
    [Arguments("responses", "'responses': { '200': { '$ref': '#/components/responses/X' } }")]
    public async Task Circular_or_missing_component_reference_is_an_error(string kind, string operation)
    {
        const string components = """
            'components': {
              'parameters': { 'X': { '$ref': '#/components/parameters/X' } },
              'requestBodies': { 'X': { '$ref': '#/components/requestBodies/Missing' } },
              'responses': { 'X': { '$ref': '#/components/responses/Y' }, 'Y': { '$ref': '#/components/responses/X' } }
            },
            """;

        var definition = Specs.Load(Get(operation), extra: components);

        _ = await Assert.That(definition.HasErrors).IsTrue();
        _ = await Assert.That(definition.Diagnostics.Single().Pointer).StartsWith("#/components/" + kind + "/");
    }

    [Test]
    [Arguments("allOf", "'allOf': [ {} ]")]
    [Arguments("oneOf", "'oneOf': [ {} ]")]
    [Arguments("anyOf", "'anyOf': [ {} ]")]
    [Arguments("not", "'not': {}")]
    [Arguments("xml", "'xml': { 'name': 'a' }")]
    [Arguments("multipleOf", "'multipleOf': 2")]
    [Arguments("uniqueItems", "'uniqueItems': true")]
    [Arguments("maxItems", "'maxItems': 2")]
    [Arguments("minProperties", "'minProperties': 1")]
    [Arguments("maxProperties", "'maxProperties': 1")]
    public async Task Unsupported_schema_keyword_is_a_warning(string keyword, string schema)
    {
        var definition = Specs.Load("", $"'A': {{ {schema} }}");

        await HasSingle(definition, "UST0003", "#/components/schemas/A/" + keyword);
        _ = await Assert.That(definition.HasErrors).IsFalse();
    }

    [Test]
    public async Task Keyword_next_to_a_reference_is_a_warning() =>
        await HasSingle(
            Specs.Load(
                "",
                "'A': { 'properties': { 'b': { '$ref': '#/components/schemas/B', 'nullable': true } } }, 'B': {}"
            ),
            "UST0003",
            "#/components/schemas/A/properties/b/nullable"
        );

    [Test]
    [Arguments("callbacks", "'callbacks': {}, ")]
    [Arguments("servers", "'servers': [ { 'url': '/x' } ], ")]
    public async Task Unsupported_operation_member_is_a_warning(string member, string json)
    {
        var text = member == "callbacks" ? "'callbacks': { 'c': { '{$request.body}': {} } }, " : json;

        await HasSingle(Specs.Load(Get(text + Ok)), "UST0003", "#/paths/~1a/get/" + member);
    }

    [Test]
    public async Task Path_item_servers_are_a_warning() =>
        await HasSingle(Specs.Load("'/a': { 'servers': [ { 'url': '/x' } ] }"), "UST0003", "#/paths/~1a/servers");

    [Test]
    [Arguments("headers", "'headers': { 'h': { 'schema': { 'type': 'string' } } }")]
    [Arguments("links", "'links': { 'l': { 'operationId': 'x' } }")]
    public async Task Unsupported_response_member_is_a_warning(string member, string json) =>
        await HasSingle(
            Specs.Load(Get($"'responses': {{ '200': {{ 'description': 'ok', {json} }} }}")),
            "UST0003",
            "#/paths/~1a/get/responses/200/" + member
        );

    [Test]
    [Arguments("application/xml")]
    [Arguments("multipart/form-data")]
    [Arguments("application/x-www-form-urlencoded")]
    public async Task Unsupported_media_type_is_a_warning(string mediaType) =>
        await HasSingle(
            Specs.Load(Content(mediaType, "")),
            "UST0003",
            "#/paths/~1a/get/responses/200/content/" + mediaType?.Replace("/", "~1", StringComparison.Ordinal)
        );

    [Test]
    public async Task External_example_is_a_warning_and_not_loaded() =>
        await HasSingle(
            Specs.Load(
                Content("application/json", "'examples': { 'e': { 'externalValue': 'https://example.invalid/e' } }")
            ),
            "UST0003",
            "#/paths/~1a/get/responses/200/content/application~1json/examples/e/externalValue"
        );

    [Test]
    [Arguments("style", "'in': 'query', 'style': 'pipeDelimited', 'schema': {}")]
    [Arguments("explode", "'in': 'query', 'explode': false, 'schema': {}")]
    [Arguments("allowReserved", "'in': 'query', 'allowReserved': true, 'schema': {}")]
    [Arguments("allowEmptyValue", "'in': 'query', 'allowEmptyValue': true, 'schema': {}")]
    [Arguments("content", "'in': 'query', 'content': { 'application/json': {} }")]
    public async Task Unsupported_parameter_member_is_a_warning(string member, string json) =>
        await HasSingle(
            Specs.Load(Get($"'parameters': [ {{ 'name': 'q', {json} }} ], " + Ok)),
            "UST0003",
            "#/paths/~1a/get/parameters/0/" + member
        );

    [Test]
    public async Task Security_is_reported_once_as_information()
    {
        var definition = Specs.Load(Get("'security': [ { 'k': [] } ], " + Ok), extra: "'security': [ { 'k': [] } ],");

        await HasSingle(definition, "UST0004", "#/security");
        _ = await Assert.That(definition.HasErrors).IsFalse();
    }

    [Test]
    [Arguments("3.1.0", "openapi")]
    [Arguments("2.0", "swagger")]
    public async Task Other_versions_are_not_supported_yet(string version, string key)
    {
        var text = Specs.Json($"{{ '{key}': '{version}', 'info': {{ 'title': 't', 'version': '1' }}, 'paths': {{}} }}");

        await HasSingle(OpenApiLoader.Load("orders.json", text), "UST0005", "#/" + key);
    }

    [Test]
    [Arguments("{ nope")]
    [Arguments("[1]")]
    [Arguments("{}")]
    [Arguments("")]
    [Arguments("{ 'openapi': '3.0.3', 'info': { 'title': 't', 'version': '1' } }")]
    [Arguments("{ 'openapi': '3.0.3', 'info': { 'title': 't', 'version': '1' }, 'paths': { '/a': {}, '/a': {} } }")]
    [Arguments(
        "{ 'openapi': '3.0.3', 'info': { 'title': 't', 'version': '1' }, 'paths': {}, 'components': { 'schemas': { 'A': null } } }"
    )]
    public async Task Broken_document_is_an_error_and_never_throws(string text) =>
        _ = await Assert.That(OpenApiLoader.Load("orders.json", Specs.Json(text ?? string.Empty)).HasErrors).IsTrue();

    [Test]
    [Arguments("'/a': { 'get': { 'responses': { 'abc': { 'description': 'x' } } } }", "#/paths/~1a/get/responses/abc")]
    [Arguments("'a': { 'get': { 'responses': { '200': { 'description': 'x' } } } }", "#/paths/a")]
    [Arguments(
        "'/a': { 'get': { 'parameters': [ { 'name': 'q' } ], 'responses': { '200': { 'description': 'x' } } } }",
        "#/paths/~1a/get/parameters/0/in"
    )]
    public async Task Invalid_member_is_an_error_with_location(string paths, string location)
    {
        var definition = Specs.Load(paths);

        _ = await Assert.That(definition.HasErrors).IsTrue();
        _ = await Assert.That(definition.Diagnostics.Any(d => d.Pointer == location)).IsTrue();
    }

    [Test]
    public async Task Unknown_member_is_an_error_with_location() =>
        await HasSingle(Specs.Load("", "'A': { 'if': {} }"), "UST0001", "#/components/schemas/A/if");
}
