namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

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

    private static readonly Dictionary<string, DiagnosticDescriptor> _descriptors = new[]
    {
        _invalid,
        _externalReference,
        _unsupported,
        _security,
        _unsupportedVersion,
        _reservedPath,
        _contradictingExample,
    }.ToDictionary(static descriptor => descriptor.Id, StringComparer.Ordinal);

    private const int DefaultPort = 8080;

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
                static (pair, _) =>
                {
                    var options = pair.Right.GetOptions(pair.Left);

                    return (
                        File: pair.Left,
                        IsSpec: Metadata(options, "ApiMocksSpec").Equals("true", StringComparison.OrdinalIgnoreCase),
                        Name: Metadata(options, "Name"),
                        Port: Metadata(options, "Port")
                    );
                }
            )
            .Where(static item => item.IsSpec)
            .Combine(files)
            .Select(
                static (pair, token) =>
                {
                    var (item, others) = pair;
                    var fileName = System.IO.Path.GetFileName(item.File.Path);
                    var texts = new Dictionary<string, string>(StringComparer.Ordinal);

                    foreach (var (path, content) in others)
                    {
                        texts[path] = content;
                    }

                    return (
                        Definition: OpenApiLoader.Load(
                            fileName,
                            item.File.GetText(token)?.ToString() ?? string.Empty,
                            item.File.Path,
                            texts
                        ),
                        Name: item.Name.Length > 0 ? item.Name : System.IO.Path.GetFileNameWithoutExtension(fileName),
                        item.Port
                    );
                }
            );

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

        var behaviors = context.SyntaxProvider.ForAttributeWithMetadataName(
            BehaviorClass.Attribute,
            static (_, _) => true,
            static (match, _) => BehaviorClass.Read(match)
        );

        context.RegisterSourceOutput(
            definitions.Collect().Combine(project).Combine(scenarios.Collect()).Combine(behaviors.Collect()),
            static (output, input) =>
                Emit(
                    output,
                    input.Left.Left.Left,
                    input.Left.Right,
                    input.Right,
                    input.Left.Left.Right.Hosting,
                    input.Left.Left.Right.Https,
                    Sanitize(input.Left.Left.Right.RootNamespace)
                )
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
        ImmutableArray<(ApiDefinition Definition, string Name, string Port)> definitions,
        ImmutableArray<ScenarioClass> scenarios,
        ImmutableArray<BehaviorClass> behaviors,
        string hosting,
        bool https,
        string rootNamespace
    )
    {
        var counts = new StringBuilder();
        var namespaces = new StringBuilder();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ports = new SortedSet<int>();
        var mocked = new List<(ApiDefinition Definition, string Name, int Port)>();
        var spaces = new List<(string Space, string Name)>();
        var routes = new List<(int Definition, int Port, ApiRoute Route)>();

        foreach (var (definition, name, portText) in definitions)
        {
            Forward(definition, definition.Diagnostics);

            // Name and port end up in the generated code, so nothing unchecked passes this point.
            var port = DefaultPort;
            var validName = SyntaxFacts.IsValidIdentifier(name) && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None;
            var validPort =
                portText.Length == 0
                || (
                    int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                    && port is > 0 and <= ushort.MaxValue
                );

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

            var space = rootNamespace.Length == 0 ? name : rootNamespace + "." + name;
            _ = ports.Add(port);
            var dtos = DtoEmitter.Emit(definition, space, name);
            Forward(definition, dtos.Diagnostics);
            Add(name + ".Models.g.cs", dtos.Source);

            var responses = ResponseEmitter.Emit(definition, space, name, dtos);
            Forward(definition, responses.Diagnostics);
            Add(name + ".Scenarios.g.cs", responses.Scenarios);
            spaces.Add((space, name));
            routes.AddRange(responses.Routes.Select(route => (mocked.Count, port, route)));
            mocked.Add((definition, name, port));
            _ = namespaces
                .Append("\nnamespace ")
                .Append(space)
                .Append("\n{\n    internal static class Definition\n    {\n        public const int Port = ")
                .Append(port.ToString(CultureInfo.InvariantCulture))
                .Append(";\n\n")
                .Append(responses.Source)
                .Append("    }\n}\n");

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
                    + namespaces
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

        foreach (var behavior in behaviors.OrderBy(static behavior => behavior.Type, StringComparer.Ordinal))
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
            output.AddSource(hintName, SourceText.From("// <auto-generated/>\n" + source, Encoding.UTF8));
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
