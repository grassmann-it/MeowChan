using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

// D5: the Subtitle step for dialog headings and card titles, and tabular figures for counters and tables. Parsed sources only.
public sealed class TypographyStyleTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    [Fact]
    public void DialogHeadingsAndCardTitlesUseTheSubtitleStep()
    {
        XElement style = Style("Border#DialogFrameHeader TextBlock.page-title, TextBlock.dialog-title, TextBlock.card-title, SelectableTextBlock.card-title");
        Assert.Equal("{DynamicResource Workspace.Text.Subtitle}", Setting(style, "FontSize"));
        Assert.Equal("SemiBold", Setting(style, "FontWeight"));
        Assert.Contains("Name = HeaderName", File.ReadAllText(Root("Desktop/Controls/DialogFrame.cs")));
        Assert.Contains("HeaderName = \"DialogFrameHeader\"", File.ReadAllText(Root("Desktop/Controls/DialogFrame.cs")));
    }

    [Fact]
    public void TabularFiguresReachTablesAndTheNamedCounters()
    {
        Assert.Equal("tnum", Setting(Style("TextBlock.tnum, SelectableTextBlock.tnum, DataGrid TextBlock"), "FontFeatures"));
        string main = File.ReadAllText(Root("Desktop/Shell/MainWindow.axaml"));
        Assert.Contains("x:Name=\"TitleBarStorageProgress\"", main);
        Assert.Contains("Classes = { \"tnum\" }", File.ReadAllText(Root("Desktop/Shell/MainWindow.TitleBarStatus.cs")));
        // The header rate labels are Codex's directional graph labels: they carry tabular figures directly (FontFeatures), not the mono class.
        foreach (string label in new[] { "TransferSpeedLabel", "TransferUploadLabel", "TransferDiskReadLabel", "TransferDiskLabel" })
            Assert.Matches("x:Name=\"" + label + "\"[^>]*FontFeatures=\"tnum\"", main);
        string archive = File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.axaml"));
        foreach (string name in new[] { "ArchiveSelectionSummary", "ArchiveReferencesPage" })
            Assert.Matches("x:Name=\"" + name + "\"[^>]*Classes=\"[^\"]*tnum", archive);
    }

    [Fact]
    public void BooruWatcherTitlesUseTheCardTitleClass()
    {
        string booru = File.ReadAllText(Root("Desktop/Views/Booru/BooruWorkbenchView.cs"));
        Assert.Contains("Classes = { \"mono\", \"card-title\" }", booru);
        Assert.DoesNotContain("FontSize = 14", booru);
    }

    [Fact]
    public void FigureStylesLiveInTheStyleFileOnly()
    {
        XElement value = Style("TextBlock.stats-value");
        Assert.Equal("{DynamicResource Workspace.Text.Subtitle}", Setting(value, "FontSize"));
        Assert.Equal("SemiBold", Setting(value, "FontWeight"));
        Assert.Equal("tnum", Setting(value, "FontFeatures"));
        Assert.Equal("tnum", Setting(Style("TextBlock.stats-num"), "FontFeatures"));
        Assert.DoesNotContain("Selector=\"TextBlock.stats-", File.ReadAllText(Root("Desktop/Views/Statistics/StatisticsPage.axaml")));
    }

    // P5: sizes come from the type scale (tokens or the heading classes); the only literals left are the About brand
    // mark (documented brand size) and the Reader's local post-number style (package P8). The tagging queue
    // deliberately bold the next-row number as a state cue in both queue presentations; no other desktop surface may use literal bold.
    [Fact]
    public void FontSizesComeFromTheScaleAndNothingIsBold()
    {
        Regex literal = new("FontSize\\s*=\\s*[0-9]|FontSize=\"[0-9]|Property=\"FontSize\" Value=\"[0-9]", RegexOptions.CultureInvariant);
        string desktop = Root("Desktop");
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(desktop, "*.*", SearchOption.AllDirectories)
                     .Where(path => path.EndsWith(".axaml", StringComparison.Ordinal) || path.EndsWith(".cs", StringComparison.Ordinal))
                     .Where(path => !path.EndsWith("WorkspaceStyles.axaml", StringComparison.Ordinal)))
        {
            string relative = Path.GetRelativePath(desktop, file).Replace('\\', '/');
            string text = File.ReadAllText(file);
            foreach (Match match in literal.Matches(text)) found.Add(relative + ": " + match.Value);
            if (relative.EndsWith(".cs", StringComparison.Ordinal))
            {
                bool taggingCue = relative is "Views/Tagging/TaggingQueueRowView.cs" or "Views/Tagging/TaggingQueueTileView.cs";
                if (!taggingCue) Assert.DoesNotContain("FontWeight.Bold", text);
                if (!text.Contains("FontWeight", StringComparison.Ordinal)) continue;
                // A design-token conversion uses the enum as a value, without assigning it to a control or style.
                var source = CSharpSource.Parse(text);
                Assert.DoesNotContain(source.DescendantNodes().OfType<AssignmentExpressionSyntax>(), assignment =>
                    Regex.IsMatch(assignment.Left.ToString(), @"(?:\bFontWeight$|\bFontWeightProperty\s*\]$)")
                    && assignment.Right.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Any(IsLiteralMedium));
                Assert.DoesNotContain(source.DescendantNodes().OfType<InvocationExpressionSyntax>(), call =>
                    call.ArgumentList.Arguments.Any(arg => Regex.IsMatch(arg.Expression.ToString(), @"\bFontWeightProperty$"))
                    && call.ArgumentList.Arguments.Any(arg => arg.Expression.DescendantNodesAndSelf()
                        .OfType<MemberAccessExpressionSyntax>().Any(IsLiteralMedium)));
            }
            else
            {
                var markup = XDocument.Parse(text);
                Assert.DoesNotContain(markup.Descendants(), element =>
                    (string?)element.Attribute("FontWeight") is "Bold" or "Medium"
                    || ((string?)element.Attribute("Property") == "FontWeight"
                        && (string?)element.Attribute("Value") is "Bold" or "Medium"));
            }
        }
        string[] allowed = { "Views/About/AboutWindow.axaml: FontSize=\"2", "Views/Archive/ArchivePage.axaml: Property=\"FontSize\" Value=\"1" };
        Assert.All(found, entry => Assert.Contains(allowed, prefix => entry.StartsWith(prefix, StringComparison.Ordinal)));
    }

    private static bool IsLiteralMedium(MemberAccessExpressionSyntax member) =>
        member.Name.Identifier.ValueText == "Medium" && Regex.IsMatch(member.Expression.ToString(), @"\bFontWeight$");

    private static XElement Style(string selector) =>
        Assert.Single(XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(A + "Style").Where(style => (string?)style.Attribute("Selector") == selector));

    private static string? Setting(XElement style, string property) =>
        (string?)Assert.Single(style.Elements(A + "Setter").Where(setter => (string?)setter.Attribute("Property") == property)).Attribute("Value");

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
