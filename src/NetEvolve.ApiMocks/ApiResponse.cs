namespace NetEvolve.ApiMocks;

/// <summary>One response of an operation.</summary>
/// <param name="Status">Status code, range such as <c>2XX</c>, or <see langword="default"/>.</param>
/// <param name="Content">Media types, empty for a response without body.</param>
internal sealed record ApiResponse(string Status, EquatableArray<ApiContent> Content);
