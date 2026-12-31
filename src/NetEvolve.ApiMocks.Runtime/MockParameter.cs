namespace NetEvolve.ApiMocks.Runtime;

using System.Collections.Generic;

/// <summary>One checked parameter of an operation.</summary>
/// <param name="Location">Part of the request.</param>
/// <param name="Name">Name as written in the definition.</param>
/// <param name="Required">Whether the request is rejected without it.</param>
/// <param name="Kind">Type of the value, of the items for a list.</param>
/// <param name="IsList">Whether the value is a list: repeated in the query, separated by commas elsewhere.</param>
/// <param name="Allowed">The only allowed values, <see langword="null"/> without restriction.</param>
public sealed record MockParameter(
    MockParameterLocation Location,
    string Name,
    bool Required,
    MockValueKind Kind = MockValueKind.Text,
    bool IsList = false,
    IReadOnlyList<string>? Allowed = null
);
