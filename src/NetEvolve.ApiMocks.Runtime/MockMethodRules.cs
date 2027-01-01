namespace NetEvolve.ApiMocks.Runtime;

using System;

/// <summary>Adds rules for the operations with one HTTP method.</summary>
public sealed class MockMethodRules
{
    private readonly MockBehaviorBuilder _mock;
    private readonly string _method;

    internal MockMethodRules(MockBehaviorBuilder mock, string method) => (_mock, _method) = (mock, method);

    /// <inheritdoc cref="MockBehaviorBuilder.Parameters{T}"/>
    public MockParameterRule<T> Parameters<T>(Func<MockBehaviorParameter, bool> filter)
        where T : IParsable<T>
    {
        ArgumentNullException.ThrowIfNull(filter);

        return _mock.Parameters<T>(parameter => parameter.Method == _method && filter(parameter));
    }

    /// <inheritdoc cref="MockBehaviorBuilder.Members{T}"/>
    public MockMemberRule<T> Members<T>(Func<MockBehaviorMember, bool> filter)
        where T : IParsable<T>
    {
        ArgumentNullException.ThrowIfNull(filter);

        return _mock.Members<T>(member => member.Method == _method && filter(member));
    }

    /// <inheritdoc cref="MockBehaviorBuilder.Body{T}"/>
    public MockBodyRule<T> Body<T>()
        where T : class, IMockBody<T> => _mock.Body<T>(operation => operation.Method == _method);
}
