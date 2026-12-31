namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

/// <summary>Generates <c>I{Name}Behavior</c>, <c>I{Name}Scenario</c> and <c>{Name}ScenarioBuilder</c> of one definition.</summary>
internal sealed partial class ResponseEmitter
{
    private const string Context = "global::Microsoft.AspNetCore.Http.HttpContext";

    /// <summary>Key of an operation in the scenarios, unique as the names of definitions and operations are.</summary>
    private static string Key(string definition, string operation) => definition + "." + operation;

    /// <summary>The source of the interface and the builder.</summary>
    /// <param name="definition">Definition without errors.</param>
    /// <param name="name">Name of the definition.</param>
    /// <param name="mocked">Mocked operations: index and name of their builder.</param>
    private string Scenarios(ApiDefinition definition, string name, IReadOnlyList<(int Index, string Name)> mocked)
    {
        var builder = name + "ScenarioBuilder";
        var members = new StringBuilder();
        var types = new StringBuilder();
        var rules = new StringBuilder();

        foreach (var (index, operation) in mocked)
        {
            var type = operation + "Builder";
            var methods = new StringBuilder();
            var pointer =
                "#/paths/"
                + Escape(definition.Operations[index].Path)
                + "/"
#pragma warning disable CA1308 // The keys of a path item are lower case.
                + definition.Operations[index].Method.ToLowerInvariant();
#pragma warning restore CA1308

            foreach (var response in definition.Operations[index].Responses)
            {
                Method(methods, response, index, pointer + "/responses/" + response.Status);
            }

            // Created on first use: a scenario usually configures only a few operations.
            _ = members.Append(
                $"        private {type}? _{operation};\n"
                    + $"        public {type} {operation} => _{operation} ??= new {type}();\n\n"
            );
            _ = types.Append(
                $"        public sealed class {type} : {Runtime}MockOperationBuilder\n        {{\n"
                    + $"            internal {type}()\n            {{\n            }}\n\n"
                    + $"            private {type}({type} source, global::System.Func<{Context}, bool> predicate)\n"
                    + "                : base(source, predicate)\n            {\n            }\n\n"
                    + $"            public {type} When(global::System.Func<Request, bool> predicate)\n"
                    + "            {\n"
                    + "                global::System.ArgumentNullException.ThrowIfNull(predicate);\n"
                    + $"                return new {type}(\n                    this,\n"
                    + $"                    context => predicate({Runtime}MockRequest.Once<Request>(context, static c => new Request(c)))\n"
                    + "                );\n"
                    + "            }\n\n"
                    + $"            public new {type} Delay(global::System.TimeSpan delay)\n            {{\n"
                    + "                _ = base.Delay(delay);\n                return this;\n            }\n"
                    + methods
                    + RequestType(definition.Operations[index], index)
                    + "        }\n\n"
            );
            _ = rules.Append(
                $"            if (_{operation} is not null)\n            {{\n"
                    + $"                rules[{Literal(Key(name, operation))}] = _{operation};\n            }}\n"
            );
        }

        var mock =
            $"    public sealed class {name}Mock : {Runtime}IApiMock\n    {{\n"
            + $"        private {name}Mock()\n        {{\n        }}\n\n"
            + $"        static global::System.Collections.Generic.IReadOnlyList<{Runtime}MockOperation> "
            + $"{Runtime}IApiMock.Operations =>\n            Definition.Operations;\n\n"
            + $"        static global::System.Collections.Generic.IEnumerable<{Runtime}MockScenario> "
            + $"{Runtime}IApiMock.CreateScenarios() =>\n            global::ApiMocksScenarios.Create();\n\n"
            + $"        static global::System.Collections.Generic.IEnumerable<{Runtime}MockBehaviorRegistration> "
            + $"{Runtime}IApiMock.CreateBehaviors() =>\n            global::ApiMocksBehaviors.Create();\n\n"
            + $"        static global::System.Collections.Generic.IReadOnlyList<{Runtime}MockOperation> "
            + $"{Runtime}IApiMock.ProjectOperations =>\n            global::ApiMocksBehaviors.Operations();\n"
            + "    }\n\n";

        return $"#nullable enable\n#pragma warning disable CS1591\nnamespace {_space}\n{{\n"
            + mock
            + $"    public interface I{name}Behavior : {Runtime}IMockBehavior\n    {{\n    }}\n\n"
            + $"    public interface I{name}Scenario\n    {{\n        void Configure({builder} mock);\n    }}\n\n"
            + $"    public sealed class {builder}\n    {{\n        internal {builder}()\n        {{\n        }}\n\n"
            + members
            + types
            + "        internal void AddTo(global::System.Collections.Generic.IDictionary<string, "
            + $"{Runtime}MockOperationBuilder> rules)\n        {{\n{rules}        }}\n    }}\n}}\n";
    }

