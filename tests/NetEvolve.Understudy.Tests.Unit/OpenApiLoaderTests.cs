namespace NetEvolve.Understudy.Tests.Unit;

using System.Linq;
using System.Threading.Tasks;

public class OpenApiLoaderTests
{
    private const string Components = """
        'components': {
          'responses': {
            'Ok': {
              'description': 'ok',
              'content': {
                'application/json': {
                  'schema': { '$ref': '#/components/schemas/Order' },
                  'examples': { 'first': { '$ref': '#/components/examples/One' }, 'second': { 'value': { 'id': 'a-2' } } }
                }
              }
            }
          },
          'examples': { 'One': { 'value': { 'id': 'a-1' } } },
          'schemas': {
            'Order': {
              'type': 'object',
              'required': [ 'id' ],
              'properties': {
                'id': { 'type': 'string', 'format': 'uuid', 'readOnly': true, 'minLength': 1, 'pattern': '^a' },
                'note': { 'type': 'string', 'nullable': true, 'default': null, 'example': 'x' },
                'quantity': { 'type': 'integer', 'minimum': 1, 'exclusiveMinimum': true, 'maximum': 9 },
                'state': { 'type': 'string', 'enum': [ 'new', 'done' ] },
                'lines': { 'type': 'array', 'minItems': 1, 'items': { '$ref': '#/components/schemas/Order' } },
                'tags': { 'type': 'object', 'additionalProperties': { 'type': 'boolean' } },
                'closed': { 'type': 'object', 'additionalProperties': false }
              }
            }
          }
        },
        """;

    private static ApiDefinition Orders() => Specs.Load(Specs.Orders, extra: Components);

    [Test]
    public async Task Operation_is_read_with_merged_parameters()
    {
        var definition = Orders();
        var operation = definition.Operations.Single();

        _ = await Assert.That(definition.Diagnostics.Count).IsEqualTo(0);
        _ = await Assert.That(operation.Method).IsEqualTo("PUT");
        _ = await Assert.That(operation.Path).IsEqualTo("/orders/{id}");
        _ = await Assert.That(operation.OperationId).IsEqualTo("UpdateOrder");
        _ = await Assert.That(operation.Parameters.Count).IsEqualTo(2);

        var id = operation.Parameters.Single(p => p.Name == "id");
        _ = await Assert.That(id.In).IsEqualTo(ApiParameterLocation.Path);
        _ = await Assert.That(id.Required).IsTrue();

        var trace = operation.Parameters.Single(p => p.Name == "trace");
        _ = await Assert.That(trace.Required).IsTrue();
        _ = await Assert.That(trace.Schema!.Type).IsEqualTo(ApiType.Integer);
    }

