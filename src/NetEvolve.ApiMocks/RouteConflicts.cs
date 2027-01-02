namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

/// <summary>Finds routes which answer the same request, as ASP.NET Core matches them.</summary>
internal static class RouteConflicts
{
    private static readonly Regex _parameter = new(@"\{[^{}]*\}", RegexOptions.CultureInvariant);

    /// <summary>For each route the first earlier one of another definition on the same port which overlaps it.</summary>
    public static IEnumerable<(int Definition, ApiRoute Route, int Other, ApiRoute OtherRoute)> Find(
        IEnumerable<(int Definition, int Port, ApiRoute Route)> routes
    )
    {
        var seen =
            new Dictionary<(int, string), List<(int Definition, ApiRoute Route, string[] Segments, int Multi)>>();

        foreach (var (definition, port, route) in routes)
        {
            var segments = Segments(route.Path);
            var multi = route.MultiSegment is { } name ? Array.IndexOf(segments, "{" + name + "}") : -1;
            var key = (port, route.Method);

            if (!seen.TryGetValue(key, out var candidates))
            {
                seen.Add(key, candidates = []);
            }

            var (otherDefinition, otherRoute, _, _) = candidates.Find(candidate =>
                candidate.Definition != definition && Overlap(candidate.Segments, candidate.Multi, segments, multi)
            );

            if (otherRoute is not null)
            {
                yield return (definition, route, otherDefinition, otherRoute);
            }

            candidates.Add((definition, route, segments, multi));
        }
    }

    // Without catch-all parameters, only paths with equally many segments overlap. A parameter with several segments
    // leaves the segments in front of it and behind it to compare.
    private static bool Overlap(string[] first, int firstMulti, string[] second, int secondMulti)
    {
        if (firstMulti < 0 && secondMulti < 0)
        {
            return first.Length == second.Length && All(first, second, Overlap);
        }

        if ((firstMulti < 0 && first.Length < second.Length) || (secondMulti < 0 && second.Length < first.Length))
        {
            return false;
        }

        var front = Math.Min(firstMulti < 0 ? int.MaxValue : firstMulti, secondMulti < 0 ? int.MaxValue : secondMulti);
        var back = Math.Min(
            firstMulti < 0 ? int.MaxValue : first.Length - firstMulti - 1,
            secondMulti < 0 ? int.MaxValue : second.Length - secondMulti - 1
        );

        for (var index = 0; index < front; index++)
        {
            if (!Overlap(first[index], second[index]))
            {
                return false;
            }
        }

        for (var index = 1; index <= back; index++)
        {
            if (!Overlap(first[first.Length - index], second[second.Length - index]))
            {
                return false;
            }
        }

        return true;
    }

    // Routing ignores a trailing slash.
    public static string[] Segments(string path) => path.Split(['/'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Whether routing cannot choose between two paths of equally many segments: they overlap, and every segment has
    /// the same precedence, a literal before one mixed with parameters before a single parameter.
    /// </summary>
    public static bool Ambiguous(string[] first, string[] second) =>
        All(first, second, static (left, right) => Precedence(left) == Precedence(right) && Overlap(left, right));

    // A loop: this runs for every pair of routes, iterators would allocate for each of them.
    private static bool All(string[] first, string[] second, Func<string, string, bool> matches)
    {
        for (var index = 0; index < first.Length; index++)
        {
            if (!matches(first[index], second[index]))
            {
                return false;
            }
        }

        return true;
    }

    // Literals and single parameters are nearly all segments of a definition, they need no split.
    private static bool IsLiteral(string segment) => segment.IndexOf('{') < 0;

    private static bool IsParameter(string segment) =>
        segment.Length > 2
        && segment[0] == '{'
        && segment.IndexOf('}') == segment.Length - 1
        && segment.LastIndexOf('{') == 0;

    private static int Precedence(string segment)
    {
        if (IsLiteral(segment))
        {
            return 1;
        }

        if (IsParameter(segment))
        {
            return 3;
        }

        var literals = _parameter.Split(segment);

        return literals.Length == 2 && literals[0].Length == 0 && literals[1].Length == 0 ? 3 : 2;
    }

    private static bool Overlap(string first, string second)
    {
        if (IsParameter(first) || IsParameter(second))
        {
            return true;
        }

        if (IsLiteral(first) && IsLiteral(second))
        {
            return first.Equals(second, StringComparison.OrdinalIgnoreCase);
        }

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
