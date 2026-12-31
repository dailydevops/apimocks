namespace NetEvolve.Understudy.Runtime;

using System;

/// <summary>
/// Registers a class as named scenario. It implements the <c>I{Name}Scenario</c> interface of one or more
/// definitions and needs a parameterless constructor.
/// </summary>
/// <param name="name">
/// Name which selects the scenario, unique in the project: up to 100 letters, digits, <c>.</c>, <c>_</c> or <c>-</c>.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class MockScenarioAttribute(string name) : Attribute
{
    /// <summary>Name which selects the scenario.</summary>
    public string Name { get; } = name;

    /// <summary>Whether the scenario is always active, with the lowest priority.</summary>
    public bool Default { get; set; }
}
