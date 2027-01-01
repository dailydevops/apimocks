namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>The rules of one behavior. The generated <c>{Name}BehaviorBuilder</c> of a definition adds its operations.</summary>
public class MockBehaviorBuilder
{
    /// <summary>Creates the builder. Called by the generated code.</summary>
    /// <param name="behavior">Name of the behavior, for error messages.</param>
    public MockBehaviorBuilder(string behavior)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(behavior);

        Behavior = behavior;
    }

    internal string Behavior { get; }

    internal List<IMockBehaviorRule> Rules { get; } = [];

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

    /// <summary>Rules for operations with HEAD only.</summary>
    public MockMethodRules Head => new(this, "HEAD");

    /// <summary>Rules for operations with OPTIONS only.</summary>
    public MockMethodRules Options => new(this, "OPTIONS");

    /// <summary>Rules for operations with TRACE only.</summary>
    public MockMethodRules Trace => new(this, "TRACE");

    /// <summary>Rules for operations with QUERY only.</summary>
    public MockMethodRules Query => new(this, "QUERY");

    /// <summary>Rules for operations with another method only, such as LINK.</summary>
    /// <param name="name">Name of the method, in any case.</param>
    /// <returns>The rules of this method.</returns>
    /// <exception cref="InvalidOperationException">The name is no HTTP method.</exception>
    public MockMethodRules Method(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        // The characters of an HTTP token.
        if (
            name.Length == 0
            || !name.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal))
        )
        {
            throw new InvalidOperationException($"Behavior '{Behavior}': '{name}' is no HTTP method.");
        }

        return new(this, name.ToUpperInvariant());
    }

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

        var rule = new MockParameterRule<T>(Kinds<T>("parameters"), filter);
        Rules.Add(rule);

        return rule;
    }

    /// <summary>A rule for values in all JSON request bodies, also in nested objects and lists.</summary>
    /// <typeparam name="T">Type of the values, as in <see cref="Parameters{T}"/>.</typeparam>
    /// <param name="filter">Which members of this type the rule concerns. Called once at startup.</param>
    /// <returns>The rule, without effect until <c>RejectWhen</c> is called.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> is not supported.</exception>
    public MockMemberRule<T> Members<T>(Func<MockBehaviorMember, bool> filter)
        where T : IParsable<T>
    {
        ArgumentNullException.ThrowIfNull(filter);

        var rule = new MockMemberRule<T>(Kinds<T>("members"), filter);
        Rules.Add(rule);

        return rule;
    }

    /// <summary>A rule for the JSON request body of every operation whose body has this schema.</summary>
    /// <typeparam name="T">Generated type of the schema.</typeparam>
    /// <param name="filter">Which of these operations the rule concerns, all without. Called once at startup.</param>
    /// <returns>The rule, without effect until <c>RejectWhen</c> is called.</returns>
    public MockBodyRule<T> Body<T>(Func<MockBehaviorOperation, bool>? filter = null)
        where T : class, IMockBody<T>
    {
        var rule = new MockBodyRule<T>(filter ?? (static _ => true));
        Rules.Add(rule);

        return rule;
    }

    private MockValueKind[] Kinds<T>(string what) =>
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
            $"Behavior '{Behavior}': {what} of type {typeof(T).Name} are not supported."
        );
}
