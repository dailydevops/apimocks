namespace NetEvolve.Understudy.Runtime;

using System;
using System.Collections.Generic;

/// <summary>A registered scenario, created by the generated code.</summary>
/// <param name="name">Name which selects the scenario.</param>
/// <param name="isDefault">Whether the scenario is always active.</param>
/// <param name="configure">Adds the configured builders, keyed by operation.</param>
public sealed class MockScenario(
    string name,
    bool isDefault,
    Action<IDictionary<string, MockOperationBuilder>> configure
)
{
    /// <summary>Name which selects the scenario.</summary>
    public string Name { get; } = name ?? throw new ArgumentNullException(nameof(name));

    /// <summary>Whether the scenario is always active.</summary>
    public bool IsDefault { get; } = isDefault;

    internal Action<IDictionary<string, MockOperationBuilder>> Configure { get; } =
        configure ?? throw new ArgumentNullException(nameof(configure));
}
