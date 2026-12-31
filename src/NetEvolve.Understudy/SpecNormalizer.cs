namespace NetEvolve.Understudy;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

/// <summary>
/// Rewrites the parsed tree of a definition where the reader loses or rejects what its version allows, so that the
/// model and the code generation do not depend on the version.
/// </summary>
internal static class SpecNormalizer
{
    /// <summary>Marks a Swagger 2.0 parameter whose <c>collectionFormat</c> is not evaluated.</summary>
    public const string CollectionFormat = "x-understudy-collectionFormat";

    private const int MaxInlined = 4 * 1024 * 1024;

    private static readonly HashSet<string> _keywords = new(StringComparer.Ordinal)
    {
        "$comment",
        "$ref",
        "$schema",
        "additionalProperties",
        "allOf",
        "anyOf",
        "const",
        "default",
        "deprecated",
        "description",
        "discriminator",
        "enum",
        "example",
        "examples",
        "exclusiveMaximum",
        "exclusiveMinimum",
        "externalDocs",
        "format",
        "items",
        "maxItems",
        "maxLength",
        "maxProperties",
        "maximum",
        "minItems",
        "minLength",
        "minProperties",
        "minimum",
        "multipleOf",
        "not",
        "oneOf",
        "pattern",
        "properties",
        "readOnly",
        "required",
        "title",
        "type",
        "uniqueItems",
        "writeOnly",
        "xml",
    };

    /// <summary>Swagger 2.0.</summary>
    public static void Swagger(JsonObject root, List<ApiDiagnostic> diagnostics)
    {
        // Only 'basePath' matters to a mock, and the reader fails on a 'host' without 'schemes'.
        _ = root.Remove("host");
        _ = root.Remove("schemes");

        var shared = root["parameters"] as JsonObject;
        var inlined = new Inlined();

        foreach (var parameter in shared?.ToList() ?? [])
        {
            Parameter(parameter.Value, Append("#/parameters", parameter.Key), diagnostics);
        }

        foreach (var path in (root["paths"] as JsonObject)?.ToList() ?? [])
        {
            if (path.Value is not JsonObject item)
            {
                continue;
            }

            var pointer = Append("#/paths", path.Key);
            Parameters(item, pointer, shared, inlined, diagnostics);

            foreach (var member in item.ToList())
            {
                if (member.Value is JsonObject operation)
                {
                    _ = operation.Remove("schemes");
                    Parameters(operation, Append(pointer, member.Key), shared, inlined, diagnostics);
                }
            }
        }
    }

    /// <summary>Total size of the copies of shared parameters, which bounds the memory of the compiler.</summary>
    private sealed class Inlined
    {
        private readonly Dictionary<string, int> _sizes = new(StringComparer.Ordinal);
        private long _total;

        public bool Reported { get; set; }

        public bool Add(string reference, JsonNode target)
        {
            if (!_sizes.TryGetValue(reference, out var size))
            {
                _sizes[reference] = size = target.ToJsonString().Length;
            }

            _total += size;

            return _total <= MaxInlined;
        }
    }

