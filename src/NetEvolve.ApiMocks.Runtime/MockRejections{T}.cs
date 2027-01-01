namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.AspNetCore.Http;

/// <summary>The rejections of one rule, in the order written.</summary>
internal sealed class MockRejections<T>
{
    private readonly List<(Func<T, bool> Predicate, string? Reason, MockReply? Reply)> _entries = [];

    public bool Any => _entries.Count > 0;

    public void Add(Func<T, bool> predicate, string reason)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        _entries.Add((predicate, reason, null));
    }

    public void Add(Func<T, bool> predicate, int status, string? contentType, string body)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(body);

        _entries.Add((predicate, null, MockReply.Create(status, contentType, Encoding.UTF8.GetBytes(body))));
    }

    // The responses are built now: a reason never depends on what a client sent.
    public Func<T, MockReply?> Bind(string subject)
    {
        var rejections = _entries.ConvertAll(entry =>
            (
                entry.Predicate,
                Reply: entry.Reply
                    ?? new MockReply(
                        StatusCodes.Status400BadRequest,
                        "application/json",
                        MockRequest.ErrorBody($"{subject}: {entry.Reason}")
                    )
            )
        );

        return value =>
        {
            foreach (var (predicate, reply) in rejections)
            {
                if (predicate(value))
                {
                    return reply;
                }
            }

            return null;
        };
    }
}
