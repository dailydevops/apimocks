namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

/// <summary>A rule for values in JSON request bodies, found by the name of their member.</summary>
/// <typeparam name="T">Type of the values.</typeparam>
public sealed class MockMemberRule<T> : IMockBehaviorRule
    where T : IParsable<T>
{
    // Written by the generator into MockOperation.BodyMembers.
    private const char Entry = '\u001e';
    private const char Segment = '\u001f';

    private readonly MockValueKind[] _kinds;
    private readonly Func<MockBehaviorMember, bool> _filter;
    private readonly MockRejections<T> _rejections = new();

    internal MockMemberRule(MockValueKind[] kinds, Func<MockBehaviorMember, bool> filter) =>
        (_kinds, _filter) = (kinds, filter);

    bool IMockBehaviorRule.HasRejections => _rejections.Any;

    string IMockBehaviorRule.Target => "body member";

    /// <summary>Rejects the request with 400 if the predicate is true for a value of a matching member.</summary>
    /// <param name="predicate">Called for every value, possibly in parallel.</param>
    /// <param name="reason">Part of the response together with the member, never with its value.</param>
    /// <returns>This rule.</returns>
    public MockMemberRule<T> RejectWhen(Func<T, bool> predicate, string reason)
    {
        _rejections.Add(predicate, reason);

        return this;
    }

    /// <summary>Like <see cref="RejectWhen(Func{T, bool}, string)"/> with a response of its own.</summary>
    /// <param name="predicate">Called for every value, possibly in parallel.</param>
    /// <param name="status">Status of the response.</param>
    /// <param name="contentType">Content type of the response.</param>
    /// <param name="body">Body of the response.</param>
    /// <returns>This rule.</returns>
    public MockMemberRule<T> RejectWhen(Func<T, bool> predicate, int status, string? contentType, string body)
    {
        _rejections.Add(predicate, status, contentType, body);

        return this;
    }

    IEnumerable<Func<HttpContext, MockReply?>> IMockBehaviorRule.Bind(string name, MockOperation operation)
    {
        if (operation.BodyMembers is not { Length: > 0 } members)
        {
            yield break;
        }

        var shortName = name[(name.IndexOf('.', StringComparison.Ordinal) + 1)..];

        foreach (var entry in members.Split(Entry))
        {
            var kind = (MockValueKind)(entry[0] - '0');
            var segments = entry[1..].Split(Segment);
            var path = string.Join('.', segments).Replace(".[]", "[]", StringComparison.Ordinal);
            var member = Array.FindLast(segments, static x => x != "[]") ?? string.Empty;

            if (
                Array.IndexOf(_kinds, kind) < 0
                || !_filter(new(shortName, operation.Method, operation.Path, member, path))
            )
            {
                continue;
            }

            var reject = _rejections.Bind($"body member '{path}'");

            yield return context =>
                MockRequest.Document(context) is { } document ? Check(document.RootElement, segments, 0, reject) : null;
        }
    }

    private static MockReply? Check(JsonElement element, string[] segments, int index, Func<T, MockReply?> reject)
    {
        if (index == segments.Length)
        {
            return TryRead(element, out var value) ? reject(value) : null;
        }

        if (segments[index] != "[]")
        {
            return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(segments[index], out var next)
                ? Check(next, segments, index + 1, reject)
                : null;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (Check(item, segments, index + 1, reject) is { } reply)
                {
                    return reply;
                }
            }
        }

        return null;
    }

    private static bool TryRead(JsonElement element, out T value)
    {
        value = default!;

        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Object or JsonValueKind.Array)
        {
            return false;
        }

        var text = element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText();

        // Most numbers are written as the type parses them, which needs no second text.
        if (T.TryParse(text, CultureInfo.InvariantCulture, out var direct))
        {
            value = direct;

            return true;
        }

        // A number may be written with an exponent, which the integer types do not parse.
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var number))
        {
            text = (number == decimal.Truncate(number) ? decimal.Truncate(number) : number).ToString(
                "0.############################",
                CultureInfo.InvariantCulture
            );
        }

        if (T.TryParse(text, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;

            return true;
        }

        return false;
    }
}
