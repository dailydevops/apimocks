namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

/// <summary>Describes the values of JSON request bodies, for the member rules of behaviors.</summary>
internal sealed partial class ResponseEmitter
{
    private const int MaxMemberDepth = 6;

    // ponytail: a ceiling which bounds the size of the binary, raise it if a definition needs deeper rules.
    private const int MaxMembers = 200;

    // In the order of MockValueKind.
    private static readonly string[] _kinds =
    [
        "Text",
        "WholeNumber",
        "SmallWholeNumber",
        "Number",
        "Boolean",
        "Uuid",
        "Date",
        "DateTime",
    ];

    // Bounds the work for schemas which reference each other many times without describing a value.
    private const int MaxMemberVisits = 10_000;

    private bool _describeBodies;
    private int _memberVisits;
    private bool _membersCut;

    private string BodyMembers(ApiOperation operation)
    {
        var schema = operation
            .RequestBody?.Content.Where(x => x.Schema is not null && DtoEmitter.IsJson(x.ContentType))
            .Select(x => x.Schema)
            .FirstOrDefault();

        if (schema is null)
        {
            return string.Empty;
        }

        var members = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        _memberVisits = 0;
        _membersCut = false;
        Walk(schema, new List<string>(), new HashSet<string>(StringComparer.Ordinal), members, seen);

        if (_membersCut)
        {
            Unsupported(
                "#/paths/" + Escape(operation.Path),
                $"the request body of {operation.Method} {operation.Path} is too large or too deep, "
                    + "member rules of behaviors do not see all of its members"
            );
        }

        // Separators as MockMemberRule reads them.
        return members.Count == 0
            ? string.Empty
            : $"                BodyMembers = {Literal(string.Join("\u001e", members))},\n";
    }

    private void Walk(
        ApiSchema schema,
        List<string> path,
        HashSet<string> open,
        List<string> members,
        HashSet<string> seen
    )
    {
        if (++_memberVisits > MaxMemberVisits || path.Count > MaxMemberDepth)
        {
            _membersCut = true;
            return;
        }

        if (schema.Reference is { } reference)
        {
            // Recursive schemas end at the first repetition.
            if (_components.TryGetValue(reference, out var target) && open.Add(reference))
            {
                Walk(target, path, open, members, seen);
                _ = open.Remove(reference);
            }

            return;
        }

        foreach (var variant in schema.Variants)
        {
            Walk(new ApiSchema { Reference = variant.Component }, path, open, members, seen);
        }

        foreach (var property in schema.Properties)
        {
            // The separators cannot be part of a name.
            if (property.Name.IndexOf('\u001e') < 0 && property.Name.IndexOf('\u001f') < 0)
            {
                path.Add(property.Name);
                Walk(property.Schema, path, open, members, seen);
                path.RemoveAt(path.Count - 1);
            }
        }

        if (schema.Items is { } items)
        {
            path.Add("[]");
            Walk(items, path, open, members, seen);
            path.RemoveAt(path.Count - 1);
        }

        // Only values: objects and lists are walked above, schemas of any type are not described.
        if (path.Count > 0 && schema.Type is ApiType.String or ApiType.Integer or ApiType.Number or ApiType.Boolean)
        {
            var entry = new StringBuilder()
                .Append((char)('0' + global::System.Array.IndexOf(_kinds, Kind(schema))))
                .Append(string.Join("\u001f", path))
                .ToString();

            if (seen.Add(entry))
            {
                if (members.Count < MaxMembers)
                {
                    members.Add(entry);
                }
                else
                {
                    _membersCut = true;
                }
            }
        }
    }
}
