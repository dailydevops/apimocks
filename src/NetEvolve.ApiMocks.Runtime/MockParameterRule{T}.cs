namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;

/// <summary>What a behavior rejects. The first matching rejection answers the request.</summary>
/// <typeparam name="T">Type of the values.</typeparam>
public sealed class MockParameterRule<T> : IMockBehaviorRule
    where T : IParsable<T>
{
    private readonly MockValueKind[] _kinds;
    private readonly Func<MockBehaviorParameter, bool> _filter;
    private readonly MockRejections<T> _rejections = new();

    internal MockParameterRule(MockValueKind[] kinds, Func<MockBehaviorParameter, bool> filter) =>
        (_kinds, _filter) = (kinds, filter);

    bool IMockBehaviorRule.HasRejections => _rejections.Any;

    string IMockBehaviorRule.Target => "parameter";

    /// <summary>
    /// Answers with 400, the header <c>X-Mock-Error</c> and the parameter with <paramref name="reason"/>.
    /// </summary>
    /// <param name="predicate">Whether a value is rejected. Called for every request, possibly in parallel.</param>
    /// <param name="reason">Why, for the client.</param>
    /// <returns>This rule.</returns>
    public MockParameterRule<T> RejectWhen(Func<T, bool> predicate, string reason)
    {
        _rejections.Add(predicate, reason);

        return this;
    }

    /// <summary>Answers with the given response and the header <c>X-Mock-Error</c>.</summary>
    /// <param name="predicate">Whether a value is rejected. Called for every request, possibly in parallel.</param>
    /// <param name="status">Status code from 200 to 599.</param>
    /// <param name="contentType">Value of <c>Content-Type</c>, <see langword="null"/> for a response without body.</param>
    /// <param name="body">Body, sent as UTF-8.</param>
    /// <returns>This rule.</returns>
    /// <exception cref="ArgumentException">The response cannot be sent.</exception>
    public MockParameterRule<T> RejectWhen(Func<T, bool> predicate, int status, string? contentType, string body)
    {
        _rejections.Add(predicate, status, contentType, body);

        return this;
    }

    IEnumerable<Func<HttpContext, MockReply?>> IMockBehaviorRule.Bind(string name, MockOperation operation)
    {
        var shortName = name[(name.IndexOf('.', StringComparison.Ordinal) + 1)..];

        foreach (var parameter in operation.Parameters)
        {
            if (
                Array.IndexOf(_kinds, parameter.Kind) < 0
                || !_filter(new(shortName, operation.Method, operation.Path, parameter.Name, parameter.Location))
            )
            {
                continue;
            }

            var reject = _rejections.Bind($"{MockRequest.NameOf(parameter.Location)} parameter '{parameter.Name}'");

            yield return context =>
            {
                foreach (
                    var value in MockRequest.Values<T>(context, parameter.Location, parameter.Name, parameter.IsList)
                )
                {
                    if (reject(value) is { } reply)
                    {
                        return reply;
                    }
                }

                return null;
            };
        }
    }
}
