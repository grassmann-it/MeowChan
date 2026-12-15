using System.Collections.Specialized;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan.DesktopTests;

/// <summary>
/// The tray's use of the statistics hub: when it holds its claim, that nothing runs while hidden and idle, that the menu lines are
/// filled when the menu opens and that a click opens the statistics page. The hub and its timers are driven by a manual clock.
/// </summary>
[Collection("Localization")]
public sealed class TrayStatsPresenterTests : IDisposable
{
    private const long MiB = 1024 * 1024;
    private static readonly DateTimeOffset Noon = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
    private readonly string _previous = Texts.Language;

    public TrayStatsPresenterTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() => Texts.SetLanguage(_previous);

    private sealed class Harness : IDisposable
    {
        internal readonly IoManualClock Clock = new(Noon);
        internal readonly IoFakeSource Source = new();
        internal readonly IoStatsHub Hub;
        internal readonly IDisposable Attachment;
        internal readonly NativeMenu Menu = new();
        internal readonly TrayStatsPresenter Presenter;
        internal bool Shown = true, TooltipOn = true, MenuOn = true, Closing, Paused;
        internal int Active, Opened;
        internal string? Tooltip;
        internal int TooltipSets;

        internal Harness(bool shown = true, bool tooltipOn = true, bool menuOn = true, int backgroundMs = 5000,
            bool useStatisticsShortcut = false)
        {
            Shown = shown; TooltipOn = tooltipOn; MenuOn = menuOn;
            Hub = new IoStatsHub(Source, Clock, new IoStatsOptions { Persist = false, BackgroundIntervalMs = backgroundMs, TrayTooltip = tooltipOn });
            Attachment = Hub.Attach(null, () => new IoActivity(Active, Active > 0 ? 4 : 0, 0));
            Menu.Items.Add(new NativeMenuItem { Header = "Open" });
            Presenter = new TrayStatsPresenter(Hub, Menu, new TrayStatsHost(
                () => TooltipOn, () => MenuOn, () => Shown, () => Closing, () => (Paused, Paused ? 0 : Active),
                tip => { Tooltip = tip; TooltipSets++; }, () => Opened++, action => action()), useStatisticsShortcut, Clock);
            Menu.Items.Add(new NativeMenuItem { Header = "Pause" });
        }

        internal void Activity(int active) { Active = active; Hub.NotifyActivityChanged(); }
        internal void OpenMenu()
        {
            Invoke(Menu, "INativeMenuExporterEventsImplBridge.RaiseNeedsUpdate");
            Invoke(Menu, "INativeMenuExporterEventsImplBridge.RaiseOpening");
        }

        internal void CloseMenu() => Invoke(Menu, "INativeMenuExporterEventsImplBridge.RaiseClosed");
        internal void Click(NativeMenuItem item) => Invoke(item, "INativeMenuItemExporterEventsImplBridge.RaiseClicked");

        private static void Invoke(object target, string suffix)
        {
            MethodInfo method = target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Single(candidate => candidate.Name.EndsWith(suffix, StringComparison.Ordinal));
            method.Invoke(target, null);
        }

        public void Dispose() { Presenter.Dispose(); Attachment.Dispose(); Hub.Dispose(); }
    }

    // --- the claim -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, true, false, true)]   // hidden, tooltip on: claim
    [InlineData(false, false, false, false)] // hidden, tooltip off: none
    [InlineData(true, true, false, false)]   // visible: the window samples for itself
    [InlineData(true, false, false, false)]
    [InlineData(false, true, true, false)]   // closing: none
    public void TheClaimIsWantedOnlyWhileHiddenWithTheTooltipOnAndNotClosing(bool shown, bool tooltipOn, bool closing, bool wanted) =>
        Assert.Equal(wanted, TrayStatsClaim.Wanted(closing, shown, tooltipOn));

