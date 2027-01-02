namespace NetEvolve.ApiMocks;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetEvolve.CodeBuilder;

/// <summary>A class of the mock project which implements a behavior interface.</summary>
/// <param name="Type">Fully qualified name of the class.</param>
/// <param name="Problem">Why it cannot be registered, <see langword="null"/> if it can.</param>
/// <remarks>As with scenarios, the interfaces of the definitions are tested in the generated code.</remarks>
internal sealed record BehaviorClass(string Type, string? Problem)
{
    private const string Interface = "NetEvolve.ApiMocks.Runtime.IMockBehavior";

    public static bool IsCandidate(SyntaxNode node) =>
        node is TypeDeclarationSyntax { BaseList: not null } and not InterfaceDeclarationSyntax;

    public static BehaviorClass? Read(GeneratorSyntaxContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        if (
            context.SemanticModel.GetDeclaredSymbol(context.Node, token)
                is not INamedTypeSymbol { IsAbstract: false } type
            || !Implements(type, new HashSet<ISymbol>(SymbolEqualityComparer.Default))
        )
        {
            return null;
        }

        return new(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), ScenarioClass.CheckClass(type));
    }

    // I{Name}Behavior is generated, so it is an unknown type here, as a base type or as an interface.
    private static bool Implements(INamedTypeSymbol type, HashSet<ISymbol> seen)
    {
        if (!seen.Add(type))
        {
            return false;
        }

        if (type.TypeKind == TypeKind.Error)
        {
            return type.Name.StartsWith("I", StringComparison.Ordinal)
                && type.Name.EndsWith("Behavior", StringComparison.Ordinal);
        }

        return type.ToDisplayString() == Interface
            || (type.BaseType is { } parent && Implements(parent, seen))
            || type.Interfaces.Any(x => Implements(x, seen));
    }

    /// <summary>The class <c>ApiMocksBehaviors</c>.</summary>
    /// <param name="behaviors">Valid behaviors.</param>
    /// <param name="definitions">Namespace and name of each definition.</param>
    public static string Registration(
        IEnumerable<BehaviorClass> behaviors,
        IReadOnlyList<(string Space, string Name)> definitions
    )
    {
        const string Runtime = "global::NetEvolve.ApiMocks.Runtime.";
        const string List = "global::System.Collections.Generic.List";
        var entries = new CSharpCodeBuilder();
        var methods = new CSharpCodeBuilder();
        var number = 0;

        foreach (var behavior in behaviors)
        {
            var name = SymbolDisplay.FormatLiteral(
                behavior.Type.Substring(behavior.Type.LastIndexOf('.') + 1).Replace("global::", string.Empty),
                quote: true
            );
            _ = entries.AppendInterpolated($"        Create{number}(registrations);\n");
            _ = methods.AppendInterpolated(
                $"\n    private static void Create{number}({List}<{Runtime}MockBehaviorRegistration> registrations)\n    {{\n"
                    + $"        object instance = new {behavior.Type}();\n\n"
                    + $"        if (instance is {Runtime}IMockBehavior all)\n        {{\n"
                    + $"            var mock = new {Runtime}MockBehaviorBuilder({name});\n"
                    + $"            all.Configure(mock);\n"
                    + $"            registrations.Add(new {Runtime}MockBehaviorRegistration(mock));\n        }}\n"
            );

            var index = 0;

            foreach (var (space, definition) in definitions)
            {
                _ = methods.AppendInterpolated(
                    $"\n        if (instance is global::{space}.I{definition}Behavior typed{index})\n        {{\n"
                        + $"            var mock = new global::{space}.{definition}BehaviorBuilder({name});\n"
                        + $"            typed{index}.Configure(mock);\n"
                        + $"            registrations.Add(new {Runtime}MockBehaviorRegistration(\n"
                        + $"                mock, new[] {{ \"{definition}\" }}));\n        }}\n"
                );
                index++;
            }

            _ = methods.Append("    }\n");
            number++;
        }

        var operations = string.Concat(
            definitions.Select(static definition =>
                $"        operations.AddRange(global::{definition.Space}.Definition.Operations);\n"
            )
        );

        return "internal static class ApiMocksBehaviors\n{\n"
            + $"    public static {Runtime}MockBehaviorRegistration[] Create()\n    {{\n"
            + $"        var registrations = new {List}<{Runtime}MockBehaviorRegistration>();\n"
            + entries
            + "        return registrations.ToArray();\n    }\n\n"
            + $"    public static {Runtime}MockOperation[] Operations()\n    {{\n"
            + $"        var operations = new {List}<{Runtime}MockOperation>();\n"
            + operations
            + $"        return operations.ToArray();\n    }}\n{methods}}}\n";
    }
}
