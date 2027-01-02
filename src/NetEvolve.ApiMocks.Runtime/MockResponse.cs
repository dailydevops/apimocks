namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

/// <summary>Writes the fixed responses of generated handlers.</summary>
public static class MockResponse
{
    private const string ScenarioHeader = "X-Mock-Scenario";

    /// <summary>
    /// Handles one operation: checks the request like <see cref="MockRequest.AcceptAsync"/> and, if it is accepted,
    /// answers it. Generated handlers only forward their constants, so that there is one state machine for all.
    /// </summary>
    /// <param name="context">Current request.</param>
    /// <param name="parameters">Parameters to check.</param>
    /// <param name="bodyRequired">Whether an empty body is rejected.</param>
    /// <param name="readJson">Reads a JSON body, <see langword="null"/> if the body is not checked.</param>
    /// <param name="operation">Key of the operation.</param>
    /// <param name="status">Status of the response of the definition.</param>
    /// <param name="contentType">Its content type, <see langword="null"/> without a body.</param>
    /// <param name="body">Its body.</param>
    /// <returns>A task which ends when the response is written.</returns>
    public static async Task HandleAsync(
        HttpContext context,
        MockParameter[] parameters,
        bool bodyRequired,
        Func<ReadOnlyMemory<byte>, object?>? readJson,
        string operation,
        int status,
        string? contentType,
        ReadOnlyMemory<byte> body
    )
    {
        if (await MockRequest.AcceptAsync(context, parameters, bodyRequired, readJson).ConfigureAwait(false))
        {
            await WriteAsync(context, operation, status, contentType, body).ConfigureAwait(false);
        }
    }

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

        // A response to HEAD names the length of the body, which it does not have.
        if (HttpMethods.IsHead(context.Request.Method))
        {
            return Task.CompletedTask;
        }

        return context.Response.Body.WriteAsync(body, context.RequestAborted).AsTask();
    }

    /// <summary>
    /// Sends the rejection of a behavior, else what the first active scenario configured for <paramref name="operation"/>, else the given response of the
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

        // Behaviors first: no scenario can switch them off.
        if (context.Features.Get<MockBehaviorCatalog>()?.Check(operation, context) is { } rejection)
        {
            context.Response.Headers[MockApplicationBuilderExtensions.ErrorHeader] = MockRequest.InvalidRequest;

            return WriteAsync(context, rejection.Status, rejection.ContentType, rejection.Body);
        }

        if (context.Features.Get<MockScenarioCatalog>() is { } catalog)
        {
            if (!catalog.TrySelect(context.Request.Headers[ScenarioHeader], operation, context, out var rule))
            {
                return RejectScenarioAsync(context, catalog.Names);
            }

            if (rule?.Reply is { } reply)
            {
                (status, contentType, body) = reply;
            }

            if (rule?.Delay > TimeSpan.Zero)
            {
                return DelayedAsync(context, rule.Delay, status, contentType, body, context.RequestAborted);
            }
        }

        return WriteAsync(context, status, contentType, body);
    }

    private static async Task DelayedAsync(
        HttpContext context,
        TimeSpan delay,
        int status,
        string? contentType,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken
    )
    {
        // Nobody waits for the response anymore.
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        await WriteAsync(context, status, contentType, body).ConfigureAwait(false);
    }

    /// <summary>The body of <c>GET /_mock/scenarios</c>.</summary>
    internal static Task WriteScenariosAsync(HttpContext context, IReadOnlyList<string> names) =>
        WriteScenariosAsync(context, StatusCodes.Status200OK, null, names);

    private static Task RejectScenarioAsync(HttpContext context, IReadOnlyList<string> names)
    {
        context.Response.Headers[MockApplicationBuilderExtensions.ErrorHeader] = "unknown-scenario";

        return WriteScenariosAsync(
            context,
            StatusCodes.Status400BadRequest,
            "unknown scenario in " + ScenarioHeader,
            names
        );
    }

    private static Task WriteScenariosAsync(HttpContext context, int status, string? error, IReadOnlyList<string> names)
    {
        var body = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();

            if (error is not null)
            {
                writer.WriteString("error", error);
            }

            writer.WriteStartArray("scenarios");

            foreach (var name in names)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return WriteAsync(context, status, "application/json", body.WrittenMemory);
    }
}
