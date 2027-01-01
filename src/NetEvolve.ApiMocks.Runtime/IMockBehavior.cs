namespace NetEvolve.ApiMocks.Runtime;

/// <summary>
/// Rules which apply to all operations, whatever scenario is active. A class which implements only this interface
/// applies to all definitions. Rules for single definitions implement the generated <c>I{Name}Behavior</c>.
/// </summary>
public interface IMockBehavior
{
    /// <summary>Adds the rules. Called once at startup.</summary>
    /// <param name="mock">Takes the rules.</param>
    void Configure(MockBehaviorBuilder mock);
}