    [Fact]
    public void AVisibleWindowHoldsNoClaimAndStartsNoTimerEvenWithDownloadsRunning()
    {
        using Harness h = new(shown: true);
        h.Activity(3);
        h.Presenter.Refresh();
        Assert.False(h.Presenter.ClaimHeld);
        Assert.Equal(0, h.Hub.ActiveTimerCount);
        Assert.Equal(0, h.Clock.ActiveTimers);
        Assert.Equal(IoStatsVisibility.None, h.Hub.SamplingMode);
    }

    [Fact]
    public void WithTheTooltipSettingOffHiddenHoldsNoClaimAndNothingRuns()
    {
        using Harness h = new(shown: false, tooltipOn: false);
        h.Activity(3);
        h.Presenter.Refresh();
        Assert.False(h.Presenter.ClaimHeld);
        Assert.Equal(0, h.Hub.ActiveTimerCount);
        Assert.Equal("MeowChan · Active downloads: 3", h.Tooltip);
    }

    [Fact]
    public void HiddenWithTheTooltipOnHoldsTheClaimAndHidingAndShowingMovesIt()
    {
        using Harness h = new(shown: true);
        h.Presenter.Refresh();
        Assert.False(h.Presenter.ClaimHeld);
        h.Shown = false;
        h.Presenter.Refresh();
        Assert.True(h.Presenter.ClaimHeld);
        h.Shown = true;
        h.Presenter.Refresh();
        Assert.False(h.Presenter.ClaimHeld);
        h.Shown = false;
        h.Presenter.Refresh();
        h.TooltipOn = false; // switched off in the settings while hidden
        h.Presenter.Refresh();
        Assert.False(h.Presenter.ClaimHeld);
        h.TooltipOn = true;
        h.Closing = true;
        h.Presenter.Refresh();
        Assert.False(h.Presenter.ClaimHeld);
    }

    [Fact]
    public void HiddenAndIdleRunsNoTimerEvenWhileTheClaimIsHeld()
    {
        using Harness h = new(shown: false);
        h.Presenter.Refresh();
        Assert.True(h.Presenter.ClaimHeld);
        Assert.Equal(0, h.Hub.ActiveTimerCount);
        Assert.Equal(0, h.Clock.ActiveTimers);
        int reads = h.Source.Reads;
        h.Clock.Advance(TimeSpan.FromHours(6));
        Assert.Equal(reads, h.Source.Reads); // nothing woke up to read the counters
        Assert.Equal(0, h.Hub.ActiveTimerCount);
        // Opening the menu reads on demand and still starts nothing.
        h.Source.Add("4chan", net: 3 * MiB);
        h.OpenMenu();
        Assert.Equal(0, h.Hub.ActiveTimerCount);
        Assert.Equal(0, h.Clock.ActiveTimers);
        Assert.Equal("Today ↓ 3.0 MiB", h.Presenter.DiskItem.Header);
        Assert.Equal("Disk: 0 B written", h.Presenter.DetailItem.Header);
    }

    [Fact]
    public void HiddenWithDownloadsRunsOneSlowTimerAndTheTooltipFollowsEachSample()
    {
        using Harness h = new(shown: false, backgroundMs: 5000);
        h.Presenter.Refresh();
        h.Activity(3);
        Assert.Equal(1, h.Hub.ActiveTimerCount);
        Assert.Equal(IoStatsVisibility.Tray, h.Hub.SamplingMode);
        Assert.Equal(5000, h.Hub.SamplingIntervalMs);

        h.Source.Add("4chan", net: 10 * MiB, diskWritten: 5 * MiB, netUp: 5 * 1024 * 5);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("MeowChan · Network ↓ 2 MiB/s ↑ 5 KiB/s · Disk R 0 B/s W 1 MiB/s · 3 downloads active", h.Tooltip);
        h.Source.Add("4chan", net: 25 * MiB, diskWritten: 25 * MiB);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("MeowChan · Network ↓ 5 MiB/s ↑ 0 B/s · Disk R 0 B/s W 5 MiB/s · 3 downloads active", h.Tooltip);

        // The window comes back: the claim ends, the slow timer goes, and samples no longer reach the tooltip.
        h.Shown = true;
        h.Presenter.Refresh();
        Assert.False(h.Presenter.ClaimHeld);
        Assert.Equal(0, h.Hub.ActiveTimerCount);
        string last = h.Tooltip!;
        int sets = h.TooltipSets;
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((last, sets), (h.Tooltip, h.TooltipSets));
    }

