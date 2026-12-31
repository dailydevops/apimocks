namespace NetEvolve.Understudy.Runtime;

/// <summary>
/// Rules which apply to all operations, whatever scenario is active. A class which implements only this interface
/// applies to all definitions; one which implements <c>I{Name}Behavior</c> of definitions applies to those only.
/// </summary>
public interface IMockBehavior
{
    /// <summary>Adds the rules. Called once at startup.</summary>
    /// <param name="mock">Takes the rules.</param>
    void Configure(MockBehaviorBuilder mock);
}
