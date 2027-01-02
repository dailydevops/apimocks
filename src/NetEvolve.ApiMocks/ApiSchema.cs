namespace NetEvolve.ApiMocks;

using System;
using System.Linq;

/// <summary>Either a <see cref="Reference"/> or an inline schema. JSON values are kept as JSON text.</summary>
internal sealed record ApiSchema
{
    /// <summary>Name of a schema in <see cref="ApiDefinition.Schemas"/>.</summary>
    public string? Reference { get; init; }

    public ApiType Type { get; init; }

    /// <summary>
    /// The accepted types where there are several, <see cref="Type"/> is <see cref="ApiType.Any"/> then. Only checked
    /// against examples. The reader also turns a <c>oneOf</c> of simple types of 3.0 into them.
    /// </summary>
    public EquatableArray<ApiType> Types { get; init; }

    public bool Nullable { get; init; }

    public string? Format { get; init; }

    public EquatableArray<ApiNamedSchema> Properties { get; init; }

    public EquatableArray<string> Required { get; init; }

    public ApiSchema? Items { get; init; }

    public EquatableArray<ApiSchema> AllOf { get; init; }

    /// <summary>
    /// <c>oneOf</c> or <c>anyOf</c>; after <see cref="SchemaComposer"/> only of a union without C# type.
    /// </summary>
    public EquatableArray<ApiSchema> OneOf { get; init; }

    /// <summary>Whether the JSON types of <see cref="OneOf"/> differ, so that it becomes a union type.</summary>
    public bool IsChoice { get; init; }

    /// <summary>Whether <see cref="OneOf"/> holds only <c>anyOf</c>.</summary>
    public bool IsAnyOf { get; init; }

    /// <summary>Property which names the variant of a union.</summary>
    public string? Discriminator { get; init; }

    /// <summary><c>mapping</c> of the discriminator.</summary>
    public EquatableArray<ApiVariant> Mapping { get; init; }

    /// <summary>Values of the discriminator and their schemas, only of a union with C# type.</summary>
    public EquatableArray<ApiVariant> Variants { get; init; }

    /// <summary>Schema of additional properties, <see langword="null"/> if not restricted to one.</summary>
    public ApiSchema? AdditionalProperties { get; init; }

    public bool AdditionalPropertiesAllowed { get; init; } = true;

    public EquatableArray<string> Enum { get; init; }

    public string? Default { get; init; }

    public string? Example { get; init; }

    /// <summary>The further <c>examples</c> of 3.1, which are only checked.</summary>
    public EquatableArray<string> OtherExamples { get; init; }

    public string? Minimum { get; init; }

    public string? ExclusiveMinimum { get; init; }

    public string? Maximum { get; init; }

    public string? ExclusiveMaximum { get; init; }

    public int? MinLength { get; init; }

    public int? MaxLength { get; init; }

    public int? MinItems { get; init; }

    public string? Pattern { get; init; }

    public bool ReadOnly { get; init; }

    public bool WriteOnly { get; init; }
}
