namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Linq;
using System.Threading.Tasks;

public class ExternalReferenceTests
{
    private const string Head = "openapi: 3.0.3\ninfo: { title: t, version: '1' }\n";

    private static string Api(string reference) =>
        Head
        + "paths:\n  /a:\n    get:\n      responses:\n        '200':\n          description: ok\n"
        + $"          content:\n            application/json:\n              schema: {{ $ref: '{reference}' }}\n";

    private const string Common = """
        components:
          schemas:
            Order:
              type: object
              properties:
                id: { type: string, example: A-1 }
                address: { $ref: '#/components/schemas/Address' }
                next: { $ref: '#/components/schemas/Order' }
            Address:
              type: object
              properties:
                city: { $ref: './nested/city.yaml' }
        """;

    private static (string Sources, string Diagnostics, string Errors) Run(string api, params Spec[] others) =>
        Harness.Run("", [new Spec("/p/api.yaml", api), .. others]);

    private static Spec File(string path, string content) => new(path, content, isSpec: false);

    [Test]
    public async Task Schemas_of_other_additional_files_become_types()
    {
        var (sources, diagnostics, errors) = Run(
            Api("common.yaml#/components/schemas/Order"),
            File("/p/common.yaml", Common),
            File("/p/nested/city.yaml", "type: string\nexample: Berlin\n")
        );

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That(errors).IsEqualTo("");
        _ = await Assert.That(sources).Contains("class Order").And.Contains("class Address").And.Contains("Berlin");
    }

    [Test]
    public async Task Component_which_only_references_a_file_keeps_its_name()
    {
        var (sources, diagnostics, errors) = Run(
            Api("#/components/schemas/Purchase") + "components:\n  schemas:\n    Purchase: { $ref: 'order.json' }\n",
            File("/p/order.json", """{ "type": "object", "properties": { "id": { "type": "string" } } }""")
        );

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That(errors).IsEqualTo("");
        _ = await Assert.That(sources).Contains("class Purchase");
    }

    [Test]
    public async Task Path_items_and_responses_of_other_files_are_read()
    {
        var (sources, diagnostics, errors) = Run(
            Head + "paths:\n  /a: { $ref: 'sub/paths.yaml#/a' }\n",
            File("/p/sub/paths.yaml", "a:\n  get:\n    responses:\n      '200': { $ref: '../responses.yaml#/Ok' }\n"),
            File(
                "/p/responses.yaml",
                "Ok:\n  description: ok\n  content:\n    text/plain: { example: from-the-file }\n"
            )
        );

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That(errors).IsEqualTo("");
        _ = await Assert.That(sources).Contains("from-the-file");
    }

    [Test]
    public async Task Swagger_definitions_of_another_file_are_read()
    {
        var (sources, diagnostics, errors) = Run(
            "swagger: '2.0'\ninfo: { title: t, version: '1' }\npaths:\n  /a:\n    get:\n      responses:\n"
                + "        '200': { description: ok, schema: { $ref: 'defs.yaml#/definitions/Item' } }\n",
            File("/p/defs.yaml", "definitions:\n  Item: { type: object, properties: { id: { type: string } } }\n")
        );

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That(errors).IsEqualTo("");
        _ = await Assert.That(sources).Contains("class Item");
    }

    [Test]
    public async Task Mapping_to_other_files_is_followed()
    {
        var (_, diagnostics, errors) = Run(
            Api("pet.yaml"),
            File(
                "/p/pet.yaml",
                "oneOf: [ { $ref: 'dog.yaml' } ]\n"
                    + "discriminator: { propertyName: kind, mapping: { hound: 'dog.yaml' } }\n"
            ),
            File("/p/dog.yaml", "type: object\nrequired: [ kind ]\nproperties: { kind: { type: string } }\n")
        );

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That(errors).IsEqualTo("");
    }

    [Test]
    [Arguments("missing.yaml#/A")]
    [Arguments("../p2/common.yaml#/components/schemas/Order")]
    [Arguments("https://example.invalid/common.yaml#/A")]
    [Arguments("file:///p/common.yaml#/components/schemas/Order")]
    [Arguments("common.yaml#/components/schemas/Missing")]
    [Arguments("common.yaml#anchor")]
    [Arguments("broken.json")]
    public async Task What_is_not_in_the_additional_files_is_an_error(string reference)
    {
        var (_, diagnostics, _) = Run(
            Api(reference),
            File("/p/common.yaml", "components: { schemas: { Order: { type: object } } }"),
            File("/p/broken.json", "{ nope")
        );

        _ = await Assert.That(diagnostics).IsEqualTo("UST0002");
    }

    [Test]
    public async Task References_which_only_go_in_circles_are_an_error()
    {
        var (_, diagnostics, _) = Run(
            Head + "paths:\n  /a: { $ref: 'a.yaml' }\n",
            File("/p/a.yaml", "$ref: 'b.yaml'\n"),
            File("/p/b.yaml", "$ref: 'a.yaml'\n")
        );

        _ = await Assert.That(diagnostics).IsEqualTo("UST0002");
    }

    [Test]
    public async Task Copies_of_referenced_parts_are_limited()
    {
        var paths = string.Concat(Enumerable.Range(0, 200).Select(i => $"  /a{i}: {{ $ref: 'big.yaml' }}\n"));
        var (_, diagnostics, _) = Run(
            Head + "paths:\n" + paths,
            File("/p/big.yaml", "description: " + new string('x', 100_000) + "\n")
        );

        _ = await Assert.That(diagnostics).IsEqualTo("UST0001");
    }

    [Test]
    public async Task A_name_which_is_taken_is_reported()
    {
        var (_, diagnostics, errors) = Run(
            Api("common.yaml#/components/schemas/Order") + "components:\n  schemas:\n    Order: { type: string }\n",
            File("/p/common.yaml", "components: { schemas: { Order: { type: object } } }")
        );

        _ = await Assert.That(diagnostics).IsEqualTo("UST0003");
        _ = await Assert.That(errors).IsEqualTo("");
    }

    [Test]
    public async Task Copies_of_referenced_schemas_are_limited()
    {
        var properties = string.Concat(
            Enumerable.Range(0, 200).Select(i => $"      p{i}: {{ $ref: 'big.yaml#/s{i}' }}\n")
        );
        var big = string.Concat(
            Enumerable.Range(0, 200).Select(i => $"s{i}: {{ description: {new string('x', 100_000)} }}\n")
        );
        var (_, diagnostics, _) = Run(
            Head
                + "paths: {}\ncomponents:\n  schemas:\n    A:\n      properties:\n"
                + properties.Replace("      p", "        p", StringComparison.Ordinal),
            File("/p/big.yaml", big)
        );

        _ = await Assert.That(diagnostics).Contains("UST0001");
    }
}
