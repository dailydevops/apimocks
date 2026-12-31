namespace NetEvolve.Understudy.Runtime;

using System.Collections.Generic;

/// <summary>The mock of one definition, implemented by the generated class <c>{Name}Mock</c>.</summary>
public interface IUnderstudyMock
{
    /// <summary>All operations of the definition.</summary>
    static abstract IReadOnlyList<MockOperation> Operations { get; }

    /// <summary>All scenarios of the mock project.</summary>
    static abstract IEnumerable<MockScenario> CreateScenarios();

    /// <summary>All behaviors of the mock project.</summary>
    static virtual IEnumerable<MockBehaviorRegistration> CreateBehaviors() => [];

    /// <summary>All operations of all definitions of the project.</summary>
    static virtual IReadOnlyList<MockOperation> ProjectOperations => [];
}
