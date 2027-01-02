namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

/// <summary>
/// Resolves <c>allOf</c>, <c>oneOf</c> and <c>anyOf</c>, so that the code generation only knows merged schemas,
/// discriminated unions (<see cref="ApiSchema.Variants"/>) and schemas without a C# type.
/// </summary>
/// <remarks>The definition is untrusted: recursion depth and the number of merged members are bounded.</remarks>
internal sealed class SchemaComposer
{
    private const int MaxDepth = 64;

    // Members which all merged schemas of one definition may hold together.
    private const int MaxMembers = 100_000;

    private readonly Dictionary<string, ApiSchema> _source;
    private readonly Dictionary<string, ApiSchema> _composed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _composing = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ApiSchema> _bare = new(StringComparer.Ordinal);
    private readonly HashSet<string> _sharing = new(StringComparer.Ordinal);
    private readonly List<(string Component, string Property)> _discriminators = [];
    private readonly List<(string Pointer, ApiSchema Base, string[] Variants)> _bases = [];
    private readonly List<ApiDiagnostic> _diagnostics;
    private int _members;

    private SchemaComposer(ApiDefinition definition, List<ApiDiagnostic> diagnostics)
    {
        _source = definition.Schemas.ToDictionary(x => x.Name, x => x.Schema, StringComparer.Ordinal);
        _diagnostics = diagnostics;
    }

    public static ApiDefinition Compose(ApiDefinition definition, List<ApiDiagnostic> diagnostics) =>
        new SchemaComposer(definition, diagnostics).Run(definition);

    private ApiDefinition Run(ApiDefinition definition)
    {
        foreach (var schema in definition.Schemas)
        {
            _ = Component(schema.Name, 0);
        }

        var operations = definition
            .Operations.Select(operation =>
            {
#pragma warning disable CA1308 // The keys of a path item are lower case.
                var pointer = Append("#/paths", operation.Path) + "/" + operation.Method.ToLowerInvariant();
#pragma warning restore CA1308
                return operation with
                {
                    Parameters = new(
                        operation.Parameters.Select(x =>
                            x with
                            {
                                Schema = Optional(x.Schema, pointer + "/parameters", 0),
                            }
                        )
                    ),
                    RequestBody = operation.RequestBody is { } body
                        ? body with
                        {
                            Content = Content(body.Content, pointer + "/requestBody"),
                        }
                        : null,
                    Responses = new(
                        operation.Responses.Select(x =>
                            x with
                            {
                                Content = Content(x.Content, pointer + "/responses/" + x.Status),
                            }
                        )
                    ),
                };
            })
            .ToList();

        // A variant has to hold the property which names it.
        foreach (var (name, property) in _discriminators)
        {
            var schema = _composed[name];

            if (schema.Properties.All(x => x.Name != property))
            {
                _composed[name] = schema with
                {
                    Properties = new(
                        schema.Properties.Concat([new ApiNamedSchema(property, new() { Type = ApiType.String })])
                    ),
                };
            }
        }

        foreach (var (pointer, shared, variants) in _bases)
        {
            var lost = shared.Properties.Any(property =>
                variants.Any(variant => _composed[variant].Properties.All(x => x.Name != property.Name))
            );

            if (lost)
            {
                Unsupported(pointer + "/properties", "properties next to 'oneOf' are only those of the variants");
            }
        }

        return definition with
        {
            Operations = new(operations),
            Schemas = new(definition.Schemas.Select(x => new ApiNamedSchema(x.Name, _composed[x.Name]))),
        };

        EquatableArray<ApiContent> Content(EquatableArray<ApiContent> content, string pointer) =>
            new(
                content.Select(x =>
                    x with
                    {
                        Schema = Optional(x.Schema, Append(pointer + "/content", x.ContentType) + "/schema", 0),
                    }
                )
            );
    }

    private ApiSchema? Optional(ApiSchema? schema, string pointer, int depth) =>
        schema is null ? null : Schema(schema, pointer, depth, null);

    private ApiSchema? Component(string name, int depth)
    {
        if (_composed.TryGetValue(name, out var known))
        {
            return known;
        }

        if (!_source.TryGetValue(name, out var schema) || !_composing.Add(name))
        {
            return null;
        }

        var result = Schema(schema, Append("#/components/schemas", name), depth, name);
        _ = _composing.Remove(name);
        _composed[name] = result;

        return result;
    }

