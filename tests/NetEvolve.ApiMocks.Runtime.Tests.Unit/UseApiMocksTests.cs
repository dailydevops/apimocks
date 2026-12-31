namespace NetEvolve.ApiMocks.Runtime.Tests.Unit;

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

public class UseApiMocksTests
{
    private static readonly MockOperation[] Operations =
    [
        Operation(8080, "GET", "/v1/orders/{id}", "order"),
        Operation(8080, "POST", "/v1/orders", "created"),
        Operation(8080, "GET", "/{a}/{b}", "catch"),
        Operation(8081, "DELETE", "/v1/orders/{id}", "deleted"),
        Operation(8081, "GET", "/v2/payments", "payments"),
    ];

    [Test]
    [Arguments(8080, "GET", "/v1/orders/1", 200, "order", null)]
    [Arguments(8080, "POST", "/v1/orders", 200, "created", null)]
    [Arguments(8081, "GET", "/v2/payments", 200, "payments", null)]
    [Arguments(8080, "GET", "/v2/payments/x/y", 404, "", "route-not-found")]
    [Arguments(8081, "GET", "/unknown", 404, "", "route-not-found")]
    [Arguments(8080, "PUT", "/v1/orders", 405, "", "method-not-allowed")]
    [Arguments(8081, "POST", "/v1/orders", 404, "", "route-not-found")]
    [Arguments(8080, "GET", "/_mock/health", 200, "Healthy", null)]
    [Arguments(8081, "GET", "/_mock/health", 200, "Healthy", null)]
    [Arguments(9999, "GET", "/_mock/health", 200, "Healthy", null)]
    [Arguments(9999, "GET", "/v2/payments", 404, "", "route-not-found")]
    [Arguments(8080, "GET", "/_mock/unknown", 404, "", "route-not-found")]
    [Arguments(8080, "POST", "/_mock/health", 405, "", "method-not-allowed")]
    public async Task Request_OnLocalPort_ReturnsExpected(
        int port,
        string method,
        string path,
        int status,
        string body,
        string? error,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            builder => builder.WebHost.UseTestServer(),
            Operations,
            cancellationToken
        );

        var context = await app.GetTestServer()
            .SendAsync(
                c =>
                {
                    c.Connection.LocalPort = port;
                    c.Request.Method = method;
                    c.Request.Path = path;
                },
                cancellationToken: cancellationToken
            );

        using var reader = new System.IO.StreamReader(context.Response.Body);
        using var assert = Assert.Multiple();
        _ = await Assert.That(context.Response.StatusCode).IsEqualTo(status);
        _ = await Assert.That(await reader.ReadToEndAsync(cancellationToken: cancellationToken)).IsEqualTo(body);
        _ = await Assert.That((string?)context.Response.Headers["X-Mock-Error"]).IsEqualTo(error);
    }

    [Test]
    public async Task Request_InProcessWithoutLocalPort_UsesAllOperations(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var app = await StartAsync(
            builder => builder.WebHost.UseTestServer(),
            Operations,
            cancellationToken
        );
        using var client = app.GetTestClient();

        var order = await client.GetStringAsync(
            new Uri("/v1/orders/1", UriKind.Relative),
            cancellationToken: cancellationToken
        );
        var payments = await client.GetStringAsync(
            new Uri("/v2/payments", UriKind.Relative),
            cancellationToken: cancellationToken
        );

        using var assert = Assert.Multiple();
        _ = await Assert.That(order).IsEqualTo("order");
        _ = await Assert.That(payments).IsEqualTo("payments");
    }

    [Test]
    public async Task Request_HostHeaderNamesOtherPort_LocalPortDecides(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var first = FreePort();
        var second = FreePort();
        await using var app = await StartAsync(
            builder => builder.WebHost.UseUrls($"http://127.0.0.1:{first}", $"http://127.0.0.1:{second}"),
            [Operation(first, "GET", "/name", "first"), Operation(second, "GET", "/name", "second")],
            cancellationToken
        );
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"http://127.0.0.1:{first}/name"));
        request.Headers.Host = $"127.0.0.1:{second}";

        using var response = await client.SendAsync(request, cancellationToken: cancellationToken);

        _ = await Assert
            .That(await response.Content.ReadAsStringAsync(cancellationToken: cancellationToken))
            .IsEqualTo("first");
    }

    [Test]
    [Arguments(0, "GET", "/a")]
    [Arguments(65536, "GET", "/a")]
    [Arguments(8080, " ", "/a")]
    [Arguments(8080, "GET", "a")]
    [Arguments(8080, "GET", "/_mock")]
    [Arguments(8080, "GET", "/_Mock/health")]
    public async Task UseApiMocks_InvalidOperation_Throws(int port, string method, string path)
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();

        _ = await Assert.That(() => app.UseApiMocks([Operation(port, method, path, "x")])).Throws<ArgumentException>();
    }

    private static MockOperation Operation(int port, string method, string path, string body) =>
        new(port, method, path, context => context.Response.WriteAsync(body));

    private static async Task<WebApplication> StartAsync(
        Action<WebApplicationBuilder> configure,
        MockOperation[] operations,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var builder = WebApplication.CreateSlimBuilder();
        configure(builder);
        var app = builder.Build();
        _ = app.UseApiMocks(operations.AsEnumerable());
        await app.StartAsync(cancellationToken: cancellationToken);
        return app;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
