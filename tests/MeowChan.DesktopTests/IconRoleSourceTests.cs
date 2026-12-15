using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

public sealed class IconRoleSourceTests
{
    private enum Presentation { Catalog, Vector, Inline }

    [Fact]
    public void SourceIconRolesHaveCatalogEntriesForTheirPresentation()
    {
        string root = Root();
        string desktop = Path.Combine(root, "Desktop");
        Dictionary<string, string> workspaceKeys = CSharpSource.Parse(File.ReadAllText(Path.Combine(desktop, "Controls/WorkspaceIcons.cs")))
            .DescendantNodes().OfType<FieldDeclarationSyntax>().Where(field => field.Modifiers.Any(SyntaxKind.ConstKeyword))
            .SelectMany(field => field.Declaration.Variables)
            .Where(variable => variable.Initializer?.Value.IsKind(SyntaxKind.StringLiteralExpression) == true)
            .ToDictionary(variable => variable.Identifier.ValueText,
                variable => ((LiteralExpressionSyntax)variable.Initializer!.Value).Token.ValueText, StringComparer.Ordinal);

        List<string> missing = [];
        HashSet<Presentation> scanned = [];
        foreach (string file in Directory.EnumerateFiles(desktop, "*.*", SearchOption.AllDirectories)
                     .Concat(Directory.EnumerateFiles(root))
                     .Where(file => !Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"))
                     .Order(StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(root, file);
            switch (Path.GetExtension(file))
            {
                case ".axaml":
                    foreach (var (kind, attribute) in XamlReferences(XDocument.Load(file, LoadOptions.SetLineInfo)))
                    {
                        if (!attribute.Value.StartsWith('{'))
                            Check(kind, attribute.Value, relative, ((IXmlLineInfo)attribute).LineNumber);
                    }
                    break;
                case ".cs":
                    string source = File.ReadAllText(file);
                    foreach (var (kind, expression) in CSharpReferences(CSharpSource.Parse(source)))
                    {
                        int line = expression.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        foreach (string role in RoleValues(expression, workspaceKeys))
                            Check(kind, role, relative, line);
                    }
                    break;
            }
        }

        Assert.Equal(Enum.GetValues<Presentation>(), scanned.Order().ToArray());
        Assert.True(missing.Count == 0, "Missing icon roles:\n" + string.Join("\n", missing.Distinct()));

        void Check(Presentation kind, string role, string file, int line)
        {
            scanned.Add(kind);
            bool exists = kind switch
            {
                Presentation.Vector => WorkspaceIcons.HasGlyph(role),
                Presentation.Inline => IconCatalog.FindInlineGlyph(role) is { } glyph && IconCatalog.Contains(glyph.Role),
                _ => IconCatalog.Contains(role)
            };
            if (!exists) missing.Add($"{file}:{line}: {role} ({kind})");
        }
    }

    private static IEnumerable<(Presentation Kind, XAttribute Value)> XamlReferences(XDocument document)
    {
        foreach (XElement element in document.Descendants())
        {
            if (element.Name.LocalName == "IconGlyph" && element.Attribute("Role") is { } role)
                yield return (Presentation.Vector, role);
            foreach (XAttribute attribute in element.Attributes())
            {
                if (attribute.Name.LocalName == "IconRole.Name") yield return (Presentation.Catalog, attribute);
                if (attribute.Name.LocalName == "IconRole.Glyph") yield return (Presentation.Inline, attribute);
            }
            if (element.Name.LocalName != "Setter" || element.Attribute("Value") is not { } value) continue;
            switch (((string?)element.Attribute("Property"))?.Split(':')[^1])
            {
                case "IconRole.Name": yield return (Presentation.Catalog, value); break;
                case "IconRole.Glyph": yield return (Presentation.Inline, value); break;
                case "IconGlyph.Role": yield return (Presentation.Vector, value); break;
                case "Role" when element.Ancestors().Any(ancestor =>
                    ((string?)ancestor.Attribute("Selector"))?.Contains("|IconGlyph", StringComparison.Ordinal) == true):
                    yield return (Presentation.Vector, value);
                    break;
            }
        }
    }

    private static IEnumerable<(Presentation Kind, ExpressionSyntax Value)> CSharpReferences(SyntaxNode root)
    {
        foreach (InvocationExpressionSyntax call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax method) continue;
            string owner = method.Expression.GetLastToken().ValueText;
            (Presentation kind, int index, string? parameter) = (owner, method.Name.Identifier.ValueText) switch
            {
                ("WorkspaceIcons", "Create" or "CreatePath" or "CreateChevron" or "GeometryOf") => (Presentation.Vector, 0, "key"),
                ("WorkspaceIcons", "Attach" or "MakeSquare") => (Presentation.Vector, 1, "key"),
                ("IconRole", "GeometryFor") => (Presentation.Inline, 0, "glyph"),
                ("IconRole", "FollowGlyph") => (Presentation.Inline, 1, "glyph"),
                ("IconRole", "SetGlyph") => (Presentation.Inline, 1, "value"),
                ("IconRole", "Follow") => (Presentation.Catalog, 1, "role"),
                ("IconRole", "SetName") => (Presentation.Catalog, 1, "value"),
                ("IconRuntime", "Mask" or "Badge" or "Replacement") => (Presentation.Catalog, 0, "key"),
                ("IconRuntime", "Native") => (Presentation.Catalog, 0, "role"),
                ("IconRuntime", "FollowNative") => (Presentation.Catalog, 1, "role"),
                ("CommandBindings", "NamedIcon" or "IconFromKey" or "TintedIcon" or "IconMask") => (Presentation.Catalog, 0, "icon"),
                ("CommandBindings", "EnsureIconBeforeText" or "ShowIconBeforeText") => (Presentation.Catalog, 1, "icon"),
                ("IconButtons", "WithText" or "Apply" or "Record") => (Presentation.Catalog, 1, "icon"),
                _ => (default, 0, null)
            };
            if (parameter == null) continue;
            var args = call.ArgumentList.Arguments;
            ArgumentSyntax? argument = args.FirstOrDefault(arg => arg.NameColon?.Name.Identifier.ValueText == parameter);
            if (argument == null && index < args.Count && args[index].NameColon == null) argument = args[index];
            if (argument != null) yield return (kind, argument.Expression);
        }

        // Glyph initializers and code-behind can both set Role, including on a control supplied by AXAML.
        foreach (AssignmentExpressionSyntax assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>()
                     .Where(assignment => assignment.Left.GetLastToken().ValueText == "Role"))
            yield return (Presentation.Vector, assignment.Right);

        // Workspace role constants also feed glyphs through locals and state tables.
        foreach (MemberAccessExpressionSyntax member in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                     .Where(member => member.Expression.GetLastToken().ValueText == "WorkspaceIcons"
                         && !member.Name.Identifier.ValueText.EndsWith("Class", StringComparison.Ordinal)))
            yield return (Presentation.Vector, member);
    }

    private static IEnumerable<string> RoleValues(ExpressionSyntax expression, IReadOnlyDictionary<string, string> workspaceKeys) =>
        expression switch
        {
            LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => [literal.Token.ValueText],
            MemberAccessExpressionSyntax member when member.Expression.GetLastToken().ValueText == "WorkspaceIcons"
                && workspaceKeys.TryGetValue(member.Name.Identifier.ValueText, out string? key) => [key],
            ParenthesizedExpressionSyntax parenthesized => RoleValues(parenthesized.Expression, workspaceKeys),
            ConditionalExpressionSyntax conditional => RoleValues(conditional.WhenTrue, workspaceKeys)
                .Concat(RoleValues(conditional.WhenFalse, workspaceKeys)),
            SwitchExpressionSyntax selection => selection.Arms.SelectMany(arm => RoleValues(arm.Expression, workspaceKeys)),
            BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression) =>
                RoleValues(coalesce.Left, workspaceKeys).Concat(RoleValues(coalesce.Right, workspaceKeys)),
            _ => []
        };

    private static string Root([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../.."));
}
