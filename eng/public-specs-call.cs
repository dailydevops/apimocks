// Calls every mocked operation of a definition once and checks the answer against the definition.
// Compiled into the project which eng/public-specs.sh creates. Arguments: definition (JSON), diagnostics of the build.
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NetEvolve.ApiMocks.Testing;

using var document = JsonDocument.Parse(File.ReadAllBytes(args[0]));
var root = document.RootElement;

// A difference is expected where the build said that an example contradicts the definition.
var reported = File.ReadAllLines(args[1])
    .Select(x => System.Text.RegularExpressions.Regex.Match(x, "NAM0013: .*? at (#/[^ ]*): "))
    .Where(x => x.Success)
    .Select(x => x.Groups[1].Value)
    .ToHashSet(StringComparer.Ordinal);
var operations = Bench.Gh.Definition.Operations;
var problems = new List<string>();
var excused = new List<string>();
var calls = 0;

await using var mock = await MockHost.StartAsync<Bench.Gh.GhMock>();
using var client = mock.CreateClient();

foreach (var operation in operations)
{
    var method = operation.Method.ToLowerInvariant();
    var name = $"{operation.Method} {operation.Path}";

    // The definition has no base path, so the route is its path.
    if (
        !root.GetProperty("paths").TryGetProperty(operation.Path, out var item)
        || !item.TryGetProperty(method, out var spec)
    )
    {
        problems.Add($"{name}: not called, not found in the definition");
        continue;
    }

    var path = operation.Path;
    var query = new List<string>();
    var headers = new List<(string, string)>();

    foreach (var parameter in operation.Parameters)
    {
        var where = parameter.Location.ToString();

        if (where != "Path" && !parameter.Required)
        {
            continue;
        }

        var value = parameter.Allowed is { Count: > 0 } allowed
            ? allowed[0]
            : parameter.Kind.ToString() switch
            {
                "Boolean" => "true",
                "Uuid" => "00000000-0000-0000-0000-000000000001",
                "Date" => "2000-01-01",
                "DateTime" => "2000-01-01T00:00:00Z",
                "Text" => "a",
                _ => "1",
            };

        if (where == "Path")
        {
            path = path.Replace("{" + parameter.Name + "}", Uri.EscapeDataString(value), StringComparison.Ordinal);
        }
        else if (where == "Query")
        {
            query.Add(Uri.EscapeDataString(parameter.Name) + "=" + Uri.EscapeDataString(value));
        }
        else
        {
            headers.Add((parameter.Name, value));
        }
    }

    // Parameters which the mock does not check can still be part of the path.
    path = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^{}]*\}", "a");
    var target = query.Count == 0 ? path : path + "?" + string.Join('&', query);
    using var request = new HttpRequestMessage(new HttpMethod(operation.Method), new Uri(target, UriKind.Relative));

    foreach (var (header, value) in headers)
    {
        _ = request.Headers.TryAddWithoutValidation(header, value);
    }

    if (spec.TryGetProperty("requestBody", out var body) && Resolve(body).TryGetProperty("content", out var content))
    {
        var media = content.EnumerateObject().OrderBy(x => x.Name.Contains("json") ? 0 : 1).First();
        var json = media.Name.Contains("json");
        var text =
            !json ? "a"
            : media.Value.TryGetProperty("schema", out var schema) ? Value(schema, 0)
            : "{}";
        request.Content = new StringContent(text, Encoding.UTF8);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(media.Name.Replace("*", "a"));
    }

    calls++;
    using var response = await client.SendAsync(request);
    var answer = await response.Content.ReadAsStringAsync();
    var responses = spec.GetProperty("responses");
    var codes = responses.EnumerateObject().Select(x => x.Name).ToList();
    var expected = codes.Where(x => x.StartsWith('2')).Order(StringComparer.Ordinal).FirstOrDefault()
        ?? (codes.Contains("default") ? "default" : codes.Order(StringComparer.Ordinal).First());
    var status = expected == "default" ? 200 : int.Parse(expected.Replace("XX", "00", StringComparison.Ordinal));
    var wrong = new List<(string Text, string At)>();
    var response_ = "#/paths/" + Escape(operation.Path) + "/" + method + "/responses/" + expected;
    var examples = new List<string> { response_ };

    if ((int)response.StatusCode != status)
    {
        wrong.Add(
            (
                $"status {(int)response.StatusCode} instead of {status}: {answer[..Math.Min(answer.Length, 200)]}",
                response_
            )
        );
    }
    else if (Resolve(responses.GetProperty(expected)).TryGetProperty("content", out var types))
    {
        var actual = response.Content.Headers.ContentType?.MediaType;
        var match = types
            .EnumerateObject()
            .Where(x =>
                actual is not null
                && (x.Name.StartsWith(actual, StringComparison.OrdinalIgnoreCase) || x.Name.Contains('*'))
            )
            .ToList();

        if (status != 204 && match.Count == 0)
        {
            wrong.Add(($"content type '{actual}' is not one of the definition", response_));
        }
        else if (match.Count > 0 && actual!.Contains("json") && match[0].Value.TryGetProperty("schema", out var schema))
        {
            References(match[0].Value, examples, 0);

            try
            {
                using var parsed = JsonDocument.Parse(answer);
                Check(
                    schema,
                    response_ + "/content/" + Escape(match[0].Name) + "/schema",
                    parsed.RootElement,
                    "$",
                    wrong,
                    0
                );
            }
            catch (JsonException)
            {
                wrong.Add(("the body is not JSON", response_));
            }
        }
    }

    var open = wrong
        .Where(x => !reported.Any(y => Covers(y, x.At) || examples.Any(z => Covers(z, y))))
        .Select(x => $"{x.Text} [{x.At}]")
        .ToList();

    if (open.Count > 0)
    {
        problems.Add($"{name}: {string.Join("; ", open.Take(3))}");
    }
    else if (wrong.Count > 0)
    {
        excused.Add($"{name}: {string.Join("; ", wrong.Take(3).Select(x => x.Text))}");
    }
}

