namespace NetEvolve.Understudy.Runtime;

using System.Collections.Generic;

/// <summary>Part of the request which carries a parameter.</summary>
public enum MockParameterLocation
{
    /// <summary>Segment of the path.</summary>
    Path,

    /// <summary>Query string.</summary>
    Query,

    /// <summary>Request header.</summary>
    Header,
}

/// <summary>Type the text of a parameter has to have.</summary>
public enum MockValueKind
{
    /// <summary>Any text.</summary>
    Text,

    /// <summary>64-bit integer.</summary>
    WholeNumber,

    /// <summary>32-bit integer.</summary>
    SmallWholeNumber,

    /// <summary>Finite number.</summary>
    Number,

    /// <summary><c>true</c> or <c>false</c>.</summary>
    Boolean,

    /// <summary>UUID with hyphens.</summary>
    Uuid,

    /// <summary>Date such as <c>2030-01-31</c>.</summary>
    Date,

    /// <summary>Date and time such as <c>2030-01-31T12:00:00Z</c>.</summary>
    DateTime,
}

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
