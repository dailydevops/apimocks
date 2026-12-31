namespace NetEvolve.Understudy.Runtime;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.AspNetCore.Http;

/// <summary>
/// What a scenario does with one operation. The generated subclasses add one method per response of the definition.
/// </summary>
/// <remarks>
/// A builder restricted by <c>When</c> is a rule of its own. Restricted rules are tried in the order of their
/// creation, the first matching one wins; only if none matches does the unrestricted rule apply. A rule without
/// response and delay is ignored.
/// </remarks>
public abstract class MockOperationBuilder
{
    // Task.Delay accepts no longer time.
    private static readonly TimeSpan _maxDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly List<MockOperationBuilder> _restricted;
    private readonly Func<HttpContext, bool>? _predicate;
    private TimeSpan _delay;
    private MockReply? _reply;

    /// <summary>The unrestricted rule of an operation.</summary>
    protected MockOperationBuilder() => _restricted = [];

    /// <summary>A rule for the requests of <paramref name="source"/> which also match the predicate.</summary>
    /// <param name="source">Builder which is restricted.</param>
    /// <param name="predicate">Called for every request, possibly in parallel.</param>
    protected MockOperationBuilder(MockOperationBuilder source, Func<HttpContext, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(predicate);

        var outer = source._predicate;
        _predicate = outer is null ? predicate : context => outer(context) && predicate(context);
        _restricted = source._restricted;
        _restricted.Add(this);
    }

    /// <summary>The rules which have an effect, in the order in which they are tried.</summary>
    internal MockRule[] Rules() =>
        [
            .. _restricted
                .Append(this)
                .Where(rule => rule._reply is not null || rule._delay > TimeSpan.Zero)
                .Select(rule => new MockRule(rule._predicate, rule._delay, rule._reply)),
        ];

    /// <summary>Waits before the response. Without a response, the one of the definition is delayed.</summary>
    /// <param name="delay">Time to wait, ends early if the client aborts the request.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The time is negative or too long.</exception>
    public MockOperationBuilder Delay(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(delay, _maxDelay);

        _delay = delay;

        return this;
    }

    /// <summary>Responds with anything, also with what the definition does not allow.</summary>
    /// <param name="status">Status code from 200 to 599.</param>
    /// <param name="contentType">Value of <c>Content-Type</c>, <see langword="null"/> for a response without body.</param>
    /// <param name="body">Body, sent as UTF-8.</param>
    /// <exception cref="ArgumentException">The response cannot be sent.</exception>
    public void RespondRaw(int status, string? contentType, string body)
    {
        ArgumentNullException.ThrowIfNull(body);

        RespondRaw(status, contentType, Encoding.UTF8.GetBytes(body));
    }

    /// <inheritdoc cref="RespondRaw(int, string?, string)"/>
    public void RespondRaw(int status, string? contentType, ReadOnlyMemory<byte> body) =>
        _reply = MockReply.Create(status, contentType, body);
}

internal sealed record MockReply(int Status, string? ContentType, ReadOnlyMemory<byte> Body)
{
    /// <summary>A response which can be sent, with a copy of the body.</summary>
    /// <exception cref="ArgumentException">The response cannot be sent.</exception>
    public static MockReply Create(int status, string? contentType, ReadOnlyMemory<byte> body)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(status, 200);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(status, 599);

        // Kestrel would only fail once a request arrives.
        if (contentType is not null && (string.IsNullOrWhiteSpace(contentType) || contentType.Any(IsForbidden)))
        {
            throw new ArgumentException("Not a value of the header Content-Type.", nameof(contentType));
        }

        if (contentType is not null && status is 204 or 205 or 304)
        {
            throw new ArgumentException($"A response with status {status} has no body.", nameof(contentType));
        }

        if (contentType is null && !body.IsEmpty)
        {
            throw new ArgumentException("A body needs a content type.", nameof(contentType));
        }

        // A copy, so that a later change of the array does not change the response.
        return new(status, contentType, body.ToArray());
    }

    private static bool IsForbidden(char c) => c is (< ' ' and not '\t') or > '~';
}

internal sealed record MockRule(Func<HttpContext, bool>? Predicate, TimeSpan Delay, MockReply? Reply);
