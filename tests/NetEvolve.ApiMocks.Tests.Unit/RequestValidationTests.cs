namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using NetEvolve.ApiMocks.Runtime;

public class RequestValidationTests
{
    private const int Limit = 1024 * 1024;

    private const string Paths = """
        '/orders': {
          'post': {
            'requestBody': { 'required': true, 'content': { 'application/json': { 'schema': { '$ref': '#/components/schemas/Order' } } } },
            'responses': { '201': { 'description': 'ok' } }
          }
        },
        '/notes': {
          'post': {
            'requestBody': { 'content': { 'application/problem+json': {} } },
            'responses': { '201': { 'description': 'ok' } }
          }
        },
        '/forms': {
          'post': {
            'requestBody': { 'required': true, 'content': {
              'application/x-www-form-urlencoded': { 'schema': { 'type': 'object', 'required': [ 'a' ] } },
              'multipart/form-data': { 'schema': { 'type': 'object', 'required': [ 'a' ] } }
            } },
            'responses': { '201': { 'description': 'ok' } }
          }
        },
        '/plain': { 'post': { 'responses': { '201': { 'description': 'ok' } } } },
        '/items/{id}': {
          'get': {
            'parameters': [
              { 'name': 'id', 'in': 'path', 'required': true, 'schema': { 'type': 'integer', 'format': 'int32' } },
              { 'name': 'session', 'in': 'cookie', 'required': true, 'schema': { 'type': 'integer' } },
              { 'name': 'limit', 'in': 'query', 'required': true, 'schema': { 'type': 'integer' } },
              { 'name': 'ratio', 'in': 'query', 'schema': { 'type': 'number' } },
              { 'name': 'all', 'in': 'query', 'schema': { 'type': 'boolean' } },
              { 'name': 'day', 'in': 'query', 'schema': { 'type': 'string', 'format': 'date' } },
              { 'name': 'at', 'in': 'query', 'schema': { 'type': 'string', 'format': 'date-time' } },
              { 'name': 'state', 'in': 'query', 'schema': { '$ref': '#/components/schemas/State' } },
              { 'name': 'size', 'in': 'query', 'schema': { 'type': 'integer', 'enum': [ 1, 2 ] } },
              { 'name': 'tag', 'in': 'query', 'schema': { 'type': 'array', 'items': { 'type': 'integer' } } },
              { 'name': 'csv', 'in': 'query', 'explode': false, 'schema': { 'type': 'array', 'items': { 'type': 'integer' } } },
              { 'name': 'filter', 'in': 'query', 'required': true, 'style': 'deepObject', 'schema': { 'type': 'object' } },
              { 'name': 'page', 'in': 'query', 'required': true, 'schema': { 'type': 'object', 'properties': { 'n': { 'type': 'integer' } } } },
              { 'name': 'X-Trace', 'in': 'header', 'required': true, 'schema': { 'type': 'string', 'format': 'uuid' } },
              { 'name': 'X-Ids', 'in': 'header', 'schema': { 'type': 'array', 'items': { 'type': 'integer' } } },
              { 'name': 'Authorization', 'in': 'header', 'required': true, 'schema': { 'type': 'string' } }
            ],
            'responses': { '200': { 'description': 'ok' } }
          }
        }
        """;

    private const string Schemas = """
        'State': { 'type': 'string', 'enum': [ 'open', 'done' ] },
        'Order': {
          'type': 'object',
          'required': [ 'id' ],
          'properties': {
            'id': { 'type': 'integer' },
            'labels': { 'type': 'object', 'additionalProperties': { 'type': 'object', 'additionalProperties': { 'type': 'integer' } } }
          }
        }
        """;

    private const string Trace = "00000000-0000-0000-0000-000000000000";

    private static readonly Lazy<MockOperation[]> _operations = new(() =>
        ResponseTests.Compile(Paths, Schemas).Operations
    );

    private sealed record Answer(int Status, string? Error, string Body)
    {
        public string Reason => Body.Length == 0 ? "" : JsonElement.Parse(Body).GetProperty("error").GetString()!;
    }

    private static async Task<Answer> Send(Action<HttpRequest> configure, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var builder = WebApplication.CreateSlimBuilder();
        _ = builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        _ = app.UseApiMocks(_operations.Value);
        await app.StartAsync(cancellationToken: cancellationToken);

        var context = await app.GetTestServer()
            .SendAsync(c => configure(c.Request), cancellationToken: cancellationToken);
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);

