namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetEvolve.ApiMocks.Runtime;
using NetEvolve.ApiMocks.Testing;

public class ScenarioTests
{
    private const string Usings = """
        using System;
        using NetEvolve.ApiMocks.Runtime;
        using Shop.Mocks.orders;

        """;

    private const string Orders = """
        '/orders/{id}': {
          'get': {
            'operationId': 'get-order',
            'parameters': [ { 'name': 'id', 'in': 'path', 'required': true, 'schema': { 'type': 'string' } } ],
            'responses': {
              '200': { 'description': 'ok', 'content': { 'application/json': { 'example': { 'id': 'A-1' } } } },
              '404': { 'description': 'no', 'content': { 'application/problem+json': { 'schema':
                { 'type': 'object', 'required': [ 'title' ], 'properties': { 'title': { 'type': 'string' } } } } } }
            }
          }
        },
        '/orders': {
          'post': {
            'operationId': 'CreateOrder',
            'responses': {
              '201': { 'description': 'ok' },
              '204': { 'description': 'none' },
              '4XX': { 'description': 'client', 'content': { 'text/plain': {} } },
              'default': { 'description': 'error', 'content': { 'application/octet-stream': {} } }
            }
          }
        },
        '/report': {
          'get': {
            'operationId': 'Equals',
            'responses': { '200': { 'description': 'ok', 'content': { 'application/json': {} } } }
          }
        }
        """;

