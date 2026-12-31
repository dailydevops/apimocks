namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

public class CompositionTests
{
    private const string Closed = """
        'Base': { 'type': 'object', 'required': [ 'id' ], 'additionalProperties': false,
          'properties': { 'id': { 'type': 'string' } } },
        'Order': { 'additionalProperties': false, 'properties': { 'own': { 'type': 'boolean' } },
          'allOf': [ { '$ref': '#/components/schemas/Base' },
            { 'required': [ 'total' ], 'properties': { 'total': { 'type': 'integer' } } } ] },
        'Holder': { 'type': 'object', 'properties': {
          'order': { 'nullable': true, 'allOf': [ { '$ref': '#/components/schemas/Order' } ] },
          'self': { 'nullable': true, 'allOf': [ { '$ref': '#/components/schemas/Holder' } ] } } }
        """;

    private const string Pets = """
        'Pet': { 'oneOf': [ { '$ref': '#/components/schemas/Cat' }, { '$ref': '#/components/schemas/Dog' } ],
          'discriminator': { 'propertyName': 'kind', 'mapping': { 'cat': '#/components/schemas/Cat' } } },
        'Cat': { 'type': 'object', 'required': [ 'kind' ], 'additionalProperties': false,
          'properties': { 'kind': { 'type': 'string' }, 'lives': { 'type': 'integer' } } },
        'Dog': { 'type': 'object', 'required': [ 'kind' ], 'properties': { 'bark': { 'type': 'boolean' } } },
        'Owner': { 'type': 'object', 'properties': { 'pet': { '$ref': '#/components/schemas/Pet' },
          'other': { 'anyOf': [ { '$ref': '#/components/schemas/Dog' } ],
            'discriminator': { 'propertyName': 'kind' } } } }
        """;

    [Test]
    [Arguments("Order", "{'id':'a','total':1,'own':true}")]
    [Arguments("Holder", "{'order':{'id':'a','total':1},'self':{}}")]
    public async Task AllOf_is_merged(string root, string json)
    {
        var (assembly, diagnostics) = DtoTests.Compile("", Closed);

        var written = DtoTests.Write(assembly, root, DtoTests.Read(assembly, root, json));

        using var expected = JsonDocument.Parse(Specs.Json($"{json}"));
        using var actual = JsonDocument.Parse(written);
        _ = await Assert.That(JsonElement.DeepEquals(actual.RootElement, expected.RootElement)).IsTrue();
        _ = await Assert.That(diagnostics).IsEqualTo("");
    }

    [Test]
    [Arguments("{'id':'a'}", "$: missing required property 'total'")]
    [Arguments("{'id':'a','total':1,'nope':1}", "$.nope: expected no additional property")]
    public async Task AllOf_keeps_the_restrictions(string json, string reason)
    {
        var (assembly, _) = DtoTests.Compile("", Closed);

        var exception = await Assert.That(() => DtoTests.Read(assembly, "Order", json)).Throws<JsonException>();

        _ = await Assert.That(exception!.Message).IsEqualTo(reason);
    }

    [Test]
    public async Task AllOf_of_one_reference_keeps_its_type()
    {
        var (assembly, _) = DtoTests.Compile("", Closed);

        var holder = assembly.GetType("Shop.Mocks.orders.Holder", throwOnError: true)!;

        _ = await Assert.That(holder.GetProperty("Order")!.PropertyType.Name).IsEqualTo("Order");
    }

