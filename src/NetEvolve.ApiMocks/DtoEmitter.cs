namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using NetEvolve.CodeBuilder;

/// <summary>Generates DTOs and their JSON code for one definition.</summary>
/// <remarks>
/// Names and values of the definition are untrusted: identifiers consist of letters and digits only, everything else
/// appears in the code solely as an escaped literal.
/// </remarks>
internal sealed class DtoEmitter
{
    private const string Element = "global::System.Text.Json.JsonElement";
    private const string Token = "global::System.Text.Json.JsonTokenType.";

    // Bounds the recursion of this type over chains of array and dictionary schemas in 'components'.
    private const int MaxNesting = 32;

    private readonly ApiDefinition _definition;
    private readonly string _space;
    private readonly Dictionary<string, ApiSchema> _components = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _componentNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Shape> _componentShapes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _visiting = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _known = new(StringComparer.Ordinal);
    private readonly HashSet<string> _types = new(StringComparer.Ordinal) { "Definition", "Json" };
    private readonly Dictionary<string, int> _helpers = new(StringComparer.Ordinal);
    private readonly Queue<(string Type, ApiSchema Schema, string Pointer)> _classes = new();
    private readonly HashSet<string> _variants = new(StringComparer.Ordinal);
    private readonly HashSet<string> _classNames = new(StringComparer.Ordinal);
    private readonly List<(string Class, string Interface)> _implementations = [];
    private readonly List<ApiDiagnostic> _diagnostics = [];
    private readonly CSharpCodeBuilder _dtos = new();
    private readonly CSharpCodeBuilder _json = new();

    private DtoEmitter(ApiDefinition definition, string space)
    {
        _definition = definition;
        _space = space;
    }

    public static DtoResult Emit(ApiDefinition definition, string space, string name, bool bodyTypes)
    {
        var emitter = new DtoEmitter(definition, space);

        // The scenario types share the namespace.
        _ = emitter._types.Add("I" + name + "Scenario");
        _ = emitter._types.Add("I" + name + "Behavior");
        _ = emitter._types.Add(name + "ScenarioBuilder");
        _ = emitter._types.Add(name + "BehaviorBuilder");
        _ = emitter._types.Add(name + "Mock");

        return emitter.Run(bodyTypes ? name : null, name + "ScenarioBuilder");
    }

    private DtoResult Run(string? bodyTypes, string builder)
    {
        // Component names first, so that no generated name of an inline schema can take one.
        foreach (var schema in _definition.Schemas)
        {
            _components[schema.Name] = schema.Schema;
            _componentNames[schema.Name] = Unique(_types, Pascal(schema.Name, "Schema"));
        }

        foreach (var variant in Unions(_definition).SelectMany(x => x.Variants))
        {
            _ = _variants.Add(_componentNames[variant.Component]);
        }

        var rootNames = new HashSet<string>(StringComparer.Ordinal);
        var roots = new Dictionary<(int, string), DtoRoot>();

        foreach (var schema in _definition.Schemas)
        {
            _ = Root(Unique(rootNames, _componentNames[schema.Name]), Component(schema.Name, 0));
        }

        // An operation becomes a property and a nested class of the scenario builder, next to these members.
        var members = new HashSet<string>(StringComparer.Ordinal)
        {
            builder,
            // The members of the behavior builder, which uses the same names for the operations.
            "Behavior",
            "Body",
            "Delete",
            "Get",
            "Head",
            "Members",
            "Method",
            "Options",
            "Parameters",
            "Patch",
            "Post",
            "Put",
            "Query",
            "Rules",
            "Trace",
            "AddTo",
            "Equals",
            "Finalize",
            "GetHashCode",
            "GetType",
            "MemberwiseClone",
            "ReferenceEquals",
            "ToString",
        };
        var operations = new List<string>();

        for (var index = 0; index < _definition.Operations.Count; index++)
        {
            var operation = _definition.Operations[index];
#pragma warning disable CA1308 // Methods and the keys of a path item are lower case.
            var method = operation.Method.ToLowerInvariant();
#pragma warning restore CA1308
            var name = Member(members, Pascal(operation.OperationId ?? method + " " + operation.Path, "Operation"));
            operations.Add(name);
            var pointer = "#/paths/" + Escape(operation.Path) + "/" + method;

            foreach (var parameter in operation.Parameters)
            {
                // No type is emitted for a parameter, the handler checks it against a list of the values.
                if (parameter.Schema is { } schema)
                {
                    var values = schema.Items ?? schema;

                    if (values.Enum.Count > 0 && EnumValues(values, out _, out _) is null)
                    {
                        ReportEnum(pointer);
                    }
                }
            }

            Bodies(operation.RequestBody?.Content, "Request", name + "Request", pointer + "/requestBody");

            foreach (var response in operation.Responses)
            {
                Bodies(
                    response.Content,
                    response.Status,
                    name + "Response" + Pascal(response.Status, "Status").TrimStart('_'),
                    pointer + "/responses/" + response.Status
                );
            }

            void Bodies(EquatableArray<ApiContent>? content, string part, string hint, string location)
            {
                foreach (var entry in content ?? default)
                {
                    if (entry.Schema is { } schema && IsJson(entry.ContentType))
                    {
                        // Only the first media type of a part is served, further ones need no methods.
                        var root = Unique(rootNames, hint);
                        var shape = ShapeOf(schema, root, location, 0);

                        if (!roots.ContainsKey((index, part)))
                        {
                            roots.Add((index, part), Root(root, shape));
                        }
                    }
                }
            }
        }

        while (_classes.Count > 0)
        {
            var (type, schema, pointer) = _classes.Dequeue();
            Class(type, schema, pointer);
        }

        if (bodyTypes is not null)
        {
            Bodies(bodyTypes, roots, operations);
        }

        // A union may be found after its variants, so the interfaces are added in a second part of the class.
        foreach (var variant in _implementations.Distinct().GroupBy(x => x.Class, x => x.Interface))
        {
            var type = variant.Key.Substring(variant.Key.LastIndexOf('.') + 1);
            _ = _dtos.AppendInterpolated(
                $"    public sealed partial class {type} : {string.Join(", ", variant)}\n    {{\n    }}\n\n"
            );
        }

        var source =
            ApiMocksGenerator.Header
            + "#nullable enable\n#pragma warning disable CS1591\nnamespace "
            + _space
            + "\n{\n"
            + _dtos
            + "    public static class Json\n    {\n"
            + _json
            + Helpers
            + "    }\n}\n";

        return new(source, roots, operations, _diagnostics);
    }

