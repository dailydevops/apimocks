namespace NetEvolve.Understudy;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

/// <summary>One mocked route of a definition.</summary>
/// <param name="Method">Upper case HTTP method.</param>
/// <param name="Path">Route pattern including the base path.</param>
/// <param name="Pointer">JSON pointer to the operation.</param>
internal sealed record ApiRoute(string Method, string Path, string Pointer);

/// <summary>Finds routes which answer the same request, as ASP.NET Core matches them.</summary>
internal static class RouteConflicts
{
    private static readonly Regex _parameter = new(@"\{[^{}]*\}", RegexOptions.CultureInvariant);

    /// <summary>For each route the first earlier one of another definition on the same port which overlaps it.</summary>
    public static IEnumerable<(int Definition, ApiRoute Route, int Other, ApiRoute OtherRoute)> Find(
        IEnumerable<(int Definition, int Port, ApiRoute Route)> routes
    )
    {
        // Without optional and catch-all parameters, only paths with equally many segments overlap.
        var seen = new Dictionary<(int, string, int), List<(int Definition, ApiRoute Route, string[] Segments)>>();

        foreach (var (definition, port, route) in routes)
        {
            var segments = Segments(route.Path);
            var key = (port, route.Method, segments.Length);

            if (!seen.TryGetValue(key, out var candidates))
            {
                seen.Add(key, candidates = []);
            }

            var (otherDefinition, otherRoute, _) = candidates.Find(candidate =>
                candidate.Definition != definition && candidate.Segments.Zip(segments, Overlap).All(static x => x)
            );

            if (otherRoute is not null)
            {
                yield return (definition, route, otherDefinition, otherRoute);
            }

            candidates.Add((definition, route, segments));
        }
    }

    // Routing ignores a trailing slash.
    public static string[] Segments(string path) => path.Split(['/'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Whether routing cannot choose between two paths of equally many segments: they overlap, and every segment has
    /// the same precedence, a literal before one mixed with parameters before a single parameter.
    /// </summary>
    public static bool Ambiguous(string[] first, string[] second) =>
        first
            .Zip(second, static (left, right) => Precedence(left) == Precedence(right) && Overlap(left, right))
            .All(static x => x);

    private static int Precedence(string segment)
    {
        var literals = _parameter.Split(segment);

        return literals.Length == 1 ? 1
            : literals.Length == 2 && literals[0].Length == 0 && literals[1].Length == 0 ? 3
            : 2;
    }

    private static bool Overlap(string first, string second)
    {
        var left = _parameter.Split(first);
        var right = _parameter.Split(second);

        if (left.Length == 1)
        {
            return right.Length == 1 ? first.Equals(second, StringComparison.OrdinalIgnoreCase) : Matches(right, first);
        }

        if (right.Length == 1)
        {
            return Matches(left, second);
        }

        // Both have parameters, which can absorb the inner literals of the other side: only the ends have to agree.
        var prefix = Math.Min(left[0].Length, right[0].Length);
        var end = left[left.Length - 1];
        var otherEnd = right[right.Length - 1];
        var suffix = Math.Min(end.Length, otherEnd.Length);

        return string.Compare(left[0], 0, right[0], 0, prefix, StringComparison.OrdinalIgnoreCase) == 0
            && string.Compare(
                end,
                end.Length - suffix,
                otherEnd,
                otherEnd.Length - suffix,
                suffix,
                StringComparison.OrdinalIgnoreCase
            ) == 0;
    }

    /// <summary>Whether the literal segment fits the literals around the parameters, none of which is empty.</summary>
    /// <remarks>Linear, so that no definition can stall the compiler with a backtracking pattern.</remarks>
    private static bool Matches(string[] literals, string segment)
    {
        var first = literals[0];
        var last = literals[literals.Length - 1];

        if (
            !segment.StartsWith(first, StringComparison.OrdinalIgnoreCase)
            || !segment.EndsWith(last, StringComparison.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        var position = first.Length;

        // Each inner literal at its first occurrence leaves the most room for the following ones.
        for (var index = 1; index < literals.Length - 1; index++)
        {
            var found =
                position < segment.Length
                    ? segment.IndexOf(literals[index], position + 1, StringComparison.OrdinalIgnoreCase)
                    : -1;

            if (found < 0)
            {
                return false;
            }

            position = found + literals[index].Length;
        }

        return position < segment.Length - last.Length;
    }
}
