namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>Reports examples and defaults which contradict their schema.</summary>
/// <remarks>
/// <c>format</c> is an annotation and not checked. The steps are limited, because unions of an untrusted definition
/// can multiply them without end.
/// </remarks>
internal sealed class ExampleValidator
{
    private const int MaxSteps = 100_000;
    private const int MaxTotalSteps = 2_000_000;
    private const int MaxDepth = 128;

    private readonly Dictionary<string, ApiSchema> _components;
    private readonly List<ApiDiagnostic> _diagnostics;
    private readonly Dictionary<string, JsonNode?> _enumValues = new(StringComparer.Ordinal);
    private int _steps;
    private int _total;
    private bool _patternTooExpensive;

    private ExampleValidator(ApiDefinition definition, List<ApiDiagnostic> diagnostics)
    {
        _components = definition.Schemas.ToDictionary(x => x.Name, x => x.Schema, StringComparer.Ordinal);
        _diagnostics = diagnostics;
    }

    public static void Check(ApiDefinition definition, List<ApiDiagnostic> diagnostics)
    {
        var validator = new ExampleValidator(definition, diagnostics);

        foreach (var component in definition.Schemas)
        {
            validator.Schema(component.Schema, "#/components/schemas/" + Escape(component.Name));
        }

        foreach (var operation in definition.Operations)
        {
#pragma warning disable CA1308 // The keys of a path item are lower case.
            var pointer = "#/paths/" + Escape(operation.Path) + "/" + operation.Method.ToLowerInvariant();
#pragma warning restore CA1308

            for (var index = 0; index < operation.Parameters.Count; index++)
            {
                var parameter = operation.Parameters[index];
                var location = $"{pointer}/parameters/{index}";
                validator.Examples(parameter.Schema, parameter.Examples, location, isJson: true);
                validator.Schema(parameter.Schema, location + "/schema");
            }

            validator.Content(operation.RequestBody?.Content ?? default, pointer + "/requestBody/content/");

            foreach (var response in operation.Responses)
            {
                validator.Content(response.Content, $"{pointer}/responses/{response.Status}/content/");
            }
        }
    }

    private void Content(EquatableArray<ApiContent> content, string pointer)
    {
        foreach (var media in content)
        {
            var type = media.ContentType.Split(';')[0].Trim().ToUpperInvariant();
            var isJson =
                type is "*/*" or "APPLICATION/*"
                || type.EndsWith("/JSON", StringComparison.Ordinal)
                || type.EndsWith("+JSON", StringComparison.Ordinal);
            var location = pointer + Escape(media.ContentType);
            var examples = media.Example is { } first ? new[] { first }.Concat(media.OtherExamples) : [];
            Examples(media.Schema, examples, location, isJson);
            Schema(media.Schema, location + "/schema");
        }
    }

    private void Examples(ApiSchema? schema, IEnumerable<string> examples, string pointer, bool isJson)
    {
        if (schema is null)
        {
            return;
        }

        foreach (var example in examples)
        {
            var value = JsonNode.Parse(example);

            // Another media type may write its body as one text, such as XML.
            if (!isJson && value?.GetValueKind() == JsonValueKind.String && Follow(schema).Type != ApiType.String)
            {
                continue;
            }

            Example(schema, value, pointer);
        }
    }

    private void Example(ApiSchema schema, JsonNode? value, string pointer)
    {
        if (_total > MaxTotalSteps)
        {
            _diagnostics.Add(
                new(ApiDiagnostic.ContradictingExample, "#", "too many examples, the remaining ones are not checked")
            );
            return;
        }

        _steps = 0;

        if (Contradiction(schema, value, 0) is { } problem)
        {
            _diagnostics.Add(new(ApiDiagnostic.ContradictingExample, pointer, problem));
        }
    }

