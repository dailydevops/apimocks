namespace NetEvolve.Understudy.Runtime;

using System;
using System.Collections.Generic;

/// <summary>A path, query or header parameter a behavior can concern.</summary>
/// <param name="Operation">Name of the operation, as in the scenario builder.</param>
/// <param name="Name">Name as written in the definition.</param>
/// <param name="Location">Part of the request.</param>
public sealed record MockBehaviorParameter(string Operation, string Name, MockParameterLocation Location);

/// <summary>The rules of one behavior.</summary>
public sealed class MockBehaviorBuilder
{
    private readonly string _behavior;

    internal MockBehaviorBuilder(string behavior) => _behavior = behavior;

    internal List<IMockParameterRule> Rules { get; } = [];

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