    /// <summary>OpenAPI 3.1 and 3.2.</summary>
    public static void Schemas(JsonNode? node, string pointer, bool isNameMap, List<ApiDiagnostic> diagnostics)
    {
        if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                Schemas(array[index], $"{pointer}/{index}", isNameMap: false, diagnostics);
            }
        }

        if (node is not JsonObject members)
        {
            return;
        }

        foreach (var member in members.ToList())
        {
            var key = member.Key;
            var child = Append(pointer, key);

            if (!isNameMap && key is "schema" or "itemSchema")
            {
                Schema(members, key, child, diagnostics);
            }
            else if (!isNameMap && key == "schemas" && member.Value is JsonObject schemas)
            {
                foreach (var schema in schemas.ToList())
                {
                    Schema(schemas, schema.Key, Append(child, schema.Key), diagnostics);
                }
            }
            else if (
                isNameMap
                || !(
                    key is "default" or "example" or "value" or "dataValue"
                    || key.StartsWith("x-", StringComparison.Ordinal)
                )
            )
            {
                var childIsNameMap =
                    !isNameMap
                    && key
                        is "additionalOperations"
                            or "callbacks"
                            or "content"
                            or "examples"
                            or "headers"
                            or "links"
                            or "mediaTypes"
                            or "parameters"
                            or "pathItems"
                            or "paths"
                            or "requestBodies"
                            or "responses"
                            or "webhooks";

                Schemas(member.Value, child, childIsNameMap, diagnostics);
            }
        }
    }

    private static void Schema(JsonObject parent, string name, string pointer, List<ApiDiagnostic> diagnostics)
    {
        if (parent[name] is JsonValue value && value.TryGetValue<bool>(out var allowed))
        {
            if (!allowed)
            {
                Unsupported(diagnostics, pointer, "the schema 'false' is not supported, any value is accepted");
            }

            parent[name] = new JsonObject();
        }

        if (parent[name] is JsonObject schema)
        {
            Schema(schema, pointer, diagnostics);
        }
    }

    private static void Schema(JsonObject schema, string pointer, List<ApiDiagnostic> diagnostics)
    {
        // Members next to '$ref' are reported with the references.
        if (!schema.ContainsKey("$ref"))
        {
            foreach (var key in schema.Select(static member => member.Key))
            {
                if (!_keywords.Contains(key) && !key.StartsWith("x-", StringComparison.Ordinal))
                {
                    Unsupported(diagnostics, Append(pointer, key), $"'{key}' is not supported and ignored");
                }
            }
        }

        // The reader would take it for a reference.
        _ = schema.Remove("$dynamicRef");

        // The reader keeps 'const' as a string only; an 'enum' with one value means the same and keeps the type.
        if (schema.TryGetPropertyValue("const", out var constant))
        {
            _ = schema.Remove("const");
            _ = schema.Remove("enum");

            if (constant is null)
            {
                schema["type"] = "null";
            }
            else
            {
                schema["enum"] = new JsonArray(constant.DeepClone());
            }
        }

        // The only value of the type 'null' is the one to respond with.
        if (IsNullType(schema["type"]) && !schema.ContainsKey("default"))
        {
            schema["default"] = null;
        }

        Stricter(schema, "minimum", "exclusiveMinimum", direction: 1);
        Stricter(schema, "maximum", "exclusiveMaximum", direction: -1);

        foreach (var property in (schema["properties"] as JsonObject)?.ToList() ?? [])
        {
            Schema(
                (JsonObject)schema["properties"]!,
                property.Key,
                Append(pointer + "/properties", property.Key),
                diagnostics
            );
        }

        Schema(schema, "items", pointer + "/items", diagnostics);

        foreach (var key in new[] { "additionalProperties", "not" })
        {
            if (schema[key] is JsonObject nested)
            {
                Schema(nested, Append(pointer, key), diagnostics);
            }
        }

        foreach (var key in new[] { "allOf", "anyOf", "oneOf" })
        {
            var index = 0;

            foreach (var nested in schema[key] as JsonArray ?? [])
            {
                if (nested is JsonObject entry)
                {
                    Schema(entry, $"{pointer}/{key}/{index}", diagnostics);
                }

                index++;
            }
        }
    }

    private static bool IsNullType(JsonNode? type) =>
        type is JsonArray { Count: 1 } array
            ? IsNullType(array[0])
            : type is JsonValue value && value.TryGetValue<string>(out var name) && name == "null";

    /// <summary>Both limits are independent since 3.1, the model evaluates one of them.</summary>
    private static void Stricter(JsonObject schema, string inclusive, string exclusive, int direction)
    {
        if (Number(schema[inclusive]) is { } limit && Number(schema[exclusive]) is { } other)
        {
            _ = schema.Remove(other.CompareTo(limit) * direction >= 0 ? inclusive : exclusive);
        }

        static decimal? Number(JsonNode? node) =>
            decimal.TryParse(node?.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? number
                : null;
    }

    private static void Parameters(
        JsonObject owner,
        string pointer,
        JsonObject? shared,
        Inlined inlined,
        List<ApiDiagnostic> diagnostics
    )
    {
        if (owner["parameters"] is not JsonArray parameters)
        {
            return;
        }

        const string Prefix = "#/parameters/";

        for (var index = 0; index < parameters.Count; index++)
        {
            // The reader ignores the 'consumes' of the operation for a referenced body or form field.
            if (
                Text(parameters[index], "$ref") is { } reference
                && reference.StartsWith(Prefix, StringComparison.Ordinal)
                && shared?[reference.Substring(Prefix.Length)] is JsonObject target
                && Text(target, "in") is "body" or "formData"
            )
            {
                if (inlined.Add(reference, target))
                {
                    parameters[index] = target.DeepClone();
                }
                else if (!inlined.Reported)
                {
                    inlined.Reported = true;
                    diagnostics.Add(
                        new(
                            ApiDiagnostic.Invalid,
                            $"{pointer}/parameters/{index}",
                            $"the shared parameters of type 'body' and 'formData' exceed {MaxInlined} characters "
                                + "when copied into their operations"
                        )
                    );
                }
            }
            else
            {
                Parameter(parameters[index], $"{pointer}/parameters/{index}", diagnostics);
            }
        }
    }

    private static void Parameter(JsonNode? node, string pointer, List<ApiDiagnostic> diagnostics)
    {
        if (node is not JsonObject parameter)
        {
            return;
        }

        _ = parameter.Remove(CollectionFormat);

        // The reader rejects these keywords of a parameter. The mock checks none of them in a request anyway.
        _ = parameter.Remove("minItems");

        foreach (var keyword in new[] { "maxItems", "multipleOf", "uniqueItems" })
        {
            var ignored = parameter[keyword] is { } value && value.ToJsonString() != "false";

            if (parameter.Remove(keyword) && ignored)
            {
                Unsupported(diagnostics, Append(pointer, keyword), $"'{keyword}' is not supported and ignored");
            }
        }

        // 'items' may repeat the keyword for nested arrays, which the reader rejects.
        var location = pointer;

        for (var items = parameter["items"] as JsonObject; items is not null; items = items["items"] as JsonObject)
        {
            location += "/items";

            if (items.Remove("collectionFormat"))
            {
                Unsupported(diagnostics, location + "/collectionFormat", "nested 'collectionFormat' is not evaluated");
            }
        }

        if (Text(parameter, "type") != "array")
        {
            return;
        }

        var format = Text(parameter, "collectionFormat");

        // The reader fails on 'tsv', and reads the default 'csv' in the query like 'multi'.
        if (format == "tsv")
        {
            _ = parameter.Remove("collectionFormat");
            parameter[CollectionFormat] = true;
        }
        else if (Text(parameter, "in") == "query" && format is null or "csv")
        {
            parameter[CollectionFormat] = true;
        }
    }

    private static string? Text(JsonNode? node, string name) =>
        node is JsonObject members && members[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : null;

    private static string Append(string pointer, string segment) =>
        pointer + "/" + segment.Replace("~", "~0").Replace("/", "~1");

    private static void Unsupported(List<ApiDiagnostic> diagnostics, string pointer, string message) =>
        diagnostics.Add(new(ApiDiagnostic.Unsupported, pointer, message));
}
