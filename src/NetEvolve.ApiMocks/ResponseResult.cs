namespace NetEvolve.ApiMocks;

using System.Collections.Generic;

/// <summary>Generated handlers of one definition.</summary>
/// <param name="Source">
/// Members of the class <c>Definition</c>: <c>Operations</c>, one method <c>Operation{index}</c> per mapped operation
/// with the index in <see cref="ApiDefinition.Operations"/>, the checked parameters and the response bodies.
/// </param>
/// <param name="Routes">The mocked operations.</param>
/// <param name="Scenarios">The scenario interface and builder of the definition.</param>
/// <param name="Diagnostics">Operations, media types and values which could not be generated as described.</param>
internal sealed record ResponseResult(
    string Source,
    string Scenarios,
    IReadOnlyList<ApiRoute> Routes,
    IReadOnlyList<ApiDiagnostic> Diagnostics
);
