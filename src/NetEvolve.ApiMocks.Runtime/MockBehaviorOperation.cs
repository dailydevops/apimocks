namespace NetEvolve.ApiMocks.Runtime;

/// <summary>An operation a body rule of a behavior may concern.</summary>
/// <param name="Operation">Name of the operation, as in the scenario builder.</param>
/// <param name="Method">HTTP method in upper case.</param>
/// <param name="Path">Path as in the definition, with base path.</param>
public sealed record MockBehaviorOperation(string Operation, string Method, string Path);