    /// <summary>Marks the classes which are request bodies, for the body rules of behaviors.</summary>
    private void Bodies(string definition, Dictionary<(int, string), DtoRoot> roots, List<string> operations)
    {
        // Only classes: a list, a value or the interface of a union cannot implement the static members.
        foreach (
            var body in roots
                .Where(x => x.Key.Item2 == "Request" && _classNames.Contains(x.Value.Type.TrimEnd('?')))
                .GroupBy(x => x.Value.Type.TrimEnd('?'), x => (Index: x.Key.Item1, Root: x.Value.Name))
        )
        {
            var type = body.Key.Substring(body.Key.LastIndexOf('.') + 1);
            var names = string.Concat(
                body.OrderBy(x => x.Index).Select(x => $" {Literal(definition + "." + operations[x.Index])},")
            );
            var contract = $"global::NetEvolve.ApiMocks.Runtime.IMockBody<{body.Key}>";

            // Static members, only used as type arguments: nothing is left of them without a body rule.
            _ = _dtos.AppendInterpolated(
                $"    public sealed partial class {type} : {contract}\n    {{\n"
                    + $"        static global::System.Collections.Generic.IReadOnlyList<string> {contract}.Operations =>\n"
                    + $"            new string[] {{{names} }};\n\n"
                    + $"        static {body.Key} {contract}.Read(global::System.ReadOnlyMemory<byte> body) =>\n"
                    + $"            global::{_space}.Json.Read{body.First().Root}(body);\n    }}\n\n"
            );
        }
    }

    /// <summary>All unions, so that a variant is a class even before its union is emitted.</summary>
    private static IEnumerable<ApiSchema> Unions(ApiDefinition definition)
    {
        var pending = new Stack<ApiSchema?>(
            definition
                .Schemas.Select(x => x.Schema)
                .Concat(
                    definition.Operations.SelectMany(operation =>
                        operation
                            .Parameters.Select(x => x.Schema)
                            .Concat(
                                (operation.RequestBody?.Content ?? default)
                                    .Concat(operation.Responses.SelectMany(x => x.Content))
                                    .Select(x => x.Schema)
                            )
                            .OfType<ApiSchema>()
                    )
                )
        );

        while (pending.Count > 0)
        {
            if (pending.Pop() is not { } schema)
            {
                continue;
            }

            if (schema.Variants.Count > 0)
            {
                yield return schema;
            }

            pending.Push(schema.Items);
            pending.Push(schema.AdditionalProperties);

            foreach (var property in schema.Properties)
            {
                pending.Push(property.Schema);
            }
        }
    }

