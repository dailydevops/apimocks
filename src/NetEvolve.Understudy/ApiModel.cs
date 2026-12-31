namespace NetEvolve.Understudy;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

/// <summary>Immutable list with value equality, so that the incremental generator can cache the model.</summary>
internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IReadOnlyList<T>
{
    private readonly T[]? _items;

    public EquatableArray(IEnumerable<T> items) => _items = items.ToArray();

    private T[] Items => _items ?? Array.Empty<T>();

    public int Count => Items.Length;

    public T this[int index] => Items[index];

    public bool Equals(EquatableArray<T> other) => Items.SequenceEqual(other.Items);

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode() =>
        Items.Aggregate(17, static (hash, item) => unchecked((hash * 31) + (item?.GetHashCode() ?? 0)));

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => Items.GetEnumerator();
}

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

    /// <summary>A definition with errors must not be used for code generation.</summary>
    public bool HasErrors => Diagnostics.Any(static diagnostic => ApiDiagnostic.IsError(diagnostic.Id));
}

/// <summary>A gap or error found in a definition.</summary>
/// <param name="Id">One of the constants of this type.</param>
/// <param name="Pointer">JSON pointer into the definition, <c>#</c> for the whole document.</param>
/// <param name="Message">What is wrong or ignored.</param>
internal sealed record ApiDiagnostic(string Id, string Pointer, string Message)
{
    public const string Invalid = "UST0001";
    public const string ExternalReference = "UST0002";
    public const string Unsupported = "UST0003";
    public const string SecurityNotEvaluated = "UST0004";
    public const string UnsupportedVersion = "UST0005";
    public const string ReservedPath = "UST0009";
    public const string ContradictingExample = "UST0013";

    public static bool IsError(string id) => id is Invalid or ExternalReference or UnsupportedVersion or ReservedPath;
}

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

internal enum ApiParameterLocation
{
    Path,
    Query,
    Header,
    Cookie,
}

/// <summary>One parameter of an operation.</summary>
/// <param name="Name">Name as written in the definition.</param>
/// <param name="In">Part of the request.</param>
/// <param name="Required">Whether a request needs it.</param>
/// <param name="Schema">Schema of the value.</param>
/// <param name="IsDefaultStyle">Whether <c>style</c> and <c>explode</c> have the defaults of the location.</param>
/// <param name="Examples">Examples of the parameter, which are only checked.</param>
internal sealed record ApiParameter(
    string Name,
    ApiParameterLocation In,
    bool Required,
    ApiSchema? Schema,
    bool IsDefaultStyle = true,
    EquatableArray<string> Examples = default
);

internal sealed record ApiRequestBody(bool Required, EquatableArray<ApiContent> Content);

/// <summary>One response of an operation.</summary>
/// <param name="Status">Status code, range such as <c>2XX</c>, or <c>default</c>.</param>
/// <param name="Content">Media types, empty for a response without body.</param>
internal sealed record ApiResponse(string Status, EquatableArray<ApiContent> Content);

/// <summary>One media type of a request or response body.</summary>
/// <param name="ContentType">Media type as written in the definition.</param>
/// <param name="Schema">Schema of the body.</param>
/// <param name="Example">Example of the media type (first of several) as JSON text.</param>
/// <param name="OtherExamples">The further examples, which are only checked.</param>
internal sealed record ApiContent(
    string ContentType,
    ApiSchema? Schema,
    string? Example,
    EquatableArray<string> OtherExamples = default
);

internal enum ApiType
{
    Any,
    String,
    Integer,
    Number,
    Boolean,
    Array,
    Object,
}

internal sealed record ApiNamedSchema(string Name, ApiSchema Schema);

/// <summary>One entry of a discriminator.</summary>
/// <param name="Value">Value of the discriminator.</param>
/// <param name="Component">Name of a schema in <see cref="ApiDefinition.Schemas"/>.</param>
internal sealed record ApiVariant(string Value, string Component);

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
