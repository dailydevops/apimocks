namespace NetEvolve.Understudy;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Copies what a definition references in other <c>AdditionalFiles</c> into the definition: schemas become
/// components, everything else is written in place of its reference. Nothing else is ever loaded.
/// </summary>
/// <remarks>
/// The files are untrusted. References are only looked up in the given dictionary, schemas are processed from a queue,
/// and the depth and total size of the copies in place are limited, so that they cannot exhaust the compiler.
/// </remarks>
internal sealed class ReferenceBundler
{
    private const int MaxCopied = 16 * 1024 * 1024;
    private const int MaxNested = 32;

    private readonly JsonObject _root;
    private readonly string _rootPath;
    private readonly IReadOnlyDictionary<string, string> _files;
    private readonly Func<string, string, JsonNode?> _parse;
    private readonly bool _isSwagger;
    private readonly List<ApiDiagnostic> _diagnostics;
    private readonly Dictionary<string, JsonNode?> _documents = new(StringComparer.Ordinal);
    private readonly Dictionary<(string File, string Fragment), string> _names = [];
    private readonly Queue<(string Name, JsonNode Node, string File)> _schemas = new();
    private readonly HashSet<(string, string)> _open = [];
    private readonly HashSet<string> _taken;
    private long _copied;
    private bool _changed;

    private ReferenceBundler(
        JsonObject root,
        string rootPath,
        IReadOnlyDictionary<string, string> files,
        Func<string, string, JsonNode?> parse,
        bool isSwagger,
        List<ApiDiagnostic> diagnostics
    )
    {
        (_root, _rootPath, _files, _parse, _isSwagger) = (root, rootPath, files, parse, isSwagger);
        _diagnostics = diagnostics;
        _taken = new(Components(create: false)?.Select(x => x.Key) ?? [], StringComparer.Ordinal);
    }

    private string Prefix => _isSwagger ? "#/definitions/" : "#/components/schemas/";

    /// <summary>Full path, which makes the two ways of writing one file equal.</summary>
    public static string Normalize(string path) => Path.GetFullPath(path);

    /// <summary>Copies the references of <paramref name="root"/> into it.</summary>
    /// <param name="root">The definition, which is changed.</param>
    /// <param name="rootPath">Its normalized path.</param>
    /// <param name="files">Text of the files which may be referenced, by normalized path.</param>
    /// <param name="parse">Parses a file, given its path and text; <see langword="null"/> if it is broken.</param>
    /// <param name="isSwagger">Whether schemas belong to <c>definitions</c>.</param>
    /// <param name="diagnostics">Receives what cannot be copied.</param>
    /// <returns>Whether the definition changed.</returns>
    public static bool Bundle(
        JsonObject root,
        string rootPath,
        IReadOnlyDictionary<string, string> files,
        Func<string, string, JsonNode?> parse,
        bool isSwagger,
        List<ApiDiagnostic> diagnostics
    )
    {
        var bundler = new ReferenceBundler(root, rootPath, files, parse, isSwagger, diagnostics);
        bundler.Run();

        return bundler._changed;
    }

    private void Run()
    {
        Claim();
        _ = Walk(_root, _rootPath, "#", isNameMap: false, inSchema: false, depth: 0);

        while (_schemas.Count > 0)
        {
            var (name, node, file) = _schemas.Dequeue();
            var walked = Walk(node, file, Prefix + Escape(name), isNameMap: false, inSchema: true, depth: 0);
            var components = Components(create: true)!;

            components[name] = walked;
            _changed = true;
        }
    }

    /// <summary>A component which is nothing but a reference to a file gives the copy its name.</summary>
    private void Claim()
    {
        foreach (var component in Components(create: false)?.ToList() ?? [])
        {
            if (
                component.Value is JsonObject { Count: 1 } members
                && Text(members["$ref"]) is { } reference
                && !reference.StartsWith("#", StringComparison.Ordinal)
                && Find(reference, _rootPath, Prefix + Escape(component.Key) + "/$ref") is { } found
                && found.File != _rootPath
                && !_names.ContainsKey((found.File, found.Fragment))
            )
            {
                if (!Fits(found.Node, Prefix + Escape(component.Key)))
                {
                    break;
                }

                _names[(found.File, found.Fragment)] = component.Key;
                _schemas.Enqueue((component.Key, found.Node.DeepClone(), found.File));
                _ = Components(create: false)!.Remove(component.Key);
            }
        }
    }

