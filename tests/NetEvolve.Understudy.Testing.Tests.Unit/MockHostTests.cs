namespace NetEvolve.Understudy.Testing.Tests.Unit;

using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using NetEvolve.Understudy.Runtime;

public sealed class RuleBuilder : MockOperationBuilder;

public sealed class OrdersMock : IUnderstudyMock
{
    public static IReadOnlyList<MockOperation> Operations =>
        [
            new MockOperation(8081, "GET", "/orders", context =>
                MockResponse.WriteAsync(context, "list", 200, "text/plain", "spec"u8.ToArray())
            ),
        ];

    public static IEnumerable<MockScenario> CreateScenarios() => [new MockScenario("gone", false, rules =>
            {
                var builder = new RuleBuilder();
                builder.RespondRaw(410, null, "");
                rules["list"] = builder;
            })];
}

public class MockHostTests
{
    [Test]
    [Arguments(null, HttpStatusCode.OK)]
    [Arguments("gone", HttpStatusCode.Gone)]
    public async Task CreateClient_CallsTheMockWithTheScenario(string? scenario, HttpStatusCode expected)
    {
        await using var mock = await MockHost.StartAsync<OrdersMock>(scenario);
        using var client = mock.CreateClient();

        using var response = await client.GetAsync(new Uri("/orders", UriKind.Relative));

        _ = await Assert.That(response.StatusCode).IsEqualTo(expected);
    }

    [Test]
    public async Task StartAsync_UnknownScenario_Fails() =>
        _ = await Assert
            .That(async () => await MockHost.StartAsync<OrdersMock>("unknown"))
            .Throws<InvalidOperationException>();

    [Test]
    public async Task DisposeAsync_StopsTheHost()
    {
        var mock = await MockHost.StartAsync<OrdersMock>();
        using var client = mock.CreateClient();

        await mock.DisposeAsync();

        _ = await Assert
            .That(async () => await client.GetAsync(new Uri("/orders", UriKind.Relative)))
            .Throws<Exception>();
    }
}
