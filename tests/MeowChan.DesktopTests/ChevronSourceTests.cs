using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

public sealed class ChevronSourceTests
{
    private static readonly Regex Glyphs = new(
        "[\u2039\u203A\u2303\u2304\u25B2\u25B4\u25B8\u25BA\u25BC\u25BE\u25C2\u25C4\u276E\u276F\u02C4\u02C5\u23F4-\u23F7\uE70D\uE70E\uE76B\uE76C]",
        RegexOptions.CultureInvariant);

    [Fact]
    public void ViewsUseIconGlyphForChevrons()
    {
        List<string> errors = [];
        foreach (string path in SourceFiles())
        {
            string relative = Path.GetRelativePath(Root(), path);
            if (path.EndsWith(".cs", StringComparison.Ordinal))
            {
                var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot();
                foreach (var token in root.DescendantTokens().Where(token =>
                    token.Parent is LiteralExpressionSyntax || token.IsKind(SyntaxKind.InterpolatedStringTextToken)))
                {
                    if (AllowedText(relative, token)) continue;
                    if (Glyphs.IsMatch(token.ValueText))
                        errors.Add($"{relative}:{token.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
                }
                continue;
            }

            XDocument xaml = XDocument.Load(path, LoadOptions.SetLineInfo);
            foreach (XObject node in xaml.DescendantNodes().OfType<XText>().Cast<XObject>()
                .Concat(xaml.Descendants().Attributes()))
            {
                string value = node is XAttribute attribute ? attribute.Value : ((XText)node).Value;
                if (Glyphs.IsMatch(value)) errors.Add($"{relative}:{((IXmlLineInfo)node).LineNumber}");
            }

            foreach (XElement element in xaml.Descendants())
            {
                string name = element.Name.LocalName;
                string selector = (string?)element.Attribute("Selector") ?? "";
                string identifiers = string.Join(" ", element.Attributes().Select(attribute => attribute.Value));
                bool iconSelector = Regex.IsMatch(selector, @"Icon|Chevron", RegexOptions.IgnoreCase);
                if (iconSelector && element.Elements().Any(setter =>
                    ((string?)setter.Attribute("Property") == "RenderTransform"
                        && ((string?)setter.Attribute("Value"))?.Contains("translate", StringComparison.OrdinalIgnoreCase) == true)
                    || (selector.Contains("Path.", StringComparison.Ordinal) && (string?)setter.Attribute("Property") == "Stretch"
                        && (string?)setter.Attribute("Value") is "Uniform" or "Fill" or "UniformToFill")))
                    errors.Add($"{relative}:{((IXmlLineInfo)element).LineNumber}: icon bounds or translation");
                if (name is "Path" or "FontIcon" && identifiers.Contains("chevron", StringComparison.OrdinalIgnoreCase)
                    || name == "Path" && identifiers.Contains("glyph-icon", StringComparison.Ordinal)
                        && (string?)element.Attribute("Stretch") is "Uniform" or "Fill" or "UniformToFill")
                    errors.Add($"{relative}:{((IXmlLineInfo)element).LineNumber}: use IconGlyph");
            }
        }
        Assert.True(errors.Count == 0, "Chevron artwork must use IconGlyph:\n" + string.Join("\n", errors));
    }

    private static bool AllowedText(string file, SyntaxToken token)
    {
        string value = token.ValueText;
        if (Path.GetFileName(file) == "EffectiveShortcutBindings.cs" && value == "\u2303") return true;
        if (!file.StartsWith("Localization" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return false;
        if (value.Contains(" \u203A ", StringComparison.Ordinal) && !Glyphs.IsMatch(value.Replace(" \u203A ", " ", StringComparison.Ordinal)))
            return true;

        // The end-of-page tooltips refer to the rendered page button by its direction.
        return Path.GetFileName(file) == "BooruGalleryCatalog.cs"
            && token.Parent?.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax tuple }
            && tuple.Arguments[0].Expression is LiteralExpressionSyntax key
            && key.Token.ValueText is "booru.gallery.pageEnd.previous" or "booru.gallery.pageEnd.previousNoKey"
            && value.Contains(" \u2039 ", StringComparison.Ordinal)
            && !Glyphs.IsMatch(value.Replace(" \u2039 ", " ", StringComparison.Ordinal));
    }

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Root(), "*.*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".axaml")
            .Where(file => !Path.GetRelativePath(Root(), file).Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"));

    private static string Root([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../Desktop"));
}
