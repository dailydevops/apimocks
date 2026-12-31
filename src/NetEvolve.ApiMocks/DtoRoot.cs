namespace NetEvolve.ApiMocks;

using System;

/// <summary>A schema used by a definition, with its public <c>Read{Name}</c> and <c>Write{Name}</c> methods.</summary>
/// <param name="Name">Suffix of both methods.</param>
/// <param name="Type">Fully qualified C# type, including <c>?</c>.</param>
internal sealed record DtoRoot(string Name, string Type);
