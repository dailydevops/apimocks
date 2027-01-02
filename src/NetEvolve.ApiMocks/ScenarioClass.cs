namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetEvolve.CodeBuilder;

/// <summary>A class of the mock project marked with <c>MockScenario</c>.</summary>
/// <param name="Type">Fully qualified name of the class.</param>
/// <param name="Name">Name of the scenario.</param>
/// <param name="IsDefault">Whether it is always active.</param>
/// <param name="Problem">Why it cannot be registered, <see langword="null"/> if it can.</param>
/// <remarks>
/// The interfaces of the class are generated, so the compiler cannot resolve them while the generator runs. The
/// registration therefore tests each class against the interface of every definition, without reflection.
/// </remarks>
internal sealed record ScenarioClass(string Type, string Name, bool IsDefault, string? Problem)
{
    public const string Attribute = "NetEvolve.ApiMocks.Runtime.MockScenarioAttribute";

    private const int MaxNameLength = 100;

    public static ScenarioClass Read(GeneratorAttributeSyntaxContext context)
    {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        var attribute = context.Attributes[0];
        var name = attribute.ConstructorArguments.FirstOrDefault().Value as string ?? string.Empty;

        return new(
            type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            name,
            attribute.NamedArguments.Any(static argument => argument.Key == "Default" && argument.Value.Value is true),
            Check(type, name)
        );
    }

    private static string? Check(INamedTypeSymbol type, string name)
    {
        if (
            name.Length is 0 or > MaxNameLength
            || !name.All(static c => c is < '\u0080' && (char.IsLetterOrDigit(c) || c is '.' or '_' or '-'))
        )
        {
            return $"the name must consist of 1 to {MaxNameLength} letters, digits, '.', '_' or '-'";
        }

        return CheckClass(type);
    }

    /// <summary>Why the generated code cannot create the class, <see langword="null"/> if it can.</summary>
    public static string? CheckClass(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (
                current.IsGenericType
                || current.IsFileLocal
                || current.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected
                || current.DeclaredAccessibility is Accessibility.ProtectedAndInternal
            )
            {
                return "the class must be visible to the project and not be generic";
            }
        }

        return
            !type.IsAbstract
            && type.InstanceConstructors.Any(static constructor =>
                constructor.Parameters.Length == 0
                && constructor.DeclaredAccessibility
                    is Accessibility.Public
                        or Accessibility.Internal
                        or Accessibility.ProtectedOrInternal
            )
            ? null
            : "the class must not be abstract and needs a parameterless constructor";
    }

    /// <summary>The class <c>ApiMocksScenarios</c>.</summary>
    /// <param name="scenarios">Valid scenarios with unique names.</param>
    /// <param name="definitions">Namespace and name of each definition.</param>
    public static string Registration(
        IEnumerable<ScenarioClass> scenarios,
        IReadOnlyList<(string Space, string Name)> definitions
    )
    {
        const string Runtime = "global::NetEvolve.ApiMocks.Runtime.";
        var entries = new CSharpCodeBuilder();
        var methods = new CSharpCodeBuilder();
        var number = 0;

        foreach (var scenario in scenarios)
        {
            var name = SymbolDisplay.FormatLiteral(scenario.Name, quote: true);
            _ = entries.AppendInterpolated(
                $"            new {Runtime}MockScenario({name}, {(scenario.IsDefault ? "true" : "false")}, "
                    + $"Configure{number}),\n"
            );
            _ = methods.AppendInterpolated(
                $"\n    private static void Configure{number}(global::System.Collections.Generic.IDictionary<string, "
                    + $"{Runtime}MockOperationBuilder> rules)\n    {{\n"
                    + $"        object scenario = new {scenario.Type}();\n        var implemented = false;\n"
            );

            for (var index = 0; index < definitions.Count; index++)
            {
                var (space, definition) = definitions[index];
                _ = methods.AppendInterpolated(
                    $"\n        if (scenario is global::{space}.I{definition}Scenario part{index})\n        {{\n"
                        + $"            var mock = new global::{space}.{definition}ScenarioBuilder();\n"
                        + $"            part{index}.Configure(mock);\n            mock.AddTo(rules);\n"
                        + $"            implemented = true;\n        }}\n"
                );
            }

            var message = SymbolDisplay.FormatLiteral(
                $"Scenario '{scenario.Name}' implements no scenario interface of a definition.",
                quote: true
            );
            _ = methods.Append(
                "\n        if (!implemented)\n        {\n"
                    + $"            throw new global::System.InvalidOperationException({message});\n"
                    + "        }\n    }\n"
            );
            number++;
        }

        return "internal static class ApiMocksScenarios\n{\n"
            + $"    public static {Runtime}MockScenario[] Create() =>\n"
            + $"        new {Runtime}MockScenario[]\n        {{\n{entries}        }};\n{methods}}}\n";
    }
}
