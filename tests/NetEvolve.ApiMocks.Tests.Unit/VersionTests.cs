namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.Linq;
using System.Threading.Tasks;

public class VersionTests
{
    private static string Found(ApiDefinition definition) =>
        string.Join(
            ",",
            definition.Diagnostics.Select(d => $"{d.Id} {d.Pointer}").OrderBy(d => d, StringComparer.Ordinal)
        );

    private static ApiDefinition Load(string text) => OpenApiLoader.Load("orders.json", Specs.Json(text));

    private static ApiDefinition Modern(
        string paths,
        string schemas = "",
        string extra = "",
        string version = "3.1.0"
    ) =>
        Load(
            $"{{ 'openapi': '{version}', 'info': {{ 'title': 't', 'version': '1' }}, {extra} 'paths': {{ {paths} }}, "
                + $"'components': {{ 'schemas': {{ {schemas} }} }} }}"
        );

    private static ApiDefinition Swagger(string paths, string extra = "") =>
        Load($"{{ 'swagger': '2.0', 'info': {{ 'title': 't', 'version': '1' }}, {extra} 'paths': {{ {paths} }} }}");

    private const string Ok = "'responses': { '200': { 'description': 'ok' } }";

    [Test]
    [Arguments("2.0")]
    [Arguments("3.0")]
    [Arguments("3.1")]
    [Arguments("3.2")]
    public async Task Json_and_Yaml_of_every_version_give_the_model_of_OpenApi_30(string version)
    {
        var expected = OpenApiLoader.Load("orders.json", Matrix.Get("3.0"));
        var json = OpenApiLoader.Load("orders.json", Matrix.Get(version));
        var yaml = OpenApiLoader.Load("orders.yml", Matrix.Yaml(Matrix.Get(version))) with { Name = "orders.json" };

        _ = await Assert.That(Found(expected)).IsEqualTo("");
        _ = await Assert.That(expected.Operations.Count).IsEqualTo(2);
        _ = await Assert.That(json).IsEqualTo(expected);
        _ = await Assert.That(yaml).IsEqualTo(expected);
    }

    [Test]
    [Arguments("2.0")]
    [Arguments("3.0")]
    [Arguments("3.1")]
    [Arguments("3.2")]
    public async Task Every_version_generates_the_same_code(string version)
    {
        var expected = Harness.Run("InProcess", new Spec("orders.json", Matrix.Get("3.0")));
        var run = Harness.Run("InProcess", new Spec("orders.json", Matrix.Get(version)));

        _ = await Assert.That(run.Errors).IsEqualTo("");
        _ = await Assert.That(run.Diagnostics).IsEqualTo("NAM0015");
        _ = await Assert.That(run.Sources).IsEqualTo(expected.Sources);
    }

