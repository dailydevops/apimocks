namespace NetEvolve.ApiMocks.Runtime;

/// <summary>A path, query or header parameter a behavior can concern.</summary>
/// <param name="Operation">Name of the operation, as in the scenario builder.</param>
/// <param name="Method">HTTP method of the operation in upper case, such as <c>GET</c>.</param>
/// <param name="Path">Path of the operation including the base path, such as <c>/v1/orders/{id}</c>.</param>
/// <param name="Name">Name as written in the definition.</param>
/// <param name="Location">Part of the request.</param>
public sealed record MockBehaviorParameter(
    string Operation,
    string Method,
    string Path,
    string Name,
    MockParameterLocation Location
);
