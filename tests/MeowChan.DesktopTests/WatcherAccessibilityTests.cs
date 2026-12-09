using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class WatcherAccessibilityTests : IDisposable
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    public WatcherAccessibilityTests()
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
    public void KoreanWatcherTabKeepsTheSameLabelWhenTheCountAppears()
    {
        Texts.SetLanguage("ko");
        string title = Texts.T("downloads.watcher.tab");
        Assert.Equal("Booru 자동 검색", title);
        foreach (int count in new[] { 0, 1, 12 })
        {
            string counted = Texts.Count("downloads.watcher.tabCount", count);
            Assert.Equal($"{title} {count}개", counted);
            Assert.Equal("Booru " + Texts.Count("booru.ui.tab.watchers", count), counted);
        }
    }

    [Fact]
    public void DownloadsWatcherRowAccessibleNameFormatsWithAndWithoutNextCheck()
    {
        Assert.Equal("cat_ears · Danbooru · Active · Next check: 5m",
            MainWindow.FormatDownloadsWatcherRowName("cat_ears", "Danbooru", "Active", "Next check: 5m"));
        Assert.Equal("cat_ears · Danbooru · Paused",
            MainWindow.FormatDownloadsWatcherRowName("cat_ears", "Danbooru", "Paused", null));
        Assert.Equal("cat_ears · Danbooru · Paused",
            MainWindow.FormatDownloadsWatcherRowName("cat_ears", "Danbooru", "Paused", "   "));
    }

    [Fact]
    public void CheckReportExpanderIdentifiesItsWatcherQueryInHelpText() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruContentSettings settings = new(BooruPostClaimRating.General, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, settings, new(1, settings)));
        BooruUiHarness harness = new();
        using BooruWatcherListModel list = new(harness.Watchers, harness.Clock);
        BooruWatcherRecord first = new("w1", "danbooru", "blue_sky", "Active", Now);
        BooruWatcherRecord second = new("w2", "danbooru", "red_clouds", "Active", Now);
        BooruCatalogSnapshot catalog = new(1, [], [first, second]);
        BooruWatcherView[] views = BooruCatalogReadMapper.Watchers(catalog, "danbooru", content.Snapshot.Filter).ToArray();

        BooruWatcherCheckReportExpander expander = new();
        expander.Update(views[0], list, content);
        Assert.Equal(Texts.T("booru.ui.watcher.checkReport.title"), AutomationProperties.GetName(expander));
        Assert.Equal("blue_sky", AutomationProperties.GetHelpText(expander));

        expander.Update(views[1], list, content);
        Assert.Equal("red_clouds", AutomationProperties.GetHelpText(expander));

        expander.Clear();
        Assert.False(expander.IsVisible);
    });

    [Fact]
    public void BooruWatcherPanelHasALocalizedNameAfterEveryLanguageChange() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        using BooruPage page = new(harness.Services);
        page.View.ShowWatchers();
        StackPanel panel = Assert.Single(page.View.Body.GetLogicalDescendants().OfType<StackPanel>(),
            control => control.Name == BooruWorkbenchView.WatchersName);
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            Dispatcher.UIThread.RunJobs();
            string? expected = Texts.Own("downloads.watcher.tab");
            Assert.False(string.IsNullOrWhiteSpace(expected));
            Assert.Equal(expected, AutomationProperties.GetName(panel));
        }
    });

    [Fact]
    public void WatcherTabsWireRowNamesRemovalHelpTextLiveRegionsAndDecorativeIcon()
    {
        XDocument window = XDocument.Load(Root("Desktop/Shell/MainWindow.axaml"));
        XElement findingsIcon = Assert.Single(window.Descendants(A + "ContentControl"),
            el => (string?)el.Attribute(X + "Name") == "DownloadsWatcherNewFindingsIcon");
        Assert.Equal("False", (string?)findingsIcon.Attribute("IsHitTestVisible"));
        Assert.Equal("Raw", (string?)findingsIcon.Attribute("AutomationProperties.AccessibilityView"));

        string downloadsWatchers = File.ReadAllText(Root("Desktop/Shell/MainWindow.DownloadsWatchers.cs"));
        Assert.Contains("DownloadsWatcherList.ContainerPrepared +=", downloadsWatchers);
        Assert.Contains("AutomationProperties.SetName(container, DownloadsWatcherRowAccessibleName(rows[i]));", downloadsWatchers);
        Assert.Contains("AutomationProperties.SetHelpText(DownloadsWatcherRemoveConfirm, removeHelp);", downloadsWatchers);
        Assert.Contains("DispatcherPriority.Loaded", downloadsWatchers);

        string booruView = File.ReadAllText(Root("Desktop/Views/Booru/BooruWorkbenchView.cs"));
        Assert.Contains("AutomationProperties.SetLiveSetting(_watchersState,", booruView);
        Assert.Contains("AutomationProperties.SetHelpText(yes, removeHelp);", booruView);
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
