namespace NetEvolve.ApiMocks.Runtime.Tests.Unit;

using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

public class BehaviorFilterTests
{
    private sealed class PositiveIds(Func<MockBehaviorBuilder, MockParameterRule<long>> rule) : IMockBehavior
    {
        public void Configure(MockBehaviorBuilder mock) =>
            _ = rule(mock).RejectWhen(id => id < 1, "must be 1 or greater");
    }

    private static MockOperation Operation(string method, string path, string name) =>
        new(8080, method, path, context => MockResponse.WriteAsync(context, name, 200, null, default))
        {
            Name = name,
            Parameters = [new(MockParameterLocation.Path, "id", true, MockValueKind.WholeNumber)],
        };

    private static readonly MockOperation[] Operations =
    [
        Operation("GET", "/orders/{id}", "Shop.GetOrder"),
        Operation("POST", "/orders/{id}", "Shop.ChangeOrder"),
        Operation("PUT", "/orders/{id}", "Shop.ReplaceOrder"),
        Operation("PATCH", "/orders/{id}", "Shop.PatchOrder"),
        Operation("DELETE", "/orders/{id}", "Shop.DeleteOrder"),
        Operation("GET", "/items/{id}", "Shop.GetItem"),
    ];

    [Test]
    [Arguments("GET", 400, 200, 200, 200, 200)]
    [Arguments("POST", 200, 400, 200, 200, 200)]
    [Arguments("PUT", 200, 200, 400, 200, 200)]
    [Arguments("PATCH", 200, 200, 200, 400, 200)]
    [Arguments("DELETE", 200, 200, 200, 200, 400)]
    public async Task Method_LeavesOtherMethodsAlone(
        string method,
        int get,
        int post,
        int put,
        int patch,
        int delete,
        CancellationToken cancellationToken = default
    ) =>
        await AssertAsync(
            mock =>
                (
                    method switch
                    {
                        "GET" => mock.Get,
                        "POST" => mock.Post,
                        "PUT" => mock.Put,
                        "PATCH" => mock.Patch,
                        _ => mock.Delete,
                    }
                ).Parameters<long>(p => p.Path == "/orders/{id}"),
            [get, post, put, patch, delete, 200],
            cancellationToken: cancellationToken
        );

    [Test]
    public async Task Filter_ByPath_CoversAllItsMethods(CancellationToken cancellationToken = default) =>
        await AssertAsync(
            mock => mock.Parameters<long>(p => p.Path == "/orders/{id}"),
            [400, 400, 400, 400, 400, 200],
            cancellationToken: cancellationToken
        );

    // Expected is the status of the ID 0 per entry of Operations.
    private static async Task AssertAsync(
        Func<MockBehaviorBuilder, MockParameterRule<long>> rule,
        int[] expected,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var builder = WebApplication.CreateSlimBuilder();
        _ = builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        var behavior = new MockBehaviorBuilder("PositiveIds");
        new PositiveIds(rule).Configure(behavior);
        _ = app.UseApiMocks(Operations, [], null, [new(behavior)], Operations);
        await app.StartAsync(cancellationToken: cancellationToken);
        using var client = app.GetTestClient();

        using var assert = Assert.Multiple();

        for (var index = 0; index < Operations.Length; index++)
        {
            var (_, method, path, _) = Operations[index];

            foreach (var (id, status) in new[] { ("0", expected[index]), ("1", 200) })
            {
                var uri = new Uri(path.Replace("{id}", id, StringComparison.Ordinal), UriKind.Relative);
                using var request = new HttpRequestMessage(new HttpMethod(method), uri);
                using var response = await client.SendAsync(request, cancellationToken: cancellationToken);

                _ = await Assert.That((int)response.StatusCode).IsEqualTo(status);
            }
        }
    }
}
