namespace NetEvolve.ApiMocks.Runtime;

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

    /// <summary><see langword="true"/> or <see langword="false"/>.</summary>
    Boolean,

    /// <summary>UUID with hyphens.</summary>
    Uuid,

    /// <summary>Date such as <c>2030-01-31</c>.</summary>
    Date,

    /// <summary>Date and time such as <c>2030-01-31T12:00:00Z</c>.</summary>
    DateTime,
}
