namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

/// <summary>All scenarios of a mock, set up once at startup and read only afterwards.</summary>
internal sealed class MockScenarioCatalog
{
    // Bounds the work a header or setting can cause, the number of active scenarios is not limited otherwise.
    private const int MaxLength = 4096;
    private const int MaxNameLength = 100;

    private readonly FrozenDictionary<string, FrozenDictionary<string, MockRule[]>> _rules;
    private readonly string[] _instance;
    private readonly string[] _defaults;

    public MockScenarioCatalog(IEnumerable<MockScenario> scenarios, string? active)
    {
        var all = scenarios.ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var scenario in all)
        {
            if (!IsName(scenario.Name) || !names.Add(scenario.Name))
            {
                throw new InvalidOperationException($"Scenario '{scenario.Name}' has an invalid or duplicate name.");
            }
        }

        _rules = all.ToFrozenDictionary(scenario => scenario.Name, RulesOf, StringComparer.Ordinal);
        Names = [.. _rules.Keys.Order(StringComparer.Ordinal)];
        _defaults =
        [
            .. all.Where(scenario => scenario.IsDefault)
                .Select(scenario => scenario.Name)
                .Order(StringComparer.Ordinal),
        ];

        _instance = Split(active)
            ?? throw new InvalidOperationException(
                $"The active scenarios are longer than {MaxLength} characters in total."
            );

        if (Array.Find(_instance, name => !_rules.ContainsKey(name)) is { } unknown)
        {
            var shown = IsName(unknown) ? unknown : "(not a valid name)";

            throw new InvalidOperationException(
                $"Unknown scenario '{shown}', valid names: {string.Join(", ", Names)}."
            );
        }
    }

    /// <summary>Names of all scenarios in ordinal order.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>
    /// The first matching rule of the first active scenario which has one for <paramref name="operation"/>: those of
    /// the header, of the instance, then the default ones.
    /// </summary>
    /// <returns><see langword="false"/> if the header is too long or names an unknown scenario.</returns>
    // The header stays a struct: as a list it would be boxed for every request.
    public bool TrySelect(StringValues header, string operation, HttpContext context, out MockRule? rule)
    {
        rule = null;

        // No scenario is asked for: nothing to split, combine or search.
        if (header.Count == 0 && _instance.Length == 0 && _defaults.Length == 0)
        {
            return true;
        }

        if (Split(header.Count == 0 ? null : header.ToString()) is not { } requested)
        {
            return false;
        }

        if (!Array.TrueForAll(requested, _rules.ContainsKey))
        {
            return false;
        }

        // Each scenario once: a repeated name would run its predicates again.
        foreach (var name in requested.Concat(_instance).Concat(_defaults).Distinct(StringComparer.Ordinal))
        {
            if (_rules[name].TryGetValue(operation, out var rules))
            {
                rule = Array.Find(rules, candidate => candidate.Predicate?.Invoke(context) != false);

                if (rule is not null)
                {
                    break;
                }
            }
        }

        return true;
    }

    private static string[]? Split(string? names) =>
        names?.Length > MaxLength
            ? null
            : names?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    private static bool IsName(string name) =>
        name.Length is > 0 and <= MaxNameLength
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    private static FrozenDictionary<string, MockRule[]> RulesOf(MockScenario scenario)
    {
        var builders = new Dictionary<string, MockOperationBuilder>(StringComparer.Ordinal);
        scenario.Configure(builders);

        // A builder without rules leaves the operation to the next scenario.
        return builders
            .Select(entry => (entry.Key, Rules: entry.Value.Rules()))
            .Where(entry => entry.Rules.Length > 0)
            .ToFrozenDictionary(entry => entry.Key, entry => entry.Rules, StringComparer.Ordinal);
    }
}
