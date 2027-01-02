namespace NetEvolve.ApiMocks;

/// <summary>One mocked route of a definition.</summary>
/// <param name="Method">Upper case HTTP method.</param>
/// <param name="Path">Route pattern including the base path.</param>
/// <param name="Pointer">JSON pointer to the operation.</param>
/// <param name="MultiSegment">Path parameter which takes several segments.</param>
internal sealed record ApiRoute(string Method, string Path, string Pointer, string? MultiSegment = null);
