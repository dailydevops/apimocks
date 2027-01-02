namespace NetEvolve.ApiMocks;

using System.Linq;

/// <summary>One definition, independent of its OpenAPI version and format.</summary>
internal sealed record ApiDefinition
{
    /// <summary>File name of the definition.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Path of the first server without trailing slash, empty for the root.</summary>
    public string BasePath { get; init; } = string.Empty;

    public EquatableArray<ApiOperation> Operations { get; init; }

    /// <summary>Schemas of <c>components</c>, referenced by <see cref="ApiSchema.Reference"/>.</summary>
    public EquatableArray<ApiNamedSchema> Schemas { get; init; }

    public EquatableArray<ApiDiagnostic> Diagnostics { get; init; }

    /// <summary>Keywords like <c>'minimum'</c> which only examples are checked against, comma separated.</summary>
    public string UncheckedConstraints { get; init; } = string.Empty;

    /// <summary>A definition with errors must not be used for code generation.</summary>
    public bool HasErrors => Diagnostics.Any(static diagnostic => ApiDiagnostic.IsError(diagnostic.Id));
}
