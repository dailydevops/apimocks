namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;

/// <summary>A rule for the JSON request body of a schema.</summary>
/// <typeparam name="T">Generated type of the schema.</typeparam>
public sealed class MockBodyRule<T> : IMockBehaviorRule
    where T : class, IMockBody<T>
{
    private readonly Func<MockBehaviorOperation, bool> _filter;
    private readonly MockRejections<T> _rejections = new();

    internal MockBodyRule(Func<MockBehaviorOperation, bool> filter) => _filter = filter;

    bool IMockBehaviorRule.HasRejections => _rejections.Any;

    string IMockBehaviorRule.Target => $"request body {typeof(T).Name}";

    /// <summary>Rejects the request with 400 if the predicate is true for its body.</summary>
    /// <param name="predicate">Called for every request, possibly in parallel.</param>
    /// <param name="reason">Part of the response, name the member but not its value.</param>
    /// <returns>This rule.</returns>
    public MockBodyRule<T> RejectWhen(Func<T, bool> predicate, string reason)
    {
        _rejections.Add(predicate, reason);

        return this;
    }

    /// <summary>Like <see cref="RejectWhen(Func{T, bool}, string)"/> with a response of its own.</summary>
    /// <param name="predicate">Called for every request, possibly in parallel.</param>
    /// <param name="status">Status of the response.</param>
    /// <param name="contentType">Content type of the response.</param>
    /// <param name="body">Body of the response.</param>
    /// <returns>This rule.</returns>
    public MockBodyRule<T> RejectWhen(Func<T, bool> predicate, int status, string? contentType, string body)
    {
        _rejections.Add(predicate, status, contentType, body);

        return this;
    }

    IEnumerable<Func<HttpContext, MockReply?>> IMockBehaviorRule.Bind(string name, MockOperation operation)
    {
        var shortName = name[(name.IndexOf('.', StringComparison.Ordinal) + 1)..];

        if (
            !T.Operations.Contains(name, StringComparer.Ordinal)
            || !_filter(new(shortName, operation.Method, operation.Path))
        )
        {
            yield break;
        }

        var reject = _rejections.Bind("request body");

        // Read once per request, however many rules there are.
        yield return context =>
            MockRequest.JsonBody(context) is null
                ? null
                : reject(
                    MockRequest.ReadBody(context) as T
                        ?? MockRequest.Once<T>(context, static c => T.Read(MockRequest.JsonBody(c)!.Value))
                );
    }
}
