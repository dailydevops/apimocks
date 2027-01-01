namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetEvolve.ApiMocks.Testing;

public class BehaviorTests
{
    private const string Usings = """
        using System;
        using NetEvolve.ApiMocks.Runtime;
        using Shop.Mocks.shop;
        using Shop.Mocks.billing;

        """;

    private const string Shop = """
        '/items/{itemId}': {
          'get': {
            'operationId': 'GetItem',
            'parameters': [
              { 'name': 'itemId', 'in': 'path', 'required': true, 'schema': { 'type': 'integer' } },
              { 'name': 'ownerId', 'in': 'query', 'schema': { 'type': 'integer', 'format': 'int32' } },
              { 'name': 'relatedId', 'in': 'query', 'schema': { 'type': 'array', 'items': { 'type': 'integer' } } },
              { 'name': 'X-Tenant-Id', 'in': 'header', 'schema': { 'type': 'array', 'items': { 'type': 'integer' } } },
              { 'name': 'name', 'in': 'query', 'schema': { 'type': 'string' } },
              { 'name': 'ratio', 'in': 'query', 'schema': { 'type': 'number' } }
            ],
            'responses': { '200': { 'description': 'ok' } }
          }
        },
        '/orders/{id}': {
          'get': {
            'operationId': 'GetOrder',
            'parameters': [ { 'name': 'id', 'in': 'path', 'required': true, 'schema': { 'type': 'integer' } } ],
            'responses': { '200': { 'description': 'ok' } }
          }
        }
        """;

    private const string Billing = """
        '/invoices/{id}': {
          'get': {
            'operationId': 'GetInvoice',
            'parameters': [ { 'name': 'id', 'in': 'path', 'required': true, 'schema': { 'type': 'integer' } } ],
            'responses': { '200': { 'description': 'ok' } }
          }
        }
        """;

    // The example of issue #83, exactly as written.
    private const string PositiveIds = """
        public sealed class PositiveIds : IMockBehavior
        {
            public void Configure(MockBehaviorBuilder mock) =>
                mock.Parameters<long>(p => p.Name.EndsWith("id", StringComparison.OrdinalIgnoreCase))
                    .RejectWhen(id => id < 1, "must be 1 or greater");
        }
        """;

