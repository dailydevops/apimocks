namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using NetEvolve.ApiMocks.Runtime;

public class ResponseTests
{
    private sealed record Answer(int Status, string? ContentType, string Body);

    internal static (MockOperation[] Operations, string Diagnostics) Compile(
        string paths,
        string? schemas = null,
        string extra = ""
    )
    {
        var driver = Harness
            .Driver([new Spec("orders.json", Specs.Document(paths, schemas, extra))])
            .RunGeneratorsAndUpdateCompilation(Harness.Compilation, out var compiled, out _);
        var problems = compiled
            .GetDiagnostics()
            .Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Location.SourceTree is not null);
        using var stream = new MemoryStream();

        if (problems.Any() || !compiled.Emit(stream).Success)
        {
            throw new InvalidOperationException(string.Join("\n", problems));
        }

        var operations = (MockOperation[])
            Assembly
                .Load(stream.ToArray())
                .GetType("Shop.Mocks.orders.Definition", throwOnError: true)!
                .GetField("Operations")!
                .GetValue(null)!;

        return (
            operations,
            string.Join(
                ",",
                driver
                    .GetRunResult()
                    .Diagnostics.Select(d => d.Id)
                    // Nearly every schema of these tests has a constraint.
                    .Where(id => id != "NAM0015")
                    .OrderBy(id => id, StringComparer.Ordinal)
            )
        );
    }

    [Test]
    [Arguments("x-multi-segment", "/contents/src/app.cs", 200)]
    [Arguments("x-ms-skip-url-encoding", "/contents/src/app.cs", 200)]
    [Arguments("allowReserved", "/contents/src/app.cs", 200)]
    [Arguments("x-multi-segment", "/contents/src%2Fapp.cs", 200)]
    [Arguments("x-multi-segment", "/contents/app.cs", 200)]
    [Arguments("x-multi-segment", "/contents", 404)]
    [Arguments("x-other", "/contents/src/app.cs", 404)]
    [Arguments("x-other", "/contents/src%2Fapp.cs", 200)]
    public async Task A_marked_path_parameter_at_the_end_takes_several_segments(
        string marker,
        string path,
        int status,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, _) = Compile(
            "'/contents/{path}': { 'get': { 'parameters': [ { 'name': 'path', 'in': 'path', 'required': true,"
                + $" '{marker}': true, 'schema': {{ 'type': 'string' }} }} ],"
                + " 'responses': { '200': { 'description': 'ok' } } } }"
        );

        var answer = await Send(operations, path, cancellationToken: cancellationToken);

        _ = await Assert.That(answer.Status).IsEqualTo(status);
    }

    [Test]
    [Arguments("/branches/main", 200, "branch")]
    [Arguments("/branches/feature/x", 200, "branch")]
    [Arguments("/branches/main/protection", 200, "protection")]
    [Arguments("/branches/feature/x/protection", 200, "protection")]
    [Arguments("/branches/feature/x/protection/", 200, "protection")]
    [Arguments("/branches/feature/x/protection/admins", 200, "admins")]
    [Arguments("/branches/feature/x/rename", 200, "branch")]
    [Arguments("/branches", 404, "")]
    public async Task A_marked_path_parameter_takes_several_segments_in_front_of_others(
        string path,
        int status,
        string body,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, diagnostics) = Compile(
            $"{Marked("", "branch")}, {Marked("/protection", "protection")}, {Marked("/protection/admins", "admins")}"
        );

        var answer = await Send(operations, path, cancellationToken: cancellationToken);

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That(answer.Status).IsEqualTo(status);
        _ = await Assert.That(answer.Body).IsEqualTo(status == 200 ? $"\"{body}\"" : "");
    }

    [Test]
    public async Task A_path_without_the_segments_behind_is_not_found(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, _) = Compile(Marked("/protection", "protection"));

        var answer = await Send(operations, "/branches/feature/x", cancellationToken: cancellationToken);

        _ = await Assert.That(answer.Status).IsEqualTo(404);
    }

    [Test]
    [Arguments("POST", "/branches/main", 405)]
    [Arguments("POST", "/branches/feature/x", 405)]
    [Arguments("DELETE", "/branches/feature/x/rename", 405)]
    [Arguments("POST", "/branches/feature/x/rename", 200)]
    [Arguments("POST", "/other", 404)]
    public async Task A_method_which_the_path_does_not_have_is_not_allowed(
        string method,
        string path,
        int status,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, _) = Compile($"{Marked("", "branch")}, {Marked("/rename", "rename", "post")}");

        var answer = await Send(operations, path, method, cancellationToken);

        _ = await Assert.That(answer.Status).IsEqualTo(status);
    }

    [Test]
    public async Task Parameters_of_mixed_segments_in_front_are_kept(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        static string Required(string name, string more = "") =>
            $"{{ 'name': '{name}', 'in': 'path', 'required': true, {more} 'schema': {{ 'type': 'string' }} }}";

        var (operations, _) = Compile(
            "'/files/{name}.{ext}/{path}/raw': { 'get': { 'parameters': [ "
                + $"{Required("name")}, {Required("ext")}, {Required("path", "'x-multi-segment': true,")} ],"
                + " 'responses': { '200': { 'description': 'ok' } } } }"
        );

        var answer = await Send(operations, "/files/a.txt/src/app/raw", cancellationToken: cancellationToken);

        _ = await Assert.That(answer.Status).IsEqualTo(200);
    }

    [Test]
    [Arguments("\"a\"", 200)]
    [Arguments("{\"name\":\"Tom\"}", 200)]
    [Arguments("[1,2]", 200)]
    [Arguments("1", 400)]
    [Arguments("{\"name\":1}", 400)]
    public async Task A_union_of_different_JSON_types_is_read_by_its_first_token(
        string body,
        int status,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, diagnostics) = Compile(
            "'/pets': { 'post': { 'requestBody': { 'required': true, 'content': { 'application/json': { 'schema': {"
                + " 'oneOf': [ { 'type': 'string' }, { '$ref': '#/components/schemas/Cat' },"
                + " { 'type': 'array', 'items': { 'type': 'integer' } } ] } } } },"
                + " 'responses': { '200': { 'description': 'ok' } } } }",
            "'Cat': { 'type': 'object', 'properties': { 'name': { 'type': 'string' } } }"
        );
        var builder = WebApplication.CreateSlimBuilder();
        _ = builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        _ = app.UseApiMocks(operations);
        await app.StartAsync(cancellationToken: cancellationToken);
        using var client = app.GetTestClient();
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(
            new System.Uri("/pets", System.UriKind.Relative),
            content,
            cancellationToken
        );

        _ = await Assert.That(diagnostics).IsEqualTo("");
        _ = await Assert.That((int)response.StatusCode).IsEqualTo(status);
    }

    private static string Marked(string behind, string body, string method = "get") =>
        $"'/branches/{{branch}}{behind}': {{ '{method}': {{ 'parameters': [ {{ 'name': 'branch', 'in': 'path',"
        + " 'required': true, 'x-multi-segment': true, 'schema': { 'type': 'string' } } ],"
        + " 'responses': { '200': { 'description': 'ok', 'content': { 'application/json':"
        + $" {{ 'example': '{body}' }} }} }} }} }} }}";

    private static async Task<Answer> Send(
        MockOperation[] operations,
        string path,
        string method = "GET",
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var builder = WebApplication.CreateSlimBuilder();
        _ = builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        _ = app.UseApiMocks(operations);
        await app.StartAsync(cancellationToken: cancellationToken);

        var context = await app.GetTestServer()
            .SendAsync(
                c =>
                {
                    c.Request.Method = method;
                    c.Request.Path = path;
                },
                cancellationToken: cancellationToken
            );
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);

        return new(
            context.Response.StatusCode,
            context.Response.ContentType,
            await reader.ReadToEndAsync(cancellationToken: cancellationToken)
        );
    }

    private static string Get(string responses) => $"'/a': {{ 'get': {{ 'responses': {{ {responses} }} }} }}";

    private static string Body(string media, string type = "application/json") =>
        Get($"'200': {{ 'description': 'ok', 'content': {{ '{type}': {{ {media} }} }} }}");

    private static async Task<(string Body, string Diagnostics)> Value(
        string schema,
        string? schemas = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, diagnostics) = Compile(Body($"'schema': {schema}"), schemas);

        return ((await Send(operations, "/a", cancellationToken: cancellationToken)).Body, diagnostics);
    }

    [Test]
    [Arguments("/a", "/a/", "/a")]
    [Arguments("/b/{x}", "/b/{y}", "/b/1")]
    [Arguments("/files/v-{x}", "/files/{y}.json", "/files/v-1.json")]
    [Arguments("/files/{a}-{b}", "/files/{c}.json", "/files/1-2.json")]
    [Arguments("/{id}.json/x", "/a.{ext}/x", "/a.json/x")]
    public async Task Ambiguous_paths_of_one_definition_serve_the_first(
        string first,
        string second,
        string request,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, diagnostics) = Compile(Ambiguous(first, second));

        var answer = await Send(operations, request, cancellationToken: cancellationToken);

        _ = await Assert.That(answer).IsEqualTo(new Answer(201, null, ""));
        _ = await Assert.That(diagnostics).IsEqualTo("NAM0003");
    }

    [Test]
    [Arguments("/a/{id}", "/a/search", "/a/search")]
    [Arguments("/files/{name}.json", "/files/{name}", "/files/report")]
    [Arguments("/files/{x}.json", "/files/{x}.csv", "/files/a.csv")]
    [Arguments("/{a}/x-{b}", "/y-{c}/{d}", "/y-1/x-2")]
    public async Task Paths_with_a_precedence_are_all_served(
        string first,
        string second,
        string request,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, diagnostics) = Compile(Ambiguous(first, second));

        var answer = await Send(operations, request, cancellationToken: cancellationToken);

        _ = await Assert.That(answer.Status).IsBetween(201, 202);
        _ = await Assert.That(operations.Length).IsEqualTo(2);
        _ = await Assert.That(diagnostics).IsEqualTo("");
    }

    [Test]
    public async Task Paths_with_the_same_signature_and_different_methods_are_all_served(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, diagnostics) = Compile(
            "'/a/{digest}': { 'get': { 'parameters': [ { 'name': 'digest', 'in': 'path', 'required': true,"
                + " 'schema': { 'type': 'string' } } ], 'responses': { '201': { 'description': 'd' } } } },"
                + "'/a/{id}': { 'delete': { 'parameters': [ { 'name': 'id', 'in': 'path', 'required': true,"
                + " 'schema': { 'type': 'string' } } ], 'responses': { '202': { 'description': 'd' } } } }"
        );

        _ = await Assert
            .That((await Send(operations, "/a/1", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(201);
        _ = await Assert
            .That((await Send(operations, "/a/1", "DELETE", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(202);
        _ = await Assert
            .That((await Send(operations, "/a/1", "PUT", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(405);
        _ = await Assert.That(diagnostics).IsEqualTo("");
    }

    private static string Ambiguous(string first, string second) =>
        $"'{first}': {{ 'get': {{ 'responses': {{ '201': {{ 'description': 'd' }} }} }} }},"
        + $"'{second}': {{ 'get': {{ 'responses': {{ '202': {{ 'description': 'd' }} }} }} }}";

    [Test]
    [Arguments("'500': {}, '202': {}, '201': {}, 'default': {}", 201)]
    [Arguments("'404': {}, '2XX': {}, 'default': {}", 200)]
    [Arguments("'2XX': {}, '201': {}", 201)]
    [Arguments("'404': {}, 'default': {}", 200)]
    [Arguments("'503': {}, '404': {}", 404)]
    [Arguments("'5XX': {}, '4XX': {}", 400)]
    [Arguments("'204': {}", 204)]
    public async Task Status_is_chosen_from_the_defined_responses(
        string responses,
        int status,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(responses);

        cancellationToken.ThrowIfCancellationRequested();

        var (operations, _) = Compile(Get(responses.Replace("{}", "{ 'description': 'd' }", StringComparison.Ordinal)));

        var answer = await Send(operations, "/a", cancellationToken: cancellationToken);

        _ = await Assert.That(answer).IsEqualTo(new Answer(status, null, ""));
    }

    [Test]
    [Arguments("'example': { 'a': 1 }, 'schema': { 'type': 'object', 'example': { 'a': 2 } }", "{'a':1}")]
    [Arguments("'examples': { 'x': { 'value': 1 }, 'y': { 'value': 2 } }", "1")]
    [Arguments("'examples': { 'x': { 'summary': 's' }, 'y': { 'value': 2 } }, 'schema': { 'type': 'integer' }", "2")]
    [Arguments("'schema': { 'type': 'integer', 'example': 2, 'default': 3, 'enum': [ 4 ] }", "2")]
    [Arguments("'schema': { 'type': 'integer', 'default': 3, 'enum': [ 4 ] }", "3")]
    [Arguments("'schema': { 'type': 'integer', 'enum': [ 4, 5 ] }", "4")]
    [Arguments("'example': null, 'schema': { 'type': 'string', 'nullable': true }", "null")]
    public async Task First_available_source_is_used(
        string media,
        string body,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(body);

        cancellationToken.ThrowIfCancellationRequested();

        var (operations, _) = Compile(Body(media));

        var answer = await Send(operations, "/a", cancellationToken: cancellationToken);

        _ = await Assert.That(answer).IsEqualTo(new Answer(200, "application/json", Specs.Json(body)));
    }

    [Test]
    [Arguments("{ 'type': 'string' }", "'string'")]
    [Arguments("{ 'type': 'string', 'minLength': 8 }", "'stringaa'")]
    [Arguments("{ 'type': 'string', 'maxLength': 3 }", "'str'")]
    [Arguments("{ 'type': 'string', 'format': 'date-time' }", "'2030-01-01T00:00:00Z'")]
    [Arguments("{ 'type': 'string', 'format': 'date' }", "'2030-01-01'")]
    [Arguments("{ 'type': 'string', 'format': 'uuid' }", "'00000000-0000-0000-0000-000000000000'")]
    [Arguments("{ 'type': 'string', 'format': 'email' }", "'user@example.com'")]
    [Arguments("{ 'type': 'string', 'format': 'byte' }", "'c3RyaW5n'")]
    [Arguments("{ 'type': 'string', 'format': 'time' }", "'00:00:00Z'")]
    [Arguments("{ 'type': 'string', 'format': 'duration' }", "'PT0S'")]
    [Arguments("{ 'type': 'string', 'format': 'uri' }", "'https://example.com'")]
    [Arguments("{ 'type': 'string', 'format': 'uri-reference' }", "'/example'")]
    [Arguments("{ 'type': 'string', 'format': 'hostname' }", "'example.com'")]
    [Arguments("{ 'type': 'string', 'format': 'ipv4' }", "'192.0.2.1'")]
    [Arguments("{ 'type': 'string', 'format': 'ipv6' }", "'2001:db8::1'")]
    [Arguments("{ 'type': 'integer' }", "0")]
    [Arguments("{ 'type': 'integer', 'minimum': 5 }", "5")]
    [Arguments("{ 'type': 'integer', 'minimum': 5, 'exclusiveMinimum': true }", "6")]
    [Arguments("{ 'type': 'integer', 'maximum': -5 }", "-5")]
    [Arguments("{ 'type': 'number', 'minimum': 1.5 }", "1.5")]
    [Arguments("{ 'type': 'number', 'minimum': 0, 'exclusiveMinimum': true, 'maximum': 0.5 }", "0.25")]
    [Arguments("{ 'type': 'boolean' }", "true")]
    [Arguments("{}", "{}")]
    [Arguments("{ 'type': 'array', 'items': { 'type': 'integer' }, 'minItems': 2 }", "[0,0]")]
    [Arguments("{ 'type': 'array', 'items': { 'type': 'boolean' } }", "[true]")]
    [Arguments(
        "{ 'type': 'object', 'required': [ 'x' ], 'properties': { 'a': { 'type': 'integer' },"
            + " 'w': { 'type': 'string', 'writeOnly': true } } }",
        "{'a':0,'x':{}}"
    )]
    [Arguments("{ 'type': 'object', 'additionalProperties': { 'type': 'string' } }", "{}")]
    public async Task Values_are_generated_from_type_format_and_limits(
        string schema,
        string body,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(body);

        cancellationToken.ThrowIfCancellationRequested();

        var (value, diagnostics) = await Value(schema, cancellationToken: cancellationToken);

        _ = await Assert.That(value).IsEqualTo(Specs.Json(body));
        _ = await Assert.That(diagnostics).IsEqualTo("");
    }

    [Test]
    [Arguments("'next': { '$ref': '#/components/schemas/Node' }", "", "{'id':0}", "")]
    [Arguments("'next': { '$ref': '#/components/schemas/Other' }", "", "{'id':0,'next':{}}", "")]
    [Arguments(
        "'next': { 'type': 'array', 'items': { '$ref': '#/components/schemas/Node' } }",
        "'next'",
        "{'id':0,'next':[]}",
        ""
    )]
    [Arguments("'next': { '$ref': '#/components/schemas/Node' }", "'next'", "{'id':0,'next':null}", "NAM0003")]
    public async Task Recursion_stops_at_the_first_repetition(
        string property,
        string required,
        string body,
        string diagnostics,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(body);

        cancellationToken.ThrowIfCancellationRequested();

        var schemas =
            $"'Other': {{ 'type': 'object' }}, 'Node': {{ 'type': 'object', 'required': [ {required} ],"
            + $" 'properties': {{ 'id': {{ 'type': 'integer' }}, {property} }} }}";

        var result = await Value(
            "{ '$ref': '#/components/schemas/Node' }",
            schemas,
            cancellationToken: cancellationToken
        );

        _ = await Assert.That(result).IsEqualTo((Specs.Json(body), diagnostics));
    }

    [Test]
    public async Task Required_nullable_recursion_is_null(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        const string schemas =
            "'Node': { 'type': 'object', 'nullable': true, 'required': [ 'next' ],"
            + " 'properties': { 'next': { '$ref': '#/components/schemas/Node' } } }";

        var result = await Value(
            "{ '$ref': '#/components/schemas/Node' }",
            schemas,
            cancellationToken: cancellationToken
        );

        _ = await Assert.That(result).IsEqualTo((Specs.Json("{'next':null}"), ""));
    }

    [Test]
    public async Task Exponential_and_endless_schemas_are_bounded(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var wide = string.Join(
            ",",
            Enumerable
                .Range(0, 40)
                .Select(i =>
                    $"'A{i}': {{ 'type': 'object', 'properties': {{ 'l': {{ '$ref': '#/components/schemas/A{i + 1}' }},"
                    + $" 'r': {{ '$ref': '#/components/schemas/A{i + 1}' }} }} }}"
                )
                .Append("'A40': { 'type': 'string' }")
        );
        var deep =
            "{ 'type': 'array', 'minItems': 2000000000, 'items': { 'type': 'string', 'minLength': 2000000000 } }";

        foreach (var (schema, schemas) in new[] { ("{ '$ref': '#/components/schemas/A0' }", wide), (deep, null) })
        {
            var (value, diagnostics) = await Value(schema, schemas, cancellationToken: cancellationToken);

            _ = await Assert.That(value.Length).IsLessThan(1_000_000);
            _ = await Assert.That(diagnostics).Contains("NAM0003");
        }
    }

    [Test]
    [Arguments("{ 'type': 'string', 'minLength': -1 }")]
    [Arguments("{ 'type': 'number', 'minimum': 79228162514264337593543950335, 'exclusiveMinimum': true }")]
    [Arguments("{ 'type': 'integer', 'maximum': -79228162514264337593543950335, 'exclusiveMaximum': true }")]
    public async Task Extreme_limits_do_not_break_the_generator(
        string schema,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (value, _) = await Value(schema, cancellationToken: cancellationToken);

        _ = await Assert.That(value).IsNotEmpty();
    }

    [Test]
    [Arguments("{ 'type': 'integer', 'minimum': 5, 'maximum': 4 }")]
    [Arguments("{ 'type': 'number', 'minimum': 1, 'maximum': 1, 'exclusiveMaximum': true }")]
    [Arguments("{ 'type': 'string', 'minLength': 5000 }")]
    public async Task Value_which_cannot_follow_the_schema_is_a_warning(
        string schema,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (_, diagnostics) = await Value(schema, cancellationToken: cancellationToken);

        _ = await Assert.That(diagnostics).IsEqualTo("NAM0003");
    }

    [Test]
    [Arguments("{ 'type': 'object', 'example': [] }")]
    [Arguments("{ 'type': 'array', 'items': {}, 'default': {} }")]
    [Arguments("{ 'type': 'string', 'default': true }")]
    [Arguments("{ 'type': 'string', 'example': 1 }")]
    public async Task Written_value_of_another_type_is_a_warning(
        string schema,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (_, diagnostics) = await Value(schema, cancellationToken: cancellationToken);

        _ = await Assert.That(diagnostics).IsEqualTo("NAM0013");
    }

    [Test]
    public async Task Recursion_which_needs_items_has_no_value(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        const string schemas =
            "'Tree': { 'type': 'array', 'minItems': 1, 'items': { '$ref': '#/components/schemas/Tree' } }";

        var result = await Value(
            "{ '$ref': '#/components/schemas/Tree' }",
            schemas,
            cancellationToken: cancellationToken
        );

        _ = await Assert.That(result.Body).IsEqualTo("null");
        _ = await Assert.That(result.Diagnostics).Contains("NAM0003");
    }

    [Test]
    public async Task Pattern_without_example_is_a_warning(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = await Value("{ 'type': 'string', 'pattern': '^[0-9]+$' }", cancellationToken: cancellationToken);
        var (_, none) = await Value(
            "{ 'type': 'string', 'pattern': '^[0-9]+$', 'example': '1' }",
            cancellationToken: cancellationToken
        );

        _ = await Assert.That(result).IsEqualTo((Specs.Json("'string'"), "NAM0003"));
        _ = await Assert.That(none).IsEqualTo("");
    }

    [Test]
    public async Task Example_of_another_type_is_sent_with_a_warning(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = await Value("{ 'type': 'integer', 'example': 'x' }", cancellationToken: cancellationToken);

        _ = await Assert.That(result).IsEqualTo((Specs.Json("'x'"), "NAM0013"));
    }

    [Test]
    [Arguments("application/problem+json", "'example': 'x'", "application/problem+json", "\"x\"")]
    [Arguments("text/plain", "'example': 'Gr\\u00fc\\u00dfe'", "text/plain; charset=utf-8", "Grüße")]
    [Arguments("text/csv; charset=utf-8", "'example': 'a,b\\n1,2'", "text/csv; charset=utf-8", "a,b\n1,2")]
    [Arguments("application/pdf", "'schema': { 'type': 'string', 'format': 'binary' }", "application/pdf", "string")]
    [Arguments("*/*", "'example': { 'a': 1 }", "application/json", "{\"a\":1}")]
    [Arguments("text/*", "'example': 'x'", "text/plain; charset=utf-8", "x")]
    [Arguments("image/*", "'example': 'x'", "application/octet-stream", "x")]
    public async Task Body_and_content_type_follow_the_media_type(
        string mediaType,
        string media,
        string contentType,
        string body,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, _) = Compile(Body(media, mediaType));

        var answer = await Send(operations, "/a", cancellationToken: cancellationToken);

        _ = await Assert.That(answer).IsEqualTo(new Answer(200, contentType, body));
    }

    [Test]
    [Arguments("text/plain; charset=UTF-8", "Grüße", "text/plain; charset=UTF-8")]
    [Arguments("text/plain; charset=\\\"utf-8\\\"", "Grüße", "text/plain; charset=\"utf-8\"")]
    [Arguments("text/plain; charset=us-ascii", "plain", "text/plain; charset=us-ascii")]
    [Arguments("text/plain; a=\\\"charset=x\\\"", "x", "text/plain; a=\"charset=x\"; charset=utf-8")]
    public async Task Charset_which_agrees_with_the_body_is_kept(
        string mediaType,
        string example,
        string contentType,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, diagnostics) = Compile(Body($"'example': '{example}'", mediaType));

        _ = await Assert
            .That(await Send(operations, "/a", cancellationToken: cancellationToken))
            .IsEqualTo(new Answer(200, contentType, example));
        _ = await Assert.That(diagnostics).IsEqualTo("");
    }

    [Test]
    [Arguments("text/plain; charset=iso-8859-1", "Grüße", "text/plain; charset=utf-8")]
    [Arguments("text/plain; charset=us-ascii", "Grüße", "text/plain; charset=utf-8")]
    [Arguments("text/csv;Charset=\\\"utf-16\\\"; header=present", "a", "text/csv;Charset=utf-8; header=present")]
    [Arguments("application/json; charset=utf-16", "x", "application/json; charset=utf-8")]
    public async Task Other_charset_is_replaced_by_utf8_with_a_warning(
        string mediaType,
        string example,
        string contentType,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, diagnostics) = Compile(Body($"'example': '{example}'", mediaType));

        var answer = await Send(operations, "/a", cancellationToken: cancellationToken);

        _ = await Assert.That(answer.ContentType).IsEqualTo(contentType);
        _ = await Assert.That(answer.Body).Contains(example!);
        _ = await Assert.That(diagnostics).Contains("NAM0003");
    }

    [Test]
    public async Task Json_is_preferred_over_other_media_types(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, _) = Compile(
            Get(
                "'200': { 'description': 'ok', 'content': { 'text/plain': { 'example': 't' },"
                    + " 'application/json': { 'example': 1 } } }"
            )
        );

        _ = await Assert.That((await Send(operations, "/a", cancellationToken: cancellationToken)).Body).IsEqualTo("1");
    }

    [Test]
    [Arguments("text/plain\\r\\nX-Injected: 1")]
    [Arguments("text/plain; a=\\u00e9")]
    [Arguments("nonsense")]
    [Arguments("application/xml")]
    public async Task Unusable_content_type_sends_no_body(
        string mediaType,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (operations, diagnostics) = Compile(Body("'example': 'x'", mediaType));

        _ = await Assert
            .That(await Send(operations, "/a", cancellationToken: cancellationToken))
            .IsEqualTo(new Answer(200, null, ""));
        _ = await Assert.That(diagnostics).Contains("NAM0003");
    }

    [Test]
    [Arguments("/orders/{id}", "/v1", "/v1/orders/4711")]
    [Arguments("/orders/{order-id}/lines/{line_id}", "", "/orders/1/lines/2")]
    [Arguments("/files/{name}.{ext}", "", "/files/a.txt")]
    [Arguments("/a*b/**", "", "/a*b/**")]
    [Arguments("/a:b/[x]/~", "", "/a:b/[x]/~")]
    [Arguments("/{p}/x", "/{tenant}", "/t/1/x")]
    [Arguments("/", "", "/")]
    public async Task Path_becomes_a_route_with_the_same_meaning(
        string path,
        string basePath,
        string request,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(basePath);

        cancellationToken.ThrowIfCancellationRequested();

        var (operations, _) = Compile(
            $"'{path}': {{ 'get': {{ 'responses': {{ '202': {{ 'description': 'ok' }} }} }} }}",
            extra: basePath.Length == 0 ? "" : $"'servers': [ {{ 'url': '{basePath}' }} ],"
        );

        _ = await Assert
            .That((await Send(operations, request, cancellationToken: cancellationToken)).Status)
            .IsEqualTo(202);
        _ = await Assert
            .That((await Send(operations, request + "/more", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(404);
    }

    [Test]
    [Arguments("/a/{id:int}")]
    [Arguments("/a/{*rest}")]
    [Arguments("/a/{id?}")]
    [Arguments("/a/{id=1}")]
    [Arguments("/a/{}")]
    [Arguments("/a/{id")]
    [Arguments("/a/id}")]
    [Arguments("/a/{{id}}")]
    [Arguments("/a/{x}{y}")]
    [Arguments("/a/{x}/{X}")]
    [Arguments("/a//b")]
    [Arguments("/a?b")]
    public async Task Unsupported_template_is_a_warning_and_not_mapped(string path)
    {
        var (operations, diagnostics) = Compile(
            $"'{path}': {{ 'get': {{ 'responses': {{ '200': {{ 'description': 'ok' }} }} }} }}"
        );

        _ = await Assert.That(operations.Length).IsEqualTo(0);
        _ = await Assert.That(diagnostics).IsEqualTo("NAM0003");
    }

    [Test]
    public async Task Same_route_twice_is_mapped_once(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        const string ok = "{ 'get': { 'responses': { '200': { 'description': 'ok' } } } }";

        var (operations, diagnostics) = Compile($"'/a/{{x}}': {ok}, '/A/{{y}}': {ok}");

        _ = await Assert
            .That((await Send(operations, "/a/1", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(200);
        _ = await Assert.That(diagnostics).IsEqualTo("NAM0003");
    }

    [Test]
    [Arguments("/_mock", "")]
    [Arguments("/_MOCK/health", "")]
    [Arguments("/x", "/_mock")]
    public async Task Reserved_path_is_an_error(string path, string basePath)
    {
        ArgumentNullException.ThrowIfNull(basePath);

        var run = Harness.Run(
            "InProcess",
            new Spec(
                "orders.json",
                Specs.Document(
                    $"'{path}': {{ 'get': {{ 'responses': {{ '200': {{ 'description': 'ok' }} }} }} }}",
                    extra: basePath.Length == 0 ? "" : $"'servers': [ {{ 'url': '{basePath}' }} ],"
                )
            )
        );

        _ = await Assert.That(run.Diagnostics).IsEqualTo("NAM0009");
    }
}