    [Test]
    public async Task Request_and_response_bodies_are_read_through_references()
    {
        var operation = Orders().Operations.Single();

        _ = await Assert.That(operation.RequestBody!.Required).IsTrue();
        _ = await Assert.That(operation.RequestBody.Content.Single().Schema!.Reference).IsEqualTo("Order");
        _ = await Assert.That(string.Join(",", operation.Responses.Select(r => r.Status))).IsEqualTo("200,default");

        var content = operation.Responses[0].Content.Single();
        _ = await Assert.That(content.ContentType).IsEqualTo("application/json");
        _ = await Assert.That(content.Example).IsEqualTo("""{"id":"a-1"}""");
        _ = await Assert.That(operation.Responses[1].Content.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Component_schemas_are_read()
    {
        var order = Orders().Schemas.Single();
        var properties = order.Schema.Properties.ToDictionary(p => p.Name, p => p.Schema);

        _ = await Assert.That(order.Name).IsEqualTo("Order");
        _ = await Assert.That(order.Schema.Type).IsEqualTo(ApiType.Object);
        _ = await Assert.That(order.Schema.Required.Single()).IsEqualTo("id");

        var id = properties["id"];
        _ = await Assert.That(id.Format).IsEqualTo("uuid");
        _ = await Assert.That(id.ReadOnly).IsTrue();
        _ = await Assert.That(id.MinLength).IsEqualTo(1);
        _ = await Assert.That(id.Pattern).IsEqualTo("^a");

        var note = properties["note"];
        _ = await Assert.That(note.Type).IsEqualTo(ApiType.String);
        _ = await Assert.That(note.Nullable).IsTrue();
        _ = await Assert.That(note.Default).IsEqualTo("null");
        _ = await Assert.That(note.Example).IsEqualTo("\"x\"");

        var quantity = properties["quantity"];
        _ = await Assert.That(quantity.ExclusiveMinimum).IsEqualTo("1");
        _ = await Assert.That(quantity.Minimum).IsNull();
        _ = await Assert.That(quantity.Maximum).IsEqualTo("9");

        _ = await Assert.That(string.Join(",", properties["state"].Enum)).IsEqualTo("\"new\",\"done\"");
        _ = await Assert.That(properties["lines"].MinItems).IsEqualTo(1);
        _ = await Assert.That(properties["lines"].Items!.Reference).IsEqualTo("Order");
        _ = await Assert.That(properties["tags"].AdditionalProperties!.Type).IsEqualTo(ApiType.Boolean);
        _ = await Assert.That(properties["closed"].AdditionalPropertiesAllowed).IsFalse();
    }

    [Test]
    [Arguments("", "")]
    [Arguments("'servers': [],", "")]
    [Arguments("'servers': [ { 'url': '/' } ],", "")]
    [Arguments("'servers': [ { 'url': '/v1/' }, { 'url': '/v2' } ],", "/v1")]
    [Arguments("'servers': [ { 'url': 'v1' } ],", "/v1")]
    [Arguments("'servers': [ { 'url': 'https://api.example.invalid:8443/shop/v1?x=1' } ],", "/shop/v1")]
    [Arguments("'servers': [ { 'url': 'https://api.example.invalid' } ],", "")]
    [Arguments(
        "'servers': [ { 'url': 'https://{host}/{v}', 'variables': { 'host': { 'default': 'a' }, 'v': { 'default': 'v3' } } } ],",
        "/v3"
    )]
    [Arguments("'servers': [ { 'url': './v1' } ],", "/v1")]
    [Arguments("'servers': [ { 'url': '.' } ],", "")]
    [Arguments("'servers': [ { 'url': 'api/./v1/' } ],", "/api/v1")]
    [Arguments("'servers': [ { 'url': '/api/old/../v1' } ],", "/api/v1")]
    [Arguments("'servers': [ { 'url': 'https://api.example.invalid/shop/./v1' } ],", "/shop/v1")]
    public async Task Base_path_comes_from_the_first_server(string servers, string expected)
    {
        var definition = Specs.Load("", extra: servers);

        _ = await Assert.That(definition.BasePath).IsEqualTo(expected);
        _ = await Assert.That(definition.Diagnostics.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("../v1")]
    [Arguments("/a/../../v1")]
    public async Task Server_url_above_the_root_is_resolved_from_the_root_with_a_warning(string server)
    {
        var definition = Specs.Load("", extra: $"'servers': [ {{ 'url': '{server}' }} ],");

        _ = await Assert.That(definition.BasePath).IsEqualTo("/v1");
        var diagnostic = definition.Diagnostics.Single();
        _ = await Assert.That($"{diagnostic.Id} {diagnostic.Pointer}").IsEqualTo("UST0003 #/servers/0/url");
    }

    [Test]
    public async Task Yaml_is_read_into_the_same_model()
    {
        const string yaml = """
            openapi: 3.0.3
            info: { title: t, version: '1' }
            paths:
              /orders:
                get: { responses: { '200': { description: ok } } }
            """;

        var json = Specs.Load("'/orders': { 'get': { 'responses': { '200': { 'description': 'ok' } } } }");

        _ = await Assert.That(OpenApiLoader.Load("orders.yaml", yaml) with { Name = json.Name }).IsEqualTo(json);
    }
}
