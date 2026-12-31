namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

public class DtoTests
{
    private const string Schemas = """
        'Order': {
          'type': 'object',
          'required': [ 'id', 'state', 'note' ],
          'properties': {
            'id': { 'type': 'string', 'format': 'uuid' },
            'state': { 'type': 'string', 'enum': [ 'open', 'in-progress', '' ] },
            'note': { 'type': 'string', 'nullable': true },
            'priority': { 'type': 'integer', 'format': 'int32', 'enum': [ -1, 1 ] },
            'total': { 'type': 'number', 'format': 'decimal' },
            'ratio': { 'type': 'number' },
            'weight': { 'type': 'number', 'format': 'float' },
            'count': { 'type': 'integer' },
            'paid': { 'type': 'boolean' },
            'created': { 'type': 'string', 'format': 'date-time' },
            'due': { 'type': 'string', 'format': 'date' },
            'blob': { 'type': 'string', 'format': 'byte' },
            'anything': {},
            'free': { 'type': 'object' },
            'labels': { 'type': 'object', 'additionalProperties': { 'type': 'string' } },
            'lines': { 'type': 'array', 'items': { '$ref': '#/components/schemas/Line' } },
            'address': { 'type': 'object', 'properties': { 'city': { 'type': 'string' } } },
            'parent': { '$ref': '#/components/schemas/Order' },
            'tags': { '$ref': '#/components/schemas/Tags' }
          }
        },
        'Line': {
          'type': 'object',
          'required': [ 'sku' ],
          'properties': { 'sku': { 'type': 'string' } },
          'additionalProperties': { 'type': 'integer' }
        },
        'Tags': { 'type': 'array', 'items': { 'type': 'string', 'nullable': true } }
        """;

    private const string Full = """
        {'id':'11111111-2222-3333-4444-555555555555','state':'in-progress','note':null,'priority':-1,'total':12.50,
        'ratio':0.5,'weight':1.5,'count':9000000000,'paid':true,'created':'2030-01-02T03:04:05+01:00',
        'due':'2030-01-02','blob':'AQID','anything':[1,{'a':null}],'free':{'x':1},'labels':{'a':'b'},
        'lines':[{'sku':'A-1','extra':2}],'address':{'city':'Exampleville'},
        'parent':{'id':'11111111-2222-3333-4444-555555555555','state':'','note':'n'},'tags':['t',null]}
        """;

    internal static (Assembly Assembly, string Diagnostics) Compile(string paths, string? schemas = Schemas)
    {
        var driver = Harness
            .Driver([new Spec("orders.json", Specs.Document(paths, schemas))])
            .RunGeneratorsAndUpdateCompilation(Harness.Compilation, out var compiled, out _);
        var problems = compiled
            .GetDiagnostics()
            .Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Location.SourceTree is not null);
        using var stream = new MemoryStream();

        if (problems.Any() || !compiled.Emit(stream).Success)
        {
            throw new InvalidOperationException(string.Join("\n", problems));
        }

