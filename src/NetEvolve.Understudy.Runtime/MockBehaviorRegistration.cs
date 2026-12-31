namespace NetEvolve.Understudy.Runtime;

using System.Collections.Generic;

/// <summary>A registered behavior, created by the generated code.</summary>
/// <param name="Behavior">The rules.</param>
/// <param name="Definitions">Names of the definitions it applies to, <see langword="null"/> for all.</param>
public sealed record MockBehaviorRegistration(IMockBehavior Behavior, IReadOnlyList<string>? Definitions = null);