        return new(
            context.Response.StatusCode,
            context.Response.Headers["X-Mock-Error"],
            await reader.ReadToEndAsync(cancellationToken: cancellationToken)
        );
    }

    private static Task<Answer> Post(
        string path,
        byte[] body,
        string? contentType = "application/json",
        CancellationToken cancellationToken = default
    ) =>
        Send(
            request =>
            {
                request.Method = "POST";
                request.Path = path;
                request.ContentType = contentType;
                request.Body = new MemoryStream(body);
            },
            cancellationToken: cancellationToken
        );

    private static Task<Answer> Post(
        string path,
        string body,
        string? contentType = "application/json",
        CancellationToken cancellationToken = default
    ) => Post(path, Encoding.UTF8.GetBytes(Specs.Json(body)), contentType, cancellationToken: cancellationToken);

    [Test]
    [Arguments("/orders", "{'id':1}", "application/json")]
    [Arguments("/orders", "{'id':1}", "application/json; charset=utf-8")]
    [Arguments("/orders", "{'id':1}", null)]
    [Arguments("/orders", "\uFEFF{'id':1}", "application/json")]
    [Arguments("/notes", "", "application/json")]
    [Arguments("/notes", "[1]", "application/problem+json")]
    [Arguments("/forms", "not a form", "application/x-www-form-urlencoded")]
    [Arguments("/forms", "not multipart", "multipart/form-data; boundary=x")]
    [Arguments("/orders", "a=1", "application/x-www-form-urlencoded")]
    [Arguments("/plain", "{", "application/json")]
    public async Task Valid_or_unchecked_body_gets_the_response(
        string path,
        string body,
        string? contentType,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var answer = await Post(path, body, contentType, cancellationToken: cancellationToken);

        _ = await Assert.That(answer).IsEqualTo(new Answer(201, null, ""));
    }

    [Test]
    [Arguments("/orders", "{'id':", "depth")]
    [Arguments("/orders", "{'id':'1'}", "$.id: expected an integer")]
    [Arguments("/orders", "{}", "$: missing required property 'id'")]
    [Arguments("/orders", "", "the request body is required")]
    [Arguments("/notes", "{", "depth")]
    [Arguments("/forms", "", "the request body is required")]
    public async Task Invalid_body_is_rejected_with_the_reason(
        string path,
        string body,
        string reason,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var answer = await Post(path, body, cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert.That(answer.Status).IsEqualTo(400);
        _ = await Assert.That(answer.Error).IsEqualTo("invalid-request");
        _ = await Assert.That(answer.Reason).Contains(reason);
    }

    [Test]
    public async Task Reason_with_client_controlled_names_is_bounded_and_encoded(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var name = "\\r\\n<x>" + new string('a', 100_000);
        var smile = string.Concat(Enumerable.Repeat("\U0001F600", 1000));

        var first = await Post(
            "/orders",
            $"{{'id':1,'labels':{{'{name}':{{'{name}':'x'}}}}}}",
            cancellationToken: cancellationToken
        );
        var second = await Post(
            "/orders",
            $"{{'id':1,'labels':{{'{smile}':1}}}}",
            cancellationToken: cancellationToken
        );
        // Shifted by one, so that the cut falls inside a surrogate pair.
        var third = await Post(
            "/orders",
            $"{{'id':1,'labels':{{'a{smile}':1}}}}",
            cancellationToken: cancellationToken
        );

        using var assert = Assert.Multiple();
        _ = await Assert.That(first.Status).IsEqualTo(400);
        _ = await Assert.That(first.Error).IsEqualTo("invalid-request");
        _ = await Assert.That(first.Body.Length).IsLessThan(4000);
        _ = await Assert.That(first.Body).DoesNotContain("<x>");
        _ = await Assert.That(second.Status).IsEqualTo(400);
        _ = await Assert.That(second.Body.Length).IsLessThan(4000);
        _ = await Assert.That(third.Status).IsEqualTo(400);
    }

    [Test]
    [Arguments("/orders")]
    [Arguments("/plain")]
    public async Task Body_above_the_limit_is_rejected(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var bytes = new byte[Limit + 1];
        Array.Fill(bytes, (byte)' ');

        var streamed = await Post(path, bytes, cancellationToken: cancellationToken);
        var declared = await Send(
            request =>
            {
                request.Method = "POST";
                request.Path = path;
                request.ContentLength = Limit + 1;
            },
            cancellationToken: cancellationToken
        );

        using var assert = Assert.Multiple();
        foreach (var answer in new[] { streamed, declared })
        {
            _ = await Assert.That(answer.Status).IsEqualTo(413);
            _ = await Assert.That(answer.Error).IsEqualTo("request-too-large");
        }
    }

    [Test]
    public async Task Body_at_the_limit_is_accepted(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var bytes = new byte[Limit];
        Array.Fill(bytes, (byte)' ');
        "{\"id\":1}"u8.CopyTo(bytes);

        var answer = await Post("/orders", bytes, cancellationToken: cancellationToken);

        _ = await Assert.That(answer.Status).IsEqualTo(201);
    }

    private static Task<Answer> Get(
        string path,
        string query,
        CancellationToken cancellationToken,
        params (string Name, string Value)[] headers
    ) =>
        Send(
            request =>
            {
                request.Method = "GET";
                request.Path = path;
                request.QueryString = new QueryString(query);
                foreach (var (name, value) in headers)
                {
                    request.Headers[name] = value;
                }
            },
            cancellationToken: cancellationToken
        );

    [Test]
    [Arguments("?limit=-5")]
    [Arguments("?limit=1&ratio=1.5e3&all=true&day=2030-01-02&at=2030-01-02T03:04:05%2B01:00&state=done&size=2")]
    [Arguments("?limit=1&at=2030-01-02T03:04:05.5Z&tag=1&tag=2&csv=1,2")]
    [Arguments("?limit=1&at=2030-01-02T03:04:05.123456789Z")]
    public async Task Valid_parameters_get_the_response(string query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var answer = await Get("/items/1", query, cancellationToken, ("X-Trace", Trace), ("X-Ids", "1, 2"));

        _ = await Assert.That(answer).IsEqualTo(new Answer(200, null, ""));
    }

    [Test]
    [Arguments("/items/x", "?limit=1", "path parameter 'id': expected an integer")]
    [Arguments("/items/3000000000", "?limit=1", "path parameter 'id': expected an integer")]
    [Arguments("/items/1", "", "query parameter 'limit' is required")]
    [Arguments("/items/1", "?limit=", "query parameter 'limit': expected an integer")]
    [Arguments("/items/1", "?limit=1&ratio=NaN", "query parameter 'ratio': expected a number")]
    [Arguments("/items/1", "?limit=1&all=1", "query parameter 'all': expected a boolean")]
    [Arguments("/items/1", "?limit=1&day=02.01.2030", "query parameter 'day': expected a date")]
    [Arguments("/items/1", "?limit=1&at=2030-01-02", "query parameter 'at': expected a date-time")]
    [Arguments("/items/1", "?limit=1&at=2030-01-02T03:04:05.1234567x9Z", "query parameter 'at': expected a date-time")]
    [Arguments("/items/1", "?limit=1&state=closed", "query parameter 'state': expected one of open, done")]
    [Arguments("/items/1", "?limit=1&size=3", "query parameter 'size': expected one of 1, 2")]
    [Arguments("/items/1", "?limit=1&tag=1&tag=b", "query parameter 'tag': expected an integer")]
    public async Task Invalid_parameters_are_rejected(
        string path,
        string query,
        string reason,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var answer = await Get(path, query, cancellationToken, ("X-Trace", Trace));

        using var assert = Assert.Multiple();
        _ = await Assert.That(answer.Status).IsEqualTo(400);
        _ = await Assert.That(answer.Error).IsEqualTo("invalid-request");
        _ = await Assert.That(answer.Reason).IsEqualTo(reason);
    }

    [Test]
    [Arguments(null, null, "header parameter 'X-Trace' is required")]
    [Arguments("x", null, "header parameter 'X-Trace': expected a UUID")]
    [Arguments(Trace, "1,b", "header parameter 'X-Ids': expected an integer")]
    public async Task Invalid_headers_are_rejected(
        string? trace,
        string? ids,
        string reason,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var headers = new[] { ("X-Trace", trace), ("X-Ids", ids) }
            .Where(header => header.Item2 is not null)
            .Select(header => (header.Item1, header.Item2!))
            .ToArray();

        var answer = await Get("/items/1", "?limit=1", cancellationToken, headers);

        using var assert = Assert.Multiple();
        _ = await Assert.That(answer.Status).IsEqualTo(400);
        _ = await Assert.That(answer.Reason).IsEqualTo(reason);
    }
}
