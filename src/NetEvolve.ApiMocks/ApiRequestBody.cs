namespace NetEvolve.ApiMocks;

internal sealed record ApiRequestBody(bool Required, EquatableArray<ApiContent> Content);