    [Fact]
    public void TheTimerEndsWhenTheDownloadsEndAndTheTooltipFallsBackToTheState()
    {
        using Harness h = new(shown: false);
        h.Presenter.Refresh();
        h.Activity(2);
        h.Source.Add("4chan", net: 5 * MiB);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        h.Activity(0);
        Assert.Equal(0, h.Hub.ActiveTimerCount);
        h.Presenter.Refresh();
        Assert.Equal("MeowChan · idle · Today ↓ 5.0 MiB", h.Tooltip);
    }

    [Fact]
    public void DisposingTheMenuPresenterReleasesTheClaimTheTimerAndTheSampleHandler()
    {
        using Harness h = new(shown: false);
        h.Presenter.Refresh();
        h.Activity(2);
        Assert.Equal(1, h.Hub.ActiveTimerCount);
        h.Presenter.Dispose();
        Assert.False(h.Presenter.ClaimHeld);
        Assert.Equal(0, h.Hub.ActiveTimerCount);
        int sets = h.TooltipSets;
        h.Source.Add("4chan", net: MiB);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        h.OpenMenu();
        Assert.Equal(sets, h.TooltipSets);
    }

    // --- the tooltip while the window is visible ---------------------------------------------------------------------------

    [Fact]
    public void ThePlainTooltipRefreshIsThrottledToOneReadingPerSecondUnlessTheStateChanges()
    {
        using Harness h = new(shown: true);
        h.Presenter.Refresh();
        int reads = h.Source.Reads;
        for (int i = 0; i < 20; i++) h.Presenter.Refresh();
        Assert.Equal(reads, h.Source.Reads);
        h.Clock.Advance(TimeSpan.FromSeconds(1.1));
        h.Presenter.Refresh();
        Assert.True(h.Source.Reads > reads);
        reads = h.Source.Reads;
        h.Active = 2; // a state change is shown at once
        h.Presenter.Refresh();
        Assert.True(h.Source.Reads > reads);
        Assert.Equal("MeowChan · 2 downloads active", h.Tooltip!.Split(" · Today")[0]);
    }

    // --- the menu lines ---------------------------------------------------------------------------------------------------

    [Fact]
    public void ThreeEnabledLinesSitBetweenTheOpenEntryAndTheActions()
    {
        using Harness h = new();
        Assert.Collection(h.Menu.Items,
            item => Assert.Equal("Open", Assert.IsType<NativeMenuItem>(item).Header),
            item => Assert.Same(h.Presenter.RatesItem, item),
            item => Assert.Same(h.Presenter.DiskItem, item),
            item => Assert.Same(h.Presenter.DetailItem, item),
            item => Assert.Equal("Pause", Assert.IsType<NativeMenuItem>(item).Header));
        Assert.True(h.Presenter.RatesItem.IsEnabled && h.Presenter.DiskItem.IsEnabled && h.Presenter.DetailItem.IsEnabled);
        Assert.All(h.Menu.Items.OfType<NativeMenuItem>(), item => Assert.True(item.IsVisible));
    }

