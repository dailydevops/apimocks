namespace NetEvolve.Understudy.Runtime;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

/// <summary>Writes the fixed responses of generated handlers.</summary>
public static class MockResponse
{
    private const string ScenarioHeader = "X-Mock-Scenario";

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

    /// <summary>
    /// Sends what the first active scenario configured for <paramref name="operation"/>, else the given response of the
    /// definition. An unknown scenario in the header <c>X-Mock-Scenario</c> is answered with 400 and the valid names.
    /// </summary>
    /// <param name="context">Current request.</param>
    /// <param name="operation">Key of the operation in the scenarios.</param>
    /// <param name="status">Status code of the definition.</param>
    /// <param name="contentType">Content type of the definition, <see langword="null"/> without body.</param>
    /// <param name="body">Body of the definition.</param>
    /// <returns>Completes once the body is written.</returns>
    public static Task WriteAsync(
        HttpContext context,
        string operation,
        int status,
        string? contentType,
        ReadOnlyMemory<byte> body
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(operation);

        if (context.Features.Get<MockScenarioCatalog>() is { } catalog)
        {
            if (!catalog.TrySelect(context.Request.Headers[ScenarioHeader], operation, out var reply))
            {
                return RejectScenarioAsync(context, catalog.Names);
            }

            if (reply is not null)
            {
                (status, contentType, body) = reply;
            }
        }

        return WriteAsync(context, status, contentType, body);
    }

    private static Task RejectScenarioAsync(HttpContext context, IReadOnlyList<string> names)
    {
        var body = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("error", "unknown scenario in " + ScenarioHeader);
            writer.WriteStartArray("scenarios");

            foreach (var name in names)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        context.Response.Headers[MockApplicationBuilderExtensions.ErrorHeader] = "unknown-scenario";

        return WriteAsync(context, StatusCodes.Status400BadRequest, "application/json", body.WrittenMemory);
    }
}
