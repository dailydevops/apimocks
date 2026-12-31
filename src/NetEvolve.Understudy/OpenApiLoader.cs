namespace NetEvolve.Understudy;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Microsoft.OpenApi.YamlReader;
using SharpYaml.Serialization;

/// <summary>Converts an OpenAPI definition into the intermediate model. Independent of Roslyn.</summary>
/// <remarks>
/// The definition is untrusted input. External references are never loaded, and the reader limits the nesting depth
/// to 64, which bounds the recursion of this type. Schema references are kept by name and therefore never followed.
/// </remarks>
internal static class OpenApiLoader
{
    public static ApiDefinition Load(string name, string text)
    {
        var diagnostics = new List<ApiDiagnostic>();
        ApiDefinition? definition = null;

        try
        {
            definition = Read(name, text, diagnostics);
        }
#pragma warning disable CA1031 // A broken input file must become a diagnostic, not a generator crash.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            diagnostics.Add(new(ApiDiagnostic.Invalid, "#", exception.Message));
        }

        return (definition ?? new()) with
        {
            Name = name,
            Diagnostics = new(diagnostics.Distinct()),
        };
    }

    private static ApiDefinition? Read(string name, string text, List<ApiDiagnostic> diagnostics)
    {
        var isJson = name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        var settings = new OpenApiReaderSettings { LoadExternalRefs = false };
        settings.AddYamlReader();

        var (document, result) = OpenApiDocument.Parse(text, isJson ? "json" : "yaml", settings);

        if (document is not null && result!.SpecificationVersion != OpenApiSpecVersion.OpenApi3_0)
        {
            var key = result.SpecificationVersion == OpenApiSpecVersion.OpenApi2_0 ? "swagger" : "openapi";
            diagnostics.Add(
                new(ApiDiagnostic.UnsupportedVersion, "#/" + key, "Only OpenAPI 3.0 is supported at the moment")
            );
            return null;
        }

        foreach (var error in result?.Errors ?? [])
        {
            diagnostics.Add(new(ApiDiagnostic.Invalid, Locate(error), error.Message));
        }

        if (document is null || diagnostics.Count > 0)
        {
            if (diagnostics.Count == 0)
            {
                diagnostics.Add(new(ApiDiagnostic.Invalid, "#", "the document could not be read"));
            }

            return null;
        }

        // Warnings about references are covered by the checks of the mapper, at the place of use.
        foreach (var warning in result!.Warnings)
        {
            if (warning.Pointer?.EndsWith("/$ref", StringComparison.Ordinal) != true)
            {
                diagnostics.Add(new(ApiDiagnostic.Unsupported, Normalize(warning.Pointer), warning.Message));
            }
        }

        var raw = ParseTree(text, isJson);
        CheckTree(raw, "#", isNameMap: false, diagnostics);

        if (raw?["paths"] is null)
        {
            diagnostics.Add(new(ApiDiagnostic.Invalid, "#", "no paths found"));
            return null;
        }

        return new Mapper(document, diagnostics).Map();
    }

    private static string Normalize(string? pointer) =>
        pointer is null || !pointer.StartsWith("#/", StringComparison.Ordinal) || pointer.Length == 2 ? "#" : pointer;

    /// <summary>The reader reports unknown members without a pointer, the location is part of the message.</summary>
    private static string Locate(OpenApiError error)
    {
        const string Marker = " is not a valid property at ";
        var split = error.Message.IndexOf(Marker, StringComparison.Ordinal);

        if (split < 0)
        {
            return Normalize(error.Pointer);
        }

        var parent = error.Message.Substring(split + Marker.Length);

        return Append(parent == "#/" ? "#" : parent, error.Message.Substring(0, split));
    }

    private static JsonNode? ParseTree(string text, bool isJson)
    {
        if (isJson)
        {
            return JsonNode.Parse(text);
        }

        var yaml = new YamlStream();
        using var reader = new StringReader(text);
        yaml.Load(reader);
        return yaml.Documents[0].ToJsonNode();
    }

    /// <summary>Finds what the reader drops without notice, and references which must not be loaded.</summary>
    private static void CheckTree(JsonNode? node, string pointer, bool isNameMap, List<ApiDiagnostic> diagnostics)
    {
        if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                CheckTree(array[index], $"{pointer}/{index}", isNameMap: false, diagnostics);
            }
        }

        if (node is not JsonObject members)
        {
            return;
        }

        if (!isNameMap && members["$ref"] is JsonValue value && value.TryGetValue<string>(out var reference))
        {
            CheckReference(members, pointer, reference, diagnostics);
        }

        foreach (var member in members)
        {
            // Data such as examples may contain anything, including "$ref".
            if (!isNameMap && IsData(member.Key))
            {
                continue;
            }

            var child = Append(pointer, member.Key);
            var childIsNameMap =
                !isNameMap
                && member.Key
                    is "callbacks"
                        or "content"
                        or "examples"
                        or "headers"
                        or "links"
                        or "parameters"
                        or "paths"
                        or "properties"
                        or "requestBodies"
                        or "responses"
                        or "schemas";

            if (childIsNameMap && member.Key is "properties" or "schemas" && member.Value is JsonObject schemas)
            {
                foreach (var schema in schemas.Where(static schema => schema.Value is not JsonObject))
                {
                    diagnostics.Add(
                        new(ApiDiagnostic.Invalid, Append(child, schema.Key), "a schema has to be an object")
                    );
                }
            }

            CheckTree(member.Value, child, childIsNameMap, diagnostics);
        }
    }

    private static void CheckReference(
        JsonObject members,
        string pointer,
        string reference,
        List<ApiDiagnostic> diagnostics
    )
    {
        if (!reference.StartsWith("#", StringComparison.Ordinal))
        {
            diagnostics.Add(
                new(
                    ApiDiagnostic.ExternalReference,
                    pointer + "/$ref",
                    $"external reference '{reference}' is not loaded"
                )
            );
            return;
        }

        foreach (var member in members)
        {
            if (member.Key is not ("$ref" or "summary" or "description") && !IsExtension(member.Key))
            {
                diagnostics.Add(
                    new(
                        ApiDiagnostic.Unsupported,
                        Append(pointer, member.Key),
                        $"'{member.Key}' next to '$ref' is ignored"
                    )
                );
            }
        }
    }

    private static bool IsData(string key) => key is "default" or "enum" or "example" or "value" || IsExtension(key);

    private static bool IsExtension(string key) => key.StartsWith("x-", StringComparison.Ordinal);

    private static string Append(string pointer, string segment) =>
        pointer + "/" + segment.Replace("~", "~0").Replace("/", "~1");

    private sealed class Mapper(OpenApiDocument document, List<ApiDiagnostic> diagnostics)
    {
        private const string SchemaPrefix = "#/components/schemas/";

        private bool _securityReported;

        public ApiDefinition Map()
        {
            var components = document.Components;

            if (document.Security?.Count > 0 || components?.SecuritySchemes?.Count > 0)
            {
                ReportSecurity("#/security");
            }

            var operations = new List<ApiOperation>();

            foreach (var path in document.Paths)
            {
                MapPath(path.Key, path.Value, operations);
            }

            var schemas = new List<ApiNamedSchema>();

            foreach (var schema in components?.Schemas ?? new Dictionary<string, IOpenApiSchema>())
            {
                var pointer = Append("#/components/schemas", schema.Key);
                schemas.Add(new(schema.Key, MapSchema(schema.Value, pointer) ?? new()));
            }

            return new()
            {
                BasePath = BasePath(),
                Operations = new(operations),
                Schemas = new(schemas),
            };
        }

        private string BasePath()
        {
            if (document.Servers is not { Count: > 0 } servers)
            {
                return string.Empty;
            }

            var url = servers[0].Url ?? string.Empty;

            foreach (var variable in servers[0].Variables ?? new Dictionary<string, OpenApiServerVariable>())
            {
                url = url.Replace("{" + variable.Key + "}", variable.Value.Default);
            }

            var end = url.IndexOfAny(['?', '#']);
            url = end < 0 ? url : url.Substring(0, end);

            var authority = url.IndexOf("//", StringComparison.Ordinal);

            if (authority >= 0 && (authority == 0 || url[authority - 1] == ':'))
            {
                var path = url.IndexOf('/', authority + 2);
                url = path < 0 ? string.Empty : url.Substring(path);
            }

            url = RemoveDotSegments(url.Trim('/'));

            if (url.IndexOf('{') >= 0)
            {
                Unsupported("#/servers/0/url", "a variable without default stays in the base path");
            }

            return url.Length == 0 ? string.Empty : "/" + url;
        }

        /// <summary>
        /// A relative URL refers to the location of the served document, which is unknown: the root is assumed.
        /// </summary>
        private string RemoveDotSegments(string path)
        {
            var segments = new List<string>();

            foreach (var segment in path.Split('/'))
            {
                if (segment == "..")
                {
                    if (segments.Count == 0)
                    {
                        Unsupported("#/servers/0/url", "'..' above the root is ignored");
                    }
                    else
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }
                }
                else if (segment != ".")
                {
                    segments.Add(segment);
                }
            }

            return string.Join("/", segments);
        }

        private void MapPath(string path, IOpenApiPathItem element, List<ApiOperation> operations)
        {
            var pointer = Append("#/paths", path);

            if (!path.StartsWith("/", StringComparison.Ordinal))
            {
                Invalid(pointer, "a path has to start with '/'");
                return;
            }

            var item = Resolve(element, "pathItems", ref pointer);

            if (item is null)
            {
                return;
            }

            if (item.Servers?.Count > 0)
            {
                Unsupported(pointer + "/servers", "only the first server of the document is used");
            }

            var shared = MapParameters(item.Parameters, pointer);

            foreach (var operation in item.Operations ?? [])
            {
                var method = operation.Key.Method;
#pragma warning disable CA1308 // The keys of a path item are lower case.
                var location = Append(pointer, method.ToLowerInvariant());
#pragma warning restore CA1308
                operations.Add(MapOperation(method.ToUpperInvariant(), path, operation.Value, shared, location));
            }
        }

        private ApiOperation MapOperation(
            string method,
            string path,
            OpenApiOperation operation,
            List<ApiParameter> shared,
            string pointer
        )
        {
            if (operation.Security?.Count > 0)
            {
                ReportSecurity(pointer + "/security");
            }

            if (operation.Callbacks?.Count > 0)
            {
                Unsupported(pointer + "/callbacks", "callbacks are not supported");
            }

            if (operation.Servers?.Count > 0)
            {
                Unsupported(pointer + "/servers", "only the first server of the document is used");
            }

            var own = MapParameters(operation.Parameters, pointer);
            var inherited = shared.Where(parameter =>
                !own.Exists(other => other.In == parameter.In && other.Name == parameter.Name)
            );
            var responses = new List<ApiResponse>();

            foreach (var response in operation.Responses ?? [])
            {
                var location = Append(pointer + "/responses", response.Key);

                if (!IsStatus(response.Key))
                {
                    Invalid(location, "not a status code, a range such as '2XX' or 'default'");
                    continue;
                }

                responses.Add(MapResponse(response.Key, response.Value, location));
            }

            return new()
            {
                Method = method,
                Path = path,
                OperationId = operation.OperationId,
                Parameters = new(inherited.Concat(own)),
                RequestBody = MapRequestBody(operation.RequestBody, pointer + "/requestBody"),
                Responses = new(responses),
            };
        }

        private static bool IsStatus(string status) =>
            status == "default"
            || (
                status.Length == 3
                && status[0] is >= '1' and <= '5'
                && (
                    (status[1] == 'X' && status[2] == 'X')
                    || (status[1] is >= '0' and <= '9' && status[2] is >= '0' and <= '9')
                )
            );

        private List<ApiParameter> MapParameters(IList<IOpenApiParameter>? parameters, string pointer)
        {
            var result = new List<ApiParameter>();

            for (var index = 0; index < (parameters?.Count ?? 0); index++)
            {
                var location = $"{pointer}/parameters/{index}";
                var parameter = Resolve(parameters![index], "parameters", ref location);

                if (parameter is null)
                {
                    continue;
                }

                if (parameter.Name is not { Length: > 0 } name || parameter.In is not { } source)
                {
                    Invalid(location, "a parameter needs 'name' and 'in'");
                    continue;
                }

                ApiParameterLocation? target = source switch
                {
                    ParameterLocation.Path => ApiParameterLocation.Path,
                    ParameterLocation.Query => ApiParameterLocation.Query,
                    ParameterLocation.Header => ApiParameterLocation.Header,
                    ParameterLocation.Cookie => ApiParameterLocation.Cookie,
                    _ => null,
                };

                if (target is not { } known)
                {
                    Invalid(location + "/in", "unknown parameter location");
                    continue;
                }

                var isDefaultStyle = CheckSerialization(parameter, known, location);
                var schema = MapSchema(parameter.Schema, location + "/schema");

                result.Add(new(name, known, parameter.Required, schema, isDefaultStyle));
            }

            return result;
        }

        /// <summary>Reports serializations which are not evaluated.</summary>
        /// <returns>Whether <c>style</c> and <c>explode</c> have their defaults.</returns>
        private bool CheckSerialization(IOpenApiParameter parameter, ApiParameterLocation source, string pointer)
        {
            var form = source is ApiParameterLocation.Query or ApiParameterLocation.Cookie;
            var style = form ? ParameterStyle.Form : ParameterStyle.Simple;

            var isDefault = true;

            if (parameter.Style is { } actual && actual != style)
            {
                isDefault = false;
                Unsupported(pointer + "/style", "only the default style is supported");
            }
            else if (parameter.Explode != form)
            {
                isDefault = false;
                Unsupported(pointer + "/explode", "only the default of 'explode' is supported");
            }

            if (parameter.AllowReserved)
            {
                Unsupported(pointer + "/allowReserved", "'allowReserved' is not evaluated");
            }

#pragma warning disable CS0618 // Deprecated, but still part of OpenAPI 3.0, so it must not be ignored silently.
            if (parameter.AllowEmptyValue)
            {
                Unsupported(pointer + "/allowEmptyValue", "'allowEmptyValue' is not evaluated");
            }
#pragma warning restore CS0618

            if (parameter.Content?.Count > 0)
            {
                Unsupported(pointer + "/content", "parameters described by 'content' are not checked");
            }

            return isDefault;
        }

        private ApiRequestBody? MapRequestBody(IOpenApiRequestBody? element, string pointer)
        {
            if (element is null)
            {
                return null;
            }

            var body = Resolve(element, "requestBodies", ref pointer);

            return body is null ? null : new(body.Required, MapContent(body.Content, pointer));
        }

        private ApiResponse MapResponse(string status, IOpenApiResponse element, string pointer)
        {
            var response = Resolve(element, "responses", ref pointer);

            if (response is null)
            {
                return new(status, default);
            }

            if (response.Headers?.Count > 0)
            {
                Unsupported(pointer + "/headers", "response headers are not sent");
            }

            if (response.Links?.Count > 0)
            {
                Unsupported(pointer + "/links", "links are not supported");
            }

            return new(status, MapContent(response.Content, pointer));
        }

        private EquatableArray<ApiContent> MapContent(IDictionary<string, IOpenApiMediaType>? content, string pointer)
        {
            var result = new List<ApiContent>();

            foreach (var entry in content ?? new Dictionary<string, IOpenApiMediaType>())
            {
                var location = Append(pointer + "/content", entry.Key);
                var type = entry.Key.Split(';')[0].Trim();

                if (EndsWith(type, "/xml") || EndsWith(type, "+xml"))
                {
                    Unsupported(location, "XML is not supported");
                }
                else if (
                    type.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase)
                    || type.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)
                )
                {
                    Unsupported(location, "forms are accepted, their content is not checked");
                }

                if (entry.Value.Encoding?.Count > 0)
                {
                    Unsupported(location + "/encoding", "'encoding' is not evaluated");
                }

                result.Add(
                    new(
                        entry.Key,
                        MapSchema(entry.Value.Schema, location + "/schema"),
                        MapExample(entry.Value, location)
                    )
                );
            }

            return new(result);
        }

        private static bool EndsWith(string type, string suffix) =>
            type.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

        private string? MapExample(IOpenApiMediaType media, string pointer)
        {
            if (media.Example is { } single)
            {
                return ToJson(single);
            }

            if (media.Examples is not { Count: > 0 } examples)
            {
                return null;
            }

            var first = examples.First();
            var location = Append(pointer + "/examples", first.Key);
            var example = Resolve(first.Value, "examples", ref location);

            if (example?.ExternalValue is not null)
            {
                Unsupported(location + "/externalValue", "external examples are not loaded");
            }

            return ToJson(example?.Value);
        }

        private ApiSchema? MapSchema(IOpenApiSchema? element, string pointer)
        {
            if (element is null)
            {
                return null;
            }

            if (element is OpenApiSchemaReference reference)
            {
                return MapReference(reference, pointer);
            }

            var schema = (OpenApiSchema)element;
            ReportKeywords(schema, pointer);

            var type = schema.Type ?? default;
            var properties = new List<ApiNamedSchema>();

            foreach (var property in schema.Properties ?? new Dictionary<string, IOpenApiSchema>())
            {
                var location = Append(pointer + "/properties", property.Key);
                properties.Add(new(property.Key, MapSchema(property.Value, location) ?? new()));
            }

#pragma warning disable CS0618 // 'Example' is the OpenAPI 3.0 keyword, 'Examples' belongs to later versions.
            var example = schema.Example;
#pragma warning restore CS0618

            return new()
            {
                Type = (type & ~JsonSchemaType.Null) switch
                {
                    JsonSchemaType.String => ApiType.String,
                    JsonSchemaType.Integer => ApiType.Integer,
                    JsonSchemaType.Number => ApiType.Number,
                    JsonSchemaType.Boolean => ApiType.Boolean,
                    JsonSchemaType.Array => ApiType.Array,
                    JsonSchemaType.Object => ApiType.Object,
                    _ => ApiType.Any,
                },
                Nullable = (type & JsonSchemaType.Null) != 0,
                Format = schema.Format,
                Properties = new(properties),
                Required = new(schema.Required ?? Enumerable.Empty<string>()),
                Items = MapSchema(schema.Items, pointer + "/items"),
                AdditionalProperties = MapSchema(schema.AdditionalProperties, pointer + "/additionalProperties"),
                AdditionalPropertiesAllowed = schema.AdditionalPropertiesAllowed,
                Enum = new(schema.Enum?.Select(static value => ToJson(value) ?? "null") ?? []),
                Default = ToJson(schema.Default),
                Example = ToJson(example),
                Minimum = schema.Minimum,
                ExclusiveMinimum = schema.ExclusiveMinimum,
                Maximum = schema.Maximum,
                ExclusiveMaximum = schema.ExclusiveMaximum,
                MinLength = schema.MinLength,
                MaxLength = schema.MaxLength,
                MinItems = schema.MinItems,
                Pattern = schema.Pattern,
                ReadOnly = schema.ReadOnly,
                WriteOnly = schema.WriteOnly,
            };
        }

        private ApiSchema MapReference(OpenApiSchemaReference element, string pointer)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            string? first = null;
            var current = element;

            // External references are reported by CheckTree.
            while (current.Reference.ExternalResource is null)
            {
                var target = current.Reference.ReferenceV3 ?? string.Empty;
                var name = target.StartsWith(SchemaPrefix, StringComparison.Ordinal)
                    ? target.Substring(SchemaPrefix.Length)
                    : string.Empty;

                if (!visited.Add(name) || document.Components?.Schemas?.TryGetValue(name, out var next) != true)
                {
                    Invalid(pointer + "/$ref", $"'{target}' cannot be resolved to a schema of 'components'");
                    break;
                }

                first ??= name;

                if (next is not OpenApiSchemaReference alias)
                {
                    break;
                }

                current = alias;
            }

            return new() { Reference = first };
        }

        private void ReportKeywords(OpenApiSchema schema, string pointer)
        {
            (string Keyword, bool Used)[] keywords =
            [
                ("allOf", schema.AllOf?.Count > 0),
                ("oneOf", schema.OneOf?.Count > 0),
                ("anyOf", schema.AnyOf?.Count > 0),
                ("not", schema.Not is not null),
                ("discriminator", schema.Discriminator is not null),
                ("xml", schema.Xml is not null),
                ("multipleOf", schema.MultipleOf is not null),
                ("uniqueItems", schema.UniqueItems == true),
                ("maxItems", schema.MaxItems is not null),
                ("minProperties", schema.MinProperties is not null),
                ("maxProperties", schema.MaxProperties is not null),
            ];

            foreach (var (keyword, used) in keywords)
            {
                if (used)
                {
                    Unsupported($"{pointer}/{keyword}", $"'{keyword}' is not supported and ignored");
                }
            }
        }

        /// <summary>Follows references between components of one kind, bounded to survive cycles.</summary>
        private T? Resolve<T>(T element, string kind, ref string pointer)
            where T : class
        {
            var current = element;

            for (var depth = 0; depth < 16; depth++)
            {
                (BaseOpenApiReference? Reference, object? Target) link = current switch
                {
                    OpenApiPathItemReference item => (item.Reference, item.Target),
                    OpenApiParameterReference item => (item.Reference, item.Target),
                    OpenApiRequestBodyReference item => (item.Reference, item.Target),
                    OpenApiResponseReference item => (item.Reference, item.Target),
                    OpenApiExampleReference item => (item.Reference, item.Target),
                    _ => (null, null),
                };

                if (link.Reference is null)
                {
                    return current;
                }

                // External references are reported by CheckTree.
                if (link.Reference.ExternalResource is not null)
                {
                    return null;
                }

                var target = link.Reference.ReferenceV3 ?? string.Empty;

                if (link.Target is not T next || !target.StartsWith($"#/components/{kind}/", StringComparison.Ordinal))
                {
                    break;
                }

                current = next;
                pointer = target;
            }

            Invalid(pointer + "/$ref", "the reference cannot be resolved");
            return null;
        }

        private static string? ToJson(JsonNode? node) =>
            node is null ? null
            : JsonNullSentinel.IsJsonNullSentinel(node) ? "null"
            : node.ToJsonString();

        private void ReportSecurity(string pointer)
        {
            if (!_securityReported)
            {
                _securityReported = true;
                diagnostics.Add(
                    new(ApiDiagnostic.SecurityNotEvaluated, pointer, "security is not evaluated by the mock")
                );
            }
        }

        private void Invalid(string pointer, string message) =>
            diagnostics.Add(new(ApiDiagnostic.Invalid, pointer, message));

        private void Unsupported(string pointer, string message) =>
            diagnostics.Add(new(ApiDiagnostic.Unsupported, pointer, message));
    }
}