    private static (Compilation Compiled, string Diagnostics) Generate(
        string code,
        string hosting = "",
        Spec? shop = null
    )
    {
        var compilation = Harness.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Usings + code));

        if (hosting.Length > 0)
        {
            compilation = compilation.WithOptions(new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        }

        var driver = Harness
            .Driver(
                [
                    shop ?? new Spec("shop.json", Specs.Document(Shop)),
                    new Spec("billing.json", Specs.Document(Billing)),
                ],
                hosting
            )
            .RunGeneratorsAndUpdateCompilation(compilation, out var compiled, out _);

        return (
            compiled,
            string.Join(
                ",",
                driver.GetRunResult().Diagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal)
            )
        );
    }

    private static Assembly Load(string code, Spec? shop = null)
    {
        var (compiled, _) = Generate(code, shop: shop);
        var problems = compiled.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning);
        using var stream = new MemoryStream();

        if (problems.Any() || !compiled.Emit(stream).Success)
        {
            throw new InvalidOperationException(string.Join("\n", problems));
        }

        return Assembly.Load(stream.ToArray());
    }

    private static Task<MockHost> StartAsync(
        Assembly assembly,
        string definition = "shop",
        string? scenario = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var mock = assembly.GetType($"Shop.Mocks.{definition}.{definition}Mock", true)!;

        return (Task<MockHost>)
            typeof(MockHost)
                .GetMethod(nameof(MockHost.StartAsync))!
                .MakeGenericMethod(mock)
                .Invoke(null, [scenario, cancellationToken])!;
    }

    private static async Task<(int Status, string? Error, string Body)> GetAsync(
        MockHost host,
        string path,
        string? tenant = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));

        if (tenant is not null)
        {
            request.Headers.Add("X-Tenant-Id", tenant);
        }

        using var response = await client.SendAsync(request, cancellationToken: cancellationToken);

        return (
            (int)response.StatusCode,
            response.Headers.TryGetValues("X-Mock-Error", out var errors) ? string.Join(",", errors) : null,
            (await response.Content.ReadAsStringAsync(cancellationToken: cancellationToken)).Replace(
                "\\u0027",
                "'",
                StringComparison.Ordinal
            )
        );
    }

    [Test]
    [Arguments("HEAD", "Head")]
    [Arguments("OPTIONS", "Options")]
    [Arguments("TRACE", "Trace")]
    [Arguments("QUERY", "Query")]
    [Arguments("LINK", "Method(\"link\")")]
    public async Task Behavior_OfOneMethod_ConcernsOnlyThisMethod(
        string method,
        string rules,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        const string operation =
            "{ 'parameters': [ { 'name': 'n', 'in': 'query', 'schema': { 'type': 'integer' } } ], "
            + "'responses': { '200': { 'description': 'ok' } } }";
        var document =
            "{ 'openapi': '3.2.0', 'info': { 'title': 't', 'version': '1' }, 'paths': { '/a': { "
            + $"'get': {operation}, 'head': {operation}, 'options': {operation}, 'trace': {operation}, "
            + $"'query': {operation}, 'additionalOperations': {{ 'LINK': {operation} }} }} }} }}";
        var assembly = Load(
            $$"""
            public sealed class OneMethod : IMockBehavior
            {
                public void Configure(MockBehaviorBuilder mock) =>
                    mock.{{rules}}.Parameters<long>(p => p.Name == "n").RejectWhen(n => n < 1, "must be 1 or greater");
            }
            """,
            new Spec("shop.json", Specs.Json(document))
        );

        await using var host = await StartAsync(assembly, cancellationToken: cancellationToken);
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri("/a?n=0", UriKind.Relative));
        using var rejected = await client.SendAsync(request, cancellationToken: cancellationToken);
        using var other = await client.GetAsync(new Uri("/a?n=0", UriKind.Relative), cancellationToken);
        var body = await rejected.Content.ReadAsStringAsync(cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert.That((int)rejected.StatusCode).IsEqualTo(400);
        _ = await Assert.That((int)other.StatusCode).IsEqualTo(200);
        if (method == "HEAD")
        {
            _ = await Assert.That(body).IsEmpty();
        }
    }

    [Test]
    [Arguments("")]
    [Arguments("GE T")]
    public async Task Behavior_OfAnInvalidMethod_StopsTheStart(
        string method,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var assembly = Load(
            $$"""
            public sealed class Invalid : IMockBehavior
            {
                public void Configure(MockBehaviorBuilder mock) =>
                    mock.Method("{{method}}").Parameters<long>(p => true).RejectWhen(n => true, "x");
            }
            """
        );

        _ = await Assert
            .That(async () => await StartAsync(assembly, cancellationToken: cancellationToken))
            .Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments("/items/0", null, "path parameter 'itemId'")]
    [Arguments("/items/1?ownerId=0", null, "query parameter 'ownerId'")]
    [Arguments("/items/1?relatedId=5&relatedId=-7", null, "query parameter 'relatedId'")]
    [Arguments("/items/1", "5,0", "header parameter 'X-Tenant-Id'")]
    [Arguments("/orders/-3", null, "path parameter 'id'")]
    public async Task Behavior_RejectsInEveryLocation(
        string path,
        string? tenant,
        string parameter,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = await StartAsync(Load(PositiveIds), cancellationToken: cancellationToken);

        var response = await GetAsync(host, path, tenant, cancellationToken: cancellationToken);

        _ = await Assert
            .That(response)
            .IsEqualTo((400, "invalid-request", $$"""{"error":"{{parameter}}: must be 1 or greater"}"""));
    }

    [Test]
    [Arguments("/items/1", null)]
    [Arguments("/items/1?ownerId=2&relatedId=3&relatedId=4&name=0&ratio=0", "5,6")]
    [Arguments("/orders/1", null)]
    public async Task Behavior_AcceptsOtherValues(
        string path,
        string? tenant,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = await StartAsync(Load(PositiveIds), cancellationToken: cancellationToken);

        var (status, error, _) = await GetAsync(host, path, tenant, cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert.That(status).IsEqualTo(200);
        _ = await Assert.That(error).IsNull();
    }

    [Test]
    [Arguments("IMockBehavior", "Mock", 400, 400)]
    [Arguments("IshopBehavior", "shopBehaviorBuilder", 400, 200)]
    [Arguments("IbillingBehavior", "billingBehaviorBuilder", 200, 400)]
    [Arguments("IshopBehavior, IbillingBehavior", "shopBehaviorBuilder billingBehaviorBuilder", 400, 400)]
    public async Task Behavior_AppliesToTheDefinitionsOfItsInterfaces(
        string interfaces,
        string builders,
        int shop,
        int billing,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(builders);

        var methods = string.Concat(
            builders
                .Split(' ')
                .Select(builder =>
                    $"public void Configure({(builder == "Mock" ? "MockBehaviorBuilder" : builder)} mock) => "
                    + "mock.Parameters<long>(p => p.Name == \"id\").RejectWhen(id => id < 1, \"no\");\n"
                )
        );
        var assembly = Load($"public sealed class Scoped : {interfaces} {{ {methods} }}");
        await using var first = await StartAsync(assembly, cancellationToken: cancellationToken);
        await using var second = await StartAsync(assembly, "billing", cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert
            .That((await GetAsync(first, "/orders/0", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(shop);
        _ = await Assert
            .That((await GetAsync(second, "/invoices/0", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(billing);
    }

    [Test]
    public async Task Behavior_LimitedToOneOperation(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var assembly = Load(
            """
            public sealed class OnlyOrder : IMockBehavior
            {
                public void Configure(MockBehaviorBuilder mock) =>
                    mock.Parameters<long>(p => p.Operation == "GetOrder" && p.Location == MockParameterLocation.Path)
                        .RejectWhen(id => id < 1, "no");
            }
            """
        );
        await using var host = await StartAsync(assembly, cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert
            .That((await GetAsync(host, "/orders/0", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(400);
        _ = await Assert
            .That((await GetAsync(host, "/items/0", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(200);
    }

    [Test]
    public async Task Behavior_WithOwnStatusAndBody(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = await StartAsync(
            Load(
                """
                public sealed class Gone : IMockBehavior
                {
                    public void Configure(MockBehaviorBuilder mock) =>
                        mock.Parameters<long>(p => p.Name == "id")
                            .RejectWhen(id => id < 1, 404, "text/plain", "nothing there");
                }
                """
            ),
            cancellationToken: cancellationToken
        );

        var response = await GetAsync(host, "/orders/0", cancellationToken: cancellationToken);

        _ = await Assert.That(response).IsEqualTo((404, "invalid-request", "nothing there"));
    }

    [Test]
    public async Task Behavior_TypesMatchTheValuesTheyCanHold(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var assembly = Load(
            """
            public sealed class Types : IMockBehavior
            {
                public void Configure(MockBehaviorBuilder mock)
                {
                    // int32 only, a 64-bit value might not fit.
                    mock.Parameters<int>(p => true).RejectWhen(value => value == 7, "int");
                    mock.Parameters<double>(p => true).RejectWhen(value => value == 8, "double");
                    mock.Parameters<string>(p => true).RejectWhen(value => value == "9", "string");
                }
            }
            """
        );
        await using var host = await StartAsync(assembly, cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert
            .That((await GetAsync(host, "/items/7?ownerId=1", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(200);
        _ = await Assert
            .That((await GetAsync(host, "/items/1?ownerId=7", cancellationToken: cancellationToken)).Body)
            .Contains("int");
        _ = await Assert
            .That((await GetAsync(host, "/items/8", cancellationToken: cancellationToken)).Body)
            .Contains("double");
        _ = await Assert
            .That((await GetAsync(host, "/items/1?ratio=8.0", cancellationToken: cancellationToken)).Body)
            .Contains("double");
        _ = await Assert
            .That((await GetAsync(host, "/items/9", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(200);
        _ = await Assert
            .That((await GetAsync(host, "/items/1?name=9", cancellationToken: cancellationToken)).Body)
            .Contains("string");
    }

    [Test]
    public async Task Behavior_RunsAfterValidationAndBeforeScenarios(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var assembly = Load(
            PositiveIds
                + """

                [MockScenario("teapot", Default = true)]
                public sealed class Teapot : IshopScenario
                {
                    public void Configure(shopScenarioBuilder mock) => mock.GetOrder.RespondRaw(418, null, "");
                }
                """
        );
        await using var host = await StartAsync(assembly, scenario: "teapot", cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert
            .That((await GetAsync(host, "/orders/1", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(418);
        _ = await Assert
            .That((await GetAsync(host, "/orders/0", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(400);
        _ = await Assert
            .That((await GetAsync(host, "/orders/x", cancellationToken: cancellationToken)).Body)
            .Contains("expected an integer");
    }

    [Test]
    public async Task Behavior_MatchesParametersOnceAtStartup(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var assembly = Load(
            """
            public sealed class Counting : IMockBehavior
            {
                public static int Calls;

                public void Configure(MockBehaviorBuilder mock) =>
                    mock.Parameters<long>(p => ++Calls > 0).RejectWhen(id => id < 1, "no");
            }
            """
        );
        var calls = assembly.GetType("Counting", true)!.GetField("Calls")!;
        await using var host = await StartAsync(assembly, cancellationToken: cancellationToken);
        var atStartup = (int)calls.GetValue(null)!;

        _ = await GetAsync(host, "/orders/1", cancellationToken: cancellationToken);
        _ = await GetAsync(host, "/orders/1", cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert.That(atStartup).IsGreaterThan(0);
        _ = await Assert.That((int)calls.GetValue(null)!).IsEqualTo(atStartup);
    }

    [Test]
    [Arguments(
        "IMockBehavior",
        "MockBehaviorBuilder",
        """mock.Parameters<long>(p => p.Name == "none").RejectWhen(id => true, "no");""",
        "matches no parameter"
    )]
    [Arguments(
        "IbillingBehavior",
        "billingBehaviorBuilder",
        """mock.Parameters<long>(p => p.Name == "itemId").RejectWhen(id => true, "no");""",
        "matches no parameter"
    )]
    [Arguments(
        "IMockBehavior",
        "MockBehaviorBuilder",
        """mock.Parameters<Guid>(p => true).RejectWhen(id => true, "no");""",
        "matches no parameter"
    )]
    [Arguments("IMockBehavior", "MockBehaviorBuilder", """mock.Parameters<long>(p => true);""", "RejectWhen")]
    [Arguments("IMockBehavior", "MockBehaviorBuilder", "", "has no rule")]
    [Arguments(
        "IMockBehavior",
        "MockBehaviorBuilder",
        """mock.Parameters<decimal>(p => true).RejectWhen(id => true, "no");""",
        "Decimal"
    )]
    public async Task Behavior_WithoutEffect_FailsAtStartup(
        string interfaces,
        string builder,
        string rule,
        string message
    )
    {
        var assembly = Load(
            $$"""
            public sealed class Useless : {{interfaces}}
            {
                public void Configure({{builder}} mock) { {{rule}} }
            }
            """
        );

        var exception = await Assert.That(async () => await StartAsync(assembly)).Throws<InvalidOperationException>();

        using var assert = Assert.Multiple();
        _ = await Assert.That(exception!.Message).Contains("Useless");
        _ = await Assert.That(exception!.Message).Contains(message);
    }

    [Test]
    [Arguments("public sealed class B<T> : IMockBehavior { public void Configure(MockBehaviorBuilder m) { } }")]
    [Arguments(
        "public sealed class B : IMockBehavior { private B() { } public void Configure(MockBehaviorBuilder m) { } }"
    )]
    public async Task Generate_InvalidBehavior_ReportsDiagnostic(
        string code,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (compiled, diagnostics) = Generate(code);

        using var assert = Assert.Multiple();
        _ = await Assert.That(diagnostics).IsEqualTo("NAM0014");
        _ = await Assert
            .That(
                compiled
                    .GetDiagnostics(cancellationToken: cancellationToken)
                    .Any(d => d.Severity == DiagnosticSeverity.Error)
            )
            .IsFalse();
    }

    private const string Rule =
        """public void Configure(shopBehaviorBuilder mock) => mock.GetOrder.Id.RejectWhen(id => id < 1, "no");""";

    [Test]
    [Arguments($"public sealed class B : IshopBehavior {{ {Rule} }}")]
    [Arguments($"public abstract class Base : IshopBehavior {{ {Rule} }} public sealed class B : Base;")]
    [Arguments($"public interface IMine : IshopBehavior; public sealed class B : IMine {{ {Rule} }}")]
    [Arguments($"public sealed class B : Shop.Mocks.shop.IshopBehavior {{ {Rule} }}")]
    [Arguments($"public sealed class B : global::Shop.Mocks.shop.IshopBehavior {{ {Rule} }}")]
    [Arguments($"public partial class B {{ {Rule} }} public partial class B : IshopBehavior;")]
    [Arguments(
        $"public partial class B : System.IDisposable {{ public void Dispose() {{ }} }} public partial class B : IshopBehavior {{ {Rule} }}"
    )]
    [Arguments($"public sealed record B : IshopBehavior {{ {Rule} }}")]
    [Arguments($"public struct B : IshopBehavior {{ {Rule} }}")]
    public async Task Behavior_IsFoundByItsInterface(string code, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = await StartAsync(Load(code), cancellationToken: cancellationToken);

        var (status, _, _) = await GetAsync(host, "/orders/0", cancellationToken: cancellationToken);

        _ = await Assert.That(status).IsEqualTo(400);
    }

    [Test]
    [Arguments("using Mine = Shop.Mocks.shop.IshopBehavior;")]
    [Arguments("global using Mine = Shop.Mocks.shop.IshopBehavior;")]
    public async Task Behavior_IsFoundThroughAnAlias(string alias, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var driver = Harness
            .Driver([new Spec("shop.json", Specs.Document(Shop))])
            .RunGeneratorsAndUpdateCompilation(
                Harness.Compilation.AddSyntaxTrees(
                    CSharpSyntaxTree.ParseText(
                        $"{alias}\npublic sealed class B : Mine {{ public void Configure(Shop.Mocks.shop.shopBehaviorBuilder mock) {{ }} }}",
                        cancellationToken: cancellationToken
                    )
                ),
                out _,
                out _,
                cancellationToken
            );
        var registration = driver
            .GetRunResult()
            .GeneratedTrees.Single(tree => tree.FilePath.EndsWith("ApiMocksBehaviors.g.cs", StringComparison.Ordinal))
            .ToString();

        _ = await Assert.That(registration).Contains("new global::B()");
    }

    [Test]
    public async Task Behavior_OfAForeignInterfaceWithTheSameName_HasNoEffect(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var assembly = Load(
            "public interface IshopBehavior; public sealed class B : Shop.Mocks.shop.IshopBehavior "
                + $"{{ {Rule} }} public sealed class C : global::IshopBehavior;".Replace(
                    "namespace_ ",
                    string.Empty,
                    StringComparison.Ordinal
                )
        );

        await using var host = await StartAsync(assembly, cancellationToken: cancellationToken);

        var (status, _, _) = await GetAsync(host, "/orders/0", cancellationToken: cancellationToken);

        _ = await Assert.That(status).IsEqualTo(400);
    }

    [Test]
    [Arguments("mock.GetOrder.None")]
    [Arguments("mock.None.Id")]
    public async Task TypedBuilder_UnknownMember_FailsTheBuild(
        string member,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (compiled, _) = Generate(
            $"public sealed class B : IshopBehavior {{ public void Configure(shopBehaviorBuilder mock) => _ = {member}; }}"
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
    public async Task TypedBuilder_HasTypedParameters(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var assembly = Load(
            """
            public sealed class B : IshopBehavior
            {
                public void Configure(shopBehaviorBuilder mock)
                {
                    mock.GetItem.OwnerId.RejectWhen((int id) => id < 1, "no");
                    mock.GetItem.XTenantId.RejectWhen((long id) => id < 1, "no");
                    mock.Get.Parameters<double>(p => p.Name == "ratio").RejectWhen(x => x < 0, "no");
                }
            }
            """
        );
        await using var host = await StartAsync(assembly, cancellationToken: cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert
            .That((await GetAsync(host, "/items/0?ownerId=0", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(400);
        _ = await Assert
            .That((await GetAsync(host, "/items/0", "0", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(400);
        _ = await Assert
            .That((await GetAsync(host, "/items/0", cancellationToken: cancellationToken)).Status)
            .IsEqualTo(200);
    }

    [Test]
    public async Task TypedBuilder_MembersAreReservedForOperations(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var names = typeof(Runtime.MockBehaviorBuilder)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance)
            .Where(member => member is not ConstructorInfo and not MethodInfo { IsSpecialName: true })
            .Select(member => member.Name)
            .Distinct()
            .ToArray();
        var operations = string.Join(
            ", ",
            names.Select(name =>
                $"'/{name}': {{ 'get': {{ 'operationId': '{name}', 'parameters': [ {{ 'name': 'n', 'in': 'query', "
                + "'schema': { 'type': 'integer' } } ], 'responses': { '200': { 'description': 'ok' } } } }"
            )
        );
        var (compiled, diagnostics) = Generate(string.Empty, shop: new Spec("shop.json", Specs.Document(operations)));

        using var assert = Assert.Multiple();
        _ = await Assert.That(diagnostics).IsEmpty();
        _ = await Assert
            .That(
                compiled
                    .GetDiagnostics(cancellationToken: cancellationToken)
                    .Where(d => d.Severity >= DiagnosticSeverity.Warning)
            )
            .IsEmpty();
    }

    private const string Bodies = """
        '/orders': {
          'post': {
            'operationId': 'CreateOrder',
            'requestBody': { 'content': { 'application/json': { 'schema': { '$ref': '#/components/schemas/Order' } } } },
            'responses': { '200': { 'description': 'ok' } }
          },
          'put': {
            'operationId': 'UpdateOrder',
            'requestBody': { 'content': { 'application/json': { 'schema': { '$ref': '#/components/schemas/Order' } } } },
            'responses': { '200': { 'description': 'ok' } }
          }
        }
        """;

    private const string Order = """
        'Order': { 'type': 'object', 'properties': {
          'quantity': { 'type': 'integer' },
          'parent': { '$ref': '#/components/schemas/Order' },
          'items': { 'type': 'array', 'items': { 'type': 'object', 'properties': { 'quantity': { 'type': 'integer' } } } }
        } }
        """;

    private static async Task<(int Status, string Body)> BodyAsync(
        MockHost host,
        HttpMethod method,
        string body,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri("/orders", UriKind.Relative));
        request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, cancellationToken: cancellationToken);

        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private static Assembly LoadBodies(string rule) =>
        Load(
            $"public sealed class B : IshopBehavior {{ public void Configure(shopBehaviorBuilder mock) => {rule}; }}",
            new Spec("shop.json", Specs.Document(Bodies, Order))
        );

    [Test]
    [Arguments(
        """mock.Members<long>(m => m.Name == "quantity").RejectWhen(q => q < 1, "too small")""",
        """{"quantity":0}""",
        "body member \\u0027quantity\\u0027",
        true
    )]
    [Arguments(
        """mock.Members<long>(m => m.Name == "quantity").RejectWhen(q => q < 1, "too small")""",
        """{"items":[{"quantity":1},{"quantity":0}]}""",
        "body member \\u0027items[].quantity\\u0027",
        true
    )]
    [Arguments(
        """mock.Post.Members<long>(m => m.Name == "quantity").RejectWhen(q => q < 1, "too small")""",
        """{"quantity":0}""",
        "too small",
        false
    )]
    [Arguments(
        """mock.Members<long>(m => m.Operation == "CreateOrder").RejectWhen(q => q < 1, "too small")""",
        """{"quantity":0}""",
        "too small",
        false
    )]
    [Arguments(
        """mock.Body<Order>().RejectWhen(o => o.Quantity < 1, "quantity too small")""",
        """{"quantity":0}""",
        "request body: quantity too small",
        true
    )]
    [Arguments(
        """mock.Post.Body<Order>().RejectWhen(o => o.Quantity < 1, "quantity too small")""",
        """{"quantity":0}""",
        "quantity too small",
        false
    )]
    public async Task BodyRule_RejectsTheBody(
        string rule,
        string body,
        string expected,
        bool alsoPut,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = await StartAsync(LoadBodies(rule), cancellationToken: cancellationToken);

        var (post, reason) = await BodyAsync(host, HttpMethod.Post, body, cancellationToken);
        var (put, _) = await BodyAsync(host, HttpMethod.Put, body, cancellationToken);
        var (valid, _) = await BodyAsync(host, HttpMethod.Post, """{"quantity":5}""", cancellationToken);

        using var assert = Assert.Multiple();
        _ = await Assert.That(post).IsEqualTo(400);
        _ = await Assert.That(reason).Contains(expected);
        _ = await Assert.That(put).IsEqualTo(alsoPut ? 400 : 200);
        _ = await Assert.That(valid).IsEqualTo(200);
    }

    [Test]
    [Arguments("""mock.Members<long>(m => m.Name == "none").RejectWhen(q => true, "no")""", "matches no body member")]
    [Arguments("""mock.Delete.Body<Order>().RejectWhen(o => true, "no")""", "matches no request body Order")]
    public async Task BodyRule_MatchingNothing_FailsAtStartup(string rule, string message)
    {
        var assembly = LoadBodies(rule);

        var exception = await Assert.That(async () => await StartAsync(assembly)).Throws<InvalidOperationException>();

        _ = await Assert.That(exception!.Message).Contains(message);
    }

    private const string Mixed = """
        '/orders': {
          'post': {
            'requestBody': { 'content': { 'application/json': { 'schema': { '$ref': '#/components/schemas/Mixed' } } } },
            'responses': { '200': { 'description': 'ok' } }
          }
        }
        """;

    private const string MixedSchemas = """
        'Mixed': { 'type': 'object', 'properties': {
          'flag': { 'type': 'boolean' },
          'code': { 'type': 'string', 'nullable': true },
          'count': { 'type': 'integer' },
          'ratio': { 'type': 'number' },
          'anything': {},
          'tags': { 'type': 'array', 'items': { 'type': 'string' } },
          'pet': { 'oneOf': [ { '$ref': '#/components/schemas/Cat' } ], 'discriminator': { 'propertyName': 'kind' } }
        } },
        'Cat': { 'type': 'object', 'required': [ 'kind' ], 'properties': { 'kind': { 'type': 'string' }, 'lives': { 'type': 'integer' } } }
        """;

    [Test]
    [Arguments("""mock.Members<bool>(m => m.Name == "flag").RejectWhen(x => x, "no")""", """{"flag":true}""", 400)]
    [Arguments(
        """mock.Members<string>(m => m.Name == "code").RejectWhen(x => x == "a", "no")""",
        """{"code":"a"}""",
        400
    )]
    [Arguments("""mock.Members<string>(m => m.Name == "code").RejectWhen(x => true, "no")""", """{"code":null}""", 200)]
    [Arguments(
        """mock.Members<string>(m => m.Name == "tags").RejectWhen(x => x == "b", "no")""",
        """{"tags":["a","b"]}""",
        400
    )]
    [Arguments("""mock.Members<string>(m => m.Name == "tags").RejectWhen(x => true, "no")""", """{}""", 200)]
    [Arguments(
        """mock.Members<long>(m => m.Name == "count").RejectWhen(x => x == 100, "no")""",
        """{"count":1e2}""",
        400
    )]
    [Arguments(
        """mock.Members<double>(m => m.Name == "ratio").RejectWhen(x => x < 1, "no")""",
        """{"ratio":0.5}""",
        400
    )]
    [Arguments(
        """mock.Members<long>(m => m.Name == "lives").RejectWhen(x => x < 1, "no")""",
        """{"pet":{"kind":"Cat","lives":0}}""",
        400
    )]
    [Arguments(
        """mock.Members<long>(m => m.Name == "count").RejectWhen(x => true, 422, "text/plain", "own")""",
        """{"count":1}""",
        422
    )]
    [Arguments("""mock.Body<Mixed>().RejectWhen(x => true, 409, "text/plain", "own")""", """{"count":1}""", 409)]
    [Arguments("""mock.Body<Mixed>(o => o.Operation.Length > 0).RejectWhen(x => x.Flag == true, "no")""", "", 200)]
    public async Task BodyRule_ReadsEveryKindOfValue(
        string rule,
        string body,
        int expected,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var assembly = Load(
            $"public sealed class B : IshopBehavior {{ public void Configure(shopBehaviorBuilder mock) => {rule}; }}",
            new Spec("shop.json", Specs.Document(Mixed, MixedSchemas))
        );
        await using var host = await StartAsync(assembly, cancellationToken: cancellationToken);

        var (status, _) = await BodyAsync(host, HttpMethod.Post, body, cancellationToken);

        _ = await Assert.That(status).IsEqualTo(expected);
    }

    [Test]
    public async Task Generate_WithoutBodyRules_DescribesNoBodies(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var spec = new Spec("shop.json", Specs.Document(Bodies, Order));
        var (without, _) = Generate(PositiveIds.Replace("name", "n", StringComparison.Ordinal), shop: spec);
        var (with, _) = Generate(
            "public sealed class B : IMockBehavior { public void Configure(MockBehaviorBuilder m) "
                + "{ _ = m.Members<long>(x => true); _ = m.Body<Order>(); } }",
            shop: spec
        );

        using var assert = Assert.Multiple();
        _ = await Assert.That(Sources(without)).DoesNotContain("BodyMembers").And.DoesNotContain("IMockBody");
        _ = await Assert.That(Sources(with)).Contains("BodyMembers").And.Contains("IMockBody");

        string Sources(Compilation compilation) => string.Join("\n", compilation.SyntaxTrees);
    }

    [Test]
    public async Task EntryPoint_PassesBehaviors(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (compiled, _) = Generate(PositiveIds, "Standalone");

        using var assert = Assert.Multiple();
        _ = await Assert
            .That(
                compiled
                    .GetDiagnostics(cancellationToken: cancellationToken)
                    .Any(d => d.Severity == DiagnosticSeverity.Error)
            )
            .IsFalse();
        _ = await Assert
            .That(string.Join("\n", compiled.SyntaxTrees.Select(tree => tree.ToString())))
            .Contains("ApiMocksBehaviors.Create(), operations)");
    }
}