    /// <summary>A component as part of <c>allOf</c>: without its own union, which ends recursion through it.</summary>
    private ApiSchema? Bare(string name, int depth)
    {
        if (!_source.TryGetValue(name, out var schema) || schema.OneOf.Count == 0)
        {
            return Component(name, depth);
        }

        if (_bare.TryGetValue(name, out var known))
        {
            return known;
        }

        if (!_sharing.Add(name))
        {
            return null;
        }

        var result = Schema(
            schema with
            {
                OneOf = default,
                Discriminator = null,
            },
            Append("#/components/schemas", name),
            depth,
            name
        );
        _ = _sharing.Remove(name);
        _bare[name] = result;

        return result;
    }

    // component is the name of the schema in components, null for an inline one.
    private ApiSchema Schema(ApiSchema schema, string pointer, int depth, string? component)
    {
        if (schema.Reference is not null)
        {
            return schema;
        }

        if (depth > MaxDepth)
        {
            Unsupported(pointer, "the composed schema is nested too deeply, any value is accepted");
            return new();
        }

        var inner = schema with
        {
            AllOf = default,
            OneOf = default,
            Discriminator = null,
            Mapping = default,
            Properties = new(
                schema.Properties.Select(x => new ApiNamedSchema(
                    x.Name,
                    Schema(x.Schema, Append(pointer + "/properties", x.Name), depth + 1, null)
                ))
            ),
            Items = Optional(schema.Items, pointer + "/items", depth + 1),
            AdditionalProperties = Optional(schema.AdditionalProperties, pointer + "/additionalProperties", depth + 1),
        };

        if (schema.AllOf.Count > 0)
        {
            var parts = new List<ApiSchema> { inner };

            for (var i = 0; i < schema.AllOf.Count; i++)
            {
                var location = $"{pointer}/allOf/{i.ToString(CultureInfo.InvariantCulture)}";
                var part = schema.AllOf[i];

                if (part.Reference is { } name)
                {
                    // The union of a base schema is not part of what its variants inherit.
                    if (
                        Target(name) is { } target
                        && _source[target].OneOf is { Count: > 0 } union
                        && (component is null || union.All(x => Target(x.Reference) != component))
                    )
                    {
                        Unsupported(location, "the 'oneOf' of a composed schema is not evaluated");
                    }

                    parts.Add(part);
                }
                else
                {
                    var composed = Schema(part, location, depth + 1, null);

                    if (composed.OneOf.Count > 0 || composed.Variants.Count > 0)
                    {
                        Unsupported(location, "'oneOf' inside 'allOf' is not evaluated");
                    }

                    parts.Add(composed);
                }
            }

            inner = Merge(parts, pointer + "/allOf", depth);
        }

        return schema.OneOf.Count > 0 ? Union(schema, inner, pointer, depth) : inner;
    }

