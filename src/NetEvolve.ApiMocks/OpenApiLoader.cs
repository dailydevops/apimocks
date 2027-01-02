namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Microsoft.OpenApi.YamlReader;
using SharpYaml.Serialization;

/// <summary>Converts an OpenAPI definition into the intermediate model. Independent of Roslyn.</summary>
/// <remarks>
/// The definition is untrusted input. External references are never loaded, and the reader limits the nesting depth
/// to 64 (SharpYaml and <c>JsonNode</c> alike), which bounds the recursion of this type. Schema references are kept by name and therefore never followed.
/// </remarks>
internal static class OpenApiLoader
{
    public static ApiDefinition Load(string name, string text) => Load(name, text, name, _noFiles);

    /// <summary>With the other files the definition may reference.</summary>
    /// <param name="name">File name of the definition.</param>
    /// <param name="text">Content of the definition.</param>
    /// <param name="path">Full path of the definition, relative references start there.</param>
    /// <param name="files">Text of the other files by <see cref="ReferenceBundler.Normalize"/>.</param>
    public static ApiDefinition Load(string name, string text, string path, IReadOnlyDictionary<string, string> files)
    {
        var diagnostics = new List<ApiDiagnostic>();
        ApiDefinition? definition = null;

        try
        {
            definition = Read(name, text, ReferenceBundler.Normalize(path), files, diagnostics);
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

    private static readonly Dictionary<string, string> _noFiles = new(StringComparer.Ordinal);

    /// <summary>
    /// The regular expressions of Microsoft.OpenApi end after 100 ms of wall-clock time. On a busy machine that happens
    /// to a harmless expression, so the definition is parsed again.
    /// </summary>
    internal static T RetryOnRegexTimeout<T>(Func<T> parse)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return parse();
            }
            catch (RegexMatchTimeoutException) when (attempt < 5) { }
        }
    }

    private static bool IsJson(string name) => name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static ApiDefinition? Read(
        string name,
        string text,
        string path,
        IReadOnlyDictionary<string, string> files,
        List<ApiDiagnostic> diagnostics
    )
    {
        var isJson = IsJson(name);
        var settings = new OpenApiReaderSettings { LoadExternalRefs = false };
        settings.AddYamlReader();

        // The rule ignores the method: GET '/a/{x}' and DELETE '/a/{y}' are distinct requests. Paths which share a
        // method are found by the response emitter, which mocks the first one and reports a warning.
        settings.RuleSet = ValidationRuleSet.GetDefaultRuleSet();
        settings.RuleSet.Remove("PathMustBeUnique");

        var raw = TryParseTree(text, isJson);
        var version = Version(raw, out var isSwagger);
        var isModern = !isSwagger && version is not null && !version.StartsWith("3.0", StringComparison.Ordinal);
        var tree = new List<ApiDiagnostic>();
        var bundled =
            raw is JsonObject definitionTree
            && ReferenceBundler.Bundle(
                definitionTree,
                path,
                files,
                static (file, content) => TryParseTree(content, IsJson(file)),
                isSwagger,
                tree
            );

        CheckTree(raw, "#", isNameMap: false, new(isSwagger, isModern), tree);

        // The reader gets a rewritten definition where it would lose or reject what the version allows.
        if (raw is JsonObject root && (isSwagger || isModern || bundled))
        {
            if (isSwagger)
            {
                SpecNormalizer.Swagger(root, tree);
            }
            else if (isModern)
            {
                SpecNormalizer.Schemas(root, "#", isNameMap: false, tree);
            }
        }

        OpenApiDocument? document;
        OpenApiDiagnostic? result;

        try
        {
            // The tree which is already read is not written and parsed again. Without one the reader names the error.
            (document, result) = RetryOnRegexTimeout(() =>
                raw is JsonObject
                    ? Read(new OpenApiJsonReader().Read(raw, new Uri(OpenApiConstants.BaseRegistryUri), settings))
                    : Read(OpenApiDocument.Parse(text, isJson ? "json" : "yaml", settings))
            );
        }
        catch (OpenApiUnsupportedSpecVersionException exception)
        {
            var key = isSwagger ? "swagger" : "openapi";
            diagnostics.Add(new(ApiDiagnostic.UnsupportedVersion, "#/" + key, exception.Message));
            return null;
        }

        foreach (var error in result?.Errors ?? [])
        {
            var pointer = Locate(error);
            var keyword = pointer.Substring(pointer.LastIndexOf('/') + 1);

            // 3.0 and Swagger 2.0 do not know the keywords of JSON Schema. The mock ignores them like 3.1 and 3.2.
            if (
                keyword is "if" or "then" or "else" or "$dynamicRef" or "patternProperties"
                && error.Message.Contains(" is not a valid property at ")
            )
            {
                tree.Add(new(ApiDiagnostic.Unsupported, pointer, $"'{keyword}' is not supported and ignored"));
                continue;
            }

            // Such a union still works: responses always name the variant, requests without the property are rejected.
            if (error.Message.Contains("in the discriminator"))
            {
                tree.Add(new(ApiDiagnostic.Unsupported, pointer, "the discriminator property should be required"));
                continue;
            }

            diagnostics.Add(new(ApiDiagnostic.Invalid, pointer, error.Message));
        }

        if (document is null || diagnostics.Count > 0)
        {
            diagnostics.AddRange(tree);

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

        diagnostics.AddRange(tree);

        if (raw?["paths"] is null && !(isModern && raw?["webhooks"] is not null))
        {
            diagnostics.Add(new(ApiDiagnostic.Invalid, "#", "no paths found"));
            return null;
        }

        var definition = SchemaComposer.Compose(new Mapper(document, isSwagger, diagnostics).Map(), diagnostics);

        ExampleValidator.Check(definition, diagnostics);

        if (isSwagger)
        {
            // The reader moves these members, the diagnostics name the place in the definition.
            for (var index = 0; index < diagnostics.Count; index++)
            {
                diagnostics[index] = diagnostics[index] with { Pointer = SwaggerPointer(diagnostics[index].Pointer) };
            }
        }

        return definition;
    }

    private static (OpenApiDocument?, OpenApiDiagnostic?) Read(ReadResult result) =>
        (result.Document, result.Diagnostic);

    private static string? Version(JsonNode? raw, out bool isSwagger)
    {
        var members = raw as JsonObject;
        isSwagger = members?["swagger"] is not null;
        return (members?["swagger"] ?? members?["openapi"])?.ToString();
    }

    private static string SwaggerPointer(string pointer) =>
        pointer
            .Replace("#/components/schemas", "#/definitions")
            .Replace("#/components/parameters", "#/parameters")
            .Replace("#/components/responses", "#/responses");

    /// <summary><see langword="null"/> for a broken definition, which the reader reports.</summary>
    private static JsonNode? TryParseTree(string text, bool isJson)
    {
        try
        {
            return ParseTree(text, isJson);
        }
#pragma warning disable CA1031 // The reader reports what is wrong.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return null;
        }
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
    private static void CheckTree(
        JsonNode? node,
        string pointer,
        bool isNameMap,
        (bool IsSwagger, bool IsModern) version,
        List<ApiDiagnostic> diagnostics
    )
    {
        if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                CheckTree(array[index], $"{pointer}/{index}", isNameMap: false, version, diagnostics);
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
            // In Swagger 2.0 'examples' maps media types to values, in a schema of 3.1 it is a list of values.
            if (
                !isNameMap
                && (
                    IsData(member.Key) || (member.Key == "examples" && (version.IsSwagger || member.Value is JsonArray))
                )
            )
            {
                continue;
            }

            var child = Append(pointer, member.Key);
            var childIsNameMap = !isNameMap && IsNameMap(member.Key);

            if (
                childIsNameMap
                && member.Key is "properties" or "schemas" or "definitions"
                && member.Value is JsonObject schemas
            )
            {
                // Boolean schemas are allowed since 3.1.
                foreach (
                    var schema in schemas.Where(schema =>
                        schema.Value is not JsonObject
                        && !(
                            version.IsModern
                            && schema.Value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False
                        )
                    )
                )
                {
                    diagnostics.Add(
                        new(ApiDiagnostic.Invalid, Append(child, schema.Key), "a schema has to be an object")
                    );
                }
            }

            CheckTree(member.Value, child, childIsNameMap, version, diagnostics);
        }
    }

    private static void CheckReference(
        JsonObject members,
        string pointer,
        string reference,
        List<ApiDiagnostic> diagnostics
    )
    {
        // The bundler has reported what it could not copy.
        if (!reference.StartsWith("#", StringComparison.Ordinal))
        {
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

    /// <summary>Members whose keys are names chosen by the definition.</summary>
    internal static bool IsNameMap(string key) =>
        key
            is "additionalOperations"
                or "callbacks"
                or "content"
                or "definitions"
                or "examples"
                or "headers"
                or "links"
                or "mediaTypes"
                or "parameters"
                or "pathItems"
                or "paths"
                or "properties"
                or "requestBodies"
                or "responses"
                or "schemas"
                or "webhooks";

    /// <summary>Members whose values are data and may contain anything.</summary>
    internal static bool IsData(string key) =>
        key is "const" or "dataValue" or "default" or "enum" or "example" or "value" || IsExtension(key);

    private static bool IsExtension(string key) => key.StartsWith("x-", StringComparison.Ordinal);

    private static string Append(string pointer, string segment) =>
        pointer + "/" + segment.Replace("~", "~0").Replace("/", "~1");

    private sealed class Mapper(OpenApiDocument document, bool isSwagger, List<ApiDiagnostic> diagnostics)
    {
        private const string SchemaPrefix = "#/components/schemas/";

        private bool _securityReported;
        private readonly SortedSet<string> _constraints = new(StringComparer.Ordinal);

        public ApiDefinition Map()
        {
            var components = document.Components;

            if (document.Security?.Count > 0 || components?.SecuritySchemes?.Count > 0)
            {
                ReportSecurity("#/security");
            }

            if (document.Webhooks?.Count > 0)
            {
                Unsupported("#/webhooks", "webhooks are not supported");
            }

            if (
                document.JsonSchemaDialect is { } dialect
                && !dialect.OriginalString.StartsWith("https://spec.openapis.org/oas/", StringComparison.Ordinal)
            )
            {
                Unsupported("#/jsonSchemaDialect", "other dialects than the one of OpenAPI are not evaluated");
            }

            var operations = new List<ApiOperation>();

            foreach (var path in document.Paths ?? [])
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
                UncheckedConstraints = string.Join(", ", _constraints.Select(static keyword => $"'{keyword}'")),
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

                if (source == ParameterLocation.QueryString)
                {
                    Unsupported(location + "/in", "'querystring' parameters are not checked");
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
                var examples = Examples(parameter.Example, parameter.Examples);

                var multiSegment = known == ApiParameterLocation.Path && IsMultiSegment(parameter);

                result.Add(new(name, known, parameter.Required, schema, isDefaultStyle, new(examples), multiSegment));
            }

            return result;
        }

        // OpenAPI cannot say that a path parameter takes '/'. GitHub and Azure mark it with an extension.
        private static bool IsMultiSegment(IOpenApiParameter parameter) =>
            parameter.AllowReserved
            || IsTrue(parameter, "x-multi-segment")
            || IsTrue(parameter, "x-ms-skip-url-encoding");

        private static bool IsTrue(IOpenApiParameter parameter, string extension) =>
            parameter.Extensions?.TryGetValue(extension, out var value) == true
            && value is JsonNodeExtension { Node: { } node }
            && node.GetValueKind() == System.Text.Json.JsonValueKind.True;

        /// <summary>Reports serializations which are not evaluated.</summary>
        /// <returns>Whether <c>style</c> and <c>explode</c> have their defaults.</returns>
        private bool CheckSerialization(IOpenApiParameter parameter, ApiParameterLocation source, string pointer)
        {
            var form = source is ApiParameterLocation.Query or ApiParameterLocation.Cookie;
            var style = form ? ParameterStyle.Form : ParameterStyle.Simple;

            var isDefault = true;

            if (parameter.Extensions?.ContainsKey(SpecNormalizer.CollectionFormat) == true)
            {
                isDefault = false;
                Unsupported(pointer + "/collectionFormat", "of the arrays in the query only 'multi' is supported");
            }
            else if (parameter.Style is { } actual && actual != style)
            {
                isDefault = false;
                Unsupported(pointer + "/style", "only the default style is supported");
            }
            else if (parameter.Explode != form)
            {
                isDefault = false;
                Unsupported(pointer + "/explode", "only the default of 'explode' is supported");
            }

            if (parameter.AllowReserved && source != ApiParameterLocation.Path)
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

        private void CollectConstraints(OpenApiSchema schema)
        {
            Add(schema.Minimum ?? schema.ExclusiveMinimum, "minimum");
            Add(schema.Maximum ?? schema.ExclusiveMaximum, "maximum");
            Add(schema.MinLength, "minLength");
            Add(schema.MaxLength, "maxLength");
            Add(schema.Pattern, "pattern");
            Add(schema.MinItems, "minItems");

            void Add(object? value, string keyword)
            {
                if (value is not null)
                {
                    _ = _constraints.Add(keyword);
                }
            }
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

            // Swagger 2.0 has 'produces' for every response, also for one without a body.
            var content = isSwagger
                ? response
                    .Content?.Where(static entry =>
                        entry.Value.Schema is not null
                        || entry.Value.Example is not null
                        || entry.Value.Examples?.Count > 0
                    )
                    .ToDictionary(static entry => entry.Key, static entry => entry.Value)
                : response.Content;

            return new(status, MapContent(content, pointer));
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

                var media = entry.Value;

                if (media is OpenApiMediaTypeReference)
                {
                    var target = location;

                    if (Resolve(media, "mediaTypes", ref target) is not { } resolved)
                    {
                        continue;
                    }

                    media = resolved;
                }

                if (
                    media.ItemSchema is not null
                    || media.ItemEncoding is not null
                    || media.PrefixEncoding?.Count > 0
                    || type.ToUpperInvariant()
                        is "TEXT/EVENT-STREAM"
                            or "APPLICATION/JSONL"
                            or "APPLICATION/X-NDJSON"
                            or "APPLICATION/JSON-SEQ"
                )
                {
                    Unsupported(location, "streaming is not supported");
                }

                if (media.Encoding?.Count > 0)
                {
                    Unsupported(location + "/encoding", "'encoding' is not evaluated");
                }

                var example = MapExample(media, location);
                var all = Examples(media.Example, media.Examples).ToList();
                // The first named example may have no inline value: then the next one takes its place.
                example ??= all.FirstOrDefault();
                var others = all.Skip(1);
                result.Add(new(entry.Key, MapSchema(media.Schema, location + "/schema"), example, new(others)));
            }

            return new(result);
        }

        private static bool EndsWith(string type, string suffix) =>
            type.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

        /// <summary>Every example written in the definition, in its order.</summary>
        private static IEnumerable<string> Examples(JsonNode? single, IDictionary<string, IOpenApiExample>? named) =>
            new[] { ToJson(single) }
                .Concat(
                    (named ?? new Dictionary<string, IOpenApiExample>()).Values.Select(static x =>
                        ToJson(x.DataValue ?? x.Value)
                    )
                )
                .OfType<string>();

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

            if (example?.SerializedValue is not null)
            {
                Unsupported(location + "/serializedValue", "serialized examples are not evaluated");
            }

            return ToJson(example?.DataValue ?? example?.Value);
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
            CollectConstraints(schema);

            var type = schema.Type ?? default;
            var types = (int)(type & ~JsonSchemaType.Null);

            if ((types & (types - 1)) != 0)
            {
                Unsupported(pointer + "/type", "several types are not supported, any value is accepted");
            }
            var properties = new List<ApiNamedSchema>();

            foreach (var property in schema.Properties ?? new Dictionary<string, IOpenApiSchema>())
            {
                var location = Append(pointer + "/properties", property.Key);
                properties.Add(new(property.Key, MapSchema(property.Value, location) ?? new()));
            }

#pragma warning disable CS0618 // 'Example' is the OpenAPI 3.0 keyword, 'Examples' belongs to later versions.
            var example = schema.Example ?? schema.Examples?.FirstOrDefault();
#pragma warning restore CS0618

            return new()
            {
                Type = MapType(type & ~JsonSchemaType.Null),
                Types = new(
                    (types & (types - 1)) == 0
                        ? []
                        : _simpleTypes.Where(x => (type & x) != 0).Select(static x => MapType(x))
                ),
                Nullable = (type & JsonSchemaType.Null) != 0,
                Format = schema.Format,
                Properties = new(properties),
                Required = new(schema.Required ?? Enumerable.Empty<string>()),
                Items = MapSchema(schema.Items, pointer + "/items"),
                AdditionalProperties = MapSchema(schema.AdditionalProperties, pointer + "/additionalProperties"),
                AdditionalPropertiesAllowed = schema.AdditionalPropertiesAllowed,
                AllOf = new(MapAll(schema.AllOf, pointer + "/allOf")),
                OneOf = new(MapAll(schema.OneOf, pointer + "/oneOf").Concat(MapAll(schema.AnyOf, pointer + "/anyOf"))),
                IsAnyOf = schema.AnyOf?.Count > 0 && schema.OneOf is not { Count: > 0 },
                Discriminator = IsUnion(schema) ? schema.Discriminator?.PropertyName : null,
                Mapping = new(IsUnion(schema) ? MapMapping(schema.Discriminator) : []),
                Enum = new(schema.Enum?.Select(static value => ToJson(value) ?? "null") ?? []),
                Default = ToJson(schema.Default),
                Example = ToJson(example),
#pragma warning disable CS0618 // See above.
                OtherExamples = new(schema.Examples?.Skip(1).Select(ToJson).OfType<string>() ?? []),
#pragma warning restore CS0618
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

        private static readonly JsonSchemaType[] _simpleTypes =
        [
            JsonSchemaType.String,
            JsonSchemaType.Integer,
            JsonSchemaType.Number,
            JsonSchemaType.Boolean,
            JsonSchemaType.Array,
            JsonSchemaType.Object,
        ];

        private static ApiType MapType(JsonSchemaType type) =>
            type switch
            {
                JsonSchemaType.String => ApiType.String,
                JsonSchemaType.Integer => ApiType.Integer,
                JsonSchemaType.Number => ApiType.Number,
                JsonSchemaType.Boolean => ApiType.Boolean,
                JsonSchemaType.Array => ApiType.Array,
                JsonSchemaType.Object => ApiType.Object,
                _ => ApiType.Any,
            };

        private static bool IsUnion(OpenApiSchema schema) => schema.OneOf?.Count > 0 || schema.AnyOf?.Count > 0;

        private List<ApiSchema> MapAll(IList<IOpenApiSchema>? schemas, string pointer) =>
            (schemas ?? []).Select((schema, index) => MapSchema(schema, $"{pointer}/{index}") ?? new()).ToList();

        private static IEnumerable<ApiVariant> MapMapping(OpenApiDiscriminator? discriminator) =>
            (discriminator?.Mapping ?? new Dictionary<string, OpenApiSchemaReference>()).Select(static entry =>
            {
                var reference = entry.Value.Reference;
                var target = reference.ReferenceV3 ?? string.Empty;

                // The reader takes a bare schema name for an external resource.
                return new ApiVariant(
                    entry.Key,
                    reference.ExternalResource
                        ?? (
                            target.StartsWith(SchemaPrefix, StringComparison.Ordinal)
                                ? target.Substring(SchemaPrefix.Length)
                                : target
                        )
                );
            });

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
                ("anyOf", schema.OneOf?.Count > 0 && schema.AnyOf?.Count > 0),
                ("not", schema.Not is not null),
                ("discriminator", schema.Discriminator is not null && !IsUnion(schema)),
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
                    OpenApiMediaTypeReference item => (item.Reference, item.Target),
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
