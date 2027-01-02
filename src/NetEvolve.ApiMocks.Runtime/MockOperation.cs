namespace NetEvolve.ApiMocks.Runtime;

using System.Collections.Generic;
using Microsoft.AspNetCore.Http;

/// <summary>One operation of a mocked API.</summary>
/// <param name="Port">Port of the definition, compared with the local port of the connection.</param>
/// <param name="Method">HTTP method.</param>
/// <param name="Path">ASP.NET Core route pattern including the base path, starting with <c>/</c>.</param>
/// <param name="Handler">Writes the response.</param>
public readonly record struct MockOperation(int Port, string Method, string Path, RequestDelegate Handler)
{
    /// <summary>
    /// <c>Definition.Operation</c>, the key of scenarios and behaviors, <see langword="null"/> if behaviors do not
    /// concern the operation.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>Path, query and header parameters behaviors can concern.</summary>
    public IReadOnlyList<MockParameter> Parameters
    {
        get => field ?? [];
        init;
    }

    /// <summary>
    /// Path parameter which is the last segment of <see cref="Path"/> and also takes <c>/</c>.
    /// </summary>
    public string? MultiSegmentParameter { get; init; }

    /// <summary>The values a JSON request body can hold, written by the generator for behaviors.</summary>
    public string? BodyMembers { get; init; }
}
