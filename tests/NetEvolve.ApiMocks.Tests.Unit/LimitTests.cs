namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.CSharp;

/// <summary>The work for an untrusted definition is limited, and reaching a limit is reported.</summary>
public class LimitTests
{
    private static string Body(string schema) =>
        "'/a': { 'post': { 'requestBody': { 'content': { 'application/json': { 'schema': "
        + schema
        + " } } }, 'responses': { '200': { 'description': 'ok' } } } }";

    private static string Properties(int count, string schema) =>
        "{ 'type': 'object', 'properties': { "
        + string.Join(", ", Enumerable.Range(0, count).Select(i => $"'p{i}': {schema}"))
        + " } }";

    private static string[] Messages(string paths, string? schemas = null)
    {
        // Bodies are only described for code which has member rules.
        var compilation = Harness.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("class C { void F(dynamic m) => m.Members<long>(); }")
        );

        return Harness
            .Driver([new Spec("orders.json", Specs.Document(paths, schemas))])
            .RunGenerators(compilation)
            .GetRunResult()
            .Diagnostics.Select(x => x.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
    }

    [Test]
    [Arguments(200, false)]
    [Arguments(201, true)]
    public async Task Too_many_body_members_are_reported(int count, bool reported)
    {
        var messages = Messages(Body(Properties(count, "{ 'type': 'string' }")));

        _ = await Assert
            .That(messages.Any(x => x.Contains("do not see all", StringComparison.Ordinal)))
            .IsEqualTo(reported);
    }

    [Test]
    public async Task Schemas_which_reference_each_other_without_values_end()
    {
        var schemas = string.Join(
            ", ",
            Enumerable
                .Range(0, 6)
                .Select(i => $"'C{i}': " + Properties(20, $"{{ '$ref': '#/components/schemas/C{i + 1}' }}"))
                .Append("'C6': { 'type': 'object' }")
        );

        var messages = Messages(Body("{ '$ref': '#/components/schemas/C0' }"), schemas);

        _ = await Assert.That(messages.Any(x => x.Contains("do not see all", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task A_referenced_enum_counts_for_the_limit_of_the_example_check()
    {
        var values = string.Join(", ", Enumerable.Range(0, 1000).Select(i => $"'v{i}'"));
        var example = string.Join(", ", Enumerable.Repeat("'v999'", 3000));

        var definition = Specs.Load(
            Body("{ 'type': 'array', 'items': { '$ref': '#/components/schemas/E' }, 'example': [ " + example + " ] }"),
            $"'E': {{ 'type': 'string', 'enum': [ {values} ] }}"
        );

        _ = await Assert
            .That(definition.Diagnostics.Select(x => x.Message))
            .Contains("the example is too large or its schema too deep to be checked");
    }

    [Test]
    public async Task A_deeply_nested_example_below_a_union_does_not_crash()
    {
        // A chain of components, so that the document stays flat while the composed value gets deep.
        var example = string.Concat(Enumerable.Repeat("{ 'a': ", 50)) + "1" + new string('}', 50);
        var schemas = string.Join(
            ", ",
            Enumerable
                .Range(0, 20)
                .Select(i =>
                    $"'W{i}': {{ 'type': 'object', 'properties': {{ 'x': {{ '$ref': '#/components/schemas/W{i + 1}' }} }} }}"
                )
                .Append($"'W20': {{ 'type': 'object', 'example': {example} }}")
        );

        var (_, diagnostics, errors) = Harness.Run(
            "Container",
            new Spec(
                "orders.json",
                Specs.Document(
                    "'/a': { 'get': { 'responses': { '200': { 'description': 'ok', 'content': { 'application/json': "
                        + "{ 'schema': { 'oneOf': [ { '$ref': '#/components/schemas/W0' } ], "
                        + "'discriminator': { 'propertyName': 'kind' } } } } } } } }",
                    schemas
                )
            )
        );

        using var assert = Assert.Multiple();
        _ = await Assert.That(diagnostics).DoesNotContain("CS8785");
        _ = await Assert.That(errors).IsEmpty();
    }
}