    /// <summary>The class <c>Request</c>, what the predicate of <c>When</c> sees.</summary>
    private string RequestType(ApiOperation operation, int index)
    {
        var properties = new StringBuilder();
        var assignments = new StringBuilder();
        var used = new HashSet<string>(StringComparer.Ordinal)
        {
            "Body",
            "Equals",
            "Finalize",
            "GetHashCode",
            "GetType",
            "MemberwiseClone",
            "ReferenceEquals",
            "Request",
            "ToString",
        };

        foreach (var (parameter, kind, isList, _) in Described(operation))
        {
            var name = DtoEmitter.Unique(used, DtoEmitter.Pascal(parameter.Name, "Value"));
            var type = kind switch
            {
                "WholeNumber" => "long",
                "SmallWholeNumber" => "int",
                "Number" => "double",
                "Boolean" => "bool",
                "Uuid" => "global::System.Guid",
                "Date" => "global::System.DateOnly",
                "DateTime" => "global::System.DateTimeOffset",
                _ => "string",
            };
            var values =
                $"{Runtime}MockRequest.Values<{type}>(context, {Runtime}MockParameterLocation.{parameter.In}, "
                + $"{Literal(parameter.Name)}, {(isList ? "true" : "false")})";
            // Only what was checked is certainly there.
            var required =
                parameter.Required && (parameter.IsDefaultStyle || parameter.In != ApiParameterLocation.Query);

            if (isList)
            {
                type = $"global::System.Collections.Generic.IReadOnlyList<{type}>";
                values = required ? values : $"{values} is {{ Count: > 0 }} v{name} ? v{name} : null";
            }
            else
            {
                values = required ? values + "[0]" : $"{values} is [var v{name}, ..] ? v{name} : null";
            }

            _ = properties.Append($"                public {type}{(required ? "" : "?")} {name} {{ get; }}\n\n");
            _ = assignments.Append($"                    {name} = {values};\n");
        }

        if (operation.RequestBody is not null)
        {
            if (_roots.TryGetValue((index, "Request"), out var root))
            {
                var type = root.Type.TrimEnd('?') + "?";
                _ = properties.Append($"                public {type} Body {{ get; }}\n\n");
                _ = assignments.Append(
                    $"                    Body = {Runtime}MockRequest.JsonBody(context) is {{ }} json\n"
                        + $"                        ? global::{_space}.Json.Read{root.Name}(json)\n"
                        + "                        : null;\n"
                );
            }
            else
            {
                _ = properties.Append("                public global::System.ReadOnlyMemory<byte> Body { get; }\n\n");
                _ = assignments.Append($"                    Body = {Runtime}MockRequest.Body(context);\n");
            }
        }

        return "\n            public sealed class Request\n            {\n"
            + properties
            + $"                internal Request({Context} context)\n                {{\n"
            + assignments
            + "                }\n            }\n";
    }

    /// <summary>
    /// The method <c>Respond{status}</c>. Ranges and <see langword="default"/> take the status, the body has the type of the
    /// response.
    /// </summary>
    private void Method(StringBuilder methods, ApiResponse response, int index, string pointer)
    {
        var isDefault = response.Status == "default";
        var isRange = !isDefault && response.Status[1] == 'X';
        var first = isDefault ? 200 : int.Parse(response.Status.Replace("X", "0"), CultureInfo.InvariantCulture);

        if (first < 200)
        {
            Unsupported(
                pointer,
                "an informational status is never the final response, scenarios have no method for it"
            );
            return;
        }

        var suffix = isDefault ? "Default" : response.Status;
        var status = isDefault || isRange ? "status" : response.Status;
        var parameters = new List<string>();
        var check = new StringBuilder();

        if (isDefault || isRange)
        {
            parameters.Add("int status");
        }

        if (isRange)
        {
            var last = (first + 99).ToString(CultureInfo.InvariantCulture);
            _ = check.Append(
                $"                global::System.ArgumentOutOfRangeException.ThrowIfLessThan(status, {first});\n"
                    + "                global::System.ArgumentOutOfRangeException.ThrowIfGreaterThan(status, "
                    + last
                    + ");\n"
            );
        }

        var arguments = "null, default(global::System.ReadOnlyMemory<byte>)";

        // These never have a body.
        if (first is not (204 or 205 or 304) && Pick(response, pointer + "/content/") is var (content, rank))
        {
            var type = ContentType(content, rank);
            var location = pointer + "/content/" + Escape(content.ContentType);
            string parameter;
            string value;

            if (_roots.TryGetValue((index, response.Status), out var root))
            {
                // The DTO belongs to the first JSON media type with a schema, which need not be the one picked above.
                var json = response.Content.First(entry => entry.Schema is not null && IsJson(entry.ContentType));
                type = json.ContentType.Trim();
                parameter = root.Type + " body";
                value = $"global::{_space}.Json.Write{root.Name}(body)";

                if (!root.Type.EndsWith("?", StringComparison.Ordinal))
                {
                    _ = check.Append("                global::System.ArgumentNullException.ThrowIfNull(body);\n");
                }
            }
            else if (rank == 2)
            {
                (parameter, value) = ("global::System.ReadOnlyMemory<byte> body", "body");
            }
            else
            {
                var argument = rank == 0 ? "json" : "body";
                (parameter, value) = ("string " + argument, argument);
            }

            // A string is sent as UTF-8, whatever the definition declares.
            // The body is not known here, and a replaced charset is already reported for the default response.
            type = Charset(type, rank == 2 ? string.Empty : "\u00e9", rank == 1, null);
            parameters.Add(parameter);
            arguments = Literal(type) + ", " + value;
        }

        _ = methods.Append(
            $"\n            public void Respond{suffix}({string.Join(", ", parameters)})\n            {{\n"
                + $"{check}                RespondRaw({status}, {arguments});\n            }}\n"
        );
    }

    private static bool IsJson(string contentType)
    {
        var essence = Essence(contentType);

        return essence == "application/json" || essence.EndsWith("+json", StringComparison.Ordinal);
    }
}
