namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Linq;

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
