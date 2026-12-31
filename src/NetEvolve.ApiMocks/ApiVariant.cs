namespace NetEvolve.ApiMocks;

/// <summary>One entry of a discriminator.</summary>
/// <param name="Value">Value of the discriminator.</param>
/// <param name="Component">Name of a schema in <see cref="ApiDefinition.Schemas"/>.</param>
internal sealed record ApiVariant(string Value, string Component);