    [Fact]
    public void TheThreeWindowsLiveLinesFollowSamplesWithoutMenuLifecycleEvents()
    {
        using Harness h = new(shown: false);
        h.Presenter.Refresh(); // first fill
        Assert.Equal("Idle", h.Presenter.RatesItem.Header);
        h.Activity(3);
        h.Source.Add("4chan", net: 10 * MiB, diskWritten: 5 * MiB, diskRead: 10 * MiB);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("Network ↓ 2 MiB/s ↑ 0 B/s", h.Presenter.RatesItem.Header);
        Assert.Equal("Disk R 2 MiB/s W 1 MiB/s", h.Presenter.DiskItem.Header);
        Assert.Equal("3 downloads active · 4 waiting · Today ↓ 10.0 MiB", h.Presenter.DetailItem.Header);
        h.Source.Add("4chan", net: 20 * MiB, diskWritten: 15 * MiB);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("Network ↓ 4 MiB/s ↑ 0 B/s", h.Presenter.RatesItem.Header);
        Assert.Equal("Disk R 0 B/s W 3 MiB/s", h.Presenter.DiskItem.Header);
        Assert.Equal("3 downloads active · 4 waiting · Today ↓ 30.0 MiB", h.Presenter.DetailItem.Header);
    }

    [Fact]
    public void OpeningTheMenuRefreshesTheThreeLiveLinesInTheCurrentLanguage()
    {
        using Harness h = new(shown: false);
        h.Presenter.Refresh();
        h.Activity(3);
        h.Source.Add("4chan", net: 10 * MiB);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        h.Source.Add("4chan", net: 20 * MiB, diskWritten: 15 * MiB);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        Texts.SetLanguage("de");
        h.OpenMenu();
        Assert.Equal("Netzwerk ↓ 4 MiB/s ↑ 0 B/s", h.Presenter.RatesItem.Header);
        Assert.Equal("Datenträger L 0 B/s S 3 MiB/s", h.Presenter.DiskItem.Header);
        Assert.Equal("3 Downloads aktiv · 4 wartend · Heute ↓ 30,0 MiB", h.Presenter.DetailItem.Header);
    }

    [Fact]
    public void SamplesLeaveTheOpenMenuUntouchedAndTheNextRefreshAfterCloseCatchesUp()
    {
        using Harness h = new(shown: false);
        h.Presenter.Refresh();
        h.Activity(3);
        h.Source.Add("4chan", net: 5 * MiB, diskWritten: 5 * MiB);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        h.OpenMenu();
        NativeMenuItem[] items = h.Menu.Items.Cast<NativeMenuItem>().ToArray();
        string?[] headers = items.Select(item => item.Header).ToArray();
        int menuChanges = 0;
        ((INotifyCollectionChanged)h.Menu.Items).CollectionChanged += (_, _) => menuChanges++;
        foreach (NativeMenuItem item in items) item.PropertyChanged += (_, _) => menuChanges++;

        h.MenuOn = false;
        for (int i = 0; i < 10; i++)
        {
            h.Source.Add("4chan", net: 10 * MiB, diskWritten: 15 * MiB);
            h.Clock.Advance(TimeSpan.FromSeconds(5));
            h.Presenter.Refresh();
        }

        Assert.Equal(0, menuChanges);
        Assert.Equal(items, h.Menu.Items);
        Assert.Equal(headers, items.Select(item => item.Header));
        Assert.All(items, item => Assert.True(item.IsVisible));
        Assert.Equal("MeowChan · Network ↓ 2 MiB/s ↑ 0 B/s · Disk R 0 B/s W 3 MiB/s · 3 downloads active", h.Tooltip);

        h.MenuOn = true;
        h.Presenter.Refresh();
        Assert.Equal(0, menuChanges);
        h.CloseMenu();
        h.Presenter.Refresh(); // The clock has not moved since the last refresh.
        Assert.Equal(items, h.Menu.Items);
        Assert.Equal("Network ↓ 2 MiB/s ↑ 0 B/s", h.Presenter.RatesItem.Header);
        Assert.Equal("Disk R 0 B/s W 3 MiB/s", h.Presenter.DiskItem.Header);
        Assert.Equal("3 downloads active · 4 waiting · Today ↓ 105.0 MiB", h.Presenter.DetailItem.Header);
    }