    [Test]
    [Arguments("'A': { 'type': 'string', 'allOf': [ { 'type': 'integer' } ] }", "/A/allOf")]
    [Arguments(
        "'A': { 'allOf': [ { '$ref': '#/components/schemas/B' }, { 'type': 'object' } ] },"
            + "'B': { 'allOf': [ { '$ref': '#/components/schemas/A' }, { 'type': 'object' } ] }",
        "/allOf"
    )]
    public async Task AllOf_which_cannot_be_merged_is_a_warning(string schemas, string suffix)
    {
        var definition = Specs.Load("", schemas);

        _ = await Assert.That(definition.HasErrors).IsFalse();
        _ = await Assert
            .That(definition.Diagnostics.Any(d => d.Pointer.EndsWith(suffix, StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task AllOf_expansion_is_limited()
    {
        var schemas = string.Join(
            ",",
            Enumerable
                .Range(1, 2000)
                .Select(i =>
                    $"'S{i}': {{ 'properties': {{ 'p{i}': {{}} }}, "
                    + $"'allOf': [ {{ '$ref': '#/components/schemas/S{i - 1}' }} ] }}"
                )
        );

        var definition = Specs.Load("", "'S0': {}," + schemas);

        _ = await Assert
            .That(definition.Diagnostics.Any(d => d.Message.Contains("too large", StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Discriminated_union_is_a_type_hierarchy()
    {
        var (assembly, diagnostics) = DtoTests.Compile("", Pets);
        var pet = assembly.GetType("Shop.Mocks.orders.Pet", throwOnError: true)!;

        var cat = DtoTests.Read(assembly, "Pet", "{'lives':9,'kind':'cat'}");
        var dog = DtoTests.Read(assembly, "Pet", "{'kind':'Dog','bark':true}");

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That(pet.IsInterface).IsTrue();
        _ = await Assert.That(cat!.GetType().Name).IsEqualTo("Cat");
        _ = await Assert.That(dog!.GetType().Name).IsEqualTo("Dog");
        _ = await Assert.That(pet.IsInstanceOfType(cat) && pet.IsInstanceOfType(dog)).IsTrue();
        _ = await Assert.That(DtoTests.Write(assembly, "Pet", cat)).IsEqualTo(Specs.Json("{'kind':'cat','lives':9}"));
        _ = await Assert.That(DtoTests.Write(assembly, "Pet", dog)).IsEqualTo(Specs.Json("{'bark':true,'kind':'Dog'}"));
    }

    [Test]
    public async Task Missing_or_wrong_discriminator_value_is_written_correctly()
    {
        var (assembly, _) = DtoTests.Compile("", Pets);

        var dog = DtoTests.Read(assembly, "Dog", "{'kind':'other','bark':true}");
        var cat = DtoTests.Read(assembly, "Cat", "{'kind':'Dog'}");

        _ = await Assert.That(DtoTests.Write(assembly, "Pet", dog)).IsEqualTo(Specs.Json("{'kind':'Dog','bark':true}"));
        _ = await Assert.That(DtoTests.Write(assembly, "Pet", cat)).IsEqualTo(Specs.Json("{'kind':'cat'}"));
    }

    [Test]
    [Arguments("{'kind':'cow'}", "$.kind: expected one of")]
    [Arguments("{}", "$.kind: expected one of")]
    [Arguments("[]", "$: expected an object")]
    public async Task Unknown_discriminator_is_rejected(string json, string reason)
    {
        var (assembly, _) = DtoTests.Compile("", Pets);

        var exception = await Assert.That(() => DtoTests.Read(assembly, "Pet", json)).Throws<JsonException>();

        _ = await Assert.That(exception!.Message).StartsWith(reason);
    }

    [Test]
    public async Task Variants_may_include_their_base()
    {
        const string schemas = """
            'Pet': { 'type': 'object', 'required': [ 'kind' ], 'properties': { 'kind': { 'type': 'string' } },
              'oneOf': [ { '$ref': '#/components/schemas/Cat' } ], 'discriminator': { 'propertyName': 'kind' } },
            'Cat': { 'allOf': [ { '$ref': '#/components/schemas/Pet' },
              { 'type': 'object', 'properties': { 'lives': { 'type': 'integer' } } } ] }
            """;

        var (assembly, diagnostics) = DtoTests.Compile("", schemas);
        var cat = DtoTests.Read(assembly, "Pet", "{'kind':'Cat','lives':1}");

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That(DtoTests.Write(assembly, "Pet", cat)).IsEqualTo(Specs.Json("{'kind':'Cat','lives':1}"));
    }

    [Test]
    [Arguments("'oneOf': [ { 'type': 'string' }, { 'type': 'integer' } ]")]
    [Arguments("'anyOf': [ { '$ref': '#/components/schemas/B' } ]")]
    [Arguments(
        "'oneOf': [ { 'type': 'object', 'properties': { 'k': {} } } ], 'required': [ 'k' ], 'discriminator': { 'propertyName': 'k' }"
    )]
    [Arguments(
        "'oneOf': [ { '$ref': '#/components/schemas/C' } ], 'required': [ 'k' ], 'discriminator': { 'propertyName': 'k' }"
    )]
    public async Task Union_without_usable_discriminator_is_a_JsonElement_with_warning(string union)
    {
        var schemas =
            $"'A': {{ {union} }}, 'B': {{ 'type': 'object' }}, 'C': {{ 'type': 'string' }},"
            + "'Holder': { 'type': 'object', 'properties': { 'a': { '$ref': '#/components/schemas/A' } } }";

        var (assembly, diagnostics) = DtoTests.Compile("", schemas);
        var holder = assembly.GetType("Shop.Mocks.orders.Holder", throwOnError: true)!;

        _ = await Assert.That(diagnostics).Contains("UST0003");
        _ = await Assert.That(holder.GetProperty("A")!.PropertyType).IsEqualTo(typeof(JsonElement?));
    }

    [Test]
    public async Task Generated_response_of_a_union_names_its_variant()
    {
        const string paths = """
            '/pet': { 'get': { 'responses': { '200': { 'description': 'ok', 'content': { 'application/json': {
              'schema': { 'oneOf': [ { '$ref': '#/components/schemas/Cat' } ],
                'discriminator': { 'propertyName': 'kind', 'mapping': { 'tom': 'Cat' } } } } } } } } },
            '/any': { 'get': { 'responses': { '200': { 'description': 'ok', 'content': { 'application/json': {
              'schema': { 'oneOf': [ { 'type': 'integer', 'minimum': 3 }, { 'type': 'string', 'enum': [ 'a' ] } ] } } } } } } }
            """;

        var (sources, _, errors) = Harness.Run("", new Spec("orders.json", Specs.Document(paths, Pets)));

        _ = await Assert.That(errors).IsEqualTo("");
        _ = await Assert.That(sources).Contains("\\\"kind\\\":\\\"tom\\\"");
        _ = await Assert.That(sources).Contains("Body1 = \"3\"u8");
    }

    [Test]
    public async Task AllOf_keeps_the_stricter_restrictions()
    {
        const string schemas = """
            'A': { 'allOf': [
              { 'properties': { 'v': { 'type': 'number', 'minimum': 1, 'maxLength': 9, 'enum': [ 1, 2, 3 ] },
                  'l': { 'type': 'array', 'items': { 'type': 'string' } },
                  'm': { 'type': 'object', 'additionalProperties': { 'type': 'integer' } } } },
              { 'properties': { 'v': { 'type': 'integer', 'minimum': 2, 'maxLength': 5, 'enum': [ 2, 3 ] },
                  'l': { 'items': { 'minLength': 1 } },
                  'm': { 'additionalProperties': { 'minimum': 0 } } } } ] }
            """;

        var definition = Specs.Load("", schemas);
        var value = definition.Schemas[0].Schema.Properties[0].Schema;

        _ = await Assert.That(definition.Diagnostics).IsEmpty();
        _ = await Assert.That($"{value.Type} {value.Minimum} {value.MaxLength}").IsEqualTo("Integer 2 5");
        _ = await Assert.That(string.Join(",", value.Enum)).IsEqualTo("2,3");
    }

    [Test]
    [Arguments("'allOf': [ { 'type': 'string', 'enum': [ 'a' ] }, { 'enum': [ 'b' ] } ]", "'enum'")]
    [Arguments("'allOf': [ { 'type': 'string', 'format': 'uuid' }, { 'format': 'date' } ]", "'format'")]
    [Arguments(
        "'allOf': [ { 'oneOf': [ { '$ref': '#/components/schemas/B' }, { '$ref': '#/components/schemas/C' } ] } ]",
        "inside 'allOf'"
    )]
    [Arguments("'allOf': [ { '$ref': '#/components/schemas/U' } ]", "of a composed schema")]
    [Arguments("'allOf': [ { 'properties': { 'a': {} } }, { 'type': 'object', 'example': {} } ]", "'example'")]
    [Arguments(
        "'oneOf': [ { '$ref': '#/components/schemas/B' } ], 'required': [ 'k' ], 'properties': { 'x': {} },"
            + "'discriminator': { 'propertyName': 'k', 'mapping': { 'z': 'Nope' } }",
        "next to 'oneOf'"
    )]
    [Arguments(
        "'oneOf': [ { '$ref': '#/components/schemas/B' } ], 'anyOf': [ { '$ref': '#/components/schemas/C' } ]",
        "'anyOf'"
    )]
    public async Task Composition_gaps_are_reported(string schema, string message)
    {
        var schemas =
            $"'A': {{ {schema} }}, 'B': {{ 'type': 'object' }}, 'C': {{ 'type': 'object', 'properties': {{ 'c': {{}} }} }},"
            + "'U': { 'oneOf': [ { '$ref': '#/components/schemas/C' } ] }";

        var definition = Specs.Load("", schemas);

        _ = await Assert.That(string.Join("\n", definition.Diagnostics.Select(d => d.Message))).Contains(message);
    }

    [Test]
    public async Task Inline_union_of_a_property_can_be_null()
    {
        const string schemas = """
            'Holder': { 'type': 'object', 'properties': { 'items': { 'type': 'array', 'items': {
              'oneOf': [ { '$ref': '#/components/schemas/A' }, { 'type': 'null' } ],
              'discriminator': { 'propertyName': 'k' } } } } },
            'A': { '$ref': '#/components/schemas/B' },
            'B': { 'type': 'object', 'required': [ 'k' ], 'properties': { 'k': { 'type': 'string' } } }
            """;

        var (assembly, diagnostics) = DtoTests.Compile("", schemas);
        const string json = "{'items':[{'k':'B'},null]}";

        var written = DtoTests.Write(assembly, "Holder", DtoTests.Read(assembly, "Holder", json));

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That(written).IsEqualTo(Specs.Json(json));
    }
}