foreach (var line in excused)
{
    Console.WriteLine("   reported by a diagnostic: " + line);
}

foreach (var line in problems)
{
    Console.WriteLine("   PROBLEM: " + line);
}

Console.WriteLine(
    $"   called {calls} of {operations.Length} operations, {excused.Count} with a reported difference, {problems.Count} problems"
);

return problems.Count == 0 && calls == operations.Length ? 0 : 1;

JsonElement Resolve(JsonElement element)
{
    while (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("$ref", out var reference))
    {
        element = root;

        foreach (var part in reference.GetString()![2..].Split('/'))
        {
            element = element.GetProperty(part.Replace("~1", "/").Replace("~0", "~"));
        }
    }

    return element;
}

static string Escape(string part) => part.Replace("~", "~0").Replace("/", "~1");

// Whether one location is the other or lies within it.
static bool Covers(string first, string second) =>
    first.Length <= second.Length
        ? second == first || second.StartsWith(first + "/", StringComparison.Ordinal)
        : first.StartsWith(second + "/", StringComparison.Ordinal);

// The referenced responses, media types and examples of a response: a diagnostic of an example may name them.
void References(JsonElement element, List<string> found, int depth)
{
    if (depth > 4)
    {
        return;
    }

    if (element.ValueKind == JsonValueKind.Object)
    {
        foreach (var member in element.EnumerateObject())
        {
            if (
                member.Name == "$ref"
                && member.Value.GetString() is { } reference
                && reference.StartsWith("#/components/examples/", StringComparison.Ordinal)
            )
            {
                found.Add(reference);
            }
            else if (member.Name != "schema")
            {
                References(member.Value, found, depth + 1);
            }
        }
    }
}

static string? TypeOf(JsonElement schema) =>
    schema.TryGetProperty("type", out var type) ? type.GetString()
    : schema.TryGetProperty("properties", out _) ? "object"
    : null;