    /// <summary>The values which all parts accept.</summary>
    private ApiSchema Merge(List<ApiSchema> parts, string pointer, int depth)
    {
        var nullable = parts.Any(x => x.Nullable);
        var readOnly = parts.Any(x => x.ReadOnly);
        var writeOnly = parts.Any(x => x.WriteOnly);
        var plain = new ApiSchema();

        // Parts which restrict nothing. A single remaining one keeps its type, such as a reference.
        var relevant = parts
            .Where(x =>
                x with
                {
                    Nullable = false,
                    ReadOnly = false,
                    WriteOnly = false,
                    Default = null,
                    Example = null,
                } != plain
            )
            .Distinct()
            .ToList();

        var defaulted = parts.Select(x => x.Default).FirstOrDefault(x => x is not null);
        var example = parts.Select(x => x.Example).FirstOrDefault(x => x is not null);

        if (relevant.Count <= 1)
        {
            var single = relevant.Count == 0 ? plain : relevant[0];

            return single with
            {
                Nullable = nullable,
                ReadOnly = readOnly,
                WriteOnly = writeOnly,
                Default = defaulted,
                Example = example,
            };
        }

        var resolved = new List<ApiSchema>();

        foreach (var part in relevant)
        {
            var target = part;

            for (var i = 0; i <= MaxDepth && target?.Reference is { } name; i++)
            {
                target = Bare(name, depth + 1);
            }

            if (target is null || target.Reference is not null)
            {
                Unsupported(pointer, "a schema which contains itself is not merged");
                continue;
            }

            resolved.Add(target);
            _members += 1 + target.Properties.Count + target.Required.Count + target.Enum.Count;
        }

        if (_members > MaxMembers)
        {
            Unsupported(pointer, "the merged schemas are too large, any value is accepted");
            return plain;
        }

        var types = resolved.Select(x => x.Type).Where(x => x != ApiType.Any).Distinct().ToList();

        if (types.Count == 2 && types.Contains(ApiType.Integer) && types.Contains(ApiType.Number))
        {
            types = [ApiType.Integer];
        }

        if (types.Count > 1)
        {
            Unsupported(pointer, "the types of the composed schemas contradict each other, any value is accepted");
            return plain;
        }

        var properties = resolved
            .SelectMany(x => x.Properties)
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .Select(group => new ApiNamedSchema(
                group.Key,
                Combine(group.Select(x => x.Schema), Append(pointer, group.Key), depth)!
            ))
            .ToList();
        var enums = resolved.Where(x => x.Enum.Count > 0).Select(x => x.Enum.AsEnumerable()).ToList();
        var values = enums.Count == 0 ? [] : enums.Aggregate((a, b) => a.Intersect(b)).ToList();

        if (enums.Count > 0 && values.Count == 0)
        {
            Unsupported(pointer, "no value is part of every 'enum', it is not enforced");
        }

        // Values of a whole object describe one part only, its properties keep their own.
        var isObject = properties.Count > 0;

        if (isObject && parts.Skip(1).Any(x => x.Example is not null || x.Default is not null))
        {
            Unsupported(pointer, "'example' and 'default' of a composed part are not used");
        }

        return new()
        {
            Type = types.Count == 0 ? ApiType.Any : types[0],
            Nullable = nullable,
            ReadOnly = readOnly,
            WriteOnly = writeOnly,
            Format = Same(x => x.Format, "format"),
            Pattern = Same(x => x.Pattern, "pattern"),
            Properties = new(properties),
            Required = new(resolved.SelectMany(x => x.Required).Distinct(StringComparer.Ordinal)),
            Items = Combine(resolved.Select(x => x.Items), pointer + "/items", depth),
            AdditionalProperties = Combine(
                resolved.Select(x => x.AdditionalProperties),
                pointer + "/additionalProperties",
                depth
            ),
            // Closed means no other properties than those of all parts together, not of the closed part alone.
            AdditionalPropertiesAllowed = resolved.All(x => x.AdditionalPropertiesAllowed),
            Enum = new(values),
            Default = isObject ? parts[0].Default : defaulted,
            Example = isObject ? parts[0].Example : example,
            Minimum = Limit(x => x.Minimum, 1),
            ExclusiveMinimum = Limit(x => x.ExclusiveMinimum, 1),
            Maximum = Limit(x => x.Maximum, -1),
            ExclusiveMaximum = Limit(x => x.ExclusiveMaximum, -1),
            MinLength = resolved.Max(x => x.MinLength),
            MaxLength = resolved.Min(x => x.MaxLength),
            MinItems = resolved.Max(x => x.MinItems),
        };

        string? Same(Func<ApiSchema, string?> select, string keyword)
        {
            var found = resolved.Select(select).Where(x => x is not null).Distinct(StringComparer.Ordinal).ToList();

            if (found.Count > 1)
            {
                Unsupported(pointer, $"of several different '{keyword}' only the first one is evaluated");
            }

            return found.Count == 0 ? null : found[0];
        }

        string? Limit(Func<ApiSchema, string?> select, int direction) =>
            resolved
                .Select(select)
                .Where(x => x is not null)
                .OrderByDescending(x =>
                    decimal.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                        ? number * direction
                        : decimal.MinValue
                )
                .FirstOrDefault();
    }

    private ApiSchema? Combine(IEnumerable<ApiSchema?> schemas, string pointer, int depth)
    {
        var parts = schemas.OfType<ApiSchema>().Distinct().ToList();

        if (parts.Count <= 1)
        {
            return parts.FirstOrDefault();
        }

        if (depth >= MaxDepth)
        {
            Unsupported(pointer, "the composed schema is nested too deeply, any value is accepted");
            return new();
        }

        return Merge(parts, pointer, depth + 1);
    }