    [Fact]
    public void WithoutMenuLifecycleEventsTheStatisticsShortcutStaysFixedWhileTheTooltipFollowsSamples()
    {
        using Harness h = new(shown: false, useStatisticsShortcut: true);
        h.Presenter.Refresh();
        NativeMenuItem[] items = h.Menu.Items.Cast<NativeMenuItem>().ToArray();
        NativeMenuItem shortcut = Assert.Single(items, item => item.Header == "Statistics");
        Assert.True(shortcut.IsVisible);
        Assert.True(shortcut.IsEnabled);
        int menuChanges = 0;
        ((INotifyCollectionChanged)h.Menu.Items).CollectionChanged += (_, _) => menuChanges++;
        foreach (NativeMenuItem item in items) item.PropertyChanged += (_, _) => menuChanges++;

        h.Activity(3);
        for (int i = 1; i <= 10; i++)
        {
            h.Source.Add("4chan", net: i * 5 * MiB);
            h.Clock.Advance(TimeSpan.FromSeconds(5));
            h.Presenter.Refresh();
            Assert.Contains($"Network ↓ {i} MiB/s", h.Tooltip);
        }

        Assert.Equal(0, menuChanges);
        Assert.Equal(items, h.Menu.Items);
        Assert.Equal("Statistics", shortcut.Header);
        h.Click(shortcut);
        Assert.Equal(1, h.Opened);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void TheTrayMenuSettingDescribesTheLocalizedLinuxShortcutAndTheLivePlatforms(string language)
    {
        string englishLabel = Texts.T("stats.settings.trayMenu");
        Texts.SetLanguage(language);
        string label = Texts.T("stats.settings.trayMenu");
        Assert.False(string.IsNullOrWhiteSpace(label));
        Assert.NotEqual("stats.settings.trayMenu", label);
        if (language != "en") Assert.NotEqual(englishLabel, label);

        using Harness h = new(useStatisticsShortcut: true);
        h.Presenter.Refresh();
        string statistics = Texts.T("nav.statistics");
        NativeMenuItem shortcut = Assert.Single(h.Menu.Items.OfType<NativeMenuItem>(), item => item.Header == statistics);
        string hint = Texts.T("stats.settings.trayMenuHint");
        string status = Texts.T("nav.status");
        Assert.Contains("Linux", hint, StringComparison.Ordinal);
        Assert.Contains("Windows", hint, StringComparison.Ordinal);
        Assert.Contains("macOS", hint, StringComparison.Ordinal);
        Assert.Matches(Regex.Escape(status) + "[»”]? › [«“]?" + Regex.Escape(statistics), hint);
        h.Click(shortcut);
        Assert.Equal(1, h.Opened);
    }

    [Theory]
    [InlineData("en", "title bar", "while the menu is open", "when the menu opens")]
    [InlineData("de", "Titelleiste", "solange das Menü geöffnet ist", "beim Öffnen des Menüs")]
    [InlineData("cs", "záhlaví okna", "dokud je nabídka otevřená", "při otevření nabídky")]
    [InlineData("es", "barra de título", "mientras el menú está abierto", "al abrir el menú")]
    [InlineData("fr", "barre de titre", "tant que le menu est ouvert", "à l’ouverture du menu")]
    [InlineData("it", "barra del titolo", "mentre il menu è aperto", "all’apertura del menu")]
    [InlineData("ja", "タイトルバー", "メニューを開いている間", "メニューを開いたとき")]
    [InlineData("ko", "제목 표시줄", "메뉴가 열려 있는 동안", "메뉴를 열 때")]
    [InlineData("pl", "pasku tytułu", "dopóki menu jest otwarte", "przy otwarciu menu")]
    [InlineData("pt-BR", "barra de título", "enquanto o menu está aberto", "ao abrir o menu")]
    [InlineData("ru", "строке заголовка", "пока меню открыто", "при открытии меню")]
    [InlineData("zh-Hans", "标题栏", "菜单打开期间", "在打开菜单时")]
    public void TheTrayHintsDescribeThePlatformBehavior(string language, string titleBar, string whileOpen, string onOpening)
    {
        Texts.SetLanguage(language);
        string statusPath = Regex.Escape(Texts.T("nav.status")) + "[»”]? › [«“]?" + Regex.Escape(Texts.T("nav.statistics"));
        string linuxTooltip = IoStatsSettingsTexts.TrayTooltipHint(isLinux: true);
        Assert.Contains(titleBar, linuxTooltip, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(statusPath, linuxTooltip);

        string windowsAndMacTooltip = IoStatsSettingsTexts.TrayTooltipHint(isLinux: false);
        Assert.Equal(Texts.Own("stats.settings.trayTooltipHint"), windowsAndMacTooltip);
        Assert.DoesNotMatch(statusPath, windowsAndMacTooltip);

        string[] menuSentences = Texts.T("stats.settings.trayMenuHint").Split('.', '。');
        string windows = Assert.Single(menuSentences, sentence => sentence.Contains(whileOpen, StringComparison.Ordinal));
        Assert.Contains("Windows", windows, StringComparison.Ordinal);
        Assert.DoesNotContain("macOS", windows, StringComparison.Ordinal);
        string mac = Assert.Single(menuSentences, sentence => sentence.Contains(onOpening, StringComparison.Ordinal));
        Assert.Contains("macOS", mac, StringComparison.Ordinal);
        Assert.DoesNotContain("Windows", mac, StringComparison.Ordinal);
    }

    [Fact]
    public void AVisibleWindowRefreshesTheMenuAtTheThrottledCadenceWithTheTooltipOff()
    {
        using Harness h = new(tooltipOn: false);
        using IoStatsSubscription window = h.Hub.Subscribe(IoStatsVisibility.Window);
        h.Activity(3);
        h.Presenter.Refresh();
        h.Source.Add("4chan", net: 10 * MiB);
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        h.Presenter.Refresh();
        Assert.Equal("Network ↓ 10 MiB/s ↑ 0 B/s", h.Presenter.RatesItem.Header);

        int reads = h.Source.Reads;
        h.Presenter.Refresh();
        Assert.Equal(reads, h.Source.Reads);
        h.Source.Add("4chan", net: 5 * MiB);
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        h.Presenter.Refresh();
        Assert.Equal("Network ↓ 5 MiB/s ↑ 0 B/s", h.Presenter.RatesItem.Header);
    }

    [Fact]
    public void OpeningTheMenuWhilePausedShowsPausedAndTodaysTotals()
    {
        using Harness h = new(shown: false) { Paused = true };
        h.Source.Add("4chan", net: 2 * MiB, diskWritten: MiB);
        h.OpenMenu();
        Assert.Equal("Paused", h.Presenter.RatesItem.Header);
        Assert.Equal("Today ↓ 2.0 MiB", h.Presenter.DiskItem.Header);
        Assert.Equal("Disk: 1.0 MiB written", h.Presenter.DetailItem.Header);
        Assert.Equal("MeowChan · paused · Today ↓ 2.0 MiB", h.Tooltip);
    }

    [Fact]
    public void DownloadStateAndLanguageChangesRefreshTheLinesWithoutAnOpenEvent()
    {
        using Harness h = new(tooltipOn: false);
        h.Presenter.Refresh();
        Assert.Equal("Idle", h.Presenter.RatesItem.Header);
        h.Active = 2;
        h.Presenter.Refresh();
        Assert.StartsWith("2 downloads active", Assert.IsType<string>(h.Presenter.RatesItem.Header));
        h.Paused = true;
        h.Presenter.Refresh();
        Assert.Equal("Paused", h.Presenter.RatesItem.Header);
        Texts.SetLanguage("de");
        h.Presenter.Refresh();
        Assert.Equal("Pausiert", h.Presenter.RatesItem.Header);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheMenuSettingHidesAndShowsTheSameItemsAndTheTooltipSettingIsIndependent(bool useStatisticsShortcut)
    {
        using Harness h = new(shown: false, menuOn: false, tooltipOn: false, useStatisticsShortcut: useStatisticsShortcut);
        NativeMenuItem[] items = h.Menu.Items.Cast<NativeMenuItem>().ToArray();
        NativeMenuItem[] actions = items.Where(item => item.IsVisible).ToArray();
        NativeMenuItem[] stats = items[1..^1];
        Assert.Equal(useStatisticsShortcut ? 1 : 3, stats.Length);
        int structureChanges = 0;
        ((INotifyCollectionChanged)h.Menu.Items).CollectionChanged += (_, _) => structureChanges++;
        Assert.Equal(2, actions.Length);
        h.Source.Add("4chan", net: MiB);
        h.OpenMenu();
        Assert.Equal(actions, items.Where(item => item.IsVisible));
        if (!useStatisticsShortcut) Assert.Null(h.Presenter.RatesItem.Header); // hidden lines are not computed
        // Fable 23: closing the tray menu restores the app name when idle.
        Assert.Equal("MeowChan", h.Tooltip);
        h.CloseMenu();
        h.MenuOn = true;
        h.Presenter.Refresh();
        Assert.Same(actions[0], h.Menu.Items[0]);
        Assert.Same(actions[1], h.Menu.Items[^1]);
        Assert.Equal(items, items.Where(item => item.IsVisible));
        string[] expectedHeaders = useStatisticsShortcut ? ["Statistics"] : ["Idle", "Today ↓ 1.0 MiB", "Disk: 0 B written"];
        Assert.Equal(expectedHeaders, stats.Select(item => item.Header));
        Assert.Equal("MeowChan", h.Tooltip);
        h.MenuOn = false;
        h.Presenter.Refresh();
        Assert.Equal(actions, items.Where(item => item.IsVisible));
        Assert.Equal(items, h.Menu.Items);
        Assert.Equal(0, structureChanges);
    }

    [Fact]
    public void ClickingEitherLineOpensTheStatisticsPage()
    {
        using Harness h = new();
        h.Click(h.Presenter.RatesItem);
        h.Click(h.Presenter.DiskItem);
        h.Click(h.Presenter.DetailItem);
        Assert.Equal(3, h.Opened);
        h.Presenter.Dispose();
        h.Click(h.Presenter.RatesItem);
        Assert.Equal(3, h.Opened);
    }

    [Fact]
    public void ClosingStopsTheMenuAndTheSamplesFromTouchingTheTray()
    {
        using Harness h = new(shown: false);
        h.Presenter.Refresh();
        h.Closing = true;
        int sets = h.TooltipSets;
        h.OpenMenu();
        Assert.Equal(sets, h.TooltipSets);
    }

    [Fact]
    public void TrayDownloadStateUsesLiveSessionCountInsteadOfFrozenUrlRows()
    {
        Assert.Equal((false, 3), MainWindow.ResolveTrayDownloadState(paused: false, activeDownloads: 3));
        Assert.Equal((true, 0), MainWindow.ResolveTrayDownloadState(paused: true, activeDownloads: 3));
        Assert.Equal((false, 0), MainWindow.ResolveTrayDownloadState(paused: false, activeDownloads: -1));
        Assert.Equal((false, 0), MainWindow.ResolveTrayDownloadState(paused: false, activeDownloads: 0));

        string source = ReadTrayStatsSource();
        Assert.DoesNotContain("UrlList", source, StringComparison.Ordinal);
        Assert.Contains("ActiveDownloadCount", source, StringComparison.Ordinal);
    }

    private static string ReadTrayStatsSource([CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", "Desktop/Shell/MainWindow.TrayStats.cs")));
}
