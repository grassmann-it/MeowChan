using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Updates;

namespace MeowChan.DesktopTests;

/// <summary>The header display's context menu: the setting value and the checked choice are the same thing, and the menu says what the settings page says.</summary>
[Collection("Localization")]
public sealed class HeaderIoMenuTests : IDisposable
{
    public HeaderIoMenuTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static ContextMenuModel Model(string? current, Action<string>? choose = null, Action? statistics = null, Action? settings = null) =>
        HeaderIoMenu.Compose(new Config { StatsHeaderGraph = current! }, choose ?? (_ => { }), _ => { },
            statistics ?? (() => { }), settings ?? (() => { })).ToModel();

    [Fact]
    public void TheChoicesAreTheSettingsValuesInTheSettingsOrderAndOneIsChecked()
    {
        ContextMenuModel model = Model(IoStatsDisplay.HeaderGraphSideBySide);
        ContextMenuEntry[] radios = model.Sections[0].ToArray();
        Assert.Equal(IoStatsDisplay.HeaderGraphChoices.Select(HeaderIoMenu.EntryId), radios.Select(entry => entry.Id));
        Assert.All(radios, entry => Assert.Equal(ContextMenuEntryKind.Radio, entry.Kind));
        Assert.Equal(HeaderIoMenu.EntryId(IoStatsDisplay.HeaderGraphSideBySide), Assert.Single(radios, entry => entry.Checked).Id);
    }

    [Theory]
    [InlineData("Auto", "Auto")]
    [InlineData("Network", "Network")]
    [InlineData("Disk", "Disk")]
    [InlineData("NetworkAndDisk", "NetworkAndDisk")]
    [InlineData("SideBySide", "SideBySide")]
    [InlineData("Text", "Text")]
    [InlineData("Off", "Off")]
    [InlineData("off", "Off")]
    [InlineData("text", "Text")]          // the stored value is normalized like the header does
    [InlineData("", "Auto")]
    [InlineData(null, "Auto")]
    [InlineData("Sideways", "Auto")]      // anything unknown reads as Auto
    public void TheCheckedChoiceIsWhatTheHeaderShows(string? stored, string expected)
    {
        ContextMenuEntry checkedEntry = Assert.Single(Model(stored).Sections[0], entry => entry.Checked);
        Assert.Equal(HeaderIoMenu.EntryId(expected), checkedEntry.Id);
    }

    [Fact]
    public void OffIsTheLastChoiceWithTheSettingsTextAndReportsTheOffValue()
    {
        List<string> chosen = [];
        ContextMenuEntry off = Model("Auto", chosen.Add).Sections[0][^1];
        Assert.Equal(HeaderIoMenu.EntryId("Off"), off.Id);
        Assert.Equal(ContextMenuEntryKind.Radio, off.Kind);
        Assert.Equal("Off, hide the display", off.Label);
        Assert.False(off.Checked);
        off.Invoke!();
        Assert.Equal(["Off"], chosen);
        // Selected, Off stays the one checked radio and reports nothing again.
        chosen.Clear();
        ContextMenuEntry selected = Model("Off", chosen.Add).Sections[0][^1];
        Assert.True(selected.Checked);
        selected.Invoke!();
        Assert.Empty(chosen);
        Texts.SetLanguage("de");
        Assert.Equal("Aus, Anzeige ausblenden", Model("Auto").Sections[0][^1].Label);
    }

    [Fact]
    public void ChoosingAValueReportsItAndTheValueAlreadySelectedReportsNothing()
    {
        List<string> chosen = [];
        ContextMenuModel model = Model("Network", chosen.Add);
        foreach (ContextMenuEntry entry in model.Sections[0]) entry.Invoke!();
        // Every value but the selected one, in the list's order.
        Assert.Equal(IoStatsDisplay.HeaderGraphChoices.Where(value => value != "Network"), chosen);
    }

    [Fact]
    public void EveryChoiceWritesAValueTheSettingAccepts()
    {
        foreach (string value in IoStatsDisplay.HeaderGraphChoices)
            Assert.Equal(value, IoStatsDisplay.NormalizeHeaderGraph(value));
        Config config = new() { StatsHeaderGraph = IoStatsDisplay.HeaderGraphText };
        Assert.Equal(IoStatsDisplay.HeaderGraphText, Assert.Single(Model(config.StatsHeaderGraph).Sections[0], entry => entry.Checked).Id[(HeaderIoMenu.Group.Length + 1)..]);
    }

