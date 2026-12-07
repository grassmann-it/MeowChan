using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Updates;

namespace MeowChan.DesktopTests;

/// <summary>
/// Statistics and Diagnostics are the two segments of one Status page: the last main page, Primary+8, wired in the shell's
/// markup. The old page commands stay as commands without a digit that open their segment, so a binding the
/// user saved for them keeps working.
/// </summary>
[Collection("Localization")]
public sealed class StatusNavigationTests : IDisposable
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string[] Earlier =
        ["navigation.downloads", "navigation.archive", "navigation.media", "navigation.tagging", "navigation.booru", "navigation.rules", "navigation.sources"];

    public StatusNavigationTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Fact]
    public void FirstStatusVisitAndReturnUseTheKeyboardRoutes() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "downloads"),
            StatusPageSegment = Config.StatusPageSegmentDiagnostics,
            AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session);
        window.Show();
        await window.StartupTimingRestoreTask;
        window.UpdateLayout();
        Assert.True(window.FindControl<Button>("DownloadsNavigationButton")!.Focus());

        WorkspacePopupToggleTests.PressCommand(window, "navigation.status");
        Assert.True(window.DiagnosticsSegmentShown);
        DiagnosticsPage diagnostics = Assert.IsType<DiagnosticsPage>(window.DiagnosticsPageHost.Content);
        Assert.True(diagnostics.IsEffectivelyVisible);

        WorkspacePopupToggleTests.PressCommand(window, "navigation.downloads");
        Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
        Assert.False(diagnostics.IsEffectivelyVisible);

        WorkspacePopupToggleTests.PressCommand(window, "navigation.status");
        Assert.Same(diagnostics, window.DiagnosticsPageHost.Content);
        Assert.True(diagnostics.IsEffectivelyVisible);
    });

    [Fact]
    public void StatusIsTheLastMainPageAndTheEarlierPagesFollowTheFooterGroups()
    {
        Assert.Equal([.. Earlier, "navigation.status"], MainPageOrder.CommandIds);
        // The default digits follow the footer order.
        Assert.Equal(new int?[] { 1, 2, 3, 4, 5, 6, 7, 8 }, MainPageOrder.CommandIds.Select(MainPageOrder.Digit));
        foreach (string id in Earlier)
            Assert.Equal("Primary+" + MainPageOrder.Digit(id), MainPageOrder.DefaultShortcut(id));
        Assert.Equal(8, MainPageOrder.Digit("navigation.status"));
        Assert.Equal("Primary+8", MainPageOrder.DefaultShortcut("navigation.status"));
        Assert.Null(CommandCatalog.Get("navigation.status").Shortcut); // the default gesture is derived from the footer numbering
        Assert.Equal("nav.status", MainPageOrder.Tag("navigation.status"));
        Assert.Equal("Status", MainPageOrder.ControlStem("navigation.status"));
        Assert.Equal("activity", CommandCatalog.Get("navigation.status").Icon);
    }

    [Fact]
    public void TheSegmentCommandsStayWithoutADigitAndPrimaryPlusNineIsFree()
    {
        Assert.Equal(["navigation.statistics", "navigation.diagnostics"], MainPageOrder.StatusSegmentCommandIds);
        foreach (string id in MainPageOrder.StatusSegmentCommandIds)
        {
            CommandDefinition command = CommandCatalog.Get(id);
            Assert.False(MainPageOrder.Contains(id));
            Assert.Null(command.Shortcut);
            Assert.True(command.IsImplemented);
            Assert.True(CommandCatalog.HasGenericScope(id));
        }
        foreach (ShortcutPlatform platform in Enum.GetValues<ShortcutPlatform>())
        {
            var bindings = EffectiveShortcutBindings.Build(platform: platform);
            Assert.All(MainPageOrder.StatusSegmentCommandIds, id => Assert.Empty(bindings.For(id)));
            ShortcutGesture nine = ShortcutGesture.Parse("Primary+9"); // Primary+1 to 8 belong to the eight main pages
            Assert.DoesNotContain(CommandCatalog.All, command => bindings.For(command.Id).Any(g => EffectiveShortcutBindings.Equivalent(nine, g, platform)));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => MainWindow.PageFor("navigation.statistics"));
        Assert.Throws<ArgumentOutOfRangeException>(() => MainWindow.PageFor("navigation.diagnostics"));
    }

    [Fact]
    public void StatusLeavesTheFooterForTheMoreMenuBeforeAnyOtherPage()
    {
        Assert.Equal("navigation.status", MainPageOrder.OverflowOrder[0]);
        Assert.Equal(MainPageOrder.CommandIds.Where(id => id != "navigation.downloads").Order(), MainPageOrder.OverflowOrder.Order());
    }

    [Fact]
    public void StatusOpensItsOwnWorkspacePage()
    {
        Assert.Equal(MainWindow.WorkspacePage.Status, MainWindow.PageFor("navigation.status"));
        Assert.Equal(MainPageOrder.CommandIds.Count, MainPageOrder.CommandIds.Select(id => MainWindow.PageFor(id)).Distinct().Count());
        Assert.DoesNotContain("Diagnostics", Enum.GetNames<MainWindow.WorkspacePage>());
        Assert.DoesNotContain("Statistics", Enum.GetNames<MainWindow.WorkspacePage>());
    }

    [Theory]
    [InlineData(ShortcutPlatform.Linux, "Ctrl+8 / Ctrl+Shift+S")]
    [InlineData(ShortcutPlatform.Windows, "Ctrl+8 / Ctrl+Shift+S")]
    [InlineData(ShortcutPlatform.MacOS, "⌘8 / ⇧⌘S")]
    public void TheShortcutIsPrimaryPlusEightWithoutAConflict(ShortcutPlatform platform, string display)
    {
        var bindings = EffectiveShortcutBindings.Build(platform: platform);
        Assert.Equal(display, bindings.Display("navigation.status"));
        Assert.Empty(bindings.Issues);
        // The digit and (revision 15) the fixed letter S: neither is owned by another command.
        Assert.Equal(2, bindings.For("navigation.status").Count);
        foreach (ShortcutGesture gesture in bindings.For("navigation.status"))
            foreach (var command in CommandCatalog.All.Where(command => command.Id != "navigation.status"))
                Assert.DoesNotContain(bindings.For(command.Id), other => EffectiveShortcutBindings.Equivalent(gesture, other, platform));
    }

    [Fact]
    public void TheNewDefaultYieldsToASavedBindingOnTheSameKey()
    {
        Assert.Contains("navigation.status", EffectiveShortcutBindings.YieldingDefaultCommandIds);
        Assert.True(EffectiveShortcutBindings.DefaultsRevision >= 7);
        var section = new ShortcutBindingsSection().Set("thread.read", [ShortcutGesture.Parse("Primary+8")]);
        var bindings = EffectiveShortcutBindings.Build(section, ShortcutPlatform.Linux);
        Assert.Equal(new[] { "S" }, bindings.For("navigation.status").Select(g => g.Key)); // the digit yields, the fixed letter stays
        Assert.Equal(1, bindings.For("thread.read").Count);
        Assert.DoesNotContain(bindings.Issues, issue => issue.BlocksSave);
    }

    // A profile that saved the old digits for Diagnostics (Primary+7) and Statistics (Primary+8) keeps both: the segment
    // commands own them, Status yields its new default instead of silencing either.
    [Fact]
    public void SavedBindingsOfTheOldPageCommandsKeepWorking()
    {
        var section = new ShortcutBindingsSection()
            .Set("navigation.diagnostics", [ShortcutGesture.Parse("Primary+7")])
            .Set("navigation.statistics", [ShortcutGesture.Parse("Primary+8")]);
        string before = section.Raw.GetRawText();
        var bindings = EffectiveShortcutBindings.Build(section, ShortcutPlatform.Linux);
        Assert.Equal("Ctrl+7", bindings.Display("navigation.diagnostics"));
        Assert.Equal("Ctrl+8", bindings.Display("navigation.statistics"));
        Assert.Equal("Ctrl+Shift+S", bindings.Display("navigation.status")); // only the digit yields; the fixed letter stays
        Assert.DoesNotContain(bindings.Issues, issue => issue.BlocksSave);
        Assert.Contains(bindings.Issues, issue => issue.CommandId == "navigation.status" && issue.OtherCommandId == "navigation.statistics"
            && issue.Reason?.Code == "defaultYields");
        Assert.Equal(before, section.Raw.GetRawText());
    }

    [Theory]
    [InlineData("en", "Status")]
    [InlineData("de", "Status")]
    [InlineData("es", "Estado")]
    [InlineData("fr", "État")]
    [InlineData("ru", "Состояние")]
    [InlineData("it", "Stato")]
    [InlineData("pl", "Stan")]
    [InlineData("cs", "Stav")]
    [InlineData("pt-BR", "Status")]
    [InlineData("ja", "状態")]
    [InlineData("ko", "상태")]
    [InlineData("zh-Hans", "状态")]
    public void TheCommandAndTheNavigationLabelAreTranslatedInAllTwelveLanguages(string language, string expected)
    {
        Texts.SetLanguage(language);
        Assert.Equal(expected, CommandCatalog.Label("navigation.status"));
        Assert.Equal(expected, Texts.T("nav.status"));
    }

    [Theory]
    [InlineData("en", "Statistics")]
    [InlineData("de", "Statistik")]
    [InlineData("es", "Estadísticas")]
    [InlineData("fr", "Statistiques")]
    [InlineData("ru", "Статистика")]
    public void TheStatisticsSegmentKeepsItsTranslatedName(string language, string expected)
    {
        Texts.SetLanguage(language);
        Assert.Equal(expected, CommandCatalog.Label("navigation.statistics"));
        Assert.Equal(expected, Texts.T("nav.statistics"));
    }

    [Fact]
    public void TheShellMarkupHasOneStatusButtonOneMenuEntryAndOneHostInTheMainPageOrder()
    {
        XDocument markup = XDocument.Load(Source("Desktop/Shell/MainWindow.axaml"));
        string? Name(XElement e) => (string?)e.Attribute(X + "Name");
        XElement footer = Assert.Single(markup.Descendants(), e => Name(e) == "WorkspaceNavigationButtons");
        string[] buttons = footer.Elements().Select(Name).OfType<string>().Where(name => name.EndsWith("NavigationButton", StringComparison.Ordinal)).ToArray();
        Assert.Equal("StatusNavigationButton", buttons[^3]);
        Assert.Equal(["ToolsNavigationButton", "SettingsNavigationButton"], buttons[^2..]);
        Assert.Contains(markup.Descendants(), e => Name(e) == "StatusPageHost");
        Assert.DoesNotContain(markup.Descendants(), e => Name(e) == "StatusMenuItem"); // F1: no page entries in the ⋯ menu
        foreach (string gone in new[] { "DiagnosticsNavigationButton", "StatisticsNavigationButton", "DiagnosticsMenuItem", "StatisticsMenuItem",
            "DiagnosticsPageHost", "StatisticsPageHost" })
            Assert.DoesNotContain(markup.Descendants(), e => Name(e) == gone);
        XElement tools = Assert.Single(markup.Descendants(), e => Name(e) == "ToolsNavigationButton");
        string[] flyout = tools.Descendants().Where(e => e.Name.LocalName == "MenuItem").Select(e => (string?)e.Attribute("Tag")).OfType<string>().ToArray();
        Assert.Equal("nav.status", flyout.Last());
        Assert.DoesNotContain("nav.diagnostics", flyout);
        Assert.DoesNotContain("nav.statistics", flyout);
    }

    [Fact]
    public void TheStatusPageHasTheSegmentBarWithStatisticsFirstAndBothHosts()
    {
        XDocument markup = XDocument.Load(Source("Desktop/Views/Status/StatusPage.axaml"));
        string? Name(XElement e) => (string?)e.Attribute(X + "Name");
        XElement bar = Assert.Single(markup.Descendants(), e => Name(e) == "StatusSegments");
        Assert.Equal("TabControl", bar.Name.LocalName);
        Assert.Equal(["StatisticsSegmentTab", "DiagnosticsSegmentTab", "PerformanceSegmentTab"], bar.Elements().Where(e => e.Name.LocalName == "TabItem").Select(Name).ToArray());
        Assert.Equal(new[] { 0, 1, 2 }, new[] { StatusSegment.Statistics, StatusSegment.Diagnostics, StatusSegment.Performance }.Select(segment => (int)segment));
        foreach (string host in new[] { "StatisticsPageHost", "DiagnosticsPageHost", "PerformancePageHost" })
        {
            XElement element = Assert.Single(markup.Descendants(), e => Name(e) == host);
            Assert.Equal("ContentControl", element.Name.LocalName);
            Assert.Equal("Stretch", (string?)element.Attribute("HorizontalContentAlignment"));
            Assert.Equal("Stretch", (string?)element.Attribute("VerticalContentAlignment"));
        }
        XElement diagnosticsHost = Assert.Single(markup.Descendants(), e => Name(e) == "DiagnosticsPageHost");
        Assert.Equal("True", (string?)diagnosticsHost.Attribute("ClipToBounds"));
        XElement performanceHost = Assert.Single(markup.Descendants(), e => Name(e) == "PerformancePageHost");
        Assert.Equal("True", (string?)performanceHost.Attribute("ClipToBounds"));
        Assert.Contains(markup.Descendants(), e => Name(e) == "StatusMoreButton");
        Assert.DoesNotContain(markup.Descendants(), e => Name(e) == "StatusStrip");
    }

    [Fact]
    public void TheHeaderGraphIsAButtonThatOpensTheStatisticsAndKeepsTheNamesTheSmokesUse()
    {
        XDocument markup = XDocument.Load(Source("Desktop/Shell/MainWindow.axaml"));
        string? Name(XElement e) => (string?)e.Attribute(X + "Name");
        XElement speed = Assert.Single(markup.Descendants(), e => Name(e) == "TransferSpeed");
        Assert.Equal("Button", speed.Name.LocalName);
        Assert.Equal("OnTransferSpeedClick", (string?)speed.Attribute("Click"));
        string[] inner = speed.Descendants().Select(Name).OfType<string>().ToArray();
        Assert.Contains("TransferSpeedGraph", inner);
        Assert.Contains("TransferSpeedLabel", inner);
        Assert.Contains("TransferDiskLabel", inner);
        Assert.Contains("TransferDiskGraph", inner);
        Assert.Contains("TransferLayoutGrid", inner);
        // Exactly two header graph surfaces: network (download + upload) and disk (write + read), never a combined sum.
        XElement[] graphs = speed.Descendants().Where(e => e.Name.LocalName == "IoGraph").ToArray();
        Assert.Equal(["DiskIo", "NetworkIo"], graphs.Select(e => (string?)e.Attribute("Source")).OrderBy(x => x).ToArray());
        Assert.Equal(2, graphs.Length);
    }

    [Fact]
    public void TheStatisticsPageDrawsNetworkWriteAndReadAsThreeSeparateGraphs()
    {
        XDocument markup = XDocument.Load(Source("Desktop/Views/Statistics/StatisticsPage.axaml"));
        XElement[] graphs = markup.Descendants().Where(e => e.Name.LocalName == "IoGraph").ToArray();
        Assert.Equal(["DiskRead", "DiskWrite", "NetDown"], graphs.Select(e => (string?)e.Attribute("Source")).OrderBy(x => x).ToArray());
        foreach (string name in new[] { "NetTitle", "NetScale", "DiskWriteTitle", "DiskWriteScale", "DiskReadTitle", "DiskReadScale" })
            Assert.Contains(markup.Descendants(), e => (string?)e.Attribute(X + "Name") == name);
    }

    [Fact]
    public void TheStatusLineCountsAndAddsTheRatesOnlyWhenTheyAreKnown()
    {
        IoRates rates = new(NetDown: 2.4 * 1024 * 1024, NetUp: 0, DiskWrite: 1.9 * 1024 * 1024, DiskRead: 0, Requests: 0);
        Assert.Equal("Active 3 · Waiting 41 · Problems 2", StatusPage.ComposeStrip(3, 41, 2, null));
        Assert.Equal("Active 3 · Waiting 41 · Problems 2 · Down 2.4 MiB/s · Write 1.9 MiB/s", StatusPage.ComposeStrip(3, 41, 2, rates));
        Texts.SetLanguage("de");
        Assert.Equal("Aktiv 0 · Wartend 0 · Probleme 0 · Download 2,4 MiB/s · Schreiben 1,9 MiB/s", StatusPage.ComposeStrip(0, 0, 0, rates));
    }

    [Fact]
    public void HeaderStatisticsNavigationDismissesCoveringReaderSurfacesBeforeStatusNavigation()
    {
        string source = File.ReadAllText(Source("Desktop/Shell/MainWindow.Statistics.cs"));
        int galleryClose = source.IndexOf("if (_gallery != null) CloseGallery(restoreOrigin: false);", StringComparison.Ordinal);
        int readerClose = source.IndexOf("if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);", StringComparison.Ordinal);
        int navigate = source.IndexOf("return ShowStatus(StatusSegment.Statistics);", StringComparison.Ordinal);
        Assert.True(galleryClose >= 0);
        Assert.True(readerClose > galleryClose);
        Assert.True(navigate > readerClose);
    }

    [Fact]
    public void TheDiagnosticsSegmentNamesTheNumberOfProblems()
    {
        Assert.Equal("Diagnostics", StatusPage.DiagnosticsHeader(0));
        Assert.Equal("Diagnostics (2)", StatusPage.DiagnosticsHeader(2));
        Texts.SetLanguage("de");
        Assert.Equal("Diagnose (5)", StatusPage.DiagnosticsHeader(5));
    }

    // Decision 4: the footer opens the segment used last, per profile. Not a setting; anything unknown reads as Statistics.
    [Fact]
    public void TheLastUsedSegmentIsAProfilePreferenceThatSurvivesCloneAndJson()
    {
        Config config = new();
        Assert.Equal(Config.StatusPageSegmentStatistics, config.StatusPageSegment);
        config.StatusPageSegment = "unknown";
        Assert.Equal(Config.StatusPageSegmentStatistics, config.StatusPageSegment);
        config.StatusPageSegment = Config.StatusPageSegmentDiagnostics;
        Assert.Equal(Config.StatusPageSegmentDiagnostics, config.Clone().StatusPageSegment);
        string json = JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config);
        Assert.Contains("StatusPageSegment", json);
        Config read = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(Config.StatusPageSegmentDiagnostics, read.StatusPageSegment);
        config.StatusPageSegment = Config.StatusPageSegmentPerformance;
        Assert.Equal(Config.StatusPageSegmentPerformance, config.Clone().StatusPageSegment);
        Config readPerf = JsonSerializer.Deserialize(JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
        Assert.Equal(Config.StatusPageSegmentPerformance, readPerf.StatusPageSegment);
    }

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
