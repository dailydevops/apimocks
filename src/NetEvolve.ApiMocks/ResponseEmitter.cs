namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using NetEvolve.CodeBuilder;

/// <summary>
/// Generates the routes of one definition, the checks of their requests and the response each of them sends without a
/// scenario.
/// </summary>
/// <remarks>
/// Paths, media types and values of the definition are untrusted: they appear in the code solely as escaped literals,
/// route patterns and media types are validated, and the size of generated values is bounded.
/// </remarks>
internal sealed partial class ResponseEmitter
{
    private const string Runtime = "global::NetEvolve.ApiMocks.Runtime.";

    // Characters which generated values of one response may spend; examples written in the definition are not cut.
    private const int Budget = 500_000;
    private const int MaxLength = 4096;
    private const int MaxDepth = 32;

    private const string TokenPattern = @"[!#$%&'*+.^_`|~0-9A-Za-z-]+";

    private static readonly Regex _mediaType = new(
        $@"\A{TokenPattern}/{TokenPattern}(?:[ \t]*;[ \t]*(?<name>{TokenPattern})="
            + $@"(?<value>{TokenPattern}|""(?:[ !#-\[\]-~]|\\[ -~])*""))*[ \t]*\z",
        RegexOptions.CultureInvariant
    );

    private static readonly Regex _parameter = new(@"\{([A-Za-z0-9_.-]+)\}", RegexOptions.CultureInvariant);

    private readonly Dictionary<string, ApiSchema> _components;
    private readonly List<ApiDiagnostic> _diagnostics = [];
    private readonly HashSet<string> _path = new(StringComparer.Ordinal);
    private readonly string _space;
    private readonly IReadOnlyDictionary<(int Operation, string Part), DtoRoot> _roots;
    private int _budget;
    private int _depth;

    private ResponseEmitter(
        ApiDefinition definition,
        string space,
        IReadOnlyDictionary<(int Operation, string Part), DtoRoot> roots
    )
    {
        _space = space;
        _roots = roots;
        _components = definition.Schemas.ToDictionary(
            static schema => schema.Name,
            static schema => schema.Schema,
            StringComparer.Ordinal
        );
    }

    /// <summary>Generates the members of <c>Definition</c>.</summary>
    /// <param name="definition">Definition without errors.</param>
    /// <param name="space">Namespace of the definition.</param>
    /// <param name="name">Name of the definition.</param>
    /// <param name="dtos">Names of the operations and the readers and writers of the bodies.</param>
    /// <param name="describeBodies">Whether the values of request bodies are described for member rules.</param>
    public static ResponseResult Emit(
        ApiDefinition definition,
        string space,
        string name,
        DtoResult dtos,
        bool describeBodies
    ) =>
        new ResponseEmitter(definition, space, dtos.Roots) { _describeBodies = describeBodies }.Run(
            definition,
            name,
            dtos.Operations
        );