    [Test]
    public async Task Unquoted_yaml_versions_are_read()
    {
        const string yaml = """
            swagger: 2.0
            info: { title: t, version: 1 }
            paths:
              /a:
                get:
                  responses:
                    200: { description: ok, schema: &s { type: string } }
                    201: { description: ok, schema: *s }
            """;
        var definition = OpenApiLoader.Load("orders.yaml", yaml);

        _ = await Assert.That(Found(definition)).IsEqualTo("");
        _ = await Assert.That(definition.Operations.Single().Responses.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("'4.0.0'", "openapi")]
    [Arguments("'1.2'", "swagger")]
    public async Task Unknown_versions_are_an_error(string version, string key)
    {
        var definition = Load($"{{ '{key}': {version}, 'info': {{ 'title': 't', 'version': '1' }}, 'paths': {{}} }}");

        _ = await Assert.That(Found(definition)).IsEqualTo($"NAM0005 #/{key}");
    }

    [Test]
    [Arguments("'x'", "'x'")]
    [Arguments("5", "5")]
    [Arguments("true", "true")]
    [Arguments("{ 'a': 1 }", "{'a':1}")]
    public async Task Const_is_the_only_allowed_value(string value, string expected)
    {
        ArgumentNullException.ThrowIfNull(expected);

        var definition = Modern("", $"'A': {{ 'const': {value}, 'enum': [ 1, 2 ] }}");
        var schema = definition.Schemas.Single().Schema;

        _ = await Assert.That(Found(definition)).IsEqualTo("");
        _ = await Assert.That(schema.Enum.Single()).IsEqualTo(Specs.Json(expected));
    }

    [Test]
    public async Task Const_is_the_generated_response_value()
    {
        var spec = new Spec(
            "orders.json",
            Specs.Json(
                "{ 'openapi': '3.1.0', 'info': { 'title': 't', 'version': '1' }, 'paths': { '/a': { 'get': { 'responses': "
                    + "{ '200': { 'description': 'ok', 'content': { 'application/json': { 'schema': { 'type': 'object', "
                    + "'properties': { 'kind': { 'type': 'string', 'const': 'fixed' }, 'none': { 'const': null }, "
                    + "'gone': { 'type': 'null' } } } } } } } } } } }"
            )
        );
        var (sources, _, errors) = Harness.Run("InProcess", spec);

        _ = await Assert.That(errors).IsEqualTo("");
        _ = await Assert.That(sources).Contains("""{\"kind\":\"fixed\",\"none\":null,\"gone\":null}""");
    }

    [Test]
    public async Task Stricter_lower_and_upper_limit_wins()
    {
        var schemas = Modern(
            "",
            "'A': { 'minimum': 10, 'exclusiveMinimum': 0, 'maximum': 20, 'exclusiveMaximum': 30 }, "
                + "'B': { 'minimum': 0, 'exclusiveMinimum': 0, 'maximum': 9, 'exclusiveMaximum': 5 }"
        )
            .Schemas.ToDictionary(s => s.Name, s => s.Schema);

        _ = await Assert.That(schemas["A"].Minimum).IsEqualTo("10");
        _ = await Assert.That(schemas["A"].ExclusiveMinimum).IsNull();
        _ = await Assert.That(schemas["A"].Maximum).IsEqualTo("20");
        _ = await Assert.That(schemas["A"].ExclusiveMaximum).IsNull();
        _ = await Assert.That(schemas["B"].Minimum).IsNull();
        _ = await Assert.That(schemas["B"].ExclusiveMinimum).IsEqualTo("0");
        _ = await Assert.That(schemas["B"].Maximum).IsNull();
        _ = await Assert.That(schemas["B"].ExclusiveMaximum).IsEqualTo("5");
    }

    [Test]
    [Arguments("if", "{ 'type': 'string' }")]
    [Arguments("then", "{}")]
    [Arguments("$dynamicRef", "'#x'")]
    [Arguments("patternProperties", "{ '^a': {} }")]
    [Arguments("prefixItems", "[ {} ]")]
    [Arguments("dependentRequired", "{}")]
    [Arguments("contentEncoding", "'base64'")]
    [Arguments("nullable", "true")]
    [Arguments("frob", "1")]
    public async Task Schema_keyword_which_is_not_evaluated_is_a_warning(string keyword, string value)
    {
        var definition = Modern("", $"'A': {{ 'type': 'string', '{keyword}': {value} }}");

        _ = await Assert.That(Found(definition)).IsEqualTo($"NAM0003 #/components/schemas/A/{keyword}");
    }

    [Test]
    public async Task Boolean_schemas_and_type_lists()
    {
        var definition = Modern(
            "",
            "'A': { 'type': 'object', 'properties': { 'any': true, 'never': false, "
                + "'mixed': { 'type': [ 'string', 'integer' ] } } }"
        );

        _ = await Assert
            .That(Found(definition))
            .IsEqualTo(
                "NAM0003 #/components/schemas/A/properties/mixed/type,NAM0003 #/components/schemas/A/properties/never"
            );
    }

    [Test]
    public async Task Webhooks_callbacks_and_xml_are_warnings()
    {
        var definition = Modern(
            "'/a': { 'post': { 'callbacks': { 'c': {} , 'd': { '{$url}': {} } }, 'responses': { '200': "
                + "{ 'description': 'ok', 'content': { 'application/xml': {} } } } } }",
            extra: "'jsonSchemaDialect': 'urn:other', 'webhooks': { 'h': { 'post': { " + Ok + " } } },"
        );

        _ = await Assert
            .That(Found(definition))
            .IsEqualTo(
                "NAM0003 #/jsonSchemaDialect,NAM0003 #/paths/~1a/post/callbacks,"
                    + "NAM0003 #/paths/~1a/post/responses/200/content/application~1xml,NAM0003 #/webhooks"
            );
    }

    [Test]
    public async Task Document_with_webhooks_alone_is_not_broken()
    {
        var definition = Load(
            "{ 'openapi': '3.1.0', 'info': { 'title': 't', 'version': '1' }, 'webhooks': { 'h': {} } }"
        );

        _ = await Assert.That(Found(definition)).IsEqualTo("NAM0003 #/webhooks");
    }

    [Test]
    [Arguments("'application/jsonl': { 'itemSchema': { 'type': 'string' } }", "application~1jsonl")]
    [Arguments("'text/event-stream': {}", "text~1event-stream")]
    [Arguments("'multipart/mixed': { 'itemSchema': {} }", "multipart~1mixed")]
    public async Task Streaming_is_a_warning(string content, string type)
    {
        var definition = Modern(
            $"'/a': {{ 'get': {{ 'responses': {{ '200': {{ 'description': 'ok', 'content': {{ {content} }} }} }} }} }}",
            version: "3.2.0"
        );

        _ = await Assert.That(definition.HasErrors).IsFalse();
        _ = await Assert.That(Found(definition)).Contains($"NAM0003 #/paths/~1a/get/responses/200/content/{type}");
    }

    [Test]
    public async Task New_members_of_32_are_read_or_reported()
    {
        var definition = Modern(
            "'/a': { 'query': { "
                + Ok
                + " }, 'additionalOperations': { 'COPY': { "
                + Ok
                + " } }, "
                + "'get': { 'parameters': [ { 'in': 'querystring', 'name': 'q', 'content': { 'text/plain': {} } } ], "
                + "'responses': { '200': { 'description': 'ok', 'content': { "
                + "'application/json': { '$ref': '#/components/mediaTypes/M' }, "
                + "'text/plain': { 'examples': { 'a': { 'dataValue': 'x' } } }, "
                + "'text/csv': { 'examples': { 'a': { 'serializedValue': 'y' } } } } } } } }",
            extra: "",
            version: "3.2.0",
            schemas: ""
        );
        var content = definition.Operations.Single(o => o.Method == "GET").Responses.Single().Content;

        _ = await Assert
            .That(string.Join(",", definition.Operations.Select(o => o.Method).Order()))
            .IsEqualTo("COPY,GET,QUERY");
        _ = await Assert.That(content[0].Example).IsEqualTo("\"x\"");
        _ = await Assert
            .That(Found(definition))
            .IsEqualTo(
                "NAM0001 #/paths/~1a/get/responses/200/content/application~1json/$ref,"
                    + "NAM0003 #/paths/~1a/get/parameters/0/in,"
                    + "NAM0003 #/paths/~1a/get/responses/200/content/text~1csv/examples/a/serializedValue"
            );
    }

    [Test]
    public async Task Referenced_media_type_is_followed()
    {
        var definition = Load(
            "{ 'openapi': '3.2.0', 'info': { 'title': 't', 'version': '1' }, 'paths': { '/a': { 'get': { 'responses': "
                + "{ '200': { 'description': 'ok', 'content': { 'application/json': "
                + "{ '$ref': '#/components/mediaTypes/M' } } } } } } }, "
                + "'components': { 'mediaTypes': { 'M': { 'schema': { 'type': 'string' } } } } }"
        );

        _ = await Assert.That(Found(definition)).IsEqualTo("");
        _ = await Assert
            .That(definition.Operations.Single().Responses.Single().Content.Single().Schema!.Type)
            .IsEqualTo(ApiType.String);
    }

    [Test]
    [Arguments("'basePath': '/v2',", "/v2")]
    [Arguments("'basePath': '/v2', 'host': 'api.example.invalid',", "/v2")]
    [Arguments("'host': 'api.example.invalid:8080',", "")]
    [Arguments("", "")]
    public async Task Base_path_of_swagger_comes_from_basePath(string extra, string expected)
    {
        var definition = Swagger("", extra);

        _ = await Assert.That(Found(definition)).IsEqualTo("");
        _ = await Assert.That(definition.BasePath).IsEqualTo(expected);
    }

    [Test]
    [Arguments("")]
    [Arguments(", 'collectionFormat': 'csv'")]
    [Arguments(", 'collectionFormat': 'ssv'")]
    [Arguments(", 'collectionFormat': 'tsv'")]
    [Arguments(", 'collectionFormat': 'pipes'")]
    public async Task Swagger_array_in_the_query_which_is_not_multi_is_not_checked(string format)
    {
        var definition = Swagger(
            "'/a': { 'get': { 'parameters': [ { 'in': 'query', 'name': 'q', 'type': 'array', "
                + $"'items': {{ 'type': 'string' }}{format} }} ], 'schemes': [ 'http' ], {Ok} }} }}"
        );

        _ = await Assert.That(definition.HasErrors).IsFalse();
        _ = await Assert.That(definition.Operations.Single().Parameters.Single().IsDefaultStyle).IsFalse();
        _ = await Assert
            .That(
                definition.Diagnostics.Any(d =>
                    d.Pointer.StartsWith("#/paths/~1a/get/parameters/0/", StringComparison.Ordinal)
                )
            )
            .IsTrue();
    }

    [Test]
    [Arguments("'uniqueItems': true", "NAM0003 #/paths/~1a/get/parameters/0/uniqueItems")]
    [Arguments("'uniqueItems': false", "")]
    [Arguments("'multipleOf': 2", "NAM0003 #/paths/~1a/get/parameters/0/multipleOf")]
    [Arguments("'maxItems': 2", "NAM0003 #/paths/~1a/get/parameters/0/maxItems")]
    [Arguments("'minItems': 1", "")]
    public async Task Swagger_validation_keyword_of_a_parameter_is_read(string keyword, string expected)
    {
        var definition = Swagger(
            $"'/a': {{ 'get': {{ 'parameters': [ {{ 'in': 'header', 'name': 'q', 'type': 'integer', {keyword} }} ], {Ok} }} }}"
        );

        _ = await Assert.That(Found(definition)).IsEqualTo(expected);
        _ = await Assert.That(definition.Operations.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Swagger_keywords_of_items_and_response_headers_do_not_break_the_definition()
    {
        const string keywords = "'uniqueItems': true, 'maxItems': 2, 'minItems': 1, 'multipleOf': 2";
        var definition = Swagger(
            "'/a': { 'get': { 'parameters': [ { 'in': 'query', 'name': 'q', 'type': 'array', 'collectionFormat': 'multi', "
                + $"'items': {{ 'type': 'integer', {keywords} }} }} ], 'responses': {{ '200': {{ 'description': 'ok', "
                + $"'headers': {{ 'X-A': {{ 'type': 'integer', {keywords} }} }} }} }} }} }}"
        );

        _ = await Assert.That(definition.Diagnostics.Select(d => d.Id)).DoesNotContain("NAM0001");
        _ = await Assert.That(definition.Operations.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Swagger_nested_collection_format_is_a_warning()
    {
        var definition = Swagger(
            "'/a': { 'get': { 'parameters': [ { 'in': 'header', 'name': 'q', 'type': 'array', 'items': "
                + "{ 'type': 'array', 'items': { 'type': 'string' }, 'collectionFormat': 'pipes' } } ], "
                + Ok
                + " } }"
        );

        _ = await Assert
            .That(Found(definition))
            .IsEqualTo("NAM0003 #/paths/~1a/get/parameters/0/items/collectionFormat");
    }

    [Test]
    public async Task Swagger_referenced_form_field_is_a_form()
    {
        var definition = Swagger(
            "'/a': { 'post': { 'consumes': [ 'application/x-www-form-urlencoded' ], "
                + "'parameters': [ { '$ref': '#/parameters/F' } ], "
                + Ok
                + " } }",
            "'parameters': { 'F': { 'in': 'formData', 'name': 'f', 'type': 'string' } },"
        );

        _ = await Assert
            .That(definition.Operations.Single().RequestBody!.Content.Single().ContentType)
            .IsEqualTo("application/x-www-form-urlencoded");
    }

    [Test]
    [Arguments("{ 'in': 'body', 'name': 'b', 'schema': { 'type': 'object', 'description': '%' } }")]
    [Arguments("{ 'in': 'formData', 'name': 'f', 'type': 'string', 'description': '%' }")]
    public async Task Swagger_inlining_of_shared_parameters_is_limited(string parameter)
    {
        var shared = $"{parameter}".Replace("%", new string('x', 100_000), StringComparison.Ordinal);
        var paths = string.Join(
            ",",
            Enumerable
                .Range(0, 100)
                .Select(i =>
                    $"'/a{i}': {{ 'post': {{ 'parameters': [ {{ '$ref': '#/parameters/P' }} ], "
                    + "'responses': { '200': { 'description': 'ok' } } } }"
                )
        );

        var definition = Swagger(paths, $"'parameters': {{ 'P': {shared} }},");

        _ = await Assert.That(definition.HasErrors).IsTrue();
        var error = definition.Diagnostics.Single(x => x.Id == "NAM0001");

        _ = await Assert.That(error.Message).Contains("shared parameters");
    }

    [Test]
    public async Task Swagger_problems_name_the_place_in_the_document()
    {
        var definition = Swagger(
            "",
            "'definitions': { 'A': { 'type': 'object', 'properties': { 'b': { '$ref': 'other.json#/B' } } }, "
                + "'C': { 'type': 'string', 'x-a': 1, 'maxItems': 1 } },"
        );

        _ = await Assert
            .That(Found(definition))
            .IsEqualTo("NAM0002 #/definitions/A/properties/b/$ref,NAM0003 #/definitions/C/maxItems");
    }
}
