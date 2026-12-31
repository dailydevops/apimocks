namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetEvolve.Understudy.Runtime;

public class ScenarioTests
{
    private const string Usings = """
        using System;
        using NetEvolve.Understudy.Runtime;
        using Shop.Mocks.orders;

        """;

    private const string Orders = """
        '/orders/{id}': {
          'get': {
            'operationId': 'get-order',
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
    private static async Task<WebApplication> StartAsync(string scenarios, string? active = null)
    {
        var (compiled, _, _) = Generate(scenarios);
        var problems = compiled.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning);
        using var stream = new MemoryStream();

        if (problems.Any() || !compiled.Emit(stream).Success)
        {
            throw new InvalidOperationException(string.Join("\n", problems));
        }

        var assembly = Assembly.Load(stream.ToArray());
        var operations = (MockOperation[])
            assembly.GetType("Shop.Mocks.orders.Definition", true)!.GetField("Operations")!.GetValue(null)!;
        var registered =
            (IEnumerable<MockScenario>)
                assembly.GetType("UnderstudyScenarios", true)!.GetMethod("Create")!.Invoke(null, null)!;
        var builder = WebApplication.CreateSlimBuilder();
        _ = builder.WebHost.UseTestServer();
        var app = builder.Build();
        _ = app.UseUnderstudy(operations, registered, active);
        await app.StartAsync();

        return app;
    }

    private static async Task<(int Status, string? ContentType, string Body)> SendAsync(
        WebApplication app,
        string method,
        string path
    )
    {
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
        using var response = await client.SendAsync(request);

        return (
            (int)response.StatusCode,
            response.Content.Headers.ContentType?.ToString(),
            await response.Content.ReadAsStringAsync()
        );
    }

    [Test]
    public async Task Scenario_TypedResponses_AreSentForTheirOperationsOnly()
    {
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
            "missing"
        );

        var order = await SendAsync(app, "GET", "/orders/1");
        var report = await SendAsync(app, "GET", "/report");
        var created = await SendAsync(app, "POST", "/orders");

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
        string body
    )
    {
        await using var app = await StartAsync(
            $$"""
            [MockScenario("s", Default = true)]
            public sealed class S : IordersScenario
            {
                public void Configure(ordersScenarioBuilder mock) => {{call}}
            }
            """
        );

        var response = await SendAsync(app, "POST", "/orders");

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
    public async Task Scenario_ResponseWhichTheDefinitionDoesNotHave_DoesNotCompile(string call)
    {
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
            .That(compiled.GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error))
            .IsEqualTo(1);
    }

    [Test]
    public async Task Scenario_ForSeveralDefinitions_IsSetUpForEach()
    {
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
        _ = await Assert.That(compiled.GetDiagnostics().Any(d => d.Severity >= DiagnosticSeverity.Warning)).IsFalse();
        _ = await Assert.That(sources).Contains("\"Payments.GetP\"");
    }

    [Test]
    public async Task Generate_NamesOfTheDefinitionClashingWithScenarioTypes_AreRenamed()
    {
        var (compiled, _, _) = Generate(
            "",
            new Spec(
                "orders.json",
                Specs.Document(
                    "'/a': { 'get': { 'operationId': 'x', 'responses': { '200': { 'description': 'ok' } } } },"
                        + "'/b': { 'get': { 'operationId': 'xBuilder', 'responses': { '200': { 'description': 'ok' } } } },"
                        + "'/c': { 'get': { 'operationId': 'ordersScenarioBuilder', 'responses': { '200': { 'description': 'ok' } } } }",
                    "'IordersScenario': { 'type': 'object', 'properties': { 'a': { 'type': 'string' } } },"
                        + "'ordersScenarioBuilder': { 'type': 'object', 'properties': { 'a': { 'type': 'string' } } }"
                )
            )
        );

        _ = await Assert
            .That(string.Join("\n", compiled.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning)))
            .IsEmpty();
    }

    [Test]
    [Arguments("""[MockScenario("a b")] public sealed class S;""", "UST0011")]
    [Arguments("""[MockScenario("a,b")] public sealed class S;""", "UST0011")]
    [Arguments("""[MockScenario("")] public sealed class S;""", "UST0011")]
    [Arguments("""[MockScenario(null!)] public sealed class S;""", "UST0011")]
    [Arguments("""[MockScenario("s")] public abstract class S;""", "UST0011")]
    [Arguments("""[MockScenario("s")] public sealed class S<T>;""", "UST0011")]
    [Arguments("""public class O<T> { [MockScenario("s")] public sealed class S; }""", "UST0011")]
    [Arguments("""public class O { [MockScenario("s")] private sealed class S; }""", "UST0011")]
    [Arguments("""[MockScenario("s")] file sealed class S;""", "UST0011")]
    [Arguments("""[MockScenario("s")] public sealed class S { private S() { } }""", "UST0011")]
    [Arguments("""[MockScenario("s")] public sealed class S(int a) { public int A => a; }""", "UST0011")]
    [Arguments("""[MockScenario("s")] public sealed class S; [MockScenario("S")] public sealed class T;""", "UST0012")]
    public async Task Generate_InvalidScenario_ReportsDiagnostic(string scenarios, string expected)
    {
        var (compiled, diagnostics, _) = Generate(scenarios);

        using var assert = Assert.Multiple();
        _ = await Assert.That(diagnostics).IsEqualTo(expected);
        _ = await Assert.That(compiled.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
    }

    [Test]
    public async Task EntryPoint_PassesScenariosAndSetting()
    {
        var (sources, _, errors) = Harness.Run("Standalone", new Spec("orders.json", Specs.Document(Orders)));

        using var assert = Assert.Multiple();
        _ = await Assert.That(errors).IsEmpty();
        _ = await Assert.That(sources).Contains("UnderstudyScenarios.Create(), app.Configuration[\"Mock:Scenario\"]");
    }
}
