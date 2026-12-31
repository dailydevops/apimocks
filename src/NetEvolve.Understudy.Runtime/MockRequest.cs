namespace NetEvolve.Understudy.Runtime;

using System;
using System.Buffers;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

/// <summary>Checks the requests of generated handlers.</summary>
public static class MockRequest
{
    // ponytail: fixed limits, make them configurable once a mock needs larger uploads.
    private const int MaxBodySize = 1024 * 1024;
    private const int MaxReasonLength = 500;

    /// <summary>
    /// Checks the parameters and the body. A rejected request is answered with 400, or 413 above 1 MiB, the header
    /// <c>X-Mock-Error</c> and the reason.
    /// </summary>
    /// <param name="context">Current request.</param>
    /// <param name="parameters">Checked parameters of the operation.</param>
    /// <param name="bodyRequired">Whether an empty body is rejected.</param>
    /// <param name="readJson">
    /// Reads a JSON body and throws <see cref="JsonException"/> if it is invalid, <see langword="null"/> if the body
    /// is not checked. Bodies of other content types are not checked.
    /// </param>
    /// <returns><see langword="false"/> if the request is already answered.</returns>
    public static async Task<bool> AcceptAsync(
        HttpContext context,
        MockParameter[] parameters,
        bool bodyRequired,
        Action<ReadOnlyMemory<byte>>? readJson
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(parameters);

        // The body first: it is limited for every operation, whatever else is wrong with the request.
        if (await ReadBodyAsync(context).ConfigureAwait(false) is not { } body)
        {
            await RejectAsync(
                    context,
                    StatusCodes.Status413PayloadTooLarge,
                    "request-too-large",
                    "the request body is larger than 1 MiB"
                )
                .ConfigureAwait(false);
            return false;
        }

        if (
            (CheckParameters(context, parameters) ?? CheckBody(context, body, bodyRequired, readJson)) is not { } reason
        )
        {
            return true;
        }

        await RejectAsync(context, StatusCodes.Status400BadRequest, "invalid-request", reason).ConfigureAwait(false);
        return false;
    }

    /// <summary>Throws <see cref="JsonException"/> unless <paramref name="utf8Json"/> is one JSON value.</summary>
    /// <param name="utf8Json">Body of a request without schema.</param>
    public static void CheckJson(ReadOnlyMemory<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json.Span);
        _ = reader.Read();
        reader.Skip();
        _ = reader.Read();
    }

    /// <summary>The whole body, <see langword="null"/> if it is larger than the limit.</summary>
    private static async Task<ReadOnlyMemory<byte>?> ReadBodyAsync(HttpContext context)
    {
        if (context.Request.ContentLength > MaxBodySize)
        {
            return null;
        }

        var body = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);

        try
        {
            int read;

            while (
                (read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted).ConfigureAwait(false)) > 0
            )
            {
                if (body.Length + read > MaxBodySize)
                {
                    return null;
                }

                await body.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return new ReadOnlyMemory<byte>(body.GetBuffer(), 0, (int)body.Length);
    }

    private static string? CheckBody(
        HttpContext context,
        ReadOnlyMemory<byte> body,
        bool required,
        Action<ReadOnlyMemory<byte>>? readJson
    )
    {
        if (body.Length == 0)
        {
            return required ? "the request body is required" : null;
        }

        if (readJson is null || !IsJson(context.Request.ContentType))
        {
            return null;
        }

        try
        {
            readJson(body.Span.StartsWith("\uFEFF"u8) ? body[3..] : body);
            return null;
        }
        catch (JsonException exception)
        {
            return exception.Message;
        }
    }

    // Without a content type the body is taken for what the definition expects.
    private static bool IsJson(string? contentType)
    {
        if (string.IsNullOrEmpty(contentType))
        {
            return true;
        }

        var type = contentType.AsSpan();
        var end = type.IndexOf(';');
        type = (end < 0 ? type : type[..end]).Trim();

        return type.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || type.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    private static string? CheckParameters(HttpContext context, MockParameter[] parameters)
    {
        foreach (var parameter in parameters)
        {
            var values = parameter.Location switch
            {
                MockParameterLocation.Path => new StringValues(context.Request.RouteValues[parameter.Name] as string),
                MockParameterLocation.Query => context.Request.Query[parameter.Name],
                _ => context.Request.Headers[parameter.Name],
            };
            var location = parameter.Location switch
            {
                MockParameterLocation.Path => "path",
                MockParameterLocation.Query => "query",
                _ => "header",
            };

            if (values.Count == 0)
            {
                if (parameter.Required)
                {
                    return $"{location} parameter '{parameter.Name}' is required";
                }

                continue;
            }

            foreach (var value in values)
            {
                var items =
                    parameter.IsList && parameter.Location != MockParameterLocation.Query
                        ? value!.Split(',', StringSplitOptions.TrimEntries)
                        : [value!];

                foreach (var item in items)
                {
                    // The value itself is not repeated, only what the definition expects.
                    if (Expected(parameter, item) is { } expected)
                    {
                        return $"{location} parameter '{parameter.Name}': expected {expected}";
                    }
                }
            }
        }

        return null;
    }

    /// <summary>What <paramref name="value"/> should have been, <see langword="null"/> if it is valid.</summary>
    private static string? Expected(MockParameter parameter, string value)
    {
        var culture = CultureInfo.InvariantCulture;
        var (valid, expected) = parameter.Kind switch
        {
            MockValueKind.WholeNumber => (
                long.TryParse(value, NumberStyles.AllowLeadingSign, culture, out _),
                "an integer"
            ),
            MockValueKind.SmallWholeNumber => (
                int.TryParse(value, NumberStyles.AllowLeadingSign, culture, out _),
                "an integer"
            ),
            MockValueKind.Number => (
                double.TryParse(value, NumberStyles.Float, culture, out var number) && double.IsFinite(number),
                "a number"
            ),
            MockValueKind.Boolean => (value is "true" or "false", "a boolean"),
            MockValueKind.Uuid => (Guid.TryParseExact(value, "D", out _), "a UUID"),
            MockValueKind.Date => (
                DateOnly.TryParseExact(value, "yyyy-MM-dd", culture, DateTimeStyles.None, out _),
                "a date"
            ),
            MockValueKind.DateTime => (
                DateTimeOffset.TryParseExact(
                    value,
                    "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
                    culture,
                    DateTimeStyles.None,
                    out _
                ),
                "a date-time"
            ),
            _ => (true, string.Empty),
        };

        if (!valid)
        {
            return expected;
        }

        return parameter.Allowed is { } allowed && !allowed.Contains(value, StringComparer.Ordinal)
            ? "one of " + string.Join(", ", allowed)
            : null;
    }

    private static Task RejectAsync(HttpContext context, int status, string error, string reason)
    {
        // Reasons can contain names the client chose: bounded here, encoded by the writer.
        if (reason.Length > MaxReasonLength)
        {
            var end = char.IsHighSurrogate(reason[MaxReasonLength - 1]) ? MaxReasonLength - 1 : MaxReasonLength;
            reason = reason[..end] + "...";
        }

        var body = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("error", reason);
            writer.WriteEndObject();
        }

        context.Response.Headers[MockApplicationBuilderExtensions.ErrorHeader] = error;

        return MockResponse.WriteAsync(context, status, "application/json", body.WrittenMemory);
    }
}