    [Fact]
    public void TheStatisticsAndSettingsEntriesAreCatalogCommandsWithTheirOwnLabels()
    {
        int statistics = 0, settings = 0;
        ContextMenuModel model = Model("Auto", statistics: () => statistics++, settings: () => settings++);
        Assert.Equal(3, model.Sections.Count);
        ContextMenuEntry[] actions = model.Sections[2].ToArray();
        Assert.Equal(new[] { "navigation.status", "navigation.settings" }, actions.Select(entry => entry.CommandId));
        Assert.Equal(new[] { "Open statistics", "Settings: Statistics…" }, actions.Select(entry => entry.Label));
        Assert.All(actions, entry => Assert.True(CommandCatalog.TryGet(entry.CommandId!, out _)));
        actions[0].Invoke!();
        actions[1].Invoke!();
        actions[1].Invoke!();
        Assert.Equal((1, 2), (statistics, settings));
        Assert.Empty(model.OversizedSections);
    }

    [Theory]
    [InlineData("en", "Network only", "Open statistics")]
    [InlineData("de", "Nur Netz", "Statistik öffnen")]
    public void TheChoicesUseTheTextsOfTheSettingsList(string language, string network, string openStatistics)
    {
        Texts.SetLanguage(language);
        ContextMenuModel model = Model("Auto");
        Assert.Equal(network, model.Sections[0].Single(entry => entry.Id == HeaderIoMenu.EntryId("Network")).Label);
        Assert.Equal(openStatistics, model.Sections[2][0].Label);
        // Every label is a real text, not a missing key.
        Assert.All(model.Entries, entry => Assert.DoesNotContain("header.io.", entry.Label));
        Assert.All(model.Entries, entry => Assert.DoesNotContain("stats.headerGraph.", entry.Label));
    }

    [Fact]
    public void TheContextKeyCommandNamesTheHeaderDisplayAndStaysConflictFree()
    {
        Assert.Contains("header-io-monitor", CommandCatalog.Get("menu.context-open").ExecutionContexts);
        Assert.Contains("header-io-monitor", CommandCatalog.Get("menu.context-open").Contexts);
        // The default gestures are unchanged: Shift+F10 (and the Menu key) and nothing else.
        Assert.Equal("Shift+F10", CommandCatalog.Get("menu.context-open").Shortcut);
    }

