namespace NetEvolve.Understudy.Runtime.Tests.Unit;

using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

public class ScenarioTests
{
    private sealed class Builder : MockOperationBuilder
    {
        public Builder() { }

        public Builder(MockOperationBuilder source, Func<HttpContext, bool> predicate)
            : base(source, predicate) { }
    }

    private static MockScenario Scenario(string name, bool isDefault = false, params string[] operations) =>
        new(name, isDefault, rules =>
        {
            foreach (var operation in operations)
            {
                var builder = new Builder();
                builder.RespondRaw(418, "text/plain", name);
                rules[operation] = builder;
            }
        });

    private static readonly MockScenario[] Scenarios =
    [
        Scenario("first", false, "a"),
        Scenario("second", false, "a", "b"),
        Scenario("z-default", true, "a", "b", "c"),
        Scenario("y-default", true, "c"),
        Scenario("idle"),
    ];

    [Test]
    // Header before instance before defaults before the definition.
    [Arguments("second", "first", "a", "second")]
    [Arguments(null, "first", "a", "first")]
    [Arguments(null, null, "a", "z-default")]
    [Arguments(null, null, "d", "spec")]
    // The levels complement each other: what the header does not configure comes from the next one.
    [Arguments("first", "second", "b", "second")]
    [Arguments("first", null, "b", "z-default")]
    // Lists: the first match wins.
    [Arguments("idle, first ,second", null, "a", "first")]
    [Arguments("first,second", null, "b", "second")]
    [Arguments(null, "idle,second,first", "a", "second")]
    // Defaults are ordered by name, not by registration.
    [Arguments(null, null, "c", "y-default")]
    [Arguments(" , ", null, "a", "z-default")]
    public async Task Request_WithActiveScenarios_FirstMatchWins(
        string? header,
        string? instance,
        string operation,
        string expected
    )
    {
        var (status, body, error) = await SendAsync(Scenarios, instance, operation, header);

        using var assert = Assert.Multiple();
        _ = await Assert.That(body).IsEqualTo(expected);
        _ = await Assert.That(status).IsEqualTo(expected == "spec" ? 200 : 418);
        _ = await Assert.That(error).IsNull();
    }

    [Test]
    [Arguments("once,once,once", null)]
    [Arguments("once", "once,once")]
    [Arguments(null, "once,once")]
    [Arguments("once", null)]
    public async Task Request_RepeatedScenario_IsTriedOnce(string? header, string? instance)
    {
        var calls = 0;
        var scenario = new MockScenario("once", isDefault: true, rules =>
        {
            var builder = new Builder();
            var restricted = new Builder(builder, _ =>
            {
                calls++;
                return false;
            });
            restricted.RespondRaw(418, null, "");
            rules["a"] = builder;
        });

        var (_, body, _) = await SendAsync([scenario], instance, "a", header);

        _ = await Assert.That(body).IsEqualTo("spec");
        _ = await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    [Arguments("unknown")]
    [Arguments("first,First")]
    public async Task Request_UnknownScenarioInHeader_Returns400WithValidNames(string header)
    {
        var (status, body, error) = await SendAsync(Scenarios, null, "a", header);

        using var assert = Assert.Multiple();
        _ = await Assert.That(status).IsEqualTo(400);
        _ = await Assert.That(error).IsEqualTo("unknown-scenario");
        _ = await Assert
            .That(body)
            .IsEqualTo(
                """{"error":"unknown scenario in X-Mock-Scenario","scenarios":["first","idle","second","y-default","z-default"]}"""
            );
    }

    [Test]
    public async Task Request_ScenarioHeaderTooLong_Returns400()
    {
        var header = string.Join(",", Enumerable.Repeat("first", 1000));

        var (status, _, error) = await SendAsync(Scenarios, null, "a", header);

        using var assert = Assert.Multiple();
        _ = await Assert.That(status).IsEqualTo(400);
        _ = await Assert.That(error).IsEqualTo("unknown-scenario");
    }

    [Test]
    [Arguments("unknown", "Unknown scenario 'unknown'")]
    [Arguments("first,no\nname", "Unknown scenario '(not a valid name)'")]
    public async Task UseUnderstudy_UnknownConfiguredScenario_FailsWithValidNames(string active, string message)
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();

        var exception = await Assert
            .That(() => app.UseUnderstudy([], Scenarios, active))
            .Throws<InvalidOperationException>();

        _ = await Assert
            .That(exception!.Message)
            .IsEqualTo(message + ", valid names: first, idle, second, y-default, z-default.");
    }

