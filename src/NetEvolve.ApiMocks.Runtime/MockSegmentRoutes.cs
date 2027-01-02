namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;

/// <summary>
/// Routing only allows a catch-all at the end of a route. Operations with <see cref="MockOperation.MultiSegmentParameter"/>
/// in front of other segments therefore share one catch-all route per prefix, which picks the operation by the method
/// and the segments behind the parameter. Routes of single segments keep their precedence over it.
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
        var groups = new Dictionary<string, List<Target>>(StringComparer.OrdinalIgnoreCase);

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

            if (!groups.TryGetValue(prefix, out var targets))
            {
                groups.Add(prefix, targets = []);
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

            RequestDelegate dispatch = context => DispatchAsync(context, targets);

            foreach (var method in targets.Select(x => x.Operation.Method).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                yield return (method, path, dispatch);
            }
        }
    }

    private static System.Threading.Tasks.Task DispatchAsync(HttpContext context, Target[] targets)
    {
        var path = Split(context.Request.Path.Value ?? "");

        var allowed = new List<string>();

        foreach (var target in targets)
        {
            if (path.Length < target.Segments.Length || !Matches(target, path))
            {
                continue;
            }

            if (HttpMethods.Equals(target.Operation.Method, context.Request.Method))
            {
                Assign(context, target, path);

                return target.Operation.Handler(context);
            }

            allowed.Add(target.Operation.Method);
        }

        // Routing answers this for routes of single segments, here only the dispatcher knows the paths.
        context.Response.StatusCode =
            allowed.Count > 0 ? StatusCodes.Status405MethodNotAllowed : StatusCodes.Status404NotFound;
        context.Response.Headers[MockApplicationBuilderExtensions.ErrorHeader] =
            allowed.Count > 0 ? "method-not-allowed" : "route-not-found";

        if (allowed.Count > 0)
        {
            context.Response.Headers.Allow = string.Join(", ", allowed.Distinct(StringComparer.OrdinalIgnoreCase));
        }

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
        // Values of mixed segments in front stay as routing read them.
        _ = values.Remove("apimocksRest");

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
