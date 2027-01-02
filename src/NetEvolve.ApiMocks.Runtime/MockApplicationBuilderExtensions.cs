namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

/// <summary>Adds a mock to the request pipeline.</summary>
public static class MockApplicationBuilderExtensions
{
    internal const string ErrorHeader = "X-Mock-Error";

    /// <summary>
    /// Serves <paramref name="operations"/> without scenarios, with <c>GET /_mock/health</c> and <c>GET /_mock/scenarios</c>, separated by the local port of the
    /// connection. Requests no operation answers get 404 or 405 with the header <c>X-Mock-Error</c>.
    /// </summary>
    /// <remarks>
    /// The mock is terminal, middleware added afterwards is never reached. Connections without a local port, as
    /// with an in-process test server, see the operations of all ports.
    /// </remarks>
    /// <param name="app">Application with routing services.</param>
    /// <param name="operations">All operations of the mock.</param>
    /// <returns><paramref name="app"/>.</returns>
    /// <exception cref="ArgumentException">An operation is incomplete or uses a reserved path.</exception>
    public static IApplicationBuilder UseApiMocks(
        this IApplicationBuilder app,
        IEnumerable<MockOperation> operations
    ) => UseApiMocks(app, operations, [], null);

    /// <inheritdoc cref="UseApiMocks(IApplicationBuilder, IEnumerable{MockOperation})"/>
    /// <param name="app">Application with routing services.</param>
    /// <param name="operations">All operations of the mock.</param>
    /// <param name="scenarios">All scenarios of the mock.</param>
    /// <param name="activeScenarios">Comma-separated names of the scenarios active for this instance.</param>
    /// <exception cref="InvalidOperationException">A scenario is unknown or cannot be set up.</exception>
    public static IApplicationBuilder UseApiMocks(
        this IApplicationBuilder app,
        IEnumerable<MockOperation> operations,
        IEnumerable<MockScenario> scenarios,
        string? activeScenarios
    ) => UseApiMocks(app, operations, scenarios, activeScenarios, [], []);

    /// <inheritdoc cref="UseApiMocks(IApplicationBuilder, IEnumerable{MockOperation}, IEnumerable{MockScenario}, string?)"/>
    /// <param name="app">Application with routing services.</param>
    /// <param name="operations">Operations which are served.</param>
    /// <param name="scenarios">All scenarios of the mock.</param>
    /// <param name="activeScenarios">Comma-separated names of the scenarios active for this instance.</param>
    /// <param name="behaviors">All behaviors of the mock.</param>
    /// <param name="projectOperations">
    /// All operations of the project, also those which are not served: every rule of a behavior has to concern one.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// A scenario is unknown or cannot be set up, or a behavior has a rule without effect.
    /// </exception>
    public static IApplicationBuilder UseApiMocks(
        this IApplicationBuilder app,
        IEnumerable<MockOperation> operations,
        IEnumerable<MockScenario> scenarios,
        string? activeScenarios,
        IEnumerable<MockBehaviorRegistration> behaviors,
        IEnumerable<MockOperation> projectOperations
    )
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(behaviors);
        ArgumentNullException.ThrowIfNull(projectOperations);

        MockOperation[] all = [.. operations];
        foreach (var operation in all)
        {
            Validate(operation);
        }

        // Sets up every scenario now, so that a broken one stops the start and not a request.
        var catalog = new MockScenarioCatalog(scenarios, activeScenarios);

        var rejections = new MockBehaviorCatalog(behaviors, projectOperations);

        // One routing table per port, so that 404 and 405 only consider the operations of that port.
        var ports = all.GroupBy(operation => operation.Port).ToArray();

        // A test host has no local port. With one port its table serves these requests too, instead of a second one.
        var single = ports.Length == 1;

        foreach (var port in ports)
        {
            Branch(app, port.Key, [.. port], catalog, rejections, orWithoutPort: single);
        }

        // ponytail: equal routes on two ports are ambiguous without a local port; a test host starts one API only.
        if (!single)
        {
            Branch(app, 0, all, catalog, rejections);
        }

        // Reserved paths and ports without operations.
        Branch(app, null, [], catalog, rejections);

        return app;
    }

    private static void Validate(MockOperation operation)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(operation.Port, 1, nameof(operation));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(operation.Port, ushort.MaxValue, nameof(operation));
        ArgumentException.ThrowIfNullOrWhiteSpace(operation.Method, nameof(operation));
        ArgumentNullException.ThrowIfNull(operation.Handler, nameof(operation));

        if (operation.Path is not ['/', ..] || MockPaths.IsReserved(operation.Path))
        {
            throw new ArgumentException(
                $"Path '{operation.Path}' must start with '/' and lie outside '{MockPaths.ReservedPrefix}'.",
                nameof(operation)
            );
        }
    }

    private static void Branch(
        IApplicationBuilder app,
        int? port,
        MockOperation[] operations,
        MockScenarioCatalog catalog,
        MockBehaviorCatalog behaviors,
        bool orWithoutPort = false
    ) =>
        _ = app.MapWhen(
            context =>
                port is null
                || (
                    (context.Connection.LocalPort == port || (orWithoutPort && context.Connection.LocalPort == 0))
                    && !MockPaths.IsReserved(context.Request.Path.Value ?? "")
                ),
            branch =>
                branch
                    .UseRouting()
                    .Use(MarkRoutingErrorAsync)
                    .Use(
                        (context, next) =>
                        {
                            context.Features.Set(catalog);
                            context.Features.Set(behaviors);
                            return next(context);
                        }
                    )
                    .UseEndpoints(endpoints =>
                    {
                        _ = Map(endpoints, HttpMethods.Get, MockPaths.ReservedPrefix + "/health", HealthAsync);

                        _ = Map(endpoints, HttpMethods.Get, MockPaths.ReservedPrefix + "/scenarios", context =>
                            MockResponse.WriteScenariosAsync(context, catalog.Names)
                        );

                        foreach (var operation in operations)
                        {
                            _ = Map(endpoints, operation.Method, Route(operation), operation.Handler);
                        }
                    })
        );

    // A catch-all matches no segment as well, which is a request for another path.
    private static string Route(MockOperation operation) =>
        operation.MultiSegmentParameter is { } name
            ? operation.Path.Replace("{" + name + "}", "{**" + name + ":required}", StringComparison.Ordinal)
            : operation.Path;

    private static IEndpointConventionBuilder Map(
        IEndpointRouteBuilder endpoints,
        string method,
        string path,
        RequestDelegate handler
    ) => endpoints.MapMethods(path, [method], handler).WithMetadata(MockEndpoint.Instance);

    // Without one of our endpoints, routing answers itself: nothing matched (404) or only the method did not (405).
    private static System.Threading.Tasks.Task MarkRoutingErrorAsync(HttpContext context, RequestDelegate next)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<MockEndpoint>() is null)
        {
            context.Response.Headers[ErrorHeader] = endpoint is null ? "route-not-found" : "method-not-allowed";
        }

        return next(context);
    }

    private static System.Threading.Tasks.Task HealthAsync(HttpContext context) =>
        context.Response.WriteAsync("Healthy", context.RequestAborted);

    private sealed class MockEndpoint
    {
        public static readonly MockEndpoint Instance = new();
    }
}
