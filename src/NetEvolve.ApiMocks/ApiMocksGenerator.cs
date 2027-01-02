namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NetEvolve.CodeBuilder;

/// <summary>
/// Reads the OpenAPI definitions passed as <c>AdditionalFiles</c> with the metadata <c>ApiMocksSpec</c>, emits one
/// namespace per definition and, depending on <c>MockHosting</c> and <c>MockHttps</c>, the entry point. DTOs come from
/// <see cref="DtoEmitter"/>, routes, request checks and default responses from
/// <see cref="ResponseEmitter"/>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ApiMocksGenerator : IIncrementalGenerator
{
    private const string Format = "'{0}' at {1}: {2}";
    private const string Category = "ApiMocks";

    private static readonly DiagnosticDescriptor _invalid = new(
        "NAM0001",
        "Invalid OpenAPI definition",
        Format,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _externalReference = new(
        "NAM0002",
        "External reference",
        Format,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _unsupported = new(
        "NAM0003",
        "Unsupported part of a definition",
        Format,
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _security = new(
        "NAM0004",
        "Security is not evaluated",
        Format,
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _unsupportedVersion = new(
        "NAM0005",
        "Unsupported OpenAPI version",
        Format,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _invalidName = new(
        "NAM0006",
        "Invalid definition name",
        "'{0}': '{1}' is not a C# identifier, set 'Name' on the ApiMocksSpec item",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _duplicateName = new(
        "NAM0007",
        "Duplicate definition name",
        "'{0}': the name '{1}' is already used by another definition",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _invalidPort = new(
        "NAM0008",
        "Invalid port",
        "'{0}': '{1}' is not a port between 1 and 65535",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _reservedPath = new(
        "NAM0009",
        "Reserved path",
        Format,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _conflict = new(
        "NAM0010",
        "Route conflict",
        "'{0}' ({1}) at {2} and '{3}' ({4}) at {5} both answer {6} requests on port {7}; "
            + "set another 'Port' on one ApiMocksSpec item",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _invalidScenario = new(
        "NAM0011",
        "Invalid scenario",
        "'{0}': {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _duplicateScenario = new(
        "NAM0012",
        "Duplicate scenario name",
        "'{0}': the name '{1}' is already used by another scenario",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _contradictingExample = new(
        "NAM0013",
        "Example contradicts its schema",
        Format,
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _invalidBehavior = new(
        "NAM0014",
        "Invalid behavior",
        "'{0}': {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor _uncheckedConstraints = new(
        "NAM0015",
        "Constraints are not checked",
        Format,
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true
    );

    private static readonly Dictionary<string, DiagnosticDescriptor> _descriptors = new[]
    {
        _invalid,
        _externalReference,
        _unsupported,
        _security,
        _unsupportedVersion,
        _reservedPath,
        _contradictingExample,
        _uncheckedConstraints,
    }.ToDictionary(static descriptor => descriptor.Id, StringComparer.Ordinal);

    private const int DefaultPort = 8080;
    internal const string Header = "// <auto-generated/>\n";

    // Every reference to a file contains its name, as it is or escaped as in an URI.
    private static bool Mentions(string text, string path, EquatableArray<(string Path, string Text)> files)
    {
        var self = ReferenceBundler.Normalize(path);

        foreach (var (other, _) in files)
        {
            var name = System.IO.Path.GetFileName(other);

            if (
                other != self
                && (
                    text.IndexOf(name, StringComparison.Ordinal) >= 0
                    || text.IndexOf(Uri.EscapeDataString(name), StringComparison.Ordinal) >= 0
                )
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // What a definition may reference: nothing but the files of the project.
        var files = context
            .AdditionalTextsProvider.Where(static file => IsReadable(file.Path))
            .Select(
                static (file, token) =>
                    (Path: ReferenceBundler.Normalize(file.Path), Text: file.GetText(token)?.ToString() ?? string.Empty)
            )
            .Collect()
            .Select(static (all, _) => new EquatableArray<(string Path, string Text)>(all));

        var definitions = context
            .AdditionalTextsProvider.Combine(context.AnalyzerConfigOptionsProvider)
            .Select(
                static (pair, token) =>
                {
                    var options = pair.Right.GetOptions(pair.Left);

                    // Path and text, so that a new instance with the same content changes nothing.
                    return (
                        pair.Left.Path,
                        Text: pair.Left.GetText(token)?.ToString() ?? string.Empty,
                        IsSpec: Metadata(options, "ApiMocksSpec").Equals("true", StringComparison.OrdinalIgnoreCase),
                        Name: Metadata(options, "Name"),
                        Port: Metadata(options, "Port")
                    );
                }
            )
            .Where(static item => item.IsSpec)
            .Combine(files)
            // A definition which names no other file does not depend on them: a change of one does not load it again.
            .Select(
                static (pair, _) =>
                    (
                        Item: pair.Left,
                        Files: Mentions(pair.Left.Text, pair.Left.Path, pair.Right)
                            ? pair.Right
                            : new EquatableArray<(string Path, string Text)>([])
                    )
            )
            .Select(
                static (pair, token) =>
                {
                    var (item, others) = pair;
                    var fileName = System.IO.Path.GetFileName(item.Path);
                    token.ThrowIfCancellationRequested();
                    var texts = new Dictionary<string, string>(StringComparer.Ordinal);

                    foreach (var (path, content) in others)
                    {
                        texts[path] = content;
                    }

                    return (
                        Definition: OpenApiLoader.Load(fileName, item.Text, item.Path, texts),
                        Name: item.Name.Length > 0 ? item.Name : System.IO.Path.GetFileNameWithoutExtension(fileName),
                        item.Port,
                        Source: item.Path
                    );
                }
            )
            .WithTrackingName("Loaded");

        var project = context.AnalyzerConfigOptionsProvider.Select(
            static (provider, _) =>
                (
                    Hosting: Property(provider.GlobalOptions, "MockHosting"),
                    Https: Property(provider.GlobalOptions, "MockHttps") == "true",
                    RootNamespace: Property(provider.GlobalOptions, "RootNamespace")
                )
        );

        var scenarios = context.SyntaxProvider.ForAttributeWithMetadataName(
            ScenarioClass.Attribute,
            static (_, _) => true,
            static (match, _) => ScenarioClass.Read(match)
        );

        // No attribute marks a behavior, the interface is enough.
        var behaviors = context
            .SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => BehaviorClass.IsCandidate(node),
                static (match, token) => BehaviorClass.Read(match, token)
            )
            .Where(static behavior => behavior is not null)
            .Select(static (behavior, _) => behavior!);

        // Emitted per definition: a change of a scenario or behavior does not emit the definitions again.
        // Descriptions of request bodies cost compile time and size: only with code which has such rules. Their type
        // argument cannot be inferred, so the name is always written with one.
        var bodyRules = context
            .SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is GenericNameSyntax { Identifier.ValueText: "Members" or "Body" },
                static (match, _) => ((GenericNameSyntax)match.Node).Identifier.ValueText
            )
            .Collect()
            .Select(static (names, _) => new BodyRules(names.Contains("Members"), names.Contains("Body")));

        var emitted = definitions
            .Combine(project.Select(static (project, _) => Sanitize(project.RootNamespace)))
            .Combine(bodyRules)
            .Select(static (pair, token) => Generate(pair.Left.Left, pair.Left.Right, pair.Right, token))
            .WithTrackingName("Emitted");

        // The sources of a definition are an output of their own: unchanged ones are not parsed again.
        var names = emitted
            .Select(static (item, _) => (item.Name, Path: item.Source))
            .Collect()
            .Select(static (all, _) => new EquatableArray<(string Name, string Path)>(all));

        context.RegisterSourceOutput(emitted.Combine(names), static (output, input) =>
            AddSources(output, input.Left, input.Right)
        );

        context.RegisterSourceOutput(
            emitted.Collect().Combine(project).Combine(scenarios.Collect()).Combine(behaviors.Collect()),
            static (output, input) =>
                Emit(
                    output,
                    input.Left.Left.Left,
                    input.Left.Right,
                    input.Right,
                    input.Left.Left.Right.Hosting,
                    input.Left.Left.Right.Https
                )
        );
    }

    private sealed record Emitted(
        ApiDefinition Definition,
        string Name,
        string Port,
        string Source,
        (string Space, DtoResult Dtos, ResponseResult Responses)? Code
    );

    private static Emitted Generate(
        (ApiDefinition Definition, string Name, string Port, string Source) input,
        string rootNamespace,
        BodyRules rules,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();

        var (definition, name, port, source) = input;

        // What Emit rejects because of the definition itself is not emitted.
        if (definition.HasErrors || !IsValidName(name) || !TryParsePort(port, out _))
        {
            return new(definition, name, port, source, null);
        }

        var space = rootNamespace.Length == 0 ? name : rootNamespace + "." + name;
        token.ThrowIfCancellationRequested();
        var dtos = DtoEmitter.Emit(definition, space, name, rules.Schemas);
        token.ThrowIfCancellationRequested();

        return new(
            definition,
            name,
            port,
            source,
            (space, dtos, ResponseEmitter.Emit(definition, space, name, dtos, rules.Members))
        );
    }

    private static void AddSources(
        SourceProductionContext output,
        Emitted item,
        EquatableArray<(string Name, string Path)> all
    )
    {
        // Of several definitions with one name only the first is mocked, the others are reported.
        if (
            item.Code is { } code
            && all.First(x => x.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)).Path == item.Source
        )
        {
            output.AddSource(item.Name + ".Models.g.cs", SourceText.From(code.Dtos.Source, Encoding.UTF8));
            output.AddSource(item.Name + ".Scenarios.g.cs", SourceText.From(code.Responses.Scenarios, Encoding.UTF8));

            // The handlers and bodies are the largest part, so they are not in the file which names all definitions.
            _ = TryParsePort(item.Port, out var port);
            var definition = new CSharpCodeBuilder()
                .Append(Header)
                .Append("\nnamespace ")
                .Append(code.Space)
                .Append("\n{\n    internal static class Definition\n    {\n        public const int Port = ")
                .Append(port.ToString(CultureInfo.InvariantCulture))
                .Append(";\n\n")
                .Append(code.Responses.Source)
                .Append("    }\n}\n");
            output.AddSource(item.Name + ".Definition.g.cs", SourceText.From(definition.ToString(), Encoding.UTF8));
        }
    }

    private static bool IsValidName(string name) =>
        SyntaxFacts.IsValidIdentifier(name) && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None;

    private static bool TryParsePort(string text, out int port)
    {
        port = DefaultPort;

        return text.Length == 0
            || (
                int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                && port is > 0 and <= ushort.MaxValue
            );
    }

    private static bool IsReadable(string path) =>
        System.IO.Path.GetExtension(path).ToUpperInvariant() is ".JSON" or ".YAML" or ".YML";

    private static string Metadata(AnalyzerConfigOptions options, string name) =>
        options.TryGetValue("build_metadata.AdditionalFiles." + name, out var value) ? value : string.Empty;

    private static string Property(AnalyzerConfigOptions options, string name) =>
        options.TryGetValue("build_property." + name, out var value) ? value : string.Empty;

    private static void Emit(
        SourceProductionContext output,
        ImmutableArray<Emitted> definitions,
        ImmutableArray<ScenarioClass> scenarios,
        ImmutableArray<BehaviorClass> behaviors,
        string hosting,
        bool https
    )
    {
        var counts = new CSharpCodeBuilder();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ports = new SortedSet<int>();
        var mocked = new List<(ApiDefinition Definition, string Name, int Port)>();
        var spaces = new List<(string Space, string Name)>();
        var routes = new List<(int Definition, int Port, ApiRoute Route)>();

        foreach (var (definition, name, portText, _, generated) in definitions)
        {
            Forward(definition, definition.Diagnostics);

            // Name and port end up in the generated code, so nothing unchecked passes this point.
            var validName = IsValidName(name);
            var validPort = TryParsePort(portText, out var port);

            if (!validName)
            {
                Report(_invalidName, definition.Name, name);
            }
            else if (!names.Add(name))
            {
                Report(_duplicateName, definition.Name, name);
                validName = false;
            }

            if (!validPort)
            {
                Report(_invalidPort, definition.Name, portText);
            }

            if (!validName || !validPort || definition.HasErrors)
            {
                continue;
            }

            var (space, dtos, responses) = generated!.Value;
            _ = ports.Add(port);
            Forward(definition, dtos.Diagnostics);
            Forward(definition, responses.Diagnostics);

            if (definition.UncheckedConstraints.Length > 0)
            {
                var message = $"requests are not checked against {definition.UncheckedConstraints}, only examples are";
                Forward(definition, [new ApiDiagnostic(ApiDiagnostic.UncheckedConstraints, "#", message)]);
            }
            spaces.Add((space, name));
            routes.AddRange(responses.Routes.Select(route => (mocked.Count, port, route)));
            mocked.Add((definition, name, port));
            var literal = SymbolDisplay.FormatLiteral(definition.Name, quote: true);
            _ = counts.Append("        (").Append(literal).Append(", ").Append(definition.Operations.Count);
            _ = counts.Append("),\n");
        }

        foreach (var (second, route, first, otherRoute) in RouteConflicts.Find(routes))
        {
            var (definition, name, port) = mocked[second];
            var (other, otherName, _) = mocked[first];
            Report(
                _conflict,
                definition.Name,
                name,
                route.Pointer,
                other.Name,
                otherName,
                otherRoute.Pointer,
                route.Method,
                port
            );
        }

        if (definitions.Length > 0)
        {
            Add(
                "ApiMocksDefinitions.g.cs",
                "internal static class ApiMocksDefinitions\n{\n"
                    + "    public static readonly (string Name, int Operations)[] All =\n"
                    + "        new (string Name, int Operations)[]\n    {\n"
                    + counts
                    + "    };\n}\n"
            );
        }

        var valid = new List<ScenarioClass>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var scenario in scenarios.OrderBy(static scenario => scenario.Type, StringComparer.Ordinal))
        {
            if (scenario.Problem is { } problem)
            {
                Report(_invalidScenario, scenario.Type, problem);
            }
            else if (!used.Add(scenario.Name))
            {
                Report(_duplicateScenario, scenario.Type, scenario.Name);
            }
            else
            {
                valid.Add(scenario);
            }
        }

        var applied = new List<BehaviorClass>();

        // Each part of a partial class with a base list is found.
        foreach (var behavior in behaviors.Distinct().OrderBy(static behavior => behavior.Type, StringComparer.Ordinal))
        {
            if (behavior.Problem is { } problem)
            {
                Report(_invalidBehavior, behavior.Type, problem);
            }
            else
            {
                applied.Add(behavior);
            }
        }

        if (definitions.Length > 0 || hosting is "Standalone" or "Container")
        {
            Add("ApiMocksScenarios.g.cs", ScenarioClass.Registration(valid, spaces));
            Add("ApiMocksBehaviors.g.cs", BehaviorClass.Registration(applied, spaces));
        }

        if (hosting is "Standalone" or "Container")
        {
            Add("ApiMocksEntryPoint.g.cs", EntryPoint(hosting == "Container", https, ports));
        }

        void Forward(ApiDefinition definition, IEnumerable<ApiDiagnostic> diagnostics)
        {
            foreach (var diagnostic in diagnostics.Distinct())
            {
                Report(_descriptors[diagnostic.Id], definition.Name, diagnostic.Pointer, diagnostic.Message);
            }
        }

        void Report(DiagnosticDescriptor descriptor, params object[] arguments) =>
            output.ReportDiagnostic(Diagnostic.Create(descriptor, Location.None, arguments));

        void Add(string hintName, string source) =>
            output.AddSource(hintName, SourceText.From(Header + source, Encoding.UTF8));
    }

    /// <summary>
    /// Only a container has to be reachable from other hosts, everything else stays on the loopback. This is decided
    /// at start, because a project with <c>MockHosting=Container</c> also runs on developer machines.
    /// </summary>
    private static string EntryPoint(bool container, bool https, SortedSet<int> ports)
    {
        var (prefix, host) = container ? ("$", "{host}") : (string.Empty, "localhost");
        _ = ports.Remove(DefaultPort);
        var scheme = https ? "https" : "http";
        var urls = string.Join(
            ", ",
            new[] { DefaultPort }
                .Concat(ports)
                .Select(port => FormattableString.Invariant($"{prefix}\"{scheme}://{host}:{port}\""))
        );

        return "internal static class ApiMocksEntryPoint\n{\n"
            + "    private static void Main(string[] args)\n    {\n"
            + "        var builder = global::Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder(args);\n"
            + (container ? ContainerHost : string.Empty)
            + QuietRequestLog
            + (https ? HttpsConfiguration : string.Empty)
            + "        global::Microsoft.AspNetCore.Hosting.HostingAbstractionsWebHostBuilderExtensions.UseUrls(\n"
            + "            builder.WebHost, "
            + urls
            + ");\n        var app = builder.Build();\n"
            + "        var operations = ApiMocksBehaviors.Operations();\n"
            + "        global::NetEvolve.ApiMocks.Runtime.MockApplicationBuilderExtensions.UseApiMocks("
            + "app, operations, ApiMocksScenarios.Create(), app.Configuration[\"Mock:Scenario\"], "
            + "ApiMocksBehaviors.Create(), operations);\n"
            + (https ? RunHttps : "        app.Run();\n")
            + "    }\n}\n";
    }

    // Every request would write several lines to the console. An own log level of the user wins.
    private const string QuietRequestLog =
        "        if (builder.Configuration[\"Logging:LogLevel:Microsoft.AspNetCore\"] is null\n"
        + "            && builder.Configuration[\"Logging:LogLevel:Default\"] is null)\n"
        + "        {\n"
        + "            global::Microsoft.Extensions.Logging.FilterLoggingBuilderExtensions.AddFilter(\n"
        + "                builder.Logging, \"Microsoft.AspNetCore\", global::Microsoft.Extensions.Logging.LogLevel.Warning);\n"
        + "        }\n";

    // The slim builder does not read certificates, neither the development certificate nor Kestrel:Certificates.
    private const string HttpsConfiguration =
        "        global::Microsoft.AspNetCore.Hosting.WebHostBuilderKestrelExtensions.UseKestrelHttpsConfiguration("
        + "builder.WebHost);\n"
        // Endpoints from the configuration replace the addresses of the mock, also with HTTP ones.
        + "        foreach (var endpoint in builder.Configuration.GetSection(\"Kestrel:Endpoints\").GetChildren())\n"
        + "        {\n"
        + "            throw new global::System.InvalidOperationException(\n"
        + "                \"The mock serves HTTPS only and does not accept endpoints from the configuration. \"\n"
        + "                + \"Remove the settings below '\" + endpoint.Path + \"'.\");\n"
        + "        }\n";

    // Without a certificate the start fails. The message of Kestrel does not know how a container gets one.
    private const string RunHttps =
        "        try\n        {\n            app.Run();\n        }\n"
        + "        catch (global::System.InvalidOperationException exception)\n        {\n"
        + "            throw new global::System.InvalidOperationException(\n"
        + "                \"The mock serves HTTPS only and could not start. Locally, create the development certificate \"\n"
        + "                + \"with 'dotnet dev-certs https'. In a container, mount a certificate read-only and set \"\n"
        + "                + \"Kestrel__Certificates__Default__Path, for PEM files also KeyPath.\",\n"
        + "                exception);\n        }\n";

    // DOTNET_RUNNING_IN_CONTAINER is set by the .NET base images. Mock:ListenAny is the explicit opt-in elsewhere.
    private const string ContainerHost =
        "        var host =\n"
        + "            global::System.Environment.GetEnvironmentVariable(\"DOTNET_RUNNING_IN_CONTAINER\") == \"true\"\n"
        + "            || builder.Configuration[\"Mock:ListenAny\"] == \"true\"\n"
        + "                ? \"*\"\n"
        + "                : \"localhost\";\n";

    /// <summary>The root namespace defaults to the project name, which need not be a valid namespace.</summary>
    private static string Sanitize(string rootNamespace) =>
        string.Join(
            ".",
            rootNamespace
                .Split('.')
                .Where(static segment => segment.Length > 0)
                .Select(static segment =>
                {
                    var name = new string(
                        segment.Select(static c => SyntaxFacts.IsIdentifierPartCharacter(c) ? c : '_').ToArray()
                    );
                    name = SyntaxFacts.IsIdentifierStartCharacter(name[0]) ? name : "_" + name;

                    return SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;
                })
        );
}