    private static (Compilation Compiled, string Diagnostics, string Sources) Generate(
        string scenarios,
        params Spec[] specs
    )
    {
        var compilation = Harness.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Usings + scenarios));
        var driver = Harness
            .Driver(specs.Length > 0 ? specs : [new Spec("orders.json", Specs.Document(Orders))])
            .RunGeneratorsAndUpdateCompilation(compilation, out var compiled, out _);
        var result = driver.GetRunResult();

        return (
            compiled,
            string.Join(",", result.Diagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal)),
            string.Join("\n", result.GeneratedTrees.Select(tree => tree.ToString()))
        );
    }

    /// <summary>Starts the mock of the definition <c>orders</c> with the given scenario classes.</summary>
    private static async Task<WebApplication> StartAsync(
        string scenarios,
        string? active = null,
        CancellationToken cancellationToken = default,
        params Spec[] specs
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (compiled, _, _) = Generate(scenarios, specs);
        var problems = compiled
            .GetDiagnostics(cancellationToken: cancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning);
        using var stream = new MemoryStream();

        if (problems.Any() || !compiled.Emit(stream, cancellationToken: cancellationToken).Success)
        {
            throw new InvalidOperationException(string.Join("\n", problems));
        }

        var assembly = Assembly.Load(stream.ToArray());
        var operations = (MockOperation[])
            assembly.GetType("Shop.Mocks.orders.Definition", true)!.GetField("Operations")!.GetValue(null)!;
        var registered =
            (IEnumerable<MockScenario>)
                assembly.GetType("ApiMocksScenarios", true)!.GetMethod("Create")!.Invoke(null, null)!;
        var builder = WebApplication.CreateSlimBuilder();
        _ = builder.WebHost.UseTestServer();
        var app = builder.Build();
        _ = app.UseApiMocks(operations, registered, active);
        await app.StartAsync(cancellationToken: cancellationToken);

        return app;
    }

    private static async Task<(int Status, string? ContentType, string Body)> SendAsync(
        WebApplication app,
        string method,
        string path,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
        using var response = await client.SendAsync(request, cancellationToken: cancellationToken);

        return (
            (int)response.StatusCode,
            response.Content.Headers.ContentType?.ToString(),
            await response.Content.ReadAsStringAsync(cancellationToken: cancellationToken)
        );
    }

    private const string Match = """
        '/items/{item-id}': {
          'post': {
            'operationId': 'UpdateItem',
            'parameters': [
              { 'name': 'item-id', 'in': 'path', 'required': true, 'schema': { 'type': 'string' } },
              { 'name': 'count', 'in': 'query', 'schema': { 'type': 'integer' } },
              { 'name': 'tag', 'in': 'query', 'schema': { 'type': 'array', 'items': { 'type': 'string' } } },
              { 'name': 'x-tenant', 'in': 'header', 'required': true, 'schema': { 'type': 'string', 'format': 'uuid' } }
            ],
            'requestBody': { 'content': { 'application/json': { 'schema':
              { 'type': 'object', 'required': [ 'name' ], 'properties': { 'name': { 'type': 'string' } } } } } },
            'responses': { '200': { 'description': 'ok' }, '409': { 'description': 'no' } }
          }
        }
        """;

    private const string Tenant = "00000000-0000-0000-0000-000000000001";

    [Test]
    [Arguments("r.ItemId == \"4711\"", "/items/4711", null, 409)]
    [Arguments("r.ItemId == \"4711\"", "/items/1", null, 200)]
    [Arguments("r.Count == 5L", "/items/1?count=5", null, 409)]
    [Arguments("r.Count == null", "/items/1", null, 409)]
    [Arguments("r.Tag is [\"a\", \"b\"]", "/items/1?tag=a&tag=b", null, 409)]
    [Arguments("r.Tag == null", "/items/1", null, 409)]
    [Arguments("r.XTenant == new Guid(\"" + Tenant + "\")", "/items/1", null, 409)]
    [Arguments("r.Body?.Name == \"x\"", "/items/1", "{\"name\":\"x\"}", 409)]
    [Arguments("r.Body?.Name == \"x\"", "/items/1", "\uFEFF{\"name\":\"x\"}", 409)]
    [Arguments("r.Body is null", "/items/1", null, 409)]
    public async Task When_TypedRequest_RestrictsTheResponse(
        string predicate,
        string path,
        string? body,
        int status,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            $$"""
            [MockScenario("s", Default = true)]
            public sealed class S : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock) => mock.UpdateItem.When(r => {{predicate}}).Respond409();
            }
            """,
            specs: new Spec("orders.json", Specs.Document(Match)),
            cancellationToken: cancellationToken
        );
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add("x-tenant", Tenant);
        request.Content = body is null ? null : new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, cancellationToken: cancellationToken);

        _ = await Assert.That((int)response.StatusCode).IsEqualTo(status);
    }

    [Test]
    public async Task When_EveryKindOfParameterAndAnUncheckedBody_IsReadAsItsType(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            """
            [MockScenario("s", Default = true)]
            public sealed class S : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock) =>
                    mock.Upload.When(r =>
                            r.Small == 1
                            && r.Price == 1.5
                            && r.Flag
                            && r.Day == new DateOnly(2030, 1, 31)
                            && r.At == new DateTimeOffset(2030, 1, 31, 12, 0, 0, TimeSpan.Zero)
                            && r.XIds is [1L, 2L]
                            && r.Raw == "a|b"
                            && r.Id == "7"
                            && r.Id2 == "q"
                            && r.Body.Length == 3
                        )
                        .Respond409();
            }
            """,
            specs: new Spec(
                "orders.json",
                Specs.Document(
                    """
                    '/u/{id}': { 'put': {
                      'operationId': 'Upload',
                      'parameters': [
                        { 'name': 'id', 'in': 'path', 'required': true, 'schema': { 'type': 'string' } },
                        { 'name': 'Id', 'in': 'query', 'schema': { 'type': 'string' } },
                        { 'name': 'small', 'in': 'query', 'required': true, 'schema': { 'type': 'integer', 'format': 'int32' } },
                        { 'name': 'price', 'in': 'query', 'required': true, 'schema': { 'type': 'number' } },
                        { 'name': 'flag', 'in': 'query', 'required': true, 'schema': { 'type': 'boolean' } },
                        { 'name': 'day', 'in': 'query', 'schema': { 'type': 'string', 'format': 'date' } },
                        { 'name': 'at', 'in': 'query', 'schema': { 'type': 'string', 'format': 'date-time' } },
                        { 'name': 'x-ids', 'in': 'header', 'required': true, 'schema': { 'type': 'array', 'items': { 'type': 'integer' } } },
                        { 'name': 'raw', 'in': 'query', 'required': true, 'style': 'pipeDelimited', 'schema': { 'type': 'array', 'items': { 'type': 'string' } } },
                        { 'name': 'filter', 'in': 'query', 'schema': { 'type': 'object' } },
                        { 'name': 'session', 'in': 'cookie', 'schema': { 'type': 'string' } }
                      ],
                      'requestBody': { 'content': { 'application/octet-stream': {} } },
                      'responses': { '200': { 'description': 'ok' }, '409': { 'description': 'no' } }
                    } }
                    """
                )
            ),
            cancellationToken: cancellationToken
        );
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            new Uri(
                "/u/7?Id=q&small=1&price=1.5&flag=true&day=2030-01-31&at=2030-01-31T12:00:00Z&raw=a|b",
                UriKind.Relative
            )
        );
        request.Headers.Add("x-ids", "1, 2");
        request.Content = new ByteArrayContent([1, 2, 3]);

        using var response = await client.SendAsync(request, cancellationToken: cancellationToken);

        _ = await Assert.That((int)response.StatusCode).IsEqualTo(409);
    }

    [Test]
    public async Task When_Rules_ShareOneRequestPerCall(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            """
            [MockScenario("shared")]
            public sealed class Shared : IordersScenario
            {
                private object _seen = new();

                public void Configure(ordersScenarioBuilder mock)
                {
                    mock.GetOrder.When(r => { _seen = r; return false; }).RespondRaw(500, null, "");
                    mock.GetOrder
                        .When(r => ReferenceEquals(r, _seen))
                        .When(r => ReferenceEquals(r, _seen) && r.Id == "1")
                        .RespondRaw(503, null, "");
                    mock.GetOrder.When(r => ReferenceEquals(r, _seen) && r.Id == "2").RespondRaw(504, null, "");
                }
            }
            """,
            "shared",
            cancellationToken: cancellationToken
        );

        var (first, _, _) = await SendAsync(app, "GET", "/orders/1", cancellationToken: cancellationToken);
        var (second, _, _) = await SendAsync(app, "GET", "/orders/2", cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert.That(first).IsEqualTo(503);
        _ = await Assert.That(second).IsEqualTo(504);
    }

    [Test]
    public async Task Scenario_OperationWhichIsOnlyRead_IsLeftToTheNextOne(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            """
            [MockScenario("reads")]
            public sealed class Reads : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock) => _ = mock.CreateOrder;
            }

            [MockScenario("responds")]
            public sealed class Responds : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock) => mock.CreateOrder.RespondRaw(501, null, "");
            }
            """,
            "reads,responds",
            cancellationToken: cancellationToken
        );

        var (status, _, _) = await SendAsync(app, "POST", "/orders", cancellationToken: cancellationToken);

        _ = await Assert.That(status).IsEqualTo(501);
    }

    [Test]
    public async Task When_Rules_WinInOrderBeforeTheUnrestrictedOneAndOtherScenarios(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            """
            [MockScenario("first")]
            public sealed class First : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock)
                {
                    mock.CreateOrder.RespondRaw(500, null, "");
                    mock.CreateOrder.When(_ => true).RespondRaw(501, null, "");
                    mock.CreateOrder.When(_ => true).RespondRaw(502, null, "");
                    mock.GetOrder.When(r => r.Id == "1").When(r => r.Id.Length == 1).RespondRaw(503, null, "");
                    mock.GetOrder.When(r => r.Id == "2");
                }
            }

            [MockScenario("second", Default = true)]
            public sealed class Second : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock) => mock.GetOrder.RespondRaw(504, null, "");
            }
            """,
            "first",
            cancellationToken: cancellationToken
        );

        using var assert = Assert.Multiple();
        _ = await Assert
            .That((await SendAsync(app, "POST", "/orders", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(501);
        _ = await Assert
            .That((await SendAsync(app, "GET", "/orders/1", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(503);
        _ = await Assert
            .That((await SendAsync(app, "GET", "/orders/2", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(504);
    }

    [Test]
    public async Task Delay_WithoutResponse_DelaysTheDefaultResponse(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            """
            [MockScenario("slow", Default = true)]
            public sealed class Slow : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock)
                {
                    mock.CreateOrder.Delay(TimeSpan.FromMilliseconds(200));
                    mock.GetOrder.When(r => r.Id == "1").Delay(TimeSpan.FromMilliseconds(200)).RespondRaw(503, null, "");
                }
            }
            """,
            cancellationToken: cancellationToken
        );
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (created, _, _) = await SendAsync(app, "POST", "/orders", cancellationToken: cancellationToken);
        var first = watch.Elapsed;
        var (order, _, _) = await SendAsync(app, "GET", "/orders/1", cancellationToken: cancellationToken);
        var second = watch.Elapsed - first;

        using var assert = Assert.Multiple();
        _ = await Assert.That((created, order)).IsEqualTo((201, 503));
        // Timers may fire a few milliseconds early.
        _ = await Assert.That(first).IsGreaterThan(TimeSpan.FromMilliseconds(150));
        _ = await Assert.That(second).IsGreaterThan(TimeSpan.FromMilliseconds(150));
    }

    [Test]
    public async Task Generate_Mock_StartsThroughMockHost(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (compiled, _, _) = Generate(
            """
            [MockScenario("gone")]
            public sealed class Gone : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock) => mock.CreateOrder.Respond204();
            }
            """
        );
        using var stream = new MemoryStream();
        _ = await Assert.That(compiled.Emit(stream, cancellationToken: cancellationToken).Success).IsTrue();
        var mock = Assembly.Load(stream.ToArray()).GetType("Shop.Mocks.orders.ordersMock", true)!;
        var start =
            (Task<MockHost>)
                typeof(MockHost)
                    .GetMethod(nameof(MockHost.StartAsync))!
                    .MakeGenericMethod(mock)
                    .Invoke(null, ["gone", default(System.Threading.CancellationToken)])!;

        await using var host = await start;
        using var client = host.CreateClient();
        using var response = await client.PostAsync(
            new Uri("/orders", UriKind.Relative),
            null,
            cancellationToken: cancellationToken
        );

        _ = await Assert.That((int)response.StatusCode).IsEqualTo(204);
    }

    [Test]
    public async Task Scenario_TypedResponses_AreSentForTheirOperationsOnly(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            """
            [MockScenario("missing")]
            public sealed class Missing : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock)
                {
                    mock.GetOrder.Respond404(new GetOrderResponse404 { Title = "gone" });
                    mock.Equals2.Respond200("[1]");
                }
            }
            """,
            "missing",
            cancellationToken: cancellationToken
        );

        var order = await SendAsync(app, "GET", "/orders/1", cancellationToken: cancellationToken);
        var report = await SendAsync(app, "GET", "/report", cancellationToken: cancellationToken);
        var created = await SendAsync(app, "POST", "/orders", cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert.That(order).IsEqualTo((404, "application/problem+json", """{"title":"gone"}"""));
        _ = await Assert.That(report).IsEqualTo((200, "application/json", "[1]"));
        _ = await Assert.That(created).IsEqualTo((201, null, ""));
    }

    [Test]
    [Arguments("mock.CreateOrder.Respond201();", 201, null, "")]
    [Arguments("mock.CreateOrder.Respond204();", 204, null, "")]
    [Arguments("""mock.CreateOrder.Respond4XX(409, "taken");""", 409, "text/plain; charset=utf-8", "taken")]
    [Arguments("mock.CreateOrder.RespondDefault(503, new byte[] { 65 });", 503, "application/octet-stream", "A")]
    [Arguments("""mock.CreateOrder.RespondRaw(418, "text/x-tea", "no");""", 418, "text/x-tea", "no")]
    public async Task Scenario_ResponsesOfTheDefinition_HaveAMethod(
        string call,
        int status,
        string? contentType,
        string body,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            $$"""
            [MockScenario("s", Default = true)]
            public sealed class S : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock) => {{call}}
            }
            """,
            cancellationToken: cancellationToken
        );

        var response = await SendAsync(app, "POST", "/orders", cancellationToken: cancellationToken);

        _ = await Assert.That(response).IsEqualTo((status, contentType, body));
    }

    [Test]
    public async Task Scenario_StatusOutsideOfTheRange_FailsAtStartup() =>
        _ = await Assert
            .That(async () =>
                await StartAsync(
                    """
                    [MockScenario("s")]
                    public sealed class S : IordersScenario
                    {
                        public void Configure(ordersScenarioBuilder mock) => mock.CreateOrder.Respond4XX(500, "x");
                    }
                    """
                )
            )
            .Throws<ArgumentOutOfRangeException>();

    [Test]
    public async Task Scenario_WithoutDefinitionInterface_FailsAtStartup()
    {
        var exception = await Assert
            .That(async () => await StartAsync("""[MockScenario("s")] public sealed class S;"""))
            .Throws<InvalidOperationException>();

        _ = await Assert.That(exception!.Message).Contains("Scenario 's' implements no scenario interface");
    }

    [Test]
    [Arguments("mock.GetOrder.Respond500();")]
    [Arguments("mock.GetOrder.Respond404(\"text\");")]
    [Arguments("mock.Unknown.Respond200();")]
    public async Task Scenario_ResponseWhichTheDefinitionDoesNotHave_DoesNotCompile(
        string call,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (compiled, _, _) = Generate(
            $$"""
            [MockScenario("s")]
            public sealed class S : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock) => {{call}}
            }
            """
        );

        _ = await Assert
            .That(
                compiled
                    .GetDiagnostics(cancellationToken: cancellationToken)
                    .Count(d => d.Severity == DiagnosticSeverity.Error)
            )
            .IsEqualTo(1);
    }

    [Test]
    public async Task Scenario_ForSeveralDefinitions_IsSetUpForEach(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (compiled, diagnostics, sources) = Generate(
            """
            [MockScenario("s")]
            public sealed class S : IordersScenario, Shop.Mocks.Payments.IPaymentsScenario
            {
                public void Configure(ordersScenarioBuilder mock) => mock.CreateOrder.Respond201();
                public void Configure(Shop.Mocks.Payments.PaymentsScenarioBuilder mock) => mock.GetP.Respond200();
            }
            """,
            new Spec("orders.json", Specs.Document(Orders)),
            new Spec(
                "payments.json",
                Specs.Document("'/p': { 'get': { 'responses': { '200': { 'description': 'ok' } } } }"),
                "Payments",
                "8081"
            )
        );

        using var assert = Assert.Multiple();
        _ = await Assert.That(diagnostics).IsEmpty();
        _ = await Assert
            .That(
                compiled
                    .GetDiagnostics(cancellationToken: cancellationToken)
                    .Any(d => d.Severity >= DiagnosticSeverity.Warning)
            )
            .IsFalse();
        _ = await Assert.That(sources).Contains("\"Payments.GetP\"");
    }

    [Test]
    public async Task Generate_NamesOfTheDefinitionClashingWithScenarioTypes_AreRenamed(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (compiled, _, _) = Generate(
            "",
            new Spec(
                "orders.json",
                Specs.Document(
                    "'/a': { 'get': { 'operationId': 'x', 'responses': { '200': { 'description': 'ok' } } } },"
                        + "'/b': { 'get': { 'operationId': 'xBuilder', 'responses': { '200': { 'description': 'ok' } } } },"
                        + "'/c': { 'get': { 'operationId': 'ordersScenarioBuilder', 'responses': { '200': { 'description': 'ok' } } } }",
                    "'IordersScenario': { 'type': 'object', 'properties': { 'a': { 'type': 'string' } } },"
                        + "'IordersBehavior': { 'type': 'object', 'properties': { 'a': { 'type': 'string' } } },"
                        + "'ordersScenarioBuilder': { 'type': 'object', 'properties': { 'a': { 'type': 'string' } } }"
                )
            )
        );

        _ = await Assert
            .That(
                string.Join(
                    "\n",
                    compiled
                        .GetDiagnostics(cancellationToken: cancellationToken)
                        .Where(d => d.Severity >= DiagnosticSeverity.Warning)
                )
            )
            .IsEmpty();
    }

    [Test]
    [Arguments("""[MockScenario("a b")] public sealed class S;""", "NAM0011")]
    [Arguments("""[MockScenario("a,b")] public sealed class S;""", "NAM0011")]
    [Arguments("""[MockScenario("")] public sealed class S;""", "NAM0011")]
    [Arguments("""[MockScenario(null!)] public sealed class S;""", "NAM0011")]
    [Arguments("""[MockScenario("s")] public abstract class S;""", "NAM0011")]
    [Arguments("""[MockScenario("s")] public sealed class S<T>;""", "NAM0011")]
    [Arguments("""public class O<T> { [MockScenario("s")] public sealed class S; }""", "NAM0011")]
    [Arguments("""public class O { [MockScenario("s")] private sealed class S; }""", "NAM0011")]
    [Arguments("""[MockScenario("s")] file sealed class S;""", "NAM0011")]
    [Arguments("""[MockScenario("s")] public sealed class S { private S() { } }""", "NAM0011")]
    [Arguments("""[MockScenario("s")] public sealed class S(int a) { public int A => a; }""", "NAM0011")]
    [Arguments("""[MockScenario("s")] public sealed class S; [MockScenario("S")] public sealed class T;""", "NAM0012")]
    public async Task Generate_InvalidScenario_ReportsDiagnostic(
        string scenarios,
        string expected,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (compiled, diagnostics, _) = Generate(scenarios);

        using var assert = Assert.Multiple();
        _ = await Assert.That(diagnostics).IsEqualTo(expected);
        _ = await Assert
            .That(
                compiled
                    .GetDiagnostics(cancellationToken: cancellationToken)
                    .Any(d => d.Severity == DiagnosticSeverity.Error)
            )
            .IsFalse();
    }

    [Test]
    public async Task EntryPoint_PassesScenariosAndSetting()
    {
        var (sources, _, errors) = Harness.Run("Standalone", new Spec("orders.json", Specs.Document(Orders)));

        using var assert = Assert.Multiple();
        _ = await Assert.That(errors).IsEmpty();
        _ = await Assert.That(sources).Contains("ApiMocksScenarios.Create(), app.Configuration[\"Mock:Scenario\"]");
    }
}
