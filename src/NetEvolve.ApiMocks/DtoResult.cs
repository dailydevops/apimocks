namespace NetEvolve.ApiMocks;

using System.Collections.Generic;

/// <summary>Generated code of one definition.</summary>
/// <param name="Source">Namespace with the DTOs and the static class <c>Json</c>.</param>
/// <param name="Roots">
/// Bodies by index in <see cref="ApiDefinition.Operations"/> and <c>Request</c> or the response status; the first
/// JSON media type wins.
/// </param>
/// <param name="Operations">
/// Unique name of each operation in <see cref="ApiDefinition.Operations"/>, also usable as member of the scenario
/// builder.
/// </param>
/// <param name="Diagnostics">Schemas which only got a <c>JsonElement</c> or lost a restriction.</param>
internal sealed record DtoResult(
    string Source,
    IReadOnlyDictionary<(int Operation, string Part), DtoRoot> Roots,
    IReadOnlyList<string> Operations,
    IReadOnlyList<ApiDiagnostic> Diagnostics
);
