namespace NetEvolve.Understudy;

using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

/// <summary>A class of the mock project marked with <c>MockBehavior</c>.</summary>
/// <param name="Type">Fully qualified name of the class.</param>
/// <param name="Problem">Why it cannot be registered, <see langword="null"/> if it can.</param>
/// <remarks>As with scenarios, the interfaces of the definitions are tested in the generated code.</remarks>
internal sealed record BehaviorClass(string Type, string? Problem)
{
    public const string Attribute = "NetEvolve.Understudy.Runtime.MockBehaviorAttribute";

    public static BehaviorClass Read(GeneratorAttributeSyntaxContext context)
    {
        var type = (INamedTypeSymbol)context.TargetSymbol;

        return new(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), ScenarioClass.CheckClass(type));
    }

    /// <summary>The class <c>UnderstudyBehaviors</c>.</summary>
    /// <param name="behaviors">Valid behaviors.</param>
    /// <param name="definitions">Namespace and name of each definition.</param>
    public static string Registration(
        IEnumerable<BehaviorClass> behaviors,
        IReadOnlyList<(string Space, string Name)> definitions
    )
    {
        const string Runtime = "global::NetEvolve.Understudy.Runtime.";
        const string List = "global::System.Collections.Generic.List";
        var entries = new StringBuilder();
        var methods = new StringBuilder();
        var number = 0;

        foreach (var behavior in behaviors)
        {
            var message = SymbolDisplay.FormatLiteral(
                $"Behavior '{behavior.Type.Replace("global::", string.Empty)}' does not implement IMockBehavior.",
                quote: true
            );
            _ = entries.Append($"            Create{number}(),\n");
            _ = methods.Append(
                $"\n    private static {Runtime}MockBehaviorRegistration Create{number}()\n    {{\n"
                    + $"        object instance = new {behavior.Type}();\n"
                    + $"        var behavior = instance as {Runtime}IMockBehavior\n"
                    + $"            ?? throw new global::System.InvalidOperationException({message});\n"
                    + $"        var definitions = new {List}<string>();\n"
            );

            foreach (var (space, definition) in definitions)
            {
                _ = methods.Append(
                    $"\n        if (instance is global::{space}.I{definition}Behavior)\n        {{\n"
                        + $"            definitions.Add(\"{definition}\");\n        }}\n"
                );
            }

            _ = methods.Append(
                $"\n        return new {Runtime}MockBehaviorRegistration(\n"
                    + "            behavior, definitions.Count == 0 ? null : definitions.ToArray());\n    }\n"
            );
            number++;
        }

        var operations = string.Concat(
            definitions.Select(static definition =>
                $"        operations.AddRange(global::{definition.Space}.Definition.Operations);\n"
            )
        );

        return "internal static class UnderstudyBehaviors\n{\n"
            + $"    public static {Runtime}MockBehaviorRegistration[] Create() =>\n"
            + $"        new {Runtime}MockBehaviorRegistration[]\n        {{\n{entries}        }};\n\n"
            + $"    public static {Runtime}MockOperation[] Operations()\n    {{\n"
            + $"        var operations = new {List}<{Runtime}MockOperation>();\n"
            + operations
            + $"        return operations.ToArray();\n    }}\n{methods}}}\n";
    }
}
