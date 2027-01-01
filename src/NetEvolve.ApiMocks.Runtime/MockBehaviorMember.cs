namespace NetEvolve.ApiMocks.Runtime;

/// <summary>A value in a JSON request body a rule of a behavior may concern.</summary>
/// <param name="Operation">Name of the operation, as in the scenario builder.</param>
/// <param name="Method">HTTP method in upper case.</param>
/// <param name="Path">Path as in the definition, with base path.</param>
/// <param name="Name">Name of the property, as in the definition.</param>
/// <param name="Member">Where it is in the body, such as <c>items[].quantity</c>.</param>
public sealed record MockBehaviorMember(string Operation, string Method, string Path, string Name, string Member);
