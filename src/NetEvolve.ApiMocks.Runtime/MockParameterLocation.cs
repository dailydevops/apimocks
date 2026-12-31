namespace NetEvolve.ApiMocks.Runtime;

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