    internal static bool IsJson(string contentType)
    {
        var type = contentType.Split(';')[0].Trim();

        return type.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || type.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    private DtoRoot Root(string name, Shape shape)
    {
        var type = shape.Declared;
        // Before the append: it writes into the same builder while its holes are evaluated.
        var helper = Helper(shape);
        _ = _json.AppendInterpolated(
            $$"""
                    public static {{type}} Read{{name}}(global::System.ReadOnlyMemory<byte> utf8Json)
                    {
                        var reader = _Start(utf8Json.Span);
                        try
                        {
                            var value = R{{helper}}(ref reader, null);
                            _End(ref reader);
                            return value;
                        }
                        catch (global::System.Text.Json.JsonException)
                        {
                            // Rejected: read again, this time with the paths for the message.
                            reader = _Start(utf8Json.Span);
                            _ = R{{helper}}(ref reader, "$");
                            _End(ref reader);
                            throw;
                        }
                    }

                    public static byte[] Write{{name}}({{type}} value)
                    {
                        var buffer = new global::System.Buffers.ArrayBufferWriter<byte>();
                        using (var writer = new global::System.Text.Json.Utf8JsonWriter(buffer, _WriterOptions))
                        {
                            W{{helper}}(writer, value);
                        }

                        return buffer.WrittenSpan.ToArray();
                    }


            """
        );

        return new(name, type);
    }

    /// <summary>C# type of a schema and how its non-null value is read and written.</summary>
    private sealed record Shape(string Type, string Read, string Write, bool Nullable = false)
    {
        public string Declared => Nullable ? Type + "?" : Type;
    }

    private Shape Component(string name, int nesting)
    {
        if (_componentShapes.TryGetValue(name, out var known))
        {
            return known;
        }

        var pointer = "#/components/schemas/" + Escape(name);

        if (!_components.TryGetValue(name, out var schema) || !_visiting.Add(name))
        {
            return Untyped(pointer, "a recursive array, dictionary or alias has no C# type");
        }

        // The name was reserved for exactly this schema.
        _ = _types.Remove(_componentNames[name]);
        var shape = ShapeOf(schema, _componentNames[name], pointer, nesting);
        _ = _visiting.Remove(name);
        _componentShapes[name] = shape;

        return shape;
    }

    private Shape Untyped(string pointer, string reason)
    {
        _diagnostics.Add(new(ApiDiagnostic.Unsupported, pointer, reason + ", it is a JsonElement"));

        return Any();
    }

    private static Shape Any() => new(Element, Element + ".ParseValue(ref reader)", "value.WriteTo(writer);");

    private Shape ShapeOf(ApiSchema schema, string hint, string pointer, int nesting)
    {
        if (nesting > MaxNesting)
        {
            return Untyped(pointer, "the schema is nested too deeply");
        }

        if (schema.Reference is { } reference)
        {
            var target = Component(reference, nesting + 1);

            // 'nullable' next to a composed reference.
            return schema.Nullable && target.Type != Element ? target with { Nullable = true } : target;
        }

        if (schema.Variants.Count > 0)
        {
            return Union(schema, hint, nesting);
        }

        if (schema.IsChoice)
        {
            return Choice(schema, hint, pointer, nesting);
        }

        // The composer has reported it.
        if (schema.OneOf.Count > 0)
        {
            return Any();
        }

        if (schema.Enum.Count > 0 && Enumeration(schema, hint, pointer) is { } enumeration)
        {
            return enumeration;
        }

        var shape = schema.Type switch
        {
            ApiType.String => Text(schema.Format),
            ApiType.Integer => schema.Format == "int32" ? Number("int", "Int32") : Number("long", "Int64"),
            ApiType.Number => schema.Format switch
            {
                "float" => Number("float", "Single"),
                "decimal" => Number("decimal", "Decimal"),
                _ => Number("double", "Double"),
            },
            ApiType.Boolean => new("bool", "_Boolean(ref reader, path)", "writer.WriteBooleanValue(value);"),
            _ => null,
        };

        if (shape is null)
        {
            // The name of a component is free while its own schema is shaped, an inline one cannot take it over.
            var isVariant = _variants.Contains(hint) && !_types.Contains(hint);
            var isObject =
                isVariant
                || schema.Type == ApiType.Object
                || (
                    schema.Type == ApiType.Any
                    && (schema.Properties.Count > 0 || schema.AdditionalProperties is not null)
                );

            if (schema.Type == ApiType.Array || (schema.Type == ApiType.Any && schema.Items is not null))
            {
                shape = List(
                    schema.Items is null ? Any() : ShapeOf(schema.Items, hint + "Item", pointer + "/items", nesting + 1)
                );
            }
            else if (!isObject)
            {
                // Any value, including null.
                return Any();
            }
            else if (
                !isVariant
                && schema.Properties.Count == 0
                && schema.Required.Count == 0
                && (schema.AdditionalProperties is not null || schema.AdditionalPropertiesAllowed)
            )
            {
                shape = Map(
                    schema.AdditionalProperties is null
                        ? Any()
                        : ShapeOf(
                            schema.AdditionalProperties,
                            hint + "Value",
                            pointer + "/additionalProperties",
                            nesting + 1
                        )
                );
            }
            else
            {
                // The properties are generated later, which ends recursive schemas.
                var type = Unique(_types, hint);
                _classes.Enqueue((type, schema, pointer));
                var full = "global::" + _space + "." + type;
                var index = Helper(new Shape(full, string.Empty, string.Empty));

                return new(full, $"R{index}(ref reader, path)", $"W{index}(writer, value);", schema.Nullable);
            }
        }

        return shape with
        {
            Nullable = schema.Nullable,
        };
    }

    /// <summary>An interface which the class of every variant implements.</summary>
    private Shape Union(ApiSchema schema, string hint, int nesting)
    {
        var type = Unique(_types, hint);
        var full = "global::" + _space + "." + type;
        var key = new Shape(full, string.Empty, string.Empty);
        var index = Helper(key);
        var property = Literal(schema.Discriminator!);
        var expected = Literal("one of " + string.Join(", ", schema.Variants.Select(x => Literal(x.Value))));
        var read = new CSharpCodeBuilder();
        var write = new CSharpCodeBuilder();

        _ = _dtos.AppendInterpolated($"    public interface {type}\n    {{\n    }}\n\n");

        foreach (var variant in schema.Variants.GroupBy(x => x.Component, StringComparer.Ordinal))
        {
            var shape = Component(variant.Key, nesting + 1);
            var helper = Helper(shape with { Nullable = false });
            var values = variant.Select(x => Literal(x.Value)).ToList();
            _implementations.Add((shape.Type, full));
            _ = read.AppendInterpolated(
                $"                {string.Join(" or ", values)} => R{helper}(ref reader, path),\n"
            );
            _ = write.AppendInterpolated(
                $"                case {shape.Type} v:\n"
                    + $"                    _Variant(writer, buffer => W{helper}(buffer, v), {property}, "
                    + $"new string[] {{ {string.Join(", ", values)} }});\n"
                    + $"                    break;\n"
            );
        }

        _ = _json.AppendInterpolated(
            $$"""
                    private static {{full}} R{{index}}(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                    {
                        _Expect(ref reader, {{Token}}StartObject, path, "an object");
                        return _Discriminator(reader, {{property}}, path) switch
                        {
            {{read}}                _ => throw _Error(_Member(path, {{property}}), {{expected}}),
                        };
                    }

                    private static void W{{index}}(global::System.Text.Json.Utf8JsonWriter writer, {{full}} value)
                    {
                        switch (value)
                        {
            {{write}}                default:
                                throw new global::System.Text.Json.JsonException("unknown variant of a union");
                        }
                    }


            """
        );

        return new(full, $"R{index}(ref reader, path)", $"W{index}(writer, value);", schema.Nullable);
    }

    /// <summary>A union of variants whose JSON types differ, the reader picks one by the first token.</summary>
    private Shape Choice(ApiSchema schema, string hint, string pointer, int nesting)
    {
        var type = Unique(_types, hint);
        var full = "global::" + _space + "." + type;
        var index = Helper(new Shape(full, string.Empty, string.Empty));
        var constructors = new CSharpCodeBuilder();
        var read = new CSharpCodeBuilder();
        var write = new CSharpCodeBuilder();
        var expected = new List<string>();

        for (var i = 0; i < schema.OneOf.Count; i++)
        {
            var member = schema.OneOf[i];
            var target = member;

            while (target.Reference is { } reference)
            {
                target = _components[reference];
            }

            var kind = target.Type;
            var (suffix, tokens, what) = kind switch
            {
                ApiType.String => ("Text", new[] { "String" }, "a string"),
                ApiType.Integer or ApiType.Number => ("Number", new[] { "Number" }, "a number"),
                ApiType.Boolean => ("Flag", new[] { "True", "False" }, "a boolean"),
                ApiType.Array => ("List", new[] { "StartArray" }, "an array"),
                _ => ("Object", new[] { "StartObject" }, "an object"),
            };
            var shape = ShapeOf(member, type + suffix, $"{pointer}/oneOf/{i}", nesting + 1) with { Nullable = false };
            var helper = Helper(shape);
            expected.Add(what);
            _ = constructors.AppendInterpolated($"        public {type}({shape.Type} value) => Value = value;\n\n");
            _ = read.AppendInterpolated(
                $"                {string.Join(" or ", tokens.Select(x => Token + x))} => new {full}(R{helper}(ref reader, path)),\n"
            );
            _ = write.AppendInterpolated(
                $"                case {shape.Type} v:\n                    W{helper}(writer, v);\n                    break;\n"
            );
        }

        _ = _dtos.AppendInterpolated(
            $"    [global::System.Runtime.CompilerServices.Union]\n"
                + $"    public sealed class {type} : global::System.Runtime.CompilerServices.IUnion\n    {{\n"
                + $"{constructors}"
                + $"        public object? Value {{ get; }}\n    }}\n\n"
        );
        _ = _json.AppendInterpolated(
            $$"""
                    private static {{full}} R{{index}}(ref global::System.Text.Json.Utf8JsonReader reader, string? path) =>
                        reader.TokenType switch
                        {
            {{read}}                _ => throw _Error(path, {{Literal(string.Join(" or ", expected))}}),
                        };

                    private static void W{{index}}(global::System.Text.Json.Utf8JsonWriter writer, {{full}} value)
                    {
                        switch (value.Value)
                        {
            {{write}}                default:
                                throw new global::System.Text.Json.JsonException("unknown variant of a union");
                        }
                    }


            """
        );

        return new(full, $"R{index}(ref reader, path)", $"W{index}(writer, value);", schema.Nullable);
    }

    private static Shape Text(string? format)
    {
        return format switch
        {
            "date-time" => Parsed("global::System.DateTimeOffset", "DateTime"),
            "date" => Parsed("global::System.DateOnly", "Date") with
            {
                Write =
                    "writer.WriteStringValue(value.ToString(\"O\", "
                    + "global::System.Globalization.CultureInfo.InvariantCulture));",
            },
            "uuid" => Parsed("global::System.Guid", "Guid"),
            "byte" => Parsed("byte[]", "Bytes") with { Write = "writer.WriteBase64StringValue(value);" },
            _ => new("string", "_String(ref reader, path)", "writer.WriteStringValue(value);"),
        };

        static Shape Parsed(string type, string helper) =>
            new(type, $"_{helper}(ref reader, path)", "writer.WriteStringValue(value);");
    }

    private static Shape Number(string type, string clr) =>
        new(type, $"_{clr}(ref reader, path)", "writer.WriteNumberValue(value);");

    private Shape List(Shape item)
    {
        var type = $"global::System.Collections.Generic.List<{item.Declared}>";
        var key = new Shape(type, string.Empty, string.Empty);

        if (!_helpers.ContainsKey(type))
        {
            var index = Helper(key);
            var element = Helper(item);
            // Untyped elements share the one document of the array, instead of one document each.
            var read =
                item.Type == Element && !item.Nullable
                    ? $"foreach (var item in {Element}.ParseValue(ref reader).EnumerateArray())\n"
                        + "                {\n                    list.Add(item);\n                }"
                    : $"while (reader.Read() && reader.TokenType != {Token}EndArray)\n"
                        + $"                {{\n                    list.Add(R{element}(ref reader, _Item(path, list.Count)));\n"
                        + "                }";
            _ = _json.AppendInterpolated(
                $$"""
                        private static {{type}} R{{index}}(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                        {
                            _Expect(ref reader, {{Token}}StartArray, path, "an array");
                            var list = new {{type}}();
                            {{read}}

                            return list;
                        }

                        private static void W{{index}}(global::System.Text.Json.Utf8JsonWriter writer, {{type}} value)
                        {
                            writer.WriteStartArray();
                            foreach (var item in value)
                            {
                                W{{element}}(writer, item);
                            }

                            writer.WriteEndArray();
                        }


                """
            );
        }

        var helper = _helpers[type];

        return new(type, $"R{helper}(ref reader, path)", $"W{helper}(writer, value);");
    }

    private Shape Map(Shape item)
    {
        var type = $"global::System.Collections.Generic.Dictionary<string, {item.Declared}>";

        if (!_helpers.ContainsKey(type))
        {
            var index = Helper(new Shape(type, string.Empty, string.Empty));
            var element = Helper(item);
            var read =
                item.Type == Element && !item.Nullable
                    ? $"foreach (var member in {Element}.ParseValue(ref reader).EnumerateObject())\n"
                        + "                {\n                    map[_Name(member, path)] = member.Value;\n                }"
                    : $"while (reader.Read() && reader.TokenType == {Token}PropertyName)\n"
                        + "                {\n                    var name = _Text(ref reader, path);\n"
                        + "                    reader.Read();\n"
                        + $"                    map[name] = R{element}(ref reader, _Member(path, name));\n"
                        + "                }";
            _ = _json.AppendInterpolated(
                $$"""
                        private static {{type}} R{{index}}(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                        {
                            _Expect(ref reader, {{Token}}StartObject, path, "an object");
                            var map = new {{type}}(global::System.StringComparer.Ordinal);
                            {{read}}

                            return map;
                        }

                        private static void W{{index}}(global::System.Text.Json.Utf8JsonWriter writer, {{type}} value)
                        {
                            writer.WriteStartObject();
                            foreach (var item in value)
                            {
                                writer.WritePropertyName(item.Key);
                                W{{element}}(writer, item.Value);
                            }

                            writer.WriteEndObject();
                        }


                """
            );
        }

        var helper = _helpers[type];

        return new(type, $"R{helper}(ref reader, path)", $"W{helper}(writer, value);");
    }

    /// <summary>
    /// Index of the methods <c>R{index}</c> and <c>W{index}</c> of a shape. Those of scalars and nullable values are
    /// emitted here, those of lists, dictionaries and classes by their own methods.
    /// </summary>
    private int Helper(Shape shape)
    {
        var key = shape.Declared;

        if (_helpers.TryGetValue(key, out var index))
        {
            return index;
        }

        if (shape.Nullable)
        {
            var inner = Helper(shape with { Nullable = false });
            index = _helpers.Count;
            _helpers.Add(key, index);
            _ = _json.AppendInterpolated(
                $$"""
                        private static {{key}} R{{index}}(ref global::System.Text.Json.Utf8JsonReader reader, string? path) =>
                            reader.TokenType == {{Token}}Null ? default({{key}}) : R{{inner}}(ref reader, path);

                        private static void W{{index}}(global::System.Text.Json.Utf8JsonWriter writer, {{key}} value)
                        {
                            if (value is { } present)
                            {
                                W{{inner}}(writer, present);
                            }
                            else
                            {
                                writer.WriteNullValue();
                            }
                        }


                """
            );

            return index;
        }

        index = _helpers.Count;
        _helpers.Add(key, index);

        // Lists, dictionaries and classes register with empty code and append their methods themselves.
        if (shape.Read.Length > 0 && !shape.Read.StartsWith("R", StringComparison.Ordinal))
        {
            _ = _json.AppendInterpolated(
                $$"""
                        private static {{key}} R{{index}}(ref global::System.Text.Json.Utf8JsonReader reader, string? path) =>
                            {{shape.Read}};

                        private static void W{{index}}(global::System.Text.Json.Utf8JsonWriter writer, {{key}} value)
                        {
                            {{shape.Write}}
                        }


                """
            );
        }

        return index;
    }

    /// <summary>String and integer enums, <see langword="null"/> if the values fit no C# enum.</summary>
    /// <summary>
    /// Emits a method which returns the known texts from the code, so that reading them allocates nothing. Escaped
    /// and unknown ones are decoded.
    /// </summary>
    private string Known(IEnumerable<string> texts)
    {
        var cases = string.Concat(
            texts
                .Select(Literal)
                .Select(x => $"            if (reader.ValueTextEquals({x}u8))\n                return {x};\n")
        );

        // The same texts share one method, which keeps the image small.
        if (_known.TryGetValue(cases, out var method))
        {
            return method + "(ref reader, path)";
        }

        _known.Add(cases, method = "_Known" + _known.Count.ToString(CultureInfo.InvariantCulture));
        _ = _json.AppendInterpolated(
            $"    private static string {method}(ref global::System.Text.Json.Utf8JsonReader reader, string? path)\n"
                + $"    {{\n        if (!reader.ValueIsEscaped)\n        {{\n"
                + $"{cases}"
                + $"        }}\n\n        return _Text(ref reader, path);\n    }}\n\n"
        );

        return method + "(ref reader, path)";
    }

    private void ReportEnum(string pointer) =>
        _diagnostics.Add(
            new(ApiDiagnostic.Unsupported, pointer + "/enum", "only string and integer enums are enforced")
        );

    /// <summary>Reads the values of an enum.</summary>
    /// <returns>The values of a string or integer enum, otherwise <see langword="null"/>.</returns>
    private static List<string>? EnumValues(ApiSchema schema, out bool isText, out bool nullable)
    {
        var values = new List<string>();
        nullable = schema.Nullable;
        isText = schema.Type is ApiType.String or ApiType.Any;
        var isInteger = schema.Type == ApiType.Integer;

        foreach (var json in schema.Enum)
        {
            using var document = JsonDocument.Parse(json);
            var value = document.RootElement;

            if (value.ValueKind == JsonValueKind.Null)
            {
                nullable = true;
            }
            else if (isText && value.ValueKind == JsonValueKind.String)
            {
                values.Add(value.GetString()!);
            }
            else if (isInteger && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
            {
                values.Add(number.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                isText = false;
                isInteger = false;
                break;
            }
        }

        return values.Count > 0 && (isText || isInteger) ? values : null;
    }

    private Shape? Enumeration(ApiSchema schema, string hint, string pointer)
    {
        if (EnumValues(schema, out var isText, out var nullable) is not { } values)
        {
            ReportEnum(pointer);
            return null;
        }

        var isInteger = !isText;
        var type = Unique(_types, hint);
        var full = "global::" + _space + "." + type;
        var members = new HashSet<string>(StringComparer.Ordinal);
        var declarations = new CSharpCodeBuilder();
        var read = new CSharpCodeBuilder();
        var write = new CSharpCodeBuilder();

        foreach (var value in values.Distinct(StringComparer.Ordinal))
        {
            var member = Unique(members, isText ? Pascal(value, "Empty") : "Value" + value.Replace("-", "Minus"));
            var literal = isText ? Literal(value) : value + "L";
            _ = declarations.Append("        ").Append(member);

            if (isInteger)
            {
                _ = declarations.Append(" = ").Append(literal);
            }

            _ = declarations.Append(",\n");
            _ = read.AppendInterpolated($"                {literal} => {full}.{member},\n");
            _ = write.AppendInterpolated($"                {full}.{member} => {literal},\n");
        }

        _ = _dtos.AppendInterpolated(
            $"    public enum {type}{(isInteger ? " : long" : "")}\n    {{\n{declarations}    }}\n\n"
        );

        var index = Helper(new Shape(full, string.Empty, string.Empty));
        var expected = Literal("one of " + string.Join(", ", values.Select(Literal)));
        var (token, get, method) = isText
            ? ("String", Known(values.Distinct(StringComparer.Ordinal)), "WriteStringValue")
            : ("Number", "_Int64(ref reader, path)", "WriteNumberValue");

        _ = _json.AppendInterpolated(
            $$"""
                    private static {{full}} R{{index}}(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                    {
                        _Expect(ref reader, {{Token}}{{token}}, path, {{expected}});
                        return {{get}} switch
                        {
            {{read}}                _ => throw _Error(path, {{expected}}),
                        };
                    }

                    private static void W{{index}}(global::System.Text.Json.Utf8JsonWriter writer, {{full}} value) =>
                        writer.{{method}}(value switch
                        {
            {{write}}                _ => throw new global::System.Text.Json.JsonException("undefined enum value"),
                        });


            """
        );

        return new(full, $"R{index}(ref reader, path)", $"W{index}(writer, value);", nullable);
    }

    private void Class(string type, ApiSchema schema, string pointer)
    {
        var full = "global::" + _space + "." + type;
        var index = _helpers[full];
        _ = _classNames.Add(full);
        var members = new HashSet<string>(StringComparer.Ordinal)
        {
            type,
            "AdditionalProperties",
            "Equals",
            "GetHashCode",
            "GetType",
            "MemberwiseClone",
            "ReferenceEquals",
            "ToString",
        };
        var declarations = new CSharpCodeBuilder();
        var locals = new CSharpCodeBuilder();
        var cases = new CSharpCodeBuilder();
        var checks = new CSharpCodeBuilder();
        var assignments = new CSharpCodeBuilder();
        var writes = new CSharpCodeBuilder();
        var additional = schema.AdditionalProperties;
        var required = new HashSet<string>(schema.Required, StringComparer.Ordinal);

        // A required name without a property schema is a property all the same.
        var properties = schema
            .Properties.Concat(
                required
                    .Where(name => schema.Properties.All(property => property.Name != name))
                    .Select(name => new ApiNamedSchema(name, additional ?? new()))
            )
            .ToList();

        for (var i = 0; i < properties.Count; i++)
        {
            var (json, property) = (properties[i].Name, properties[i].Schema);
            var name = Unique(members, Pascal(json, "Value"));
            var shape = ShapeOf(property, type + name, pointer + "/properties/" + Escape(json), 0);

            // ponytail: one DTO for request and response, so readOnly and writeOnly properties cannot be required.
            var isRequired = required.Contains(json) && !IsOneWay(property);
            var declared = isRequired ? shape.Declared : shape.Type + "?";
            var literal = Literal(json);
            var helper = Helper(shape);

            _ = declarations.AppendInterpolated(
                $"        public {(isRequired ? "required " : "")}{declared} {name} {{ get; init; }}\n"
            );
            _ = locals.AppendInterpolated($"            {declared} f{i} = default!;\n");
            // Only required properties are tracked, an unread flag would be a compiler warning.
            var found = isRequired ? $" h{i} = true;" : string.Empty;
            _ = cases.AppendInterpolated(
                $"                    case {literal}: f{i} = R{helper}(ref reader, member);{found} break;\n"
            );
            _ = assignments.AppendInterpolated($"                {name} = f{i},\n");

            if (isRequired)
            {
                _ = locals.AppendInterpolated($"            var h{i} = false;\n");
                _ = checks.AppendInterpolated(
                    $"            if (!h{i})\n            {{\n                throw _Missing(path, {literal});\n"
                        + $"            }}\n\n"
                );
                _ = writes.AppendInterpolated(
                    $"            writer.WritePropertyName({literal});\n"
                        + $"            W{helper}(writer, value.{name});\n"
                );
            }
            else
            {
                // ponytail: an explicit null of an optional nullable property is written back as absent.
                _ = writes.AppendInterpolated(
                    $"            if (value.{name} is {{ }} p{i})\n            {{\n"
                        + $"                writer.WritePropertyName({literal});\n"
                        + $"                W{helper}(writer, p{i});\n            }}\n\n"
                );
            }
        }

        var other = "reader.Skip(); break;";
        var rest = string.Empty;

        if (additional is not null)
        {
            var shape = ShapeOf(additional, type + "Value", pointer + "/additionalProperties", 0);
            var helper = Helper(shape);
            var map = $"global::System.Collections.Generic.Dictionary<string, {shape.Declared}>";
            _ = declarations.AppendInterpolated(
                $"        public {map} AdditionalProperties {{ get; init; }} =\n"
                    + $"            new(global::System.StringComparer.Ordinal);\n"
            );
            _ = locals.AppendInterpolated(
                $"            var rest = new {map}(global::System.StringComparer.Ordinal);\n"
            );
            _ = assignments.Append("                AdditionalProperties = rest,\n");
            other = $"rest[name] = R{helper}(ref reader, member); break;";

            // A declared property must not be written twice. A switch stays flat for any number of them.
            var declaredNames = string.Concat(
                properties.Select(property => $"                    case {Literal(property.Name)}:\n")
            );
            rest =
                "            foreach (var item in value.AdditionalProperties)\n            {\n"
                + "                switch (item.Key)\n                {\n"
                + (declaredNames.Length == 0 ? string.Empty : declaredNames + "                        break;\n")
                + "                    default:\n"
                + "                        writer.WritePropertyName(item.Key);\n"
                + $"                        W{helper}(writer, item.Value);\n"
                + "                        break;\n                }\n            }\n\n";
        }
        else if (!schema.AdditionalPropertiesAllowed)
        {
            other = "throw _Error(member, \"no additional property\");";
        }

        _ = _dtos.AppendInterpolated($"    public sealed partial class {type}\n    {{\n{declarations}    }}\n\n");
        var propertyName =
            properties.Count == 0 ? "_Text(ref reader, path)" : Known(properties.Select(property => property.Name));

        _ = _json.AppendInterpolated(
            $$"""
                    private static {{full}} R{{index}}(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                    {
                        _Expect(ref reader, {{Token}}StartObject, path, "an object");
            {{locals}}            while (reader.Read() && reader.TokenType == {{Token}}PropertyName)
                        {
                            var name = {{propertyName}};
                            var member = _Member(path, name);
                            reader.Read();
                            switch (name)
                            {
            {{cases}}                    default: {{other}}
                            }
                        }

            {{checks}}            return new {{full}}
                        {
            {{assignments}}            };
                    }

                    private static void W{{index}}(global::System.Text.Json.Utf8JsonWriter writer, {{full}} value)
                    {
                        writer.WriteStartObject();
            {{writes}}{{rest}}            writer.WriteEndObject();
                    }


            """
        );
    }

    private bool IsOneWay(ApiSchema schema)
    {
        for (var i = 0; i < MaxNesting && schema.Reference is { } name; i++)
        {
            if (!_components.TryGetValue(name, out var target))
            {
                break;
            }

            if (schema.ReadOnly || schema.WriteOnly)
            {
                break;
            }

            schema = target;
        }

        return schema.ReadOnly || schema.WriteOnly;
    }

    internal static string Pascal(string text, string fallback)
    {
        var name = new StringBuilder(text.Length);
        var upper = true;

        foreach (var c in text)
        {
            if (!char.IsLetterOrDigit(c))
            {
                upper = true;
                continue;
            }

            _ = name.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }

        var result = name.Length == 0 ? fallback : name.ToString();

        return char.IsLetter(result[0]) ? result : "_" + result;
    }

    /// <summary>A name which is free as it is and with the suffixes <c>Builder</c> and <c>Rules</c>.</summary>
    private static string Member(HashSet<string> used, string name)
    {
        name = name.Length > 200 ? name.Substring(0, 200) : name;
        var result = name;

        for (
            var suffix = 2;
            used.Contains(result) || used.Contains(result + "Builder") || used.Contains(result + "Rules");
            suffix++
        )
        {
            result = name + suffix.ToString(CultureInfo.InvariantCulture);
        }

        _ = used.Add(result);
        _ = used.Add(result + "Builder");
        _ = used.Add(result + "Rules");

        return result;
    }

    internal static string Unique(HashSet<string> used, string name)
    {
        // Names of nested inline schemas add up, identifiers of the compiler are limited.
        name = name.Length > 200 ? name.Substring(0, 200) : name;
        var result = name;

        for (var suffix = 2; !used.Add(result); suffix++)
        {
            result = name + suffix.ToString(CultureInfo.InvariantCulture);
        }

        return result;
    }

    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

    private static string Escape(string segment) => segment.Replace("~", "~0").Replace("/", "~1");

    private const string Helpers = """
                private static readonly global::System.Text.Json.JsonWriterOptions _WriterOptions =
                    new global::System.Text.Json.JsonWriterOptions { MaxDepth = 64 };

                private static global::System.Text.Json.Utf8JsonReader _Start(global::System.ReadOnlySpan<byte> utf8Json)
                {
                    if (!global::System.Text.Unicode.Utf8.IsValid(utf8Json))
                    {
                        throw _Error("$", "valid UTF-8");
                    }

                    var reader = new global::System.Text.Json.Utf8JsonReader(
                        utf8Json,
                        new global::System.Text.Json.JsonReaderOptions { MaxDepth = 64 });
                    reader.Read();
                    return reader;
                }

                private static void _End(ref global::System.Text.Json.Utf8JsonReader reader)
                {
                    // Throws on anything but whitespace.
                    reader.Read();
                }

                // Reads ahead on a copy, the variant then reads the whole object.
            private static string? _Discriminator(
                global::System.Text.Json.Utf8JsonReader reader,
                string property,
                string? path)
            {
                string? value = null;
                while (reader.Read() && reader.TokenType == global::System.Text.Json.JsonTokenType.PropertyName)
                {
                    var found = reader.ValueIsEscaped ? _Text(ref reader, path) == property : reader.ValueTextEquals(property);
                    reader.Read();
                    if (found)
                    {
                        value = reader.TokenType == global::System.Text.Json.JsonTokenType.String
                            ? _Text(ref reader, path)
                            : null;
                    }

                    reader.Skip();
                }

                return value;
            }

            private static void _Variant(
                global::System.Text.Json.Utf8JsonWriter writer,
                global::System.Action<global::System.Text.Json.Utf8JsonWriter> write,
                string property,
                string[] values)
            {
                var buffer = new global::System.Buffers.ArrayBufferWriter<byte>();
                using (var inner = new global::System.Text.Json.Utf8JsonWriter(buffer, _WriterOptions))
                {
                    write(inner);
                }

                using var document = global::System.Text.Json.JsonDocument.Parse(buffer.WrittenMemory);
                var named = document.RootElement.TryGetProperty(property, out var current)
                    && current.ValueKind == global::System.Text.Json.JsonValueKind.String
                    && global::System.Array.IndexOf(values, current.GetString()) >= 0;
                writer.WriteStartObject();
                if (!named)
                {
                    writer.WriteString(property, values[0]);
                }

                foreach (var member in document.RootElement.EnumerateObject())
                {
                    if (named || !member.NameEquals(property))
                    {
                        member.WriteTo(writer);
                    }
                }

                writer.WriteEndObject();
            }

            // Names come from the client and paths grow with every level, so both stay short.
            // Without a path nothing is built: only the message of a rejection needs it.
            private static string? _Member(string? path, string name) =>
                path is null || path.Length > 256
                    ? path
                    : path + "." + (name.Length > 64 ? name.Substring(0, 64) : name);

            private static string? _Item(string? path, int index) =>
                path is null || path.Length > 256 ? path : path + "[" + index + "]";

            private static global::System.Text.Json.JsonException _Error(string? path, string expected) =>
                    new global::System.Text.Json.JsonException(path + ": expected " + expected);

                private static global::System.Text.Json.JsonException _Missing(string? path, string name) =>
                    new global::System.Text.Json.JsonException(path + ": missing required property '" + name + "'");

                private static void _Expect(
                    ref global::System.Text.Json.Utf8JsonReader reader,
                    global::System.Text.Json.JsonTokenType token,
                    string? path,
                    string expected)
                {
                    if (reader.TokenType != token)
                    {
                        throw _Error(path, expected);
                    }
                }

                private static string _Text(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                {
                    try
                    {
                        return reader.GetString()!;
                    }
                    catch (global::System.InvalidOperationException)
                    {
                        throw _Error(path, "valid UTF-8");
                    }
                }

                // The name of a property of a parsed document, which may not be valid text.
                private static string _Name(global::System.Text.Json.JsonProperty property, string? path)
                {
                    try
                    {
                        return property.Name;
                    }
                    catch (global::System.InvalidOperationException)
                    {
                        throw _Error(path, "valid UTF-8");
                    }
                }

                private static string _String(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.String, path, "a string");
                    return _Text(ref reader, path);
                }

                private static bool _Boolean(ref global::System.Text.Json.Utf8JsonReader reader, string? path) =>
                    reader.TokenType == global::System.Text.Json.JsonTokenType.True ? true
                    : reader.TokenType == global::System.Text.Json.JsonTokenType.False ? false
                    : throw _Error(path, "a boolean");

                private static int _Int32(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.Number, path, "an integer");
                    return reader.TryGetInt32(out var value) ? value : throw _Error(path, "an integer");
                }

                private static long _Int64(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.Number, path, "an integer");
                    return reader.TryGetInt64(out var value) ? value : throw _Error(path, "an integer");
                }

                private static float _Single(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.Number, path, "a number");
                    return reader.TryGetSingle(out var value) && float.IsFinite(value)
                        ? value
                        : throw _Error(path, "a number");
                }

                private static double _Double(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.Number, path, "a number");
                    return reader.TryGetDouble(out var value) && double.IsFinite(value)
                        ? value
                        : throw _Error(path, "a number");
                }

                private static decimal _Decimal(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.Number, path, "a number");
                    return reader.TryGetDecimal(out var value) ? value : throw _Error(path, "a number");
                }

                private static global::System.DateTimeOffset _DateTime(
                    ref global::System.Text.Json.Utf8JsonReader reader,
                    string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.String, path, "a date-time");
                    return reader.TryGetDateTimeOffset(out var value) ? value : throw _Error(path, "a date-time");
                }

                private static global::System.DateOnly _Date(
                    ref global::System.Text.Json.Utf8JsonReader reader,
                    string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.String, path, "a date");
                    return global::System.DateOnly.TryParseExact(
                        _Text(ref reader, path),
                        "yyyy-MM-dd",
                        global::System.Globalization.CultureInfo.InvariantCulture,
                        global::System.Globalization.DateTimeStyles.None,
                        out var value)
                        ? value
                        : throw _Error(path, "a date");
                }

                private static global::System.Guid _Guid(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.String, path, "a UUID");
                    return reader.TryGetGuid(out var value) ? value : throw _Error(path, "a UUID");
                }

                private static byte[] _Bytes(ref global::System.Text.Json.Utf8JsonReader reader, string? path)
                {
                    _Expect(ref reader, global::System.Text.Json.JsonTokenType.String, path, "base64");
                    return reader.TryGetBytesFromBase64(out var value) ? value : throw _Error(path, "base64");
                }

        """;
}