    private ResponseResult Run(ApiDefinition definition, string name, IReadOnlyList<string> names)
    {
        var builders = new List<(int Index, string Name)>();
        var operations = new CSharpCodeBuilder();
        var members = new CSharpCodeBuilder();
        var bodies = new Dictionary<string, string>(StringComparer.Ordinal);
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        var parameterFields = new CSharpCodeBuilder();
        var mocked = new List<ApiRoute>();
        var routes = new Dictionary<(string Method, int Length), List<(string Path, string[] Segments)>>();

        for (var index = 0; index < definition.Operations.Count; index++)
        {
            var operation = definition.Operations[index];
            var route = definition.BasePath + operation.Path;
#pragma warning disable CA1308 // The keys of a path item are lower case.
            var method = operation.Method.ToLowerInvariant();
#pragma warning restore CA1308
            var pointer = "#/paths/" + Escape(operation.Path) + "/" + method;

            if (
                route.Equals("/_mock", StringComparison.OrdinalIgnoreCase)
                || route.StartsWith("/_mock/", StringComparison.OrdinalIgnoreCase)
            )
            {
                _diagnostics.Add(
                    new(ApiDiagnostic.ReservedPath, pointer, $"'{route}' is below '/_mock', which the mock reserves")
                );
                continue;
            }

            if (!IsRoute(route))
            {
                Unsupported(pointer, $"'{route}' cannot be expressed as a route, the operation is not mocked");
                continue;
            }

            var segments = RouteConflicts.Segments(route);

            if (!routes.TryGetValue((operation.Method, segments.Length), out var candidates))
            {
                routes.Add((operation.Method, segments.Length), candidates = []);
            }

            // Routing would fail such a request at runtime, so only the first of these paths is mocked.
            var (earlier, _) = candidates.Find(candidate => RouteConflicts.Ambiguous(candidate.Segments, segments));

            if (earlier is not null)
            {
                Unsupported(pointer, $"'{route}' matches the same requests as '{earlier}' and is not mocked");
                continue;
            }

            candidates.Add((route, segments));

            var number = index.ToString(CultureInfo.InvariantCulture);
            var (status, contentType, body) = Response(operation, pointer);
            var bodyField = string.Empty;

            if (contentType is not null)
            {
                // The round trip replaces lone surrogates, which a UTF-8 literal cannot hold.
                var text = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(body));

                // Identical bodies share one field, nothing writes into it.
                if (!bodies.TryGetValue(text, out bodyField))
                {
                    bodies.Add(text, bodyField = "Body" + number);
                    _ = members.AppendInterpolated(
                        $"\n        private static readonly byte[] {bodyField} = {Literal(text)}u8.ToArray();\n"
                    );
                }
            }
            var multiSegment = MultiSegment(operation, route, segments, pointer);
            mocked.Add(new(operation.Method, route, pointer, multiSegment));

            // Inline: static fields declared later are not set yet.
            _ = operations.AppendInterpolated(
                $"            new {Runtime}MockOperation(Port, {Literal(operation.Method)}, {Literal(route)}, "
                    + $"Operation{number})\n            {{\n"
                    + $"                Name = {Literal(Key(name, names[index]))},\n"
                    + $"{(multiSegment is null ? "" : $"                MultiSegmentParameter = {Literal(multiSegment)},\n")}"
                    + $"                Parameters = {Shared(Parameters(operation, all: true))},\n"
                    + $"{(_describeBodies ? BodyMembers(operation) : string.Empty)}"
                    + $"            }},\n"
            );
            builders.Add((index, names[index]));
            var (bodyRequired, readJson) = RequestBody(operation, index);
            var read = Shared(Parameters(operation));
            _ = members.AppendInterpolated(
                $"\n        private static global::System.Threading.Tasks.Task Operation{number}("
                    + $"global::Microsoft.AspNetCore.Http.HttpContext context) =>\n"
                    + $"            {Runtime}MockResponse.HandleAsync(\n"
                    + $"                context, {read}, {bodyRequired}, {readJson},\n"
                    + $"                {Literal(Key(name, names[index]))}, {status}, "
                    + $"{(contentType is null ? "null, default" : $"{Literal(contentType)}, {bodyField}")}"
                    + $");\n"
            );
        }

        // Static fields are set in the order of the text, so the shared arrays come first.
        var source =
            $"{parameterFields}        public static readonly {Runtime}MockOperation[] Operations =\n"
            + $"            new {Runtime}MockOperation[]\n        {{\n{operations}        }};\n{members}";

        var scenarios = Scenarios(definition, name, builders);

        return new(source, scenarios, mocked, _diagnostics);

