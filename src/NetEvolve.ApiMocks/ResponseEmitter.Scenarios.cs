namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NetEvolve.CodeBuilder;

/// <summary>Generates <c>I{Name}Behavior</c>, <c>{Name}BehaviorBuilder</c>, <c>I{Name}Scenario</c> and
/// <c>{Name}ScenarioBuilder</c> of one definition.</summary>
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
        var members = new CSharpCodeBuilder();
        var types = new CSharpCodeBuilder();
        var rules = new CSharpCodeBuilder();

        foreach (var (index, operation) in mocked)
        {
            var type = operation + "Builder";
            var methods = new CSharpCodeBuilder();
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
            _ = members.AppendInterpolated(
                $"        private {type}? _{operation};\n"
                    + $"        public {type} {operation} => _{operation} ??= new {type}();\n\n"
            );
            var requestType = RequestType(definition.Operations[index], index);
            _ = types.AppendInterpolated(
                $"        public sealed class {type} : {Runtime}MockOperationBuilder\n        {{\n"
                    + $"            internal {type}()\n            {{\n            }}\n\n"
                    + $"            private {type}({type} source, global::System.Func<{Context}, bool> predicate)\n"
                    + $"                : base(source, predicate)\n            {{\n            }}\n\n"
                    + $"            public {type} When(global::System.Func<Request, bool> predicate)\n"
                    + $"            {{\n"
                    + $"                global::System.ArgumentNullException.ThrowIfNull(predicate);\n"
                    + $"                return new {type}(\n                    this,\n"
                    + $"                    context => predicate({Runtime}MockRequest.Once<Request>(context, static c => new Request(c)))\n"
                    + $"                );\n"
                    + $"            }}\n\n"
                    + $"            public new {type} Delay(global::System.TimeSpan delay)\n            {{\n"
                    + $"                _ = base.Delay(delay);\n                return this;\n            }}\n"
                    + $"{methods}"
                    + $"{requestType}"
                    + $"        }}\n\n"
            );
            _ = rules.AppendInterpolated(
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

        return ApiMocksGenerator.Header
            + $"#nullable enable\n#pragma warning disable CS1591\nnamespace {_space}\n{{\n"
            + mock
            + Behaviors(definition, name, mocked)
            + $"    public interface I{name}Scenario\n    {{\n        void Configure({builder} mock);\n    }}\n\n"
            + $"    public sealed class {builder}\n    {{\n        internal {builder}()\n        {{\n        }}\n\n"
            + members.ToString()
            + types.ToString()
            + "        internal void AddTo(global::System.Collections.Generic.IDictionary<string, "
            + $"{Runtime}MockOperationBuilder> rules)\n        {{\n{rules}        }}\n    }}\n}}\n";
    }

    /// <summary>The class <c>Request</c>, what the predicate of <c>When</c> sees.</summary>
    /// <summary>The parameters with their type and property name, which scenarios and behaviors share.</summary>
    private IEnumerable<(ApiParameter Parameter, string Type, bool IsList, string Name)> Typed(
        ApiOperation operation,
        params string[] reserved
    )
    {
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
        used.UnionWith(reserved);

        foreach (var (parameter, kind, isList, _) in Described(operation))
        {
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

            yield return (parameter, type, isList, DtoEmitter.Unique(used, DtoEmitter.Pascal(parameter.Name, "Value")));
        }
    }

    /// <summary>The source of <c>{Name}BehaviorBuilder</c>.</summary>
    private string Behaviors(ApiDefinition definition, string name, IReadOnlyList<(int Index, string Name)> mocked)
    {
        var builder = name + "BehaviorBuilder";
        var members = new CSharpCodeBuilder();
        var types = new CSharpCodeBuilder();

        foreach (var (index, operation) in mocked)
        {
            var type = operation + "Rules";
            var properties = new CSharpCodeBuilder();
            var operationOf = definition.Operations[index];

            // Parameters without a kind are not checked, so no rule can concern them.
            var unchecked_ = Described(operationOf).Where(static x => x.Kind is null).Select(static x => x.Parameter);
            var skipped = new HashSet<ApiParameter>(unchecked_);

            foreach (var (parameter, value, _, property) in Typed(operationOf, type))
            {
                if (skipped.Contains(parameter))
                {
                    continue;
                }

                // Without state in this class: only what a behavior uses is left after trimming.
                _ = properties.AppendInterpolated(
                    $"                public {Runtime}MockParameterRule<{value}> {property} =>\n"
                        + $"                    _mock.Parameters<{value}>(ApiMocksFilter({Literal(operation)}, "
                        + $"{Runtime}MockParameterLocation.{parameter.In}, {Literal(parameter.Name)}));\n\n"
                );
            }

            if (properties.Length == 0)
            {
                continue;
            }

            _ = members.AppendInterpolated($"        public {type} {operation} => new {type}(this);\n\n");
            _ = types.AppendInterpolated(
                $"        public sealed class {type}\n        {{\n"
                    + $"            private readonly {Runtime}MockBehaviorBuilder _mock;\n\n"
                    + $"            internal {type}({Runtime}MockBehaviorBuilder mock) => _mock = mock;\n\n"
                    + $"{properties}"
                    + $"        }}\n\n"
            );
        }

        // One method for all rules instead of a lambda for each parameter of each operation.
        var filter =
            types.Length == 0
                ? string.Empty
                : $"        private static global::System.Func<{Runtime}MockBehaviorParameter, bool> ApiMocksFilter(\n"
                    + $"            string operation,\n            {Runtime}MockParameterLocation location,\n"
                    + "            string name) =>\n"
                    + "            p => p.Operation == operation && p.Location == location && p.Name == name;\n\n";

        return $"    public interface I{name}Behavior\n    {{\n        void Configure({builder} mock);\n    }}\n\n"
            + $"    public sealed class {builder} : {Runtime}MockBehaviorBuilder\n    {{\n"
            + $"        public {builder}(string behavior)\n            : base(behavior)\n        {{\n        }}\n\n"
            + members
            + filter
            + types
            + "    }\n\n";
    }

    private string RequestType(ApiOperation operation, int index)
    {
        var properties = new CSharpCodeBuilder();
        var assignments = new CSharpCodeBuilder();
        foreach (var (parameter, type0, isList, name) in Typed(operation))
        {
            var type = type0;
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

            _ = properties.AppendInterpolated(
                $"                public {type}{(required ? "" : "?")} {name} {{ get; }}\n\n"
            );
            _ = assignments.AppendInterpolated($"                    {name} = {values};\n");
        }

        if (operation.RequestBody is not null)
        {
            if (_roots.TryGetValue((index, "Request"), out var root))
            {
                var type = root.Type.TrimEnd('?') + "?";
                _ = properties.AppendInterpolated($"                public {type} Body {{ get; }}\n\n");
                _ = assignments.AppendInterpolated(
                    $"                    Body = {Runtime}MockRequest.JsonBody(context) is {{ }} json\n"
                        + $"                        ? global::{_space}.Json.Read{root.Name}(json)\n"
                        + $"                        : null;\n"
                );
            }
            else
            {
                _ = properties.Append("                public global::System.ReadOnlyMemory<byte> Body { get; }\n\n");
                _ = assignments.AppendInterpolated($"                    Body = {Runtime}MockRequest.Body(context);\n");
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
    private void Method(CSharpCodeBuilder methods, ApiResponse response, int index, string pointer)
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
        var check = new CSharpCodeBuilder();

        if (isDefault || isRange)
        {
            parameters.Add("int status");
        }

        if (isRange)
        {
            var last = (first + 99).ToString(CultureInfo.InvariantCulture);
            _ = check.AppendInterpolated(
                $"                global::System.ArgumentOutOfRangeException.ThrowIfLessThan(status, {first});\n"
                    + $"                global::System.ArgumentOutOfRangeException.ThrowIfGreaterThan(status, "
                    + $"{last}"
                    + $");\n"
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

        _ = methods.AppendInterpolated(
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
