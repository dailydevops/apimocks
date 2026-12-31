namespace NetEvolve.Understudy.Runtime;

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.AspNetCore.Http;

/// <summary>What a behavior rejects. The first matching rejection answers the request.</summary>
/// <typeparam name="T">Type of the values.</typeparam>
public sealed class MockParameterRule<T> : IMockParameterRule
    where T : IParsable<T>
{
    private readonly MockValueKind[] _kinds;
    private readonly Func<MockBehaviorParameter, bool> _filter;
    private readonly List<(Func<T, bool> Predicate, string? Reason, MockReply? Reply)> _rejections = [];

    internal MockParameterRule(MockValueKind[] kinds, Func<MockBehaviorParameter, bool> filter) =>
        (_kinds, _filter) = (kinds, filter);

    bool IMockParameterRule.HasRejections => _rejections.Count > 0;

    /// <summary>
    /// Answers with 400, the header <c>X-Mock-Error</c> and the parameter with <paramref name="reason"/>.
    /// </summary>
    /// <param name="predicate">Whether a value is rejected. Called for every request, possibly in parallel.</param>
    /// <param name="reason">Why, for the client.</param>
    /// <returns>This rule.</returns>
    public MockParameterRule<T> RejectWhen(Func<T, bool> predicate, string reason)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        _rejections.Add((predicate, reason, null));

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
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(body);

        _rejections.Add((predicate, null, MockReply.Create(status, contentType, Encoding.UTF8.GetBytes(body))));

        return this;
    }

    Func<HttpContext, MockReply?>? IMockParameterRule.Bind(MockBehaviorParameter concerned, MockParameter parameter)
    {
        if (Array.IndexOf(_kinds, parameter.Kind) < 0 || !_filter(concerned))
        {
            return null;
        }

        var location = MockRequest.NameOf(parameter.Location);
        // The responses are built now: a reason never depends on what a client sent.
        var rejections = _rejections.ConvertAll(rejection =>
            (
                rejection.Predicate,
                Reply: rejection.Reply
                    ?? new MockReply(
                        StatusCodes.Status400BadRequest,
                        "application/json",
                        MockRequest.ErrorBody($"{location} parameter '{parameter.Name}': {rejection.Reason}")
                    )
            )
        );

        return context =>
        {
            foreach (var value in MockRequest.Values<T>(context, parameter.Location, parameter.Name, parameter.IsList))
            {
                foreach (var (predicate, reply) in rejections)
                {
                    if (predicate(value))
                    {
                        return reply;
                    }
                }
            }

            return null;
        };
    }
}

internal interface IMockParameterRule
{
    bool HasRejections { get; }

    /// <summary>The check of one parameter, <see langword="null"/> if the rule does not concern it.</summary>
    Func<HttpContext, MockReply?>? Bind(MockBehaviorParameter concerned, MockParameter parameter);
}
