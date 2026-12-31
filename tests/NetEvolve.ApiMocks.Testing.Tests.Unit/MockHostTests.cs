namespace NetEvolve.ApiMocks.Testing.Tests.Unit;

using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using NetEvolve.ApiMocks.Runtime;

public class MockHostTests
{
    [Test]
    [Arguments(null, HttpStatusCode.OK)]
    [Arguments("gone", HttpStatusCode.Gone)]
    public async Task CreateClient_CallsTheMockWithTheScenario(
        string? scenario,
        HttpStatusCode expected,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var mock = await MockHost.StartAsync<OrdersMock>(scenario, cancellationToken: cancellationToken);
        using var client = mock.CreateClient();

        using var response = await client.GetAsync(
            new Uri("/orders", UriKind.Relative),
            cancellationToken: cancellationToken
        );

        _ = await Assert.That(response.StatusCode).IsEqualTo(expected);
    }

    [Test]
    public async Task StartAsync_UnknownScenario_Fails() =>
        _ = await Assert
            .That(async () => await MockHost.StartAsync<OrdersMock>("unknown"))
            .Throws<InvalidOperationException>();

    [Test]
    public async Task DisposeAsync_StopsTheHost(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var mock = await MockHost.StartAsync<OrdersMock>(cancellationToken: cancellationToken);
        using var client = mock.CreateClient();

        await mock.DisposeAsync();

        _ = await Assert
            .That(async () => await client.GetAsync(new Uri("/orders", UriKind.Relative)))
            .Throws<Exception>();
    }
}