    [Test]
    public async Task UseUnderstudy_ConfiguredValueTooLong_Fails()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();

        _ = await Assert
            .That(() => app.UseUnderstudy([], Scenarios, new string(',', 5000)))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task UseUnderstudy_DuplicateName_Fails()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();

        _ = await Assert
            .That(() => app.UseUnderstudy([], [Scenario("a"), Scenario("A")], null))
            .Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments(199, "text/plain", "x")]
    [Arguments(600, "text/plain", "x")]
    [Arguments(204, "text/plain", "x")]
    [Arguments(204, null, "x")]
    [Arguments(200, null, "x")]
    [Arguments(200, "text/plain\r\nX-Injected: 1", "x")]
    [Arguments(200, " ", "x")]
    public async Task RespondRaw_ResponseWhichCannotBeSent_Throws(int status, string? contentType, string body) =>
        _ = await Assert.That(() => new Builder().RespondRaw(status, contentType, body)).Throws<ArgumentException>();

    [Test]
    public async Task MockScenarios_Get_ListsNamesInOrder()
    {
        var builder = WebApplication.CreateSlimBuilder();
        _ = builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        _ = app.UseUnderstudy([], Scenarios, null);
        await app.StartAsync();
        using var client = app.GetTestClient();

        var body = await client.GetStringAsync(new Uri("/_mock/scenarios", UriKind.Relative));

        _ = await Assert.That(body).IsEqualTo("""{"scenarios":["first","idle","second","y-default","z-default"]}""");
    }

    [Test]
    public async Task Delay_AbortedRequest_EndsWithoutWaiting()
    {
        var builder = new Builder();
        _ = builder.Delay(TimeSpan.FromMinutes(10));
        var scenario = new MockScenario("slow", true, rules => rules["a"] = builder);
        var context = new DefaultHttpContext();
        using var aborted = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        context.RequestAborted = aborted.Token;
        context.Features.Set(new MockScenarioCatalog([scenario], null));

        await MockResponse.WriteAsync(context, "a", 201, null, default).WaitAsync(TimeSpan.FromSeconds(30));

        _ = await Assert.That(context.Response.StatusCode).IsEqualTo(200);
    }

    [Test]
    [Arguments(-1d)]
    [Arguments(5_000_000_000d)]
    public async Task Delay_OutOfRange_Throws(double milliseconds) =>
        _ = await Assert
            .That(() => new Builder().Delay(TimeSpan.FromMilliseconds(milliseconds)))
            .Throws<ArgumentOutOfRangeException>();

    private static async Task<(int Status, string Body, string? Error)> SendAsync(
        MockScenario[] scenarios,
        string? instance,
        string operation,
        string? header
    )
    {
        var builder = WebApplication.CreateSlimBuilder();
        _ = builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        _ = app.UseUnderstudy(
            [
                new MockOperation(8080, "GET", "/x", context =>
                    MockResponse.WriteAsync(context, operation, 200, "text/plain", "spec"u8.ToArray())
                ),
            ],
            scenarios,
            instance
        );
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/x", UriKind.Relative));

        if (header is not null)
        {
            _ = request.Headers.TryAddWithoutValidation("X-Mock-Scenario", header);
        }

        using var response = await client.SendAsync(request);

        return (
            (int)response.StatusCode,
            await response.Content.ReadAsStringAsync(),
            response.Headers.TryGetValues("X-Mock-Error", out var errors) ? errors.Single() : null
        );
    }
}
