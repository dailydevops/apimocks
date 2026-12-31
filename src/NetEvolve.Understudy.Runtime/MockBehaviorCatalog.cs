namespace NetEvolve.Understudy.Runtime;

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;

/// <summary>The checks of all behaviors per operation, set up once at startup and read only afterwards.</summary>
internal sealed class MockBehaviorCatalog
{
    private readonly FrozenDictionary<string, Func<HttpContext, MockReply?>[]> _checks;

    /// <summary>Binds every rule to the parameters it concerns.</summary>
    /// <param name="behaviors">Behaviors in the order in which they are tried.</param>
    /// <param name="operations">All operations of the project, also those this instance does not serve.</param>
    /// <exception cref="InvalidOperationException">A rule would never have an effect.</exception>
    public MockBehaviorCatalog(IEnumerable<MockBehaviorRegistration> behaviors, IEnumerable<MockOperation> operations)
    {
        var described = operations.Where(operation => operation.Name is not null).ToArray();
        var checks = new Dictionary<string, List<Func<HttpContext, MockReply?>>>(StringComparer.Ordinal);

        foreach (var (behavior, definitions) in behaviors)
        {
            var name = behavior.GetType().Name;
            var builder = new MockBehaviorBuilder(name);
            behavior.Configure(builder);

            if (builder.Rules.Count == 0)
            {
                throw new InvalidOperationException($"Behavior '{name}' has no rule.");
            }

            for (var index = 0; index < builder.Rules.Count; index++)
            {
                var rule = builder.Rules[index];

                if (!rule.HasRejections)
                {
                    throw new InvalidOperationException($"Behavior '{name}': rule {index + 1} has no RejectWhen.");
                }

                if (!Bind(rule, definitions, described, checks))
                {
                    throw new InvalidOperationException(
                        $"Behavior '{name}': rule {index + 1} matches no parameter of any operation it applies to."
                    );
                }
            }
        }

        _checks = checks.ToFrozenDictionary(entry => entry.Key, entry => entry.Value.ToArray(), StringComparer.Ordinal);
    }

    /// <summary>The answer of the first behavior which rejects the request.</summary>
    public MockReply? Check(string operation, HttpContext context)
    {
        if (_checks.TryGetValue(operation, out var checks))
        {
            foreach (var check in checks)
            {
                if (check(context) is { } reply)
                {
                    return reply;
                }
            }
        }

        return null;
    }

    private static bool Bind(
        IMockParameterRule rule,
        IReadOnlyList<string>? definitions,
        MockOperation[] operations,
        Dictionary<string, List<Func<HttpContext, MockReply?>>> checks
    )
    {
        var bound = false;

        foreach (var operation in operations)
        {
            // "Definition.Operation", neither part contains a dot.
            var key = operation.Name!;
            var dot = key.IndexOf('.', StringComparison.Ordinal);

            if (definitions?.Contains(key[..dot], StringComparer.Ordinal) == false)
            {
                continue;
            }

            foreach (var parameter in operation.Parameters)
            {
                var concerned = new MockBehaviorParameter(
                    key[(dot + 1)..],
                    operation.Method,
                    operation.Path,
                    parameter.Name,
                    parameter.Location
                );

                if (rule.Bind(concerned, parameter) is not { } check)
                {
                    continue;
                }

                if (!checks.TryGetValue(key, out var list))
                {
                    checks.Add(key, list = []);
                }

                list.Add(check);
                bound = true;
            }
        }

        return bound;
    }
}
