namespace NetEvolve.Understudy.Runtime;

using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

/// <summary>Writes the fixed responses of generated handlers.</summary>
public static class MockResponse
{
    /// <summary>Sends status, content type and body.</summary>
    /// <param name="context">Current request.</param>
    /// <param name="status">Status code.</param>
    /// <param name="contentType">Value of <c>Content-Type</c>, <see langword="null"/> for a response without body.</param>
    /// <param name="body">Body, ignored without <paramref name="contentType"/>.</param>
    /// <returns>Completes once the body is written.</returns>
    public static Task WriteAsync(HttpContext context, int status, string? contentType, ReadOnlyMemory<byte> body)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Response.StatusCode = status;

        if (contentType is null)
        {
            return Task.CompletedTask;
        }

        context.Response.ContentType = contentType;
        context.Response.ContentLength = body.Length;

        return context.Response.Body.WriteAsync(body, context.RequestAborted).AsTask();
    }
}
