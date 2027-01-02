namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;

/// <summary>
/// Routing only allows a catch-all at the end of a route. Operations with <see cref="MockOperation.MultiSegmentParameter"/>
/// in front of other segments therefore share one catch-all route per method and prefix, which picks the operation by
/// the segments behind the parameter. Routes of single segments keep their precedence over it.
/// </summary>
internal static class MockSegmentRoutes
{
    private sealed record Target(MockOperation Operation, string[] Segments, int Index)
    {
        public int Behind => Segments.Length - Index - 1;
    }

    /// <summary>The routes to map for the operations.</summary>
    public static IEnumerable<(string Method, string Path, RequestDelegate Handler)> Of(
        IEnumerable<MockOperation> operations
    )
    {
        var groups = new Dictionary<(string Method, string Prefix), List<Target>>();

        foreach (var operation in operations)
        {
            var segments = Split(operation.Path);
            var index = operation.MultiSegmentParameter is { } name ? Array.IndexOf(segments, "{" + name + "}") : -1;

            if (index < 0)
            {
                yield return (operation.Method, operation.Path, operation.Handler);
                continue;
            }

            // The names of the parameters in front differ between operations, the routes must not.
            var prefix = string.Join('/', segments.Take(index).Select(x => IsParameter(x) ? "{}" : x));
            var key = (operation.Method.ToUpperInvariant(), prefix.ToUpperInvariant());

            if (!groups.TryGetValue(key, out var targets))
            {
                groups.Add(key, targets = []);
            }

            targets.Add(new(operation, segments, index));
        }

        foreach (var group in groups)
        {
            // The longest match wins, of equally long ones the one with more literals.
            var targets = group
                .Value.OrderByDescending(x => x.Behind)
                .ThenByDescending(x => x.Segments.Skip(x.Index + 1).Count(s => !IsParameter(s)))
                .ToArray();
            var first = targets[0];
            var path = "/" + string.Join('/', first.Segments.Take(first.Index).Append("{**apimocksRest:required}"));

            yield return (first.Operation.Method, path, context => DispatchAsync(context, targets));
        }
    }

    private static System.Threading.Tasks.Task DispatchAsync(HttpContext context, Target[] targets)
    {
        var path = Split(context.Request.Path.Value ?? "");

        foreach (var target in targets)
        {
            if (path.Length >= target.Segments.Length && Matches(target, path))
            {
                Assign(context, target, path);

                return target.Operation.Handler(context);
            }
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.Headers[MockApplicationBuilderExtensions.ErrorHeader] = "route-not-found";

        return System.Threading.Tasks.Task.CompletedTask;
    }

    // The segments in front are matched by routing already.
    private static bool Matches(Target target, string[] path)
    {
        var offset = path.Length - target.Segments.Length;

        for (var index = target.Index + 1; index < target.Segments.Length; index++)
        {
            var segment = target.Segments[index];

            if (!IsParameter(segment) && !segment.Equals(path[index + offset], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static void Assign(HttpContext context, Target target, string[] path)
    {
        var offset = path.Length - target.Segments.Length;
        var values = context.Request.RouteValues;
        values.Clear();

        for (var index = 0; index < target.Segments.Length; index++)
        {
            var segment = target.Segments[index];

            if (IsParameter(segment))
            {
                values[segment[1..^1]] =
                    index == target.Index
                        ? string.Join('/', path, index, offset + 1)
                        : path[index < target.Index ? index : index + offset];
            }
        }
    }

    // Routing ignores a trailing slash.
    private static string[] Split(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsParameter(string segment) =>
        segment.Length > 2 && segment[0] == '{' && segment.IndexOf('}', StringComparison.Ordinal) == segment.Length - 1;
}
