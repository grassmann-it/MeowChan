using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class PluginsSourcesAccessibilityTests : IDisposable
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public PluginsSourcesAccessibilityTests()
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
    public void HealthySourcesOverviewDisclosureKeepsNonEmptyAccessibleNameAndSummary() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        SourcesPage sources = new();
        Window window = new() { Width = 680, Height = 720, Content = sources };
        window.Show();
        try
        {
            ProviderDescriptor healthy = new("healthy-fixture", "Healthy fixture source",
                new Uri("https://healthy.example.test/"), ProviderCapabilities.ThreadWatch, ["healthy.example.test"], null, true);
            DesktopSessionView session = new([], [], [], DesktopSessionState.Ready, null);
            sources.Refresh([healthy], session, true);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ToggleButton disclosure = sources.FindControl<ToggleButton>("SourceOverviewDisclosure")!;
            TextBlock summary = sources.FindControl<TextBlock>("SourceOverviewSummary")!;
            const string expected = "All good. Active sources: 1 of 1.";

            Assert.Equal(expected, AutomationProperties.GetName(disclosure));
            Assert.Contains(expected, summary.Text, StringComparison.Ordinal);
        }
        finally { sources.EndLifetime(); window.Close(); }
    });

    [Fact]
    public void PluginSelectionListOrdersRowChildrenInVisualLeftToRightColumnOrder() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        PluginSelectionList list = new() { Width = 360 };
        PluginListRow entry = new("first", "first", PluginListGroup.Chans, "Example Source",
            "Example Source", "Active", true, true, true, false);
        Window window = new() { Width = 420, Height = 300, Content = list };
        window.Show();
        try
        {
            list.Present([entry], searching: false);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ListBoxItem item = Assert.IsType<ListBoxItem>(list.Realized(entry.Id));
            Border rowBody = Assert.Single(item.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("plugin-list-row"));
            Grid rowGrid = Assert.IsType<Grid>(rowBody.Child);
            Assert.Equal(3, rowGrid.Children.Count);
            Assert.Equal(0, Grid.GetColumn(rowGrid.Children[0]));
            Assert.Equal(1, Grid.GetColumn(rowGrid.Children[1]));
            Assert.Equal(2, Grid.GetColumn(rowGrid.Children[2]));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void PluginsPageExposesProbeResultNameEditorHelpTextAndDecorativeStatusIcon() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using PluginsPage page = new();
        TextBox probeResult = page.FindControl<TextBox>("PluginProbeResult")!;
        TextBox editorExecutable = page.FindControl<TextBox>("PluginEditorExecutable")!;
        TextBox editorArguments = page.FindControl<TextBox>("PluginEditorArguments")!;
        TextBlock editorHint = page.FindControl<TextBlock>("PluginEditorHint")!;
        Button add = page.FindControl<Button>("PluginsAdd")!;
        Button emptyAdd = page.FindControl<Button>("PluginsEmptyAdd")!;
        StackPanel iconHost = page.FindControl<StackPanel>("PluginStatusIconHost")!;

        Assert.Equal(Texts.T("plugins.probeResult"), AutomationProperties.GetName(probeResult));
        Assert.Equal(editorHint.Text, AutomationProperties.GetHelpText(editorExecutable));
        Assert.Equal(editorHint.Text, AutomationProperties.GetHelpText(editorArguments));
        Assert.Equal(Texts.T("plugins.add.help"), AutomationProperties.GetHelpText(add));
        Assert.Equal(Texts.T("plugins.add.help"), AutomationProperties.GetHelpText(emptyAdd));
        Assert.False(iconHost.IsHitTestVisible);
        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(iconHost));
    });

    [Fact]
    public void ProbeResultLocalizationExistsInEveryLanguageAndIsTranslatedInAllPacks()
    {
        string english = BuiltInCatalog.English["plugins.probeResult"];
        string german = BuiltInCatalog.German["plugins.probeResult"];
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.False(string.IsNullOrWhiteSpace(german));
        Assert.NotEqual(english, german);

        string[] packs = Directory.GetFiles(Root("Desktop/Localization/Packs"), "*.json");
        Assert.Equal(10, packs.Length);
        foreach (string packPath in packs)
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(packPath));
            string value = doc.RootElement.GetProperty("strings").GetProperty("plugins.probeResult").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(value), packPath);
            Assert.NotEqual(english, value);
        }
    }

    [Fact]
    public void SourcesPageWatchesListAndPluginMoreButtonExposeAccessibleNamesAndHelpText()
    {
        XDocument sources = XDocument.Load(Root("Desktop/Views/Sources/SourcesPage.axaml"));
        Assert.Single(sources.Descendants(A + "TextBlock"), el => (string?)el.Attribute(X + "Name") == "SourceWatchesHeading");
        XElement watchesList = Assert.Single(sources.Descendants(A + "ListBox"), el => (string?)el.Attribute(X + "Name") == "SourceWatchesList");
        Assert.Equal("{Binding ElementName=SourceWatchesHeading}", (string?)watchesList.Attribute("AutomationProperties.LabeledBy"));

        string sourcesCs = File.ReadAllText(Root("Desktop/Views/Sources/SourcesPage.axaml.cs"));
        Assert.Contains("ContainerPrepared", sourcesCs);
        Assert.Contains("AutomationProperties.SetName(e.Container, watch.Resource + \" · \" + watch.Status);", sourcesCs);
        Assert.Contains("AutomationProperties.SetHelpText(addToDownloads, addToDownloadsTip);", sourcesCs);

        string pluginsCs = File.ReadAllText(Root("Desktop/Views/Sources/SourcesPage.Plugins.cs"));
        Assert.Contains("AutomationProperties.SetName(more, Texts.T(\"plugins.actionsFor\", plugin.Name));", pluginsCs);
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
