namespace NetEvolve.ApiMocks.Testing;

using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.ApiMocks.Runtime;

/// <summary>One mocked API running in process on a <see cref="TestServer"/>, without network.</summary>
public sealed class MockHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private MockHost(WebApplication app) => _app = app;

    /// <summary>Starts the mock of one definition.</summary>
    /// <typeparam name="TMock">Generated class <c>{Name}Mock</c> of the definition.</typeparam>
    /// <param name="scenario">Comma-separated names of the scenarios active for this instance.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <exception cref="InvalidOperationException">A scenario is unknown or cannot be set up, or a behavior has a rule without effect.</exception>
    public static async Task<MockHost> StartAsync<TMock>(
        string? scenario = null,
        CancellationToken cancellationToken = default
    )
        where TMock : IApiMocksMock
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Empty, so that neither settings files nor environment variables of the test run change the mock.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        _ = builder.WebHost.UseTestServer();
        _ = builder.Services.AddRouting();
        var app = builder.Build();

        try
        {
            _ = app.UseApiMocks(
                TMock.Operations,
                TMock.CreateScenarios(),
                scenario,
                TMock.CreateBehaviors(),
                TMock.ProjectOperations
            );
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new MockHost(app);
    }

    /// <summary>A new client of the mock, its base address is the root of the server.</summary>
    public HttpClient CreateClient() => _app.GetTestClient();

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
