namespace NetEvolve.ApiMocks;

/// <summary>One parameter of an operation.</summary>
/// <param name="Name">Name as written in the definition.</param>
/// <param name="In">Part of the request.</param>
/// <param name="Required">Whether a request needs it.</param>
/// <param name="Schema">Schema of the value.</param>
/// <param name="IsDefaultStyle">Whether <c>style</c> and <c>explode</c> have the defaults of the location.</param>
/// <param name="Examples">Examples of the parameter, which are only checked.</param>
/// <param name="MultiSegment">Whether the definition says that a value of the path contains <c>/</c>.</param>
internal sealed record ApiParameter(
    string Name,
    ApiParameterLocation In,
    bool Required,
    ApiSchema? Schema,
    bool IsDefaultStyle = true,
    EquatableArray<string> Examples = default,
    bool MultiSegment = false
);