    private JsonObject? Components(bool create)
    {
        var owner = _root;

        foreach (var key in _isSwagger ? new[] { "definitions" } : ["components", "schemas"])
        {
            if (owner[key] is not JsonObject next)
            {
                if (!create || owner[key] is not null)
                {
                    return null;
                }

                owner[key] = next = [];
            }

            owner = next;
        }

        return owner;
    }

    /// <summary>Returns the node which belongs where the given one is.</summary>
    private JsonNode Walk(JsonNode node, string file, string pointer, bool isNameMap, bool inSchema, int depth)
    {
        if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                if (array[index] is { } item)
                {
                    var walked = Walk(item, file, $"{pointer}/{index}", isNameMap: false, inSchema, depth);

                    if (!ReferenceEquals(walked, item))
                    {
                        array[index] = walked;
                    }
                }
            }
        }

        if (node is not JsonObject members)
        {
            return node;
        }

        if (!isNameMap && Text(members["$ref"]) is { } reference)
        {
            if (inSchema)
            {
                if (Import(reference, file, pointer + "/$ref") is { } target && target != reference)
                {
                    members["$ref"] = target;
                    _changed = true;
                }
            }
            else if (file != _rootPath || !reference.StartsWith("#", StringComparison.Ordinal))
            {
                return Inline(members, reference, file, pointer, depth);
            }
        }

        if (inSchema && !isNameMap)
        {
            Mapping(members, file, pointer);
        }

        foreach (var member in members.ToList())
        {
            var key = member.Key;

            if (
                member.Value is not { } value
                || (
                    !isNameMap
                    && (
                        OpenApiLoader.IsData(key)
                        || (key == "examples" && (_isSwagger || value is JsonArray))
                        || key == "discriminator"
                    )
                )
            )
            {
                continue;
            }

            var childIsNameMap = !isNameMap && OpenApiLoader.IsNameMap(key);
            var childInSchema =
                inSchema
                || (!isNameMap && key is "schema" or "itemSchema")
                || (childIsNameMap && key is "schemas" or "definitions");
            var walked = Walk(value, file, pointer + "/" + Escape(key), childIsNameMap, childInSchema, depth);

            if (!ReferenceEquals(walked, value))
            {
                members[key] = walked;
            }
        }

        return members;
    }

    private void Mapping(JsonObject schema, string file, string pointer)
    {
        if (
            schema["discriminator"] is not JsonObject discriminator
            || discriminator["mapping"] is not JsonObject mapping
        )
        {
            return;
        }

        foreach (var entry in mapping.ToList())
        {
            if (Text(entry.Value) is not { } value)
            {
                continue;
            }

            // A value is a reference or the bare name of a schema of the same file.
            var isReference = value.IndexOf('#') >= 0 || value.IndexOf('/') >= 0 || IsFile(value);

            if (!isReference && file == _rootPath)
            {
                continue;
            }

            var location = $"{pointer}/discriminator/mapping/{Escape(entry.Key)}";

            if (Import(isReference ? value : Prefix + Escape(value), file, location) is { } target && target != value)
            {
                mapping[entry.Key] = target;
                _changed = true;
            }
        }
    }

    /// <summary>The reference to use in the definition instead, <see langword="null"/> if there is none.</summary>
    private string? Import(string reference, string file, string pointer)
    {
        if (file == _rootPath && reference.StartsWith("#", StringComparison.Ordinal))
        {
            return reference;
        }

        if (Find(reference, file, pointer) is not { } found)
        {
            return null;
        }

        if (found.File == _rootPath)
        {
            return "#" + found.Fragment;
        }

        if (!_names.TryGetValue((found.File, found.Fragment), out var name))
        {
            if (!Fits(found.Node, pointer))
            {
                return null;
            }

            var wanted = Unescape(found.Fragment.Split('/').Last());
            wanted = wanted.Length > 0 ? wanted : Path.GetFileNameWithoutExtension(found.File);
            wanted = new string(wanted.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray());
            name = wanted;

            for (var suffix = 2; !_taken.Add(name); suffix++)
            {
                name = wanted + "_" + suffix;
            }

            if (name != wanted)
            {
                _diagnostics.Add(
                    new(
                        ApiDiagnostic.Unsupported,
                        pointer,
                        $"the name '{wanted}' is taken, the schema of '{reference}' is named '{name}'"
                    )
                );
            }

            _names[(found.File, found.Fragment)] = name;
            _schemas.Enqueue((name, found.Node.DeepClone(), found.File));
        }

        return Prefix + Escape(name);
    }

    private JsonNode Inline(JsonObject members, string reference, string file, string pointer, int depth)
    {
        if (Find(reference, file, pointer + "/$ref") is not { } found)
        {
            return members;
        }

        var key = (found.File, found.Fragment);

        if (depth >= MaxNested || !_open.Add(key))
        {
            Error(pointer + "/$ref", $"'{reference}' leads in a circle or through more than {MaxNested} references");
            return members;
        }

        try
        {
            if (!Fits(found.Node, pointer))
            {
                return members;
            }

            _changed = true;
            var copy = found.Node.DeepClone();

            return Walk(copy, found.File, pointer, isNameMap: false, inSchema: false, depth + 1);
        }
        finally
        {
            _ = _open.Remove(key);
        }
    }

    /// <summary>Whether the limit of all copies allows one more; reports the first which does not.</summary>
    private bool Fits(JsonNode node, string pointer)
    {
        if (_copied > MaxCopied)
        {
            return false;
        }

        _copied += node.ToJsonString().Length;

        if (_copied <= MaxCopied)
        {
            return true;
        }

        _diagnostics.Add(
            new(ApiDiagnostic.Invalid, pointer, $"the referenced parts exceed {MaxCopied} characters when copied")
        );
        return false;
    }

    private (string File, string Fragment, JsonNode Node)? Find(string reference, string file, string pointer)
    {
        var hash = reference.IndexOf('#');
        var address = hash < 0 ? reference : reference.Substring(0, hash);
        var fragment = hash < 0 ? string.Empty : Uri.UnescapeDataString(reference.Substring(hash + 1));

        // A scheme such as 'https:' or a drive: only relative paths name a file of the project.
        if (address.IndexOf(':') >= 0)
        {
            Error(pointer, "external reference is a URL, which is never loaded");
            return null;
        }

        var target =
            address.Length == 0
                ? file
                : Normalize(Path.Combine(Path.GetDirectoryName(file)!, Uri.UnescapeDataString(address)));

        if (!_documents.TryGetValue(target, out var document))
        {
            document =
                target == _rootPath ? _root
                : _files.TryGetValue(target, out var text) ? _parse(target, text)
                : null;
            _documents[target] = document;
        }

        if (document is null)
        {
            Error(
                pointer,
                $"external reference '{reference}' is not loaded, "
                    + "the file has to be a readable AdditionalFiles item of the project"
            );
            return null;
        }

        var node = document;

        foreach (var segment in fragment.Split('/').Skip(1).Select(Unescape))
        {
            node = node switch
            {
                JsonObject o when o.TryGetPropertyValue(segment, out var next) => next,
                JsonArray a when int.TryParse(segment, out var index) && index >= 0 && index < a.Count => a[index],
                _ => null,
            };

            if (node is null)
            {
                break;
            }
        }

        if (node is null || (fragment.Length > 0 && fragment[0] != '/'))
        {
            Error(pointer, $"external reference '{reference}' does not lead to a value of the file");
            return null;
        }

        return (target, fragment, node);
    }

    private void Error(string pointer, string message) =>
        _diagnostics.Add(new(ApiDiagnostic.ExternalReference, pointer, message));

    private static bool IsFile(string value) =>
        value.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        || value.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
        || value.EndsWith(".yml", StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string Escape(string segment) => segment.Replace("~", "~0").Replace("/", "~1");

    private static string Unescape(string segment) => segment.Replace("~1", "/").Replace("~0", "~");
}