        return (
            Assembly.Load(stream.ToArray()),
            string.Join("\n", driver.GetRunResult().Diagnostics.Select(d => d.Id))
        );
    }

    internal static object? Read(Assembly assembly, string root, string json) =>
        assembly
            .GetType("Shop.Mocks.orders.Json", throwOnError: true)!
            .GetMethod("Read" + root)!
            .Invoke(
                null,
                BindingFlags.DoNotWrapExceptions,
                null,
                [new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(Specs.Json(json)))],
                null
            );

    internal static string Write(Assembly assembly, string root, object? value) =>
        Encoding.UTF8.GetString(
            (byte[])
                assembly
                    .GetType("Shop.Mocks.orders.Json", throwOnError: true)!
                    .GetMethod("Write" + root)!
                    .Invoke(null, [value])!
        );

    [Test]
    public async Task All_supported_constructs_round_trip()
    {
        var (assembly, diagnostics) = Compile("");

        var written = Write(assembly, "Order", Read(assembly, "Order", Full));

        var expected = Specs.Json(Full.ReplaceLineEndings(""));
        _ = await Assert.That(written).IsEqualTo(expected);
        _ = await Assert.That(diagnostics).IsEqualTo("");
    }

    [Test]
    public async Task Types_are_public_and_typed()
    {
        var (assembly, _) = Compile("");
        var order = assembly.GetType("Shop.Mocks.orders.Order", throwOnError: true)!;

        _ = await Assert.That(order.IsPublic).IsTrue();
        _ = await Assert.That(order.GetProperty("Id")!.PropertyType).IsEqualTo(typeof(Guid));
        _ = await Assert.That(order.GetProperty("Total")!.PropertyType).IsEqualTo(typeof(decimal?));
        _ = await Assert.That(order.GetProperty("Due")!.PropertyType).IsEqualTo(typeof(DateOnly?));
        _ = await Assert.That(order.GetProperty("State")!.PropertyType.IsEnum).IsTrue();
        _ = await Assert.That(order.GetProperty("Parent")!.PropertyType).IsEqualTo(order);
        _ = await Assert.That(order.GetProperty("Address")!.PropertyType.Name).IsEqualTo("OrderAddress");
    }

    [Test]
    [Arguments("{'id':'11111111-2222-3333-4444-555555555555','state':'open'}", "$: missing required property 'note'")]
    [Arguments("{'id':1,'state':'open','note':null}", "$.id: expected a UUID")]
    [Arguments("{'id':null}", "$.id: expected a UUID")]
    [Arguments("{'state':'closed'}", "$.state: expected one of")]
    [Arguments("{'priority':2}", "$.priority: expected one of")]
    [Arguments("{'count':1.5}", "$.count: expected an integer")]
    [Arguments("{'ratio':1e999}", "$.ratio: expected a number")]
    [Arguments("{'due':'02.01.2030'}", "$.due: expected a date")]
    [Arguments("{'lines':[{'sku':5}]}", "$.lines[0].sku: expected a string")]
    [Arguments("{'lines':[{'sku':'a','x':'y'}]}", "$.lines[0].x: expected an integer")]
    [Arguments("{'tags':{}}", "$.tags: expected an array")]
    [Arguments("[]", "$: expected an object")]
    [Arguments("{'id':", "depth")]
    [Arguments(
        "{'id':'11111111-2222-3333-4444-555555555555','state':'open','note':null} {}",
        "after a single JSON value"
    )]
    public async Task Invalid_input_is_reported_with_a_reason(string json, string reason)
    {
        var (assembly, _) = Compile("");

        var exception = await Assert.That(() => Read(assembly, "Order", json)).Throws<JsonException>();

        if (reason != "depth")
        {
            _ = await Assert.That(exception!.Message).Contains(reason);
        }
    }

    [Test]
    public async Task Untyped_lists_and_maps_keep_their_values()
    {
        var (assembly, _) = Compile(
            "",
            "'L': { 'type': 'array' }, 'M': { 'type': 'object', 'additionalProperties': {} }"
        );

        var list = Write(assembly, "L", Read(assembly, "L", "[1,'a',true,null,{'b':[]}]"));
        var map = Write(assembly, "M", Read(assembly, "M", "{'a':1,'b':null,'a':{'c':2}}"));

        using var assert = Assert.Multiple();
        _ = await Assert.That(list).IsEqualTo(Specs.Json("[1,'a',true,null,{'b':[]}]"));
        _ = await Assert.That(map).IsEqualTo(Specs.Json("{'a':{'c':2},'b':null}"));
        _ = await Assert.That(() => Read(assembly, "L", "{}")).Throws<JsonException>();
        _ = await Assert.That(() => Read(assembly, "M", "{'\\uD800':1}")).Throws<JsonException>();
    }

    [Test]
    public async Task Escaped_names_and_values_are_recognized()
    {
        var (assembly, _) = Compile(
            "",
            "'E': { 'type': 'object', 'properties': { 'kind': { 'type': 'string', 'enum': [ 'open' ] } } }"
        );

        var written = Write(assembly, "E", Read(assembly, "E", "{'k\\u0069nd':'op\\u0065n'}"));

        _ = await Assert.That(written).IsEqualTo(Specs.Json("{'kind':'open'}"));
        _ = await Assert.That(() => Read(assembly, "E", "{'\\uD800':1}")).Throws<JsonException>();
        _ = await Assert.That(() => Read(assembly, "E", "{'kind':'\\uD800'}")).Throws<JsonException>();
    }

    [Test]
    public async Task Invalid_utf8_is_a_JsonException()
    {
        var (assembly, _) = Compile("");
        var read = assembly.GetType("Shop.Mocks.orders.Json")!.GetMethod("ReadTags")!;
        byte[] json = [(byte)'[', (byte)'"', 0xC3, 0x28, (byte)'"', (byte)']'];
        // A lone surrogate is valid UTF-8 on the wire, but no string.
        var surrogate = Encoding.UTF8.GetBytes(Specs.Json("['\\uD800']"));

        foreach (var input in new[] { json, surrogate })
        {
            _ = await Assert
                .That(() =>
                    read.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [new ReadOnlyMemory<byte>(input)], null)
                )
                .Throws<JsonException>();
        }
    }

    [Test]
    public async Task Deeply_nested_inline_schemas_and_extras_compile()
    {
        var name = new string('a', 300);
        var schema = "{ 'type': 'string' }";

        for (var i = 0; i < 10; i++)
        {
            schema = $"{{ 'type': 'object', 'properties': {{ '{name}': {schema} }}, 'additionalProperties': {{}} }}";
        }

        var (assembly, _) = Compile(
            "",
            $"'A': {schema}, 'B': {{ 'type': 'object', 'additionalProperties': {{}}, 'required': [ 'x' ] }}"
        );

        var written = Write(assembly, "B", Read(assembly, "B", "{'x':1,'y':2}"));

        _ = await Assert.That(written).IsEqualTo(Specs.Json("{'x':1,'y':2}"));
    }

    [Test]
    public async Task Nesting_depth_is_limited()
    {
        var (assembly, _) = Compile(
            "",
            "'Node': { 'type': 'object', 'properties': { 'n': { '$ref': '#/components/schemas/Node' } } }"
        );
        var json = string.Concat(Enumerable.Repeat("{'n':", 10_000)) + "{}" + new string('}', 10_000);

        var exception = await Assert.That(() => Read(assembly, "Node", json)).Throws<JsonException>();

        _ = await Assert.That(exception!.Message).Contains("depth");
    }

    [Test]
    public async Task Closed_object_rejects_unknown_members_and_an_open_one_skips_them()
    {
        var (assembly, _) = Compile(
            "",
            "'Closed': { 'type': 'object', 'additionalProperties': false }, 'Open': { 'type': 'object', 'properties': { 'a': {} } }"
        );

        _ = await Assert.That(() => Read(assembly, "Closed", "{'x':1}")).Throws<JsonException>();
        _ = await Assert.That(Write(assembly, "Open", Read(assembly, "Open", "{'x':[{}]}"))).IsEqualTo("{}");
    }

    [Test]
    public async Task Read_only_and_write_only_properties_are_not_required()
    {
        var (assembly, _) = Compile(
            "",
            "'A': { 'type': 'object', 'required': [ 'r', 'w', 'x' ], 'properties': {"
                + " 'r': { 'type': 'string', 'readOnly': true }, 'w': { 'type': 'string', 'writeOnly': true } } }"
        );

        var exception = await Assert.That(() => Read(assembly, "A", "{}")).Throws<JsonException>();

        _ = await Assert.That(exception!.Message).Contains("'x'");
        _ = await Assert.That(Write(assembly, "A", Read(assembly, "A", "{'x':1}"))).IsEqualTo(Specs.Json("{'x':1}"));
    }

    [Test]
    public async Task Request_response_and_parameter_schemas_get_types()
    {
        const string paths = """
            '/orders/{id}': {
              'post': {
                'operationId': 'create-order',
                'parameters': [ { 'name': 'id', 'in': 'path', 'required': true,
                                  'schema': { 'type': 'string', 'enum': [ 'a' ] } } ],
                'requestBody': { 'content': { 'application/json': { 'schema': {
                  'type': 'object', 'properties': { 'a': { 'type': 'string' } } } } } },
                'responses': {
                  '200': { 'description': 'ok', 'content': { 'application/problem+json': { 'schema': {
                    'type': 'array', 'items': { 'type': 'object', 'properties': { 'b': { 'type': 'integer' } } } } } } },
                  'default': { 'description': 'ok', 'content': { 'application/json': { 'schema': {
                    '$ref': '#/components/schemas/Tags' } } } }
                }
              },
              'get': { 'responses': { '200': { 'description': 'ok', 'content': { 'application/json': { 'schema': {
                'type': 'string' } } } } } }
            }
            """;

        var (assembly, _) = Compile(paths);

        foreach (
            var (root, json) in new[]
            {
                ("CreateOrderRequest", "{'a':'x'}"),
                ("CreateOrderResponse200", "[{'b':1}]"),
                ("CreateOrderResponseDefault", "['x']"),
                ("GetOrdersIdResponse200", "'x'"),
            }
        )
        {
            _ = await Assert.That(Write(assembly, root, Read(assembly, root, json))).IsEqualTo(Specs.Json(json));
        }

        _ = await Assert.That(assembly.GetType("Shop.Mocks.orders.CreateOrderIdParameter")).IsNull();
        _ = await Assert.That(assembly.GetType("Shop.Mocks.orders.CreateOrderResponse200Item")).IsNotNull();
    }

    [Test]
    public async Task Hostile_names_are_sanitized_and_escaped()
    {
        const string hostile = "\\\"; } class Evil { //\\n\\u2028";
        const string schemas = """
            'class': { 'type': 'object', 'properties': {
              'class': { 'type': 'string' }, 'Class': { 'type': 'string' }, 'Equals': { 'type': 'string' },
              'GetType': { 'type': 'string' }, '1': { 'type': 'string' }, '': { 'type': 'string' },
              'additionalProperties': { 'type': 'string' }, 'HOSTILE': { 'type': 'string', 'enum': [ 'HOSTILE' ] }
            }, 'required': [ 'HOSTILE' ], 'additionalProperties': { 'type': 'string' } },
            'Json': { 'type': 'object' }, 'Definition': { 'type': 'object' }, 'string': { 'type': 'object' },
            'String': { 'type': 'object', 'properties': { 'a': { '$ref': '#/components/schemas/string' } } },
            'Choice': { 'type': 'string', 'enum': [ 'a', 'A', 'a b', 'a-b' ] }
            """;
        var (assembly, _) = Compile(
            "'/a': { 'get': { 'operationId': 'HOSTILE', 'responses': { '200': { 'description': 'ok' } } } }",
            schemas.Replace("HOSTILE", hostile, StringComparison.Ordinal)
        );

        var json =
            "{'class':'1','Class':'2','Equals':'3','GetType':'4','1':'5','':'6','additionalProperties':'7',"
            + "'HOSTILE':'HOSTILE','z':'8'}";
        json = json.Replace("HOSTILE", "\\u0022; } class Evil { //\\n\\u2028", StringComparison.Ordinal);
        using var written = JsonDocument.Parse(Write(assembly, "Class", Read(assembly, "Class", json)));

        _ = await Assert.That(written.RootElement.EnumerateObject().Count()).IsEqualTo(9);
        _ = await Assert.That(assembly.GetTypes().Any(t => t.Name == "Evil")).IsFalse();
    }

    [Test]
    [Arguments("'A': { 'type': 'array', 'items': { '$ref': '#/components/schemas/A' } }")]
    [Arguments("'A': { 'type': 'object', 'additionalProperties': { '$ref': '#/components/schemas/A' } }")]
    [Arguments("'A': { 'type': 'number', 'enum': [ 1.5 ] }")]
    [Arguments("'A': { 'type': 'string', 'enum': [ 1 ] }")]
    public async Task Construct_without_a_type_is_a_warning(string schemas)
    {
        var (_, diagnostics) = Compile("", schemas);

        _ = await Assert.That(diagnostics).IsEqualTo("NAM0003");
    }

    [Test]
    public async Task Long_alias_chain_does_not_overflow()
    {
        var schemas = string.Join(
            ",",
            Enumerable
                .Range(0, 5000)
                .Select(i => $"'A{i}': {{ 'type': 'array', 'items': {{ '$ref': '#/components/schemas/A{i + 1}' }} }}")
                .Append("'A5000': { 'type': 'string' }")
        );

        var (_, diagnostics) = Compile("", schemas);

        _ = await Assert.That(diagnostics).Contains("NAM0003");
    }
}