    /// <summary>The values written in the schema itself. References are checked with their component.</summary>
    private void Schema(ApiSchema? schema, string pointer)
    {
        if (schema is null || schema.Reference is not null)
        {
            return;
        }

        foreach (var written in new[] { schema.Example, schema.Default }.Concat(schema.OtherExamples))
        {
            if (written is not null)
            {
                Example(schema, JsonNode.Parse(written), pointer);
            }
        }

        foreach (var property in schema.Properties)
        {
            Schema(property.Schema, pointer + "/properties/" + Escape(property.Name));
        }

        Schema(schema.Items, pointer + "/items");
        Schema(schema.AdditionalProperties, pointer + "/additionalProperties");

        for (var index = 0; index < schema.OneOf.Count; index++)
        {
            Schema(schema.OneOf[index], $"{pointer}/oneOf/{index}");
        }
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

    /// <summary>Why the value does not fit, <see langword="null"/> if it does.</summary>
    private string? Contradiction(ApiSchema written, JsonNode? value, int depth)
    {
        var schema = Follow(written);
        // The followed schema: a referenced 'enum' costs as much as a written one.
        _total += 1 + schema.Enum.Count;

        if (++_steps > MaxSteps || depth > MaxDepth || _total > MaxTotalSteps)
        {
            return "the example is too large or its schema too deep to be checked";
        }
        var kind = value?.GetValueKind() ?? JsonValueKind.Null;

        if (kind == JsonValueKind.Null)
        {
            return written.Nullable || schema.Nullable || (schema.Type == ApiType.Any && IsFree(schema))
                ? null
                : "the value must not be null";
        }

        if (schema.Enum.Count > 0 && !schema.Enum.Any(x => Equal(EnumValue(x), value)))
        {
            return "the value is not one of 'enum'";
        }

        if (schema.Variants.Count > 0)
        {
            return Variant(schema, value, depth);
        }

        if (schema.OneOf.Count > 0 && schema.OneOf.All(x => Contradiction(x, value, depth + 1) is not null))
        {
            return "the value fits none of the schemas of 'oneOf' or 'anyOf'";
        }

        if (schema.Types.Count > 0)
        {
            if (!schema.Types.Any(x => Fits(x, kind, value!)))
            {
                return $"the value is of none of the types {string.Join(", ", schema.Types.Select(x => Name(x)))}";
            }
        }
        else if (!Fits(schema.Type, kind, value!))
        {
            return $"the value is not of type {Name(schema.Type)}";
        }

        return value switch
        {
            JsonArray array => Array(schema, array, depth),
            JsonObject members => Object(schema, members, depth),
            _ when kind == JsonValueKind.String => Text(schema, value!.GetValue<string>()),
            _ when kind == JsonValueKind.Number => Number(schema, value!),
            _ => null,
        };
    }

    private JsonNode? EnumValue(string text)
    {
        if (!_enumValues.TryGetValue(text, out var node))
        {
            _enumValues.Add(text, node = JsonNode.Parse(text));
        }

        return node;
    }

    private static bool Fits(ApiType type, JsonValueKind kind, JsonNode value) =>
        type switch
        {
            ApiType.String => kind == JsonValueKind.String,
            ApiType.Integer => kind == JsonValueKind.Number && IsInteger(value),
            ApiType.Number => kind == JsonValueKind.Number,
            ApiType.Boolean => kind is JsonValueKind.True or JsonValueKind.False,
            ApiType.Array => kind == JsonValueKind.Array,
            ApiType.Object => kind == JsonValueKind.Object,
            _ => true,
        };

#pragma warning disable CA1308 // The names of the types are lower case.
    private static string Name(ApiType type) => $"'{type.ToString().ToLowerInvariant()}'";
#pragma warning restore CA1308

    /// <summary>Whether the schema restricts nothing about <see langword="null"/>.</summary>
    private static bool IsFree(ApiSchema schema) =>
        schema.Enum.Count == 0 && schema.OneOf.Count == 0 && schema.Types.Count == 0;

    private string? Variant(ApiSchema union, JsonNode? value, int depth)
    {
        if (
            value is not JsonObject members
            || members[union.Discriminator!] is not JsonValue named
            || !named.TryGetValue<string>(out var name)
            || union.Variants.FirstOrDefault(x => x.Value == name) is not { } variant
        )
        {
            return $"the discriminator '{union.Discriminator}' does not name a variant";
        }

        return Contradiction(new() { Reference = variant.Component }, value, depth + 1);
    }

    private string? Array(ApiSchema schema, JsonArray array, int depth)
    {
        if (array.Count < schema.MinItems)
        {
            return "the array has less items than 'minItems'";
        }

        return schema.Items is { } items
            ? array.Select(x => Contradiction(items, x, depth + 1)).FirstOrDefault(x => x is not null)
            : null;
    }

    private string? Object(ApiSchema schema, JsonObject members, int depth)
    {
        var properties = new Dictionary<string, ApiSchema>(StringComparer.Ordinal);

        foreach (var property in schema.Properties)
        {
            properties[property.Name] = property.Schema;
        }

        // Read-only and write-only properties are only part of one direction.
        var missing = schema.Required.FirstOrDefault(name =>
            !members.ContainsKey(name)
            && !(properties.TryGetValue(name, out var x) && Follow(x) is var y && (y.ReadOnly || y.WriteOnly))
        );

        if (missing is not null)
        {
            return $"the required property '{missing}' is missing";
        }

        foreach (var member in members)
        {
            if (!properties.TryGetValue(member.Key, out var property))
            {
                if (!schema.AdditionalPropertiesAllowed)
                {
                    return $"the property '{member.Key}' is not allowed";
                }

                property = schema.AdditionalProperties;
            }

            if (property is not null && Contradiction(property, member.Value, depth + 1) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private string? Text(ApiSchema schema, string text)
    {
        var length = text.Count(c => !char.IsLowSurrogate(c));

        if (length < schema.MinLength || length > schema.MaxLength)
        {
            return "the length of the text is outside of 'minLength' and 'maxLength'";
        }

        // One expensive expression ends the matching, so that many values cannot stall the compiler. The timeout counts
        // wall-clock time, so it is generous: a busy machine must not report a harmless expression.
        if (schema.Pattern is { } pattern && !_patternTooExpensive)
        {
            try
            {
                if (!Regex.IsMatch(text, pattern, RegexOptions.ECMAScript, TimeSpan.FromSeconds(1)))
                {
                    return "the text does not match 'pattern'";
                }
            }
            catch (ArgumentException)
            {
                // Not an expression of .NET: not decidable here.
            }
            catch (RegexMatchTimeoutException)
            {
                _patternTooExpensive = true;
                return "'pattern' is too expensive, patterns are not checked any further";
            }
        }

        return null;
    }

    private static string? Number(ApiSchema schema, JsonNode value)
    {
        if (Parse(value.ToJsonString()) is not { } number)
        {
            return null;
        }

        return
            number < Parse(schema.Minimum)
            || number <= Parse(schema.ExclusiveMinimum)
            || number > Parse(schema.Maximum)
            || number >= Parse(schema.ExclusiveMaximum)
            ? "the number is outside of the limits"
            : null;
    }

    private static decimal? Parse(string? text) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static bool IsInteger(JsonNode value) =>
        Parse(value.ToJsonString()) is not { } number || number == Math.Truncate(number);

    private static bool Equal(JsonNode? first, JsonNode? second) =>
        Parse(first?.ToJsonString()) is { } x && Parse(second?.ToJsonString()) is { } y
            ? x == y
            : first?.ToJsonString() == second?.ToJsonString();

    private static string Escape(string segment) => segment.Replace("~", "~0").Replace("/", "~1");
}
