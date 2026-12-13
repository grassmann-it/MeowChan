using System.Runtime.CompilerServices;
using System.Xml.Linq;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

// DS-P3: the one centred empty state (WorkspaceEmptyState). Parsed sources only; no Avalonia application.
public sealed class EmptyStateStyleTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    // The three centred empty states (Downloads threads and boards, Archive, Media) are one control with one sentence class.
    [Theory]
    [InlineData("Desktop/Shell/MainWindow.axaml", "ThreadsEmptyPanel", "ThreadsEmptyState")]
    [InlineData("Desktop/Shell/MainWindow.axaml", "BoardsEmptyPanel", "BoardsEmptyState")]
    [InlineData("Desktop/Views/Archive/ArchivePage.axaml", "ArchiveEmptyState", "ArchiveEmpty")]
    [InlineData("Desktop/Views/Rules/RulesPage.axaml", "RulesOverviewEmpty", "RulesOverviewEmptyText")]
    [InlineData("Desktop/Shell/MainWindow.axaml", "DownloadsWatchersEmptyState", "DownloadsWatchersEmptyText")]
    [InlineData("Desktop/Shell/MainWindow.axaml", "InspectorEmptyState", "InspectorEmptyText")]
    [InlineData("Desktop/Views/Diagnostics/DiagnosticsPage.axaml", "DiagnosticsEmptyState", "DiagnosticsEmpty")]
    [InlineData("Desktop/Views/Plugins/PluginsPage.axaml", "PluginsEmptyState", "PluginsEmpty")]
    public void TheCentredEmptyStatesAreTheSharedControlWithTheSharedSentenceClass(string file, string panel, string sentence)
    {
        XDocument document = XDocument.Load(Root(file));
        XElement state = document.Descendants().Single(element => (string?)element.Attribute(X + "Name") == panel);
        Assert.Equal("WorkspaceEmptyState", state.Name.LocalName);
        // Geometry comes from the style: no local alignment, width, margin or spacing on the page.
        foreach (string local in new[] { "MaxWidth", "Margin", "Spacing", "HorizontalAlignment", "VerticalAlignment" })
            Assert.Null(state.Attribute(local));
        XElement text = state.Descendants().Single(element => (string?)element.Attribute(X + "Name") == sentence);
        Assert.Contains("workspace-empty-text", ((string?)text.Attribute("Classes"))!.Split(' '));
        Assert.DoesNotContain("muted", ((string?)text.Attribute("Classes"))!.Split(' '));
    }

    [Fact]
    public void TheMediaEmptyStateIsTheSharedControlToo()
    {
        string source = File.ReadAllText(Root("Desktop/Views/Media/MediaPage.cs"));
        Assert.Contains("private readonly WorkspaceEmptyState _emptyState = new() { Name = \"MediaEmptyState\"", source);
        Assert.Contains("_empty.Classes.Add(WorkspaceEmptyState.TextClass);", source);
        Assert.Equal("workspace-empty-text", WorkspaceEmptyState.TextClass);
    }

    [Fact]
    public void TheEmptyStateStyleCarriesAlignmentWidthMarginAndSpacingAsTokens()
    {
        string selector = "controls|WorkspaceEmptyState";
        Assert.Equal("Center", Setting(selector, "HorizontalAlignment"));
        Assert.Equal("Center", Setting(selector, "VerticalAlignment"));
        Assert.Equal("{StaticResource Workspace.Size.EmptyStateWidth}", Setting(selector, "MaxWidth"));
        Assert.Equal("{StaticResource Workspace.Inset.EmptyState}", Setting(selector, "Margin"));
        Assert.Equal("{StaticResource Workspace.Space.12}", Setting(selector, "Spacing"));
        Assert.Equal("{DynamicResource Workspace.Muted}", Setting("TextBlock.workspace-empty-text, SelectableTextBlock.workspace-empty-text", "Foreground"));
    }

    [Fact]
    public void TheThemedFormUsesSubtitleTypographyAndTheThemeLogo()
    {
        Assert.Equal("{StaticResource Workspace.Size.EmptyStateMascot}", Setting("Image.workspace-empty-mascot", "Width"));
        Assert.Equal("{StaticResource Workspace.Size.EmptyStateMascot}", Setting("Image.workspace-empty-mascot", "Height"));
        Assert.Equal("{DynamicResource Workspace.Type.Subtitle.Size}", Setting("TextBlock.workspace-empty-title", "FontSize"));
        Assert.Equal("{DynamicResource Workspace.Type.Subtitle.LineHeight}", Setting("TextBlock.workspace-empty-title", "LineHeight"));
        Assert.Equal("Horizontal", Setting("controls|WorkspaceEmptyState.workspace-empty-compact", "Orientation"));
        Assert.Equal("{StaticResource Workspace.Size.EmptyStateCompactWidth}", Setting("controls|WorkspaceEmptyState.workspace-empty-compact", "MaxWidth"));
        Assert.Equal("{StaticResource Workspace.Space.4}", Setting("controls|WorkspaceEmptyState.workspace-empty-compact > StackPanel.workspace-empty-compact-content", "Spacing"));
        const string narrowMascot = "controls|WorkspaceEmptyState.workspace-empty-narrow > Image.workspace-empty-mascot";
        Assert.Equal("{StaticResource Workspace.Size.EmptyStateNarrowMascot}", Setting(narrowMascot, "Width"));
        Assert.Equal("{StaticResource Workspace.Size.EmptyStateNarrowMascot}", Setting(narrowMascot, "Height"));

        string control = File.ReadAllText(Root("Desktop/Controls/WorkspaceEmptyState.cs"));
        Assert.Contains("ThemeLogo.Follow(_mascot, _ => RefreshGraphic())", control);
        Assert.Contains("!MascotStore.IsHidden", control);
        Assert.Contains("_mascot.Source = show ? ThemeLogo.BitmapFor(_mascot.ActualThemeVariant) : null;", control);
        Assert.DoesNotContain("Assets/meowchan", control);
        Assert.DoesNotContain("BoxShadow", control);
        Assert.DoesNotContain("Transitions", control);
        Assert.DoesNotContain("KeyBinding", control);
        Assert.DoesNotContain("HotKey", control);
    }

    [Fact]
    public void TheDiagnosisSurfacesOptIntoTheThemedForm()
    {
        Assert.Contains("ThreadsEmptyPanel.Title =", File.ReadAllText(Root("Desktop/Shell/MainWindow.DownloadSearch.cs")));
        Assert.Contains("BoardsEmptyPanel.Title =", File.ReadAllText(Root("Desktop/Shell/MainWindow.DownloadSearch.cs")));
        Assert.Contains("ArchiveSelectHintState.Title =", File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.EmptyState.cs")));
        Assert.Contains("ArchiveNoMediaState.Title =", File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.EmptyState.cs")));
        Assert.Contains("UpdateArchiveSelectHint();", File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.axaml.cs")));
        Assert.Contains("_emptyState.Title =", File.ReadAllText(Root("Desktop/Views/Media/MediaPage.cs")));
        Assert.Contains("SetupEmptyState.IsCompact = true;", File.ReadAllText(Root("Desktop/Views/Settings/FirstRunSetupWindow.axaml.cs")));
    }

    [Theory]
    [InlineData("Desktop/Views/Media/MediaPage.Panel.cs", "panel.ConfigureStageSections(")]
    [InlineData("Desktop/Views/Tagging/TaggingPage.Panel.cs", "panel.UseQuietEmptyState();")]
    public void MediaAndTaggingUseTheSameEmptyTitleInTheirDockPresentation(string path, string presentation)
    {
        string source = File.ReadAllText(Root(path));
        Assert.Contains("EmptyTitleKey = \"emptyState.media.noPicture\"", source);
        Assert.Contains(presentation, source);
    }

    [Fact]
    public void IconStatesUseTheCenterColumnAndQuietStageTokens()
    {
        const string state = "controls|WorkspaceEmptyState.workspace-empty-icon-state";
        const string icon = "Border.workspace-empty-icon";
        Assert.Equal("Stretch", Setting(state, "HorizontalAlignment"));
        Assert.Equal("{DynamicResource Workspace.Layout.Space.ControlGap}", Setting(state, "Spacing"));
        Assert.Equal("{DynamicResource Workspace.Raised}", Setting(icon, "Background"));
        Assert.Equal("{StaticResource Workspace.Size.EmptyStateIcon}", Setting(icon, "Width"));
        Assert.Equal("{DynamicResource Workspace.Type.BodyStrong.Size}",
            Setting("controls|WorkspaceEmptyState.workspace-empty-quiet TextBlock.workspace-empty-title", "FontSize"));
    }

    private static IEnumerable<XElement> Styles() => XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(A + "Style");

    private static XElement Style(string selector) =>
        Assert.Single(Styles().Where(style => (string?)style.Attribute("Selector") == selector));

    private static string? Setting(string selector, string property) =>
        (string?)Assert.Single(Style(selector).Elements(A + "Setter").Where(setter => (string?)setter.Attribute("Property") == property)).Attribute("Value");

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
