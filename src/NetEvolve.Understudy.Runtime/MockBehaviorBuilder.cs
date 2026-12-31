namespace NetEvolve.Understudy.Runtime;

using System;
using System.Collections.Generic;

/// <summary>A path, query or header parameter a behavior can concern.</summary>
/// <param name="Operation">Name of the operation, as in the scenario builder.</param>
/// <param name="Method">HTTP method of the operation in upper case, such as <c>GET</c>.</param>
/// <param name="Path">Path of the operation including the base path, such as <c>/v1/orders/{id}</c>.</param>
/// <param name="Name">Name as written in the definition.</param>
/// <param name="Location">Part of the request.</param>
public sealed record MockBehaviorParameter(
    string Operation,
    string Method,
    string Path,
    string Name,
    MockParameterLocation Location
);

/// <summary>The rules of one behavior.</summary>
public sealed class MockBehaviorBuilder
{
    private readonly string _behavior;

    internal MockBehaviorBuilder(string behavior) => _behavior = behavior;

    internal List<IMockParameterRule> Rules { get; } = [];

    /// <summary>Rules for operations with GET only.</summary>
    public MockMethodRules Get => new(this, "GET");

    /// <summary>Rules for operations with POST only.</summary>
    public MockMethodRules Post => new(this, "POST");

    /// <summary>Rules for operations with PUT only.</summary>
    public MockMethodRules Put => new(this, "PUT");

    /// <summary>Rules for operations with PATCH only.</summary>
    public MockMethodRules Patch => new(this, "PATCH");

    /// <summary>Rules for operations with DELETE only.</summary>
    public MockMethodRules Delete => new(this, "DELETE");

    /// <summary>A rule for the values of all matching parameters, for lists of every item.</summary>
    /// <typeparam name="T">
    /// Type of the values: <see cref="long"/> (all integers), <see cref="int"/> (32-bit integers), <see cref="double"/>
    /// (numbers and integers), <see cref="bool"/>, <see cref="Guid"/>, <see cref="DateOnly"/>,
    /// <see cref="DateTimeOffset"/> or <see cref="string"/> (text without one of these formats).
    /// </typeparam>
    /// <param name="filter">Which parameters of this type the rule concerns. Called once at startup.</param>
    /// <returns>The rule, without effect until <c>RejectWhen</c> is called.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> is not supported.</exception>
    public MockParameterRule<T> Parameters<T>(Func<MockBehaviorParameter, bool> filter)
        where T : IParsable<T>
    {
        ArgumentNullException.ThrowIfNull(filter);

        MockValueKind[] kinds =
            typeof(T) == typeof(long) ? [MockValueKind.WholeNumber, MockValueKind.SmallWholeNumber]
            : typeof(T) == typeof(int) ? [MockValueKind.SmallWholeNumber]
            : typeof(T) == typeof(double)
                ? [MockValueKind.Number, MockValueKind.WholeNumber, MockValueKind.SmallWholeNumber]
            : typeof(T) == typeof(bool) ? [MockValueKind.Boolean]
            : typeof(T) == typeof(Guid) ? [MockValueKind.Uuid]
            : typeof(T) == typeof(DateOnly) ? [MockValueKind.Date]
            : typeof(T) == typeof(DateTimeOffset) ? [MockValueKind.DateTime]
            : typeof(T) == typeof(string) ? [MockValueKind.Text]
            : throw new InvalidOperationException(
                $"Behavior '{_behavior}': parameters of type {typeof(T).Name} are not supported."
            );

        var rule = new MockParameterRule<T>(kinds, filter);
        Rules.Add(rule);

        return rule;
    }
}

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
}
