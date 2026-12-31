namespace NetEvolve.ApiMocks;

internal sealed record ApiOperation
{
    /// <summary>Upper case HTTP method.</summary>
    public string Method { get; init; } = string.Empty;

    /// <summary>Path template as written in the definition, without <see cref="ApiDefinition.BasePath"/>.</summary>
    public string Path { get; init; } = string.Empty;

    public string? OperationId { get; init; }

    /// <summary>Parameters of the path item and the operation.</summary>
    public EquatableArray<ApiParameter> Parameters { get; init; }

    public ApiRequestBody? RequestBody { get; init; }

    public EquatableArray<ApiResponse> Responses { get; init; }
}