        // Many operations have the same parameters, and nothing writes into the arrays.
        string Shared(string items)
        {
            if (!shared.TryGetValue(items, out var field))
            {
                shared.Add(items, field = "Parameters" + shared.Count.ToString(CultureInfo.InvariantCulture));
                _ = parameterFields.AppendInterpolated(
                    $"        private static readonly {Runtime}MockParameter[] {field} =\n"
                        + $"            new {Runtime}MockParameter[] {{{items} }};\n\n"
                );
            }

            return field;
        }
    }

    /// <summary>The last two arguments of <c>MockRequest.AcceptAsync</c>.</summary>
    private (string Required, string ReadJson) RequestBody(ApiOperation operation, int index)
    {
        if (operation.RequestBody is not { } body)
        {
            return ("false", "null");
        }

        var required = body.Required ? "true" : "false";

        if (_roots.TryGetValue((index, "Request"), out var root))
        {
            return (required, $"static body => _ = global::{_space}.Json.Read{root.Name}(body)");
        }

        var isJson = body.Content.Any(static content =>
            Essence(content.ContentType) is var type
            && (type == "application/json" || type.EndsWith("+json", StringComparison.Ordinal))
        );

        return (required, isJson ? $"{Runtime}MockRequest.CheckJson" : "null");
    }

    /// <summary>
    /// Elements of the checked parameters, with <paramref name="all"/> of every parameter whose type is known, as
    /// behaviors can concern it.
    /// </summary>
    private string Parameters(ApiOperation operation, bool all = false)
    {
        var result = new CSharpCodeBuilder();

        foreach (var (parameter, kind, isList, allowed) in Described(operation))
        {
            if (kind is null || (!all && !parameter.Required && kind == "Text" && allowed == "null"))
            {
                continue;
            }

            _ = result.AppendInterpolated(
                $" new {Runtime}MockParameter({Runtime}MockParameterLocation.{parameter.In}, "
                    + $"{Literal(parameter.Name)}, {(parameter.Required ? "true" : "false")}, "
                    + $"{Runtime}MockValueKind.{kind}, {(isList ? "true" : "false")}, {allowed}),"
            );
        }

        return result.ToString();
    }

    /// <summary>
    /// How the parameters of an operation are read. Cookies, the headers OpenAPI ignores and objects in the query are
    /// left out. Another serialization than the default in the query has no kind: it is not checked.
    /// </summary>
    private IEnumerable<(ApiParameter Parameter, string? Kind, bool IsList, string Allowed)> Described(
        ApiOperation operation
    )
    {
        foreach (var parameter in operation.Parameters)
        {
            // OpenAPI ignores these header parameters.
            if (
                parameter.In == ApiParameterLocation.Cookie
                || (
                    parameter.In == ApiParameterLocation.Header
                    && (
                        parameter.Name.Equals("Accept", StringComparison.OrdinalIgnoreCase)
                        || parameter.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
                        || parameter.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                    )
                )
            )
            {
                continue;
            }

            var schema = parameter.Schema is null ? new() : Follow(parameter.Schema);
            var isList = schema.Type == ApiType.Array;
            var inQuery = parameter.In == ApiParameterLocation.Query;

            // Objects spread over keys which do not have the name of the parameter.
            if (
                inQuery
                && (
                    schema.Type == ApiType.Object
                    || schema.Properties.Count > 0
                    || schema.AdditionalProperties is not null
                )
            )
            {
                continue;
            }

            if (inQuery && !parameter.IsDefaultStyle)
            {
                yield return (parameter, null, false, "null");
                continue;
            }

            if (isList)
            {
                schema = schema.Items is null ? new() : Follow(schema.Items);
            }

            yield return parameter.IsDefaultStyle
                ? (parameter, Kind(schema), isList, Allowed(schema))
                : (parameter, "Text", isList, "null");
        }
    }

    private static string Kind(ApiSchema schema) =>
        schema.Type switch
        {
            ApiType.Integer => schema.Format == "int32" ? "SmallWholeNumber" : "WholeNumber",
            ApiType.Number => "Number",
            ApiType.Boolean => "Boolean",
            ApiType.String => schema.Format switch
            {
                "uuid" => "Uuid",
                "date" => "Date",
                "date-time" => "DateTime",
                _ => "Text",
            },
            _ => "Text",
        };

    /// <summary>Values of string and integer enums, like the DTOs enforce them.</summary>
    private static string Allowed(ApiSchema schema)
    {
        var values = schema
            .Enum.Where(static json => json != "null")
            .Select(static json =>
                json.StartsWith("\"", StringComparison.Ordinal) ? JsonNode.Parse(json)!.GetValue<string>() : json
            )
            .ToList();

        return values.Count == 0 || schema.Type is not (ApiType.String or ApiType.Integer or ApiType.Any)
            ? "null"
            : $"new string[] {{ {string.Join(", ", values.Select(Literal))} }}";
    }

    /// <summary>
    /// The path parameter which takes several segments: a whole segment, followed only by literals and whole parameters,
    /// which the runtime can match from the end. Only one of a path can.
    /// </summary>
    private string? MultiSegment(ApiOperation operation, string route, string[] segments, string pointer)
    {
        string? result = null;

        foreach (var parameter in operation.Parameters)
        {
            var template = "{" + parameter.Name + "}";

            if (!parameter.MultiSegment || !route.Contains(template))
            {
                continue;
            }

            var index = System.Array.IndexOf(segments, template);

            if (
                result is null
                && index >= 0
                && segments.Skip(index + 1).All(static x => x.IndexOf('{') < 0 || _parameter.Replace(x, "").Length == 0)
            )
            {
                result = parameter.Name;
            }
            else
            {
                Unsupported(pointer, $"'{parameter.Name}' takes only one segment in '{route}'");
            }
        }

        return result;
    }

    /// <summary>
    /// Whether ASP.NET Core reads the path as the same template: literal segments and simple parameters, no
    /// constraints, defaults, catch-all or optional parameters.
    /// </summary>
    private static bool IsRoute(string route)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var segments = route.Substring(1).Split('/');

        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];

            // Only a trailing slash leaves an empty segment.
            if (segment.Length == 0 && index < segments.Length - 1)
            {
                return false;
            }

            // Braces left over are literal or malformed, '?' cannot be a literal, "}{" joins two parameters.
            if (
                segment.Contains("}{")
                || _parameter.Replace(segment, string.Empty).IndexOfAny(['{', '}', '?']) >= 0
                || !_parameter.Matches(segment).Cast<Match>().All(match => names.Add(match.Groups[1].Value))
            )
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Lowest defined 2xx, else <see langword="default"/> as 200, else the lowest defined at all.</summary>
    private static (int Status, ApiResponse? Response) Select(EquatableArray<ApiResponse> responses)
    {
        var ordered = responses
            .Where(static response => response.Status != "default")
            .Select(static response =>
                (
                    Code: response.Status[1] == 'X'
                        ? (response.Status[0] - '0') * 100
                        : int.Parse(response.Status, CultureInfo.InvariantCulture),
                    IsRange: response.Status[1] == 'X',
                    Response: response
                )
            )
            .OrderBy(static entry => entry.IsRange)
            .ThenBy(static entry => entry.Code)
            .ToList();
        var success = ordered.FirstOrDefault(static entry => entry.Code is >= 200 and < 300);

        if (success.Response is not null)
        {
            return (success.Code, success.Response);
        }

        if (responses.FirstOrDefault(static response => response.Status == "default") is { } fallback)
        {
            return (200, fallback);
        }

        var lowest = ordered.OrderBy(static entry => entry.Code).FirstOrDefault();

        return lowest.Response is null ? (200, null) : (lowest.Code, lowest.Response);
    }

    private (int Status, string? ContentType, string Body) Response(ApiOperation operation, string pointer)
    {
        var (status, response) = Select(operation.Responses);

        // These never have a body, and Kestrel refuses to write one.
        if (response is null || status is < 200 or 204 or 205 or 304)
        {
            return (status, null, string.Empty);
        }

        pointer += "/responses/" + response.Status + "/content/";

        if (Pick(response, pointer) is not var (content, rank))
        {
            return (status, null, string.Empty);
        }

        var type = ContentType(content, rank);

        var body = Body(content, rank == 0, pointer + Escape(content.ContentType));

        // Text and binary bodies are written as strings in the definition, not as JSON.
        if (rank > 0 && body.StartsWith("\"", StringComparison.Ordinal))
        {
            body = JsonNode.Parse(body)!.GetValue<string>();
        }

        type = Charset(type, body, rank == 1, pointer + Escape(content.ContentType));

        return (status, type, body);
    }

    /// <summary>
    /// The media type which is sent: JSON before text before anything else, <see langword="null"/> without usable one.
    /// </summary>
    private (ApiContent Content, int Rank)? Pick(ApiResponse response, string pointer)
    {
        ApiContent? content = null;
        var rank = int.MaxValue;

        foreach (var entry in response.Content)
        {
            var essence = Essence(entry.ContentType);

            if (!_mediaType.IsMatch(entry.ContentType))
            {
                Unsupported(pointer + Escape(entry.ContentType), "not a media type, it is not sent");
            }
            else if (
                !essence.EndsWith("/xml", StringComparison.Ordinal)
                && !essence.EndsWith("+xml", StringComparison.Ordinal)
            )
            {
                var candidate =
                    essence is "application/json" or "application/*" or "*/*"
                    || essence.EndsWith("+json", StringComparison.Ordinal)
                        ? 0
                    : essence.StartsWith("text/", StringComparison.Ordinal) ? 1
                    : 2;

                if (candidate < rank)
                {
                    (content, rank) = (entry, candidate);
                }
            }
        }

        return content is null ? null : (content, rank);
    }

    /// <summary>The value of the header, a range is none.</summary>
    private static string ContentType(ApiContent content, int rank)
    {
        var type = content.ContentType.Trim();

        if (Essence(type).IndexOf('*') < 0)
        {
            return type;
        }

        return rank switch
        {
            0 => "application/json",
            1 => "text/plain",
            _ => "application/octet-stream",
        };
    }

    /// <summary>The body is sent as UTF-8, so the declared charset has to say so.</summary>
    private string Charset(string type, string body, bool isText, string? pointer)
    {
        // The match covers all parameters, so that "charset=" inside a quoted value is not taken for one.
        var parameters = _mediaType.Match(type);
        var names = parameters.Groups["name"].Captures;
        var values = parameters.Groups["value"].Captures;
        var declared = false;

        // Backwards, so that replacing a value keeps the positions of the others.
        for (var index = names.Count - 1; index >= 0; index--)
        {
            if (!names[index].Value.Equals("charset", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            declared = true;
            var value = values[index].Value.Trim('"');

            if (
                !value.Equals("utf-8", StringComparison.OrdinalIgnoreCase)
                && !(value.Equals("us-ascii", StringComparison.OrdinalIgnoreCase) && body.All(static c => c < 128))
            )
            {
                type = type.Remove(values[index].Index, values[index].Length).Insert(values[index].Index, "utf-8");

                if (pointer is not null)
                {
                    Unsupported(pointer, $"the body is sent as UTF-8, the charset {value} is replaced");
                }
            }
        }

        return isText && !declared ? type + "; charset=utf-8" : type;
    }

#pragma warning disable CA1308 // Media types are case-insensitive and usually written in lower case.
    private static string Essence(string contentType) => contentType.Split(';')[0].Trim().ToLowerInvariant();
#pragma warning restore CA1308

    private string Body(ApiContent content, bool isJson, string pointer)
    {
        if (content.Example is { } example)
        {
            return example;
        }

        if (content.Schema is not { } schema)
        {
            return isJson ? "{}" : "\"string\"";
        }

        _budget = Budget;

        if (Value(schema, pointer + "/schema") is { } value)
        {
            return value;
        }

        Unsupported(pointer + "/schema", "a recursive schema has no finite value, add an example");
        return "null";
    }

    /// <summary>Value as JSON text, <see langword="null"/> if it would repeat a schema which contains it.</summary>
    private string? Value(ApiSchema schema, string pointer)
    {
        var entered = new List<string>();

        try
        {
            while (schema.Reference is { } name && _components.TryGetValue(name, out var target))
            {
                if (!_path.Add(name))
                {
                    return null;
                }

                entered.Add(name);
                schema = target;
                pointer = "#/components/schemas/" + Escape(name);
            }

            if (_budget <= 0 || _depth >= MaxDepth)
            {
                Unsupported(pointer, "the generated value is too large or too deep, it is cut off");
                return "null";
            }

            _budget--;
            _depth++;

            try
            {
                if ((schema.Example ?? schema.Default) is { } written)
                {
                    return Spend(written);
                }

                if (schema.Variants.Count > 0)
                {
                    return Variant(schema, pointer);
                }

                if (schema.OneOf.Count > 0)
                {
                    return schema
                        .OneOf.Select((x, i) => Value(x, $"{pointer}/oneOf/{i}"))
                        .FirstOrDefault(static x => x is not null);
                }

                return schema.Enum.Count > 0 ? Spend(schema.Enum[0]) : Generate(schema, pointer);
            }
            finally
            {
                _depth--;
            }
        }
        finally
        {
            _path.ExceptWith(entered);
        }
    }

    /// <summary>The first variant with a finite value, named by the discriminator.</summary>
    private string? Variant(ApiSchema union, string pointer)
    {
        foreach (var variant in union.Variants.GroupBy(static x => x.Component, StringComparer.Ordinal))
        {
            var text = Value(new ApiSchema { Reference = variant.Key }, pointer);

            if (text is null)
            {
                continue;
            }

            // An example of another kind is sent as written, ExampleValidator has reported it.
            // Generated levels plus an embedded example exceed the default depth of 64.
            if (JsonNode.Parse(text, documentOptions: new() { MaxDepth = 256 }) is not JsonObject members)
            {
                return text;
            }

            if (
                members[union.Discriminator!] is JsonValue value
                && value.TryGetValue<string>(out var name)
                && variant.Any(x => x.Value == name)
            )
            {
                return text;
            }

            members[union.Discriminator!] = variant.First().Value;

            return members.ToJsonString();
        }

        return null;
    }

    private string Spend(string value)
    {
        _budget -= value.Length;
        return value;
    }

    private string? Generate(ApiSchema schema, string pointer) =>
        schema.Type switch
        {
            ApiType.String => Spend(Quote(Text(schema, pointer))),
            ApiType.Integer or ApiType.Number => Number(schema, pointer),
            ApiType.Boolean => "true",
            ApiType.Array => Array(schema, pointer),
            ApiType.Object => Object(schema, pointer),
            _ when schema.Items is not null => Array(schema, pointer),
            _ => Object(schema, pointer),
        };

    private string Text(ApiSchema schema, string pointer)
    {
        if (schema.Pattern is not null)
        {
            Unsupported(pointer + "/pattern", "no value is computed for 'pattern', add an example");
        }

        var value = schema.Format switch
        {
            "date-time" => "2030-01-01T00:00:00Z",
            "date" => "2030-01-01",
            "time" => "00:00:00Z",
            "duration" => "PT0S",
            "uuid" => "00000000-0000-0000-0000-000000000000",
            "email" => "user@example.com",
            "uri" => "https://example.com",
            "uri-reference" => "/example",
            "hostname" => "example.com",
            "ipv4" => "192.0.2.1",
            "ipv6" => "2001:db8::1",
            "byte" => "c3RyaW5n",
            _ => null,
        };

        if (value is not null)
        {
            return value;
        }

        if (schema.MinLength > MaxLength)
        {
            Unsupported(pointer + "/minLength", $"generated strings have at most {MaxLength} characters");
        }

        value = "string".PadRight(Math.Min(Math.Max(schema.MinLength ?? 0, 0), MaxLength), 'a');

        return schema.MaxLength is { } max && max >= 0 && max < value.Length ? value.Substring(0, max) : value;
    }

    /// <summary>Zero, or the value closest to it which the limits allow.</summary>
    private string Number(ApiSchema schema, string pointer)
    {
        var low = Limit(schema.ExclusiveMinimum ?? schema.Minimum, pointer);
        var high = Limit(schema.ExclusiveMaximum ?? schema.Maximum, pointer);
        var above = schema.ExclusiveMinimum is not null;
        var below = schema.ExclusiveMaximum is not null;
        var isInteger = schema.Type == ApiType.Integer;

        // Whole numbers have inclusive limits.
        if (isInteger)
        {
            low = low is { } l ? (above ? Next(Math.Floor(l)) : Math.Ceiling(l)) : null;
            high = high is { } h ? (below ? -Next(Math.Floor(-h)) : Math.Floor(h)) : null;
            above = below = false;
        }

        var value = 0m;
        var tooLow = low is { } min && (above ? value <= min : value < min);
        var tooHigh = high is { } max && (below ? value >= max : value > max);

        if (tooLow || tooHigh)
        {
            value = tooLow ? (above ? Next(low!.Value) : low!.Value) : (below ? -Next(-high!.Value) : high!.Value);

            if (
                (low is { } l && (above ? value <= l : value < l))
                || (high is { } h && (below ? value >= h : value > h))
            )
            {
                if (low is { } from && high is { } to && (from < to || (from == to && !above && !below)))
                {
                    value = (from / 2) + (to / 2);
                    value = isInteger ? Math.Floor(value) : value;
                }
                else
                {
                    Unsupported(pointer, "no number satisfies the limits");
                }
            }
        }

        return value.ToString(CultureInfo.InvariantCulture);

        static decimal Next(decimal number) => Math.Min(number, decimal.MaxValue - 1) + 1;
    }

    private decimal? Limit(string? text, string pointer)
    {
        if (text is null)
        {
            return null;
        }

        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        Unsupported(pointer, $"the limit '{text}' is not supported");
        return null;
    }

    /// <summary>One item, or as many as <c>minItems</c> asks for.</summary>
    private string? Array(ApiSchema schema, string pointer)
    {
        var item = schema.Items is null ? "{}" : Value(schema.Items, pointer + "/items");
        var minimum = schema.MinItems ?? 0;

        if (item is null)
        {
            return minimum > 0 ? null : "[]";
        }

        var count = Math.Max(1, minimum);
        var fitting = Math.Max(1, _budget / (item.Length + 1));

        if (count > fitting)
        {
            Unsupported(pointer + "/minItems", "the generated value is too large, it has fewer items");
            count = fitting;
        }

        _budget -= (count - 1) * (item.Length + 1);

        return "[" + string.Join(",", Enumerable.Repeat(item, count)) + "]";
    }

    private string? Object(ApiSchema schema, string pointer)
    {
        var required = new HashSet<string>(schema.Required, StringComparer.Ordinal);
        var declared = new HashSet<string>(schema.Properties.Select(static p => p.Name), StringComparer.Ordinal);
        // A required name without a property schema is a property all the same.
        var properties = schema.Properties.Concat(
            required
                .Where(name => !declared.Contains(name))
                .Select(name => new ApiNamedSchema(name, schema.AdditionalProperties ?? new()))
        );
        var members = new List<string>();

        foreach (var property in properties)
        {
            // Only requests carry write-only properties.
            if (Follow(property.Schema).WriteOnly)
            {
                continue;
            }

            var location = pointer + "/properties/" + Escape(property.Name);
            var value = Value(property.Schema, location);

            if (value is null)
            {
                if (!required.Contains(property.Name))
                {
                    continue;
                }

                if (!property.Schema.Nullable && !Follow(property.Schema).Nullable)
                {
                    Unsupported(location, "a required recursive property has no finite value, add an example");
                }

                value = "null";
            }

            var name = Quote(property.Name);
            _budget -= name.Length + 3;
            members.Add(name + ":" + value);
        }

        return "{" + string.Join(",", members) + "}";
    }

    private ApiSchema Follow(ApiSchema schema)
    {
        for (var i = 0; i < MaxDepth && schema.Reference is { } name; i++)
        {
            if (!_components.TryGetValue(name, out var target))
            {
                break;
            }

            schema = target;
        }

        return schema;
    }

    private void Unsupported(string pointer, string message) =>
        _diagnostics.Add(new(ApiDiagnostic.Unsupported, pointer, message));

    private static string Quote(string value) => JsonValue.Create(value)!.ToJsonString();

    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

    private static string Escape(string segment) => segment.Replace("~", "~0").Replace("/", "~1");
}
