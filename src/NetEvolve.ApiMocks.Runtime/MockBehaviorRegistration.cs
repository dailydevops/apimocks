namespace NetEvolve.ApiMocks.Runtime;

using System.Collections.Generic;

/// <summary>The rules of a behavior, created and configured by the generated code.</summary>
/// <param name="Rules">The configured rules.</param>
/// <param name="Definitions">Names of the definitions they apply to, <see langword="null"/> for all.</param>
public sealed record MockBehaviorRegistration(MockBehaviorBuilder Rules, IReadOnlyList<string>? Definitions = null);
