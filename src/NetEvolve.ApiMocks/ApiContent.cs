namespace NetEvolve.ApiMocks;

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