    [Theory]
    [InlineData("history")]
    [InlineData("io")]
    [InlineData("theme")]
    public void FullscreenHeaderKeepsItsPositionWhileItsPopupHasFocus(string popup) =>
        WithWindow(async (window, session) =>
        {
            if (popup == "history")
            {
                Control historyTrigger = window.FindControl<Control>("ContinueReadingHistoryButton")!;
                await BooruTestSupport.WaitAsync(() => historyTrigger.IsEffectivelyVisible && historyTrigger.IsEffectivelyEnabled,
                    "the reading history trigger for the saved place");
            }

            Border strip = window.FindControl<Border>("MediaFocusHeaderStrip")!;
            Border frame = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
            TextBox content = window.FindControl<TextBox>("UrlInput")!;
            window.WindowState = WindowState.FullScreen;
            window.UpdateLayout();
            Assert.False(frame.IsVisible);

            window.MouseMove(strip.TranslatePoint(new Point(strip.Bounds.Width / 2, 3), window)!.Value);
            ContextGestures.Settle(window);
            Assert.True(frame.IsVisible);
            Control anchor = window.FindControl<Control>(popup switch
            {
                "history" => "ContinueReadingHistoryButton",
                "io" => "TransferSpeed",
                _ => "ThemeToggleButton"
            })!;
            Assert.True(anchor.IsEffectivelyVisible);
            Point anchorPosition = anchor.TranslatePoint(default, window)!.Value;
            Assert.True(anchor.Focus(NavigationMethod.Tab));
            Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ContextMenuHost? host = popup == "io" ? window.HeaderIoMenuHost : window.HeaderThemeMenuHost;
            ReadingHistoryFlyout history = window.ReadingHistoryList!;
            Control popupControl = popup == "history" ? history.Panel : Assert.IsType<ContextMenu>(host!.OpenMenu);
            Assert.True(popup == "history" ? history.IsOpen : host!.OpenMenu is not null);
            if (popup == "history") PopupContentAssertions.Rendered(history.Flyout.Popup, "Reading history");
            else PopupContentAssertions.Rendered(popupControl, popup);
            if (popup == "history")
                Assert.True(Assert.Single(history.Panel.PlaceButtons).Focus(NavigationMethod.Tab));
            else
                Assert.True(((ContextMenu)popupControl).Items.OfType<MenuItem>().First().Focus(NavigationMethod.Tab));
            TopLevel receiver = TopLevel.GetTopLevel(popupControl)!;
            Press(receiver, Key.Down, PhysicalKey.ArrowDown);
            window.MouseMove(new Point(120, 400));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await Task.Delay(session.Config.FullscreenHeaderHideDelayMs + 50, BooruComponentDispatcher.Cancellation);
            Assert.True(frame.IsVisible);
            Assert.Equal(anchorPosition, anchor.TranslatePoint(default, window)!.Value);

            Press(receiver, Key.Escape, PhysicalKey.Escape);
            await BooruTestSupport.WaitAsync(() => popup == "history" ? !history.IsOpen : host!.OpenMenu is null,
                "Escape to close the header popup");
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            Assert.True(content.Focus(NavigationMethod.Tab));
            window.MouseMove(new Point(140, 420));
            await BooruTestSupport.WaitAsync(() => !frame.IsVisible && strip.IsVisible, "the floating header to hide again");
        }, seedReadingHistory: popup == "history");

    [Fact]
    public void LinuxTrayOffersOneStatisticsTargetWithEitherSettingAndRestoresAHiddenWindow()
    {
        if (!OperatingSystem.IsLinux()) return;
        WithWindow(async (window, session) =>
        {
            var menu = new NativeMenu();
            InvokePrivate(window, "DisposeTrayStats");
            InvokePrivate(window, "AddTrayStatsItems", menu);
            InvokePrivate(window, "AddTrayNavigationItems", menu);
            NativeMenuItem[] statistics = menu.Items.OfType<NativeMenuItem>().Take(2).ToArray();
            Assert.Equal(2, statistics.Length);
            foreach (bool enabled in new[] { true, false, true })
            {
                session.Config.StatsTrayMenu = enabled;
                InvokePrivate(menu, "INativeMenuExporterEventsImplBridge.RaiseNeedsUpdate");
                NativeMenuItem entry = Assert.Single(statistics.Where(item => item.IsVisible));
                Assert.Same(statistics[enabled ? 0 : 1], entry);
                window.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
                window.Hide();
                Assert.False(window.IsVisible);
                InvokePrivate(entry, "INativeMenuItemExporterEventsImplBridge.RaiseClicked");
                await BooruTestSupport.WaitAsync(() => window.IsVisible && window.StatisticsSegmentShown,
                    "the tray statistics entry to restore the window and open Statistics");
            }
        });
    }

    private static void WithWindow(Func<MainWindow, DesktopSessionHost, Task> exercise, bool seedReadingHistory = false) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, Language = "en",
            WorkspaceMode = "Advanced", WindowWidth = 1440, WindowHeight = 850, RememberReadingPosition = true,
            StatsHeaderGraph = IoStatsDisplay.HeaderGraphText
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        if (seedReadingHistory)
        {
            await session.StartAsync();
            await session.RememberReadingPositionAsync(new LocalReadingPosition("offline", "a", "1", "10", 0, "10", "A remembered thread"),
                session.ReadingPositionGeneration);
        }
        await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        await exercise(window, session);
    });

    private static void Press(TopLevel top, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        top.KeyPress(key, modifiers, physicalKey, null);
        top.KeyRelease(key, modifiers, physicalKey, null);
    }

    private static void InvokePrivate(object target, string name, params object?[] args) =>
        target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(method => method.Name.EndsWith(name, StringComparison.Ordinal)).Invoke(target, args);
}