// The smallest value of a schema: required properties only.
string Value(JsonElement schema, int depth)
{
    schema = Resolve(schema);

    if (depth > 20)
    {
        return "null";
    }

    if (schema.TryGetProperty("enum", out var values))
    {
        return values[0].GetRawText();
    }

    foreach (var union in new[] { "oneOf", "anyOf" })
    {
        if (schema.TryGetProperty(union, out var members))
        {
            return Value(members[0], depth + 1);
        }
    }

    var parts = new List<JsonElement> { schema };

    if (schema.TryGetProperty("allOf", out var all))
    {
        parts.AddRange(all.EnumerateArray().Select(Resolve));
    }

    switch (parts.Select(TypeOf).FirstOrDefault(x => x is not null))
    {
        case "string":
            var format = schema.TryGetProperty("format", out var f) ? f.GetString() : null;
            return format switch
            {
                "date" => "\"2000-01-01\"",
                "date-time" => "\"2000-01-01T00:00:00Z\"",
                "uuid" => "\"00000000-0000-0000-0000-000000000001\"",
                _ => "\"a\"",
            };
        case "integer" or "number":
            return "1";
        case "boolean":
            return "true";
        case "array":
            return "[]";
        default:
            var properties = new SortedDictionary<string, string>(StringComparer.Ordinal);

            foreach (var part in parts)
            {
                if (!part.TryGetProperty("required", out var required))
                {
                    continue;
                }

                foreach (var property in required.EnumerateArray().Select(x => x.GetString()!))
                {
                    var declared = parts
                        .Where(p => p.TryGetProperty("properties", out var x) && x.TryGetProperty(property, out _))
                        .ToList();
                    properties[property] =
                        declared.Count > 0
                            ? Value(declared[0].GetProperty("properties").GetProperty(property), depth + 1)
                            : "\"a\"";
                }
            }

            return "{"
                + string.Join(
                    ',',
                    properties.Select(x => JsonSerializer.Serialize(x.Key, Text.Default.String) + ":" + x.Value)
                )
                + "}";
    }
}

// Type, required properties, enum values and items. Unions are not checked beyond that.
void Check(
    JsonElement schema,
    string pointer,
    JsonElement value,
    string at,
    List<(string Text, string At)> wrong,
    int depth
)
{
    while (schema.TryGetProperty("$ref", out var reference))
    {
        pointer = reference.GetString()!;
        schema = Resolve(schema);
    }

    if (depth > 12 || wrong.Count > 3 || schema.TryGetProperty("oneOf", out _) || schema.TryGetProperty("anyOf", out _))
    {
        return;
    }

    if (schema.TryGetProperty("allOf", out var all))
    {
        foreach (var part in all.EnumerateArray())
        {
            Check(part, pointer + "/allOf", value, at, wrong, depth + 1);
        }
    }

    if (value.ValueKind == JsonValueKind.Null)
    {
        if (
            TypeOf(schema) is not null
            && !(schema.TryGetProperty("nullable", out var nullable) && nullable.GetBoolean())
        )
        {
            wrong.Add(($"{at} is null", pointer));
        }

        return;
    }

    var fits = TypeOf(schema) switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "integer" or "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        _ => true,
    };

    if (!fits)
    {
        wrong.Add(($"{at} is {value.ValueKind}, not {TypeOf(schema)}", pointer));
        return;
    }

    if (
        schema.TryGetProperty("enum", out var values)
        && !values.EnumerateArray().Any(x => x.ToString() == value.ToString())
    )
    {
        wrong.Add(($"{at} is not a value of the enum", pointer));
    }

    if (value.ValueKind == JsonValueKind.Object)
    {
        if (schema.TryGetProperty("required", out var required))
        {
            foreach (var property in required.EnumerateArray().Select(x => x.GetString()!))
            {
                if (!value.TryGetProperty(property, out _))
                {
                    wrong.Add(($"{at}.{property} is missing", pointer));
                }
            }
        }

        if (schema.TryGetProperty("properties", out var properties))
        {
            foreach (var property in value.EnumerateObject())
            {
                if (properties.TryGetProperty(property.Name, out var declared))
                {
                    Check(
                        declared,
                        pointer + "/properties/" + Escape(property.Name),
                        property.Value,
                        $"{at}.{property.Name}",
                        wrong,
                        depth + 1
                    );
                }
            }
        }
    }
    else if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items))
    {
        foreach (var element in value.EnumerateArray())
        {
            Check(items, pointer + "/items", element, $"{at}[]", wrong, depth + 1);
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class Text : System.Text.Json.Serialization.JsonSerializerContext;
