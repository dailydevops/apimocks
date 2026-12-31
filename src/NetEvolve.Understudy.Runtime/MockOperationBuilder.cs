namespace NetEvolve.Understudy.Runtime;

using System;
using System.Linq;
using System.Text;

/// <summary>
/// What a scenario does with one operation. The generated subclasses add one method per response of the definition.
/// </summary>
public abstract class MockOperationBuilder
{
    internal MockReply? Reply { get; private set; }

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
    public void RespondRaw(int status, string? contentType, ReadOnlyMemory<byte> body)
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
        Reply = new(status, contentType, body.ToArray());
    }

    private static bool IsForbidden(char c) => c is (< ' ' and not '\t') or > '~';
}

internal sealed record MockReply(int Status, string? ContentType, ReadOnlyMemory<byte> Body);