    /// <summary>A type hierarchy if the discriminator names object schemas of <c>components</c>.</summary>
    private ApiSchema Union(ApiSchema schema, ApiSchema shared, string pointer, int depth)
    {
        pointer += "/oneOf";
        var members = schema.OneOf.Where(x => x != new ApiSchema { Nullable = true }).ToList();
        var nullable = shared.Nullable || members.Count < schema.OneOf.Count;
        var names = members.Select(x => Target(x.Reference)).ToList();

        if (
            schema.Discriminator is { } discriminator
            && names.Count > 0
            && names.All(x => x is not null && IsObject(x, depth))
        )
        {
            var variants = names.Select(x => x!).Distinct(StringComparer.Ordinal).ToList();
            var values = new List<ApiVariant>();

            foreach (var entry in schema.Mapping)
            {
                if (Target(entry.Component) is { } target && variants.Contains(target))
                {
                    values.Add(new(entry.Value, target));
                }
                else
                {
                    Unsupported(pointer, $"the mapping '{entry.Value}' names no schema of the union, it is ignored");
                }
            }

            // Without a mapping the name of the schema is the value.
            values.AddRange(
                variants
                    .Where(x => values.All(value => value.Component != x && value.Value != x))
                    .ToList()
                    .Select(x => new ApiVariant(x, x))
            );
            _discriminators.AddRange(variants.Select(x => (x, discriminator)));

            if (shared.Properties.Count > 0)
            {
                _bases.Add((pointer, shared, variants.ToArray()));
            }

            return new()
            {
                Type = ApiType.Object,
                Nullable = nullable,
                ReadOnly = shared.ReadOnly,
                WriteOnly = shared.WriteOnly,
                Discriminator = discriminator,
                Variants = new(values),
                Example = shared.Example,
                Default = shared.Default,
            };
        }

        // The members are composed once, they are also what a response value is generated from.
        var composed = members.Select((x, i) => Schema(x, $"{pointer}/{i}", depth + 1, null)).ToList();
        var choice = new ApiSchema
        {
            Nullable = nullable,
            Example = shared.Example,
            Default = shared.Default,
            OneOf = new(composed),
        };

        // The reader can tell the variants apart by the first token of a value.
        if (schema.Discriminator is null && shared.Properties.Count == 0 && composed.Count > 1)
        {
            var kinds = composed.Select(x => Kind(x, depth)).ToList();

            if (kinds.All(x => x is not null) && kinds.Distinct().Count() == kinds.Count)
            {
                return choice with { IsChoice = true };
            }
        }

        Unsupported(
            schema.IsAnyOf ? pointer.Substring(0, pointer.Length - "oneOf".Length) + "anyOf" : pointer,
            schema.Discriminator is null
                ? "'oneOf' or 'anyOf' without 'discriminator' has no C# type, it is a JsonElement"
                : "a 'discriminator' needs object schemas of 'components', it is a JsonElement"
        );

        return choice;
    }

    /// <summary>The single JSON type of a value, <see langword="null"/> if there is none or it is not known.</summary>
    private ApiType? Kind(ApiSchema schema, int depth)
    {
        if (schema.Reference is not null)
        {
            // A component which is being composed is recursive, its type is not known yet.
            if (Target(schema.Reference) is not { } name || _composing.Contains(name))
            {
                return null;
            }

            if (Component(name, depth + 1) is not { } component)
            {
                return null;
            }

            schema = component;
        }

        if (schema.OneOf.Count > 0 || schema.Variants.Count > 0)
        {
            return null;
        }

        return schema.Type switch
        {
            ApiType.Integer => ApiType.Number,
            ApiType.Any => schema.Properties.Count > 0 ? ApiType.Object : null,
            var type => type,
        };
    }

    /// <summary>Name of the component behind a chain of references.</summary>
    private string? Target(string? name)
    {
        for (var i = 0; i < MaxDepth && name is not null && _source.TryGetValue(name, out var schema); i++)
        {
            if (schema.Reference is null)
            {
                return name;
            }

            name = schema.Reference;
        }

        return null;
    }

    private bool IsObject(string name, int depth)
    {
        // A variant which is being composed includes this union as its base, it is checked by its own parts.
        if (_composing.Contains(name))
        {
            var source = _source[name];

            return source.OneOf.Count == 0
                && (source.Type == ApiType.Object || source.Properties.Count > 0 || source.AllOf.Count > 0);
        }

        return Component(name, depth + 1) is { OneOf.Count: 0, Variants.Count: 0 } schema
            && (schema.Type == ApiType.Object || (schema.Type == ApiType.Any && schema.Properties.Count > 0));
    }

    private static string Append(string pointer, string segment) =>
        pointer + "/" + segment.Replace("~", "~0").Replace("/", "~1");

    private void Unsupported(string pointer, string message) =>
        _diagnostics.Add(new(ApiDiagnostic.Unsupported, pointer, message));
}
