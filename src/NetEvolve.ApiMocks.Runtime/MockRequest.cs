namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;

/// <summary>Checks the requests of generated handlers.</summary>
public static class MockRequest
{
    // ponytail: fixed limits, make them configurable once a mock needs larger uploads.
    private const int MaxBodySize = 1024 * 1024;
    private const int MaxReasonLength = 500;

    internal const string InvalidRequest = "invalid-request";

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
        Func<ReadOnlyMemory<byte>, object?>? readJson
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

        object? value = null;

        if (
            (CheckParameters(context, parameters) ?? CheckBody(context, body, bodyRequired, readJson, out value))
            is not { } reason
        )
        {
            if (body.Length > 0)
            {
                context.Features.Set(new RequestBody(WithoutMark(body), value));
            }

            return true;
        }

        await RejectAsync(context, StatusCodes.Status400BadRequest, InvalidRequest, reason).ConfigureAwait(false);
        return false;
    }

    /// <summary>
    /// The values of a parameter of an accepted request, for the typed request of <c>When</c>. Values which are no
    /// <typeparamref name="T"/>, only possible for unchecked parameters, are left out.
    /// </summary>
    /// <typeparam name="T">Type of the value, of the items for a list.</typeparam>
    /// <param name="context">Current request.</param>
    /// <param name="location">Part of the request.</param>
    /// <param name="name">Name as written in the definition.</param>
    /// <param name="isList">Whether the value is a list.</param>
    /// <returns>Empty without the parameter.</returns>
    public static IReadOnlyList<T> Values<T>(
        HttpContext context,
        MockParameterLocation location,
        string name,
        bool isList
    )
        where T : IParsable<T>
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(name);

        var values = new List<T>();

        foreach (var item in Items(context, location, name, isList))
        {
            if (T.TryParse(item, CultureInfo.InvariantCulture, out var value))
            {
                values.Add(value);
            }
        }

        return values;
    }

    /// <summary>
    /// What the predicates of <c>When</c> see, created once per request and shared by all rules which are tried.
    /// </summary>
    /// <typeparam name="T">Type of the generated class, one per operation.</typeparam>
    /// <param name="context">Current request.</param>
    /// <param name="create">Reads the request, called for the first rule only.</param>
    /// <returns>The instance of this request.</returns>
    public static T Once<T>(HttpContext context, Func<HttpContext, T> create)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(create);

        if (context.Features.Get<T>() is { } existing)
        {
            return existing;
        }

        var created = create(context);
        context.Features.Set(created);

        return created;
    }

    // What the check has read from the body, so that a rule does not read it a second time.
    internal static object? ReadBody(HttpContext context) => context.Features.Get<RequestBody>()?.Value;

    /// <summary>The body of an accepted request without byte order mark, empty without one.</summary>
    /// <param name="context">Current request.</param>
    public static ReadOnlyMemory<byte> Body(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Features.Get<RequestBody>()?.Bytes ?? default;
    }

    /// <summary>Like <see cref="Body"/>, <see langword="null"/> unless it is a JSON body which was checked.</summary>
    /// <param name="context">Current request.</param>
    public static ReadOnlyMemory<byte>? JsonBody(HttpContext context)
    {
        var body = Body(context);

        return body.Length > 0 && IsJson(context.Request.ContentType) ? body : default(ReadOnlyMemory<byte>?);
    }

    /// <summary>The JSON body which was checked, parsed once per request, <see langword="null"/> without one.</summary>
    internal static JsonDocument? Document(HttpContext context)
    {
        if (context.Features.Get<JsonDocument>() is { } existing)
        {
            return existing;
        }

        if (JsonBody(context) is not { } body)
        {
            return null;
        }

        var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 128 });
        context.Response.RegisterForDispose(document);
        context.Features.Set(document);

        return document;
    }

    private static StringValues Raw(HttpContext context, MockParameterLocation location, string name) =>
        location switch
        {
            MockParameterLocation.Path => new StringValues(context.Request.RouteValues[name] as string),
            MockParameterLocation.Query => context.Request.Query[name],
            _ => context.Request.Headers[name],
        };

    // Lists are repeated in the query and separated by commas elsewhere.
    private static IEnumerable<string> Items(
        HttpContext context,
        MockParameterLocation location,
        string name,
        bool isList
    )
    {
        foreach (var value in Raw(context, location, name))
        {
            if (isList && location != MockParameterLocation.Query)
            {
                foreach (var item in value!.Split(',', StringSplitOptions.TrimEntries))
                {
                    yield return item;
                }
            }
            else
            {
                yield return value!;
            }
        }
    }

    /// <summary>Throws <see cref="JsonException"/> unless <paramref name="utf8Json"/> is one JSON value.</summary>
    /// <param name="utf8Json">Body of a request without schema.</param>
    public static object? CheckJson(ReadOnlyMemory<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json.Span);
        _ = reader.Read();
        reader.Skip();
        _ = reader.Read();

        return null;
    }

    /// <summary>The whole body, <see langword="null"/> if it is larger than the limit.</summary>
    private static async Task<ReadOnlyMemory<byte>?> ReadBodyAsync(HttpContext context)
    {
        if (context.Request.ContentLength > MaxBodySize)
        {
            return null;
        }

        // Most requests have no body: no stream and no buffer for them.
        if (
            context.Request.ContentLength == 0
            || context.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false }
        )
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        // The declared length saves growing and copying, capped as a client can declare without sending.
        var body = new MemoryStream((int)Math.Min(context.Request.ContentLength ?? 0, 64 * 1024));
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
        Func<ReadOnlyMemory<byte>, object?>? readJson,
        out object? value
    )
    {
        value = null;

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
            value = readJson(WithoutMark(body));
            return null;
        }
        catch (JsonException exception)
        {
            return exception.Message;
        }
    }

    private static ReadOnlyMemory<byte> WithoutMark(ReadOnlyMemory<byte> body) =>
        body.Span.StartsWith("\uFEFF"u8) ? body[3..] : body;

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
            var values = Raw(context, parameter.Location, parameter.Name);
            var location = NameOf(parameter.Location);

            if (values.Count == 0)
            {
                if (parameter.Required)
                {
                    return $"{location} parameter '{parameter.Name}' is required";
                }

                continue;
            }

            foreach (var item in Items(context, parameter.Location, parameter.Name, parameter.IsList))
            {
                // The value itself is not repeated, only what the definition expects.
                if (Expected(parameter, item) is { } expected)
                {
                    return $"{location} parameter '{parameter.Name}': expected {expected}";
                }
            }
        }

        return null;
    }

    internal static string NameOf(MockParameterLocation location) =>
        location switch
        {
            MockParameterLocation.Path => "path",
            MockParameterLocation.Query => "query",
            _ => "header",
        };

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
                    WithoutExcessDigits(value),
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

    /// <summary>Drops fraction digits beyond the seventh, which <see cref="DateTimeOffset"/> cannot hold.</summary>
    private static string WithoutExcessDigits(string value)
    {
        var dot = value.IndexOf('.', StringComparison.Ordinal);
        var end = dot + 8;
        var after = end;

        while (dot >= 0 && after < value.Length && char.IsAsciiDigit(value[after]))
        {
            after++;
        }

        return dot >= 0 && after > end ? value.Remove(end, after - end) : value;
    }

    private static Task RejectAsync(HttpContext context, int status, string error, string reason)
    {
        context.Response.Headers[MockApplicationBuilderExtensions.ErrorHeader] = error;

        return MockResponse.WriteAsync(context, status, "application/json", ErrorBody(reason));
    }

    /// <summary>The body <c>{"error":"reason"}</c>.</summary>
    internal static ReadOnlyMemory<byte> ErrorBody(string reason)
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

        return body.WrittenMemory;
    }

    private sealed record RequestBody(ReadOnlyMemory<byte> Bytes, object? Value);
}
