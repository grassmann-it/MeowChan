using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DetailsPanelAccessibilityTests : IDisposable
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public DetailsPanelAccessibilityTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void ActionLabelRowMovesFocusBackToPrecedingStandingActionWhenNoTrailingActionExists() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button first = new() { Content = "Check" };
        Button second = new() { Content = "Folder" };
        Button optional = new() { Content = "Export" };
        Button hiddenMore = new() { Content = "More", IsVisible = false };
        ActionLabelRow.SetOptional(optional, true);
        ActionLabelRow.SetOffered(optional, true);

        ActionLabelRow row = new() { Children = { first, second, optional, hiddenMore } };
        Window window = new() { Width = 640, Height = 120, Content = row };
        window.Show();
        try
        {
            window.UpdateLayout();
            Assert.True(optional.IsVisible);
            Assert.True(optional.Focus());
            Assert.True(optional.IsFocused);

            ActionLabelRow.SetOffered(optional, false);
            Dispatcher.UIThread.RunJobs();

            Assert.False(optional.IsVisible);
            Assert.True(second.IsFocused);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ActionLabelRowFindsNestedStandingActionWhenFallingBackBackward() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button read = new() { Content = "Read" };
        Button gallery = new() { Content = "Gallery" };
        StackPanel group = new() { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { read, gallery } };
        Button optional = new() { Content = "Retry" };
        ActionLabelRow.SetOptional(optional, true);
        ActionLabelRow.SetOffered(optional, true);

        ActionLabelRow row = new() { Children = { group, optional } };
        Window window = new() { Width = 640, Height = 120, Content = row };
        window.Show();
        try
        {
            window.UpdateLayout();
            Assert.True(optional.Focus());

            ActionLabelRow.SetOffered(optional, false);
            Dispatcher.UIThread.RunJobs();

            Assert.False(optional.IsVisible);
            Assert.True(gallery.IsFocused);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void CatalogIconsAreHiddenFromAccessibilityTreeAndPointerHitTesting() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Control icon = CommandBindings.NamedIcon("link", 14);
        Assert.False(icon.IsHitTestVisible);
        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(icon));
    });

    [Fact]
    public void GridSplitterUsesSharedKeyboardFocusAdorner()
    {
        XElement styles = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;
        XElement style = Assert.Single(styles.Elements(A + "Style").Where(element =>
            element.Elements(A + "Setter").Any(setter => (string?)setter.Attribute("Property") == "FocusAdorner")
            && ((string?)element.Attribute("Selector"))!.Contains("SelectableTextBlock", StringComparison.Ordinal)));
        string[] selectors = ((string)style.Attribute("Selector")!).Split(", ");
        Assert.Contains("GridSplitter", selectors);
        Assert.Equal("{StaticResource Workspace.FocusAdorner}",
            (string?)style.Elements(A + "Setter").Single(setter => (string?)setter.Attribute("Property") == "FocusAdorner").Attribute("Value"));
    }

    [Fact]
    public void DetailsPanelSplitterResizeTextExistsInEveryLanguageAndIsTranslatedInAllPacks()
    {
        string english = BuiltInCatalog.English["detail.panel.resize"];
        string german = BuiltInCatalog.German["detail.panel.resize"];
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.False(string.IsNullOrWhiteSpace(german));
        Assert.NotEqual(english, german);

        string[] packs = Directory.GetFiles(Root("Desktop/Localization/Packs"), "*.json");
        Assert.Equal(10, packs.Length);
        foreach (string packPath in packs)
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(packPath));
            string value = doc.RootElement.GetProperty("strings").GetProperty("detail.panel.resize").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(value), packPath);
            Assert.NotEqual(english, value);
        }
    }

    [Fact]
    public void DetailsPanelDeclarativeAccessibilityAttributesAreWired()
    {
        XDocument window = XDocument.Load(Root("Desktop/Shell/MainWindow.axaml"));
        foreach (string iconName in new[] { "InspectorUrlIcon", "InspectorDirectoryIcon", "AdmissionStatusIcon", "DownloadsDisabledSourceIcon" })
        {
            XElement icon = Assert.Single(window.Descendants(A + "ContentControl"), el => (string?)el.Attribute(X + "Name") == iconName);
            Assert.Equal("False", (string?)icon.Attribute("IsHitTestVisible"));
            Assert.Equal("Raw", (string?)icon.Attribute("AutomationProperties.AccessibilityView"));
        }

        XElement posts = Assert.Single(window.Descendants(), el => (string?)el.Attribute(X + "Name") == "InspectorRecentList");
        Assert.Contains("inspector-recent-posts", ((string?)posts.Attribute("Classes")) ?? string.Empty);
        Assert.Equal("Once", (string?)posts.Attribute("KeyboardNavigation.TabNavigation"));
        Assert.Equal("Auto", (string?)posts.Attribute("ScrollViewer.VerticalScrollBarVisibility"));
        XElement chevron = Assert.Single(window.Descendants(), el => (string?)el.Attribute(X + "Name") == "AdmissionStatusChevron");
        Assert.Equal("IconGlyph", chevron.Name.LocalName);
        var glyph = WorkspaceIcons.CreateChevron(compact: true);
        Assert.False(glyph.IsHitTestVisible);
        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(glyph));

        XElement settingsButton = Assert.Single(window.Descendants(A + "Button"), el => (string?)el.Attribute(X + "Name") == "InspectorMediaSettings");
        XElement flyout = Assert.Single(settingsButton.Descendants(A + "Flyout"));
        Assert.Equal("OnInspectorMediaSettingsOpened", (string?)flyout.Attribute("Opened"));
        Assert.Equal("OnInspectorMediaSettingsClosed", (string?)flyout.Attribute("Closed"));

        string presentation = File.ReadAllText(Root("Desktop/Shell/MainWindow.Presentation.cs"));
        Assert.Contains("AutomationProperties.SetHelpText(InspectorCloseButton, closeDetailsTip);", presentation);
        Assert.Contains("Texts.T(\"detail.panel.resize\")", presentation);
        Assert.Contains("AutomationProperties.SetName(WorkspaceInspectorSplitter, inspectorResize);", presentation);
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
