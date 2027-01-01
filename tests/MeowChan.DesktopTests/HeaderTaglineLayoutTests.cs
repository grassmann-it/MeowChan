using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class HeaderTaglineLayoutTests
{
    private static readonly double[] WindowWidths = [760, 900, 1100, 1400, 1800];

    [Fact]
    public void ResizingAcrossTheFullTaglineThresholdKeepsBothHeaderGapsStable() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, Language = "en",
            HeaderTagline = TaglinePicker.ModeFixed, HeaderTaglineFixedId = "offline"
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session) { Height = 800, Classes = { MotionPolicy.OffClass } };
        window.Show();
        await window.StartupTimingRestoreTask;
        BooruReviewTestPlatform.Resize(window, 2200);
        Grid header = window.FindControl<Grid>("WorkspaceHeader")!;
        Panel host = window.FindControl<Panel>("WorkspaceTaglineHost")!;
        TextBlock subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
        Assert.Equal(HeaderTaglineStage.Full, window.TaglineStage);
        Assert.Equal(12, header.ColumnSpacing);
        double text = new HeaderTaglineMeasurer().Measure(subtitle.Text!, subtitle, window.RenderScaling).Width;
        double occupied = window.ClientSize.Width - host.Bounds.Width;
        using DockLayoutCycleProbe cycles = new();
        // Keep enough room for the line, borrow 8 DIP from each gap, then grow again.
        foreach (int surplus in new[] { 24, 16, -8, 16, 24 })
        {
            BooruReviewTestPlatform.Resize(window, occupied + text + surplus);
            cycles.AssertNoCycles($"Tagline with {surplus} DIP to spare at regular spacing");
            int gap = surplus < 0 ? 4 : 12;
            Assert.True(header.ColumnSpacing == gap,
                $"Expected {gap} DIP gaps for {text} DIP of text at {window.ClientSize.Width} DIP, "
                + $"got {header.ColumnSpacing} with a {host.Bounds.Width} DIP column ({window.TaglineStage}).");
            Assert.Equal(HeaderTaglineStage.Full, window.TaglineStage);
            Assert.True(host.Bounds.Width >= text + HeaderTaglineFit.Tolerance);
        }
    });

    [Fact]
    public void HidingTheHeaderTaglineSurvivesSavingAnOpenSettingsDraft() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, Language = "en",
            HeaderTagline = TaglinePicker.ModeDaily
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session) { Height = 800, Classes = { MotionPolicy.OffClass } };
        window.Show();
        await window.StartupTimingRestoreTask;
        BooruReviewTestPlatform.Resize(window, 1800);
        BooruResultActionsTests.Click(window.FindControl<Button>("SettingsNavigationButton")!);
        SettingsEditor editor = window.SettingsEditor;
        Assert.Equal(TaglinePicker.ModeDaily, editor.SelectedHeaderTagline?.Value);
        bool newShortcutHelp = !editor.ShowShortcutHelp;
        editor.ShowShortcutHelp = newShortcutHelp;

        TextBlock subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
        ContextGestures.MenuKey(subtitle);
        ContextMenu menu = Assert.IsType<ContextMenu>(subtitle.ContextMenu);
        Assert.Single(MenuProbe.Entries(menu), item => item.Id == "tagline.hide").Activate();
        await BooruTestSupport.WaitAsync(() => editor.SelectedHeaderTagline?.Value == TaglinePicker.ModeOff, "confirmed tagline setting");
        Assert.Equal(newShortcutHelp, editor.ShowShortcutHelp);

        bool saved = false;
        editor.Saved += (_, _) => saved = true;
        BooruResultActionsTests.Click(editor.FindControl<Button>("SaveSettingsButton")!);
        await BooruTestSupport.WaitAsync(() => saved && !editor.IsBusy, "settings saved");
        Config persisted = Config.LoadConfig(profile.Path);
        Assert.Equal(TaglinePicker.ModeOff, persisted.HeaderTagline);
        Assert.Equal(newShortcutHelp, persisted.ShowShortcutHelp);
    });

    [Fact]
    public void FailedReleaseTaglineWriteRetriesOnTheNextFlushWithoutAnotherSelection() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        const string previousVersion = "1.0.0";
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, Language = "en",
            HeaderTagline = TaglinePicker.ModeDaily, LastTaglineVersion = previousVersion
        }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(Exercise());

        async Task Exercise()
        {
            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Height = 600, Classes = { MotionPolicy.OffClass } };
            Panel host = window.FindControl<Panel>("WorkspaceTaglineHost")!;
            host.Width = 0;
            window.Show();
            await window.StartupTimingRestoreTask;
            BooruReviewTestPlatform.Resize(window, 1800);
            Assert.Equal(HeaderTaglineStage.None, window.TaglineStage);

            string settings = Path.Combine(profile.Path, "settings.json");
            string saved = settings + ".held";
            File.Move(settings, saved);
            Directory.CreateDirectory(settings);
            string? displayed;
            var subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
            try
            {
                host.ClearValue(Layoutable.WidthProperty);
                ContextGestures.Settle(window);
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
                while (session.PreferenceWriteCounts.Failed == 0) await Task.Delay(10, timeout.Token);
                Assert.Equal(previousVersion, session.Config.LastTaglineVersion);
                Assert.Empty(session.Config.HeaderTaglineHistory);
                displayed = subtitle.Text;
                Assert.NotEqual(HeaderTaglineStage.None, window.TaglineStage);
            }
            finally
            {
                Directory.Delete(settings);
                File.Move(saved, settings);
            }

            await window.FlushTaglineHistoryAsync();
            Config persisted = Config.LoadConfig(profile.Path);
            Version current = TaglineCatalog.ParseVersion(typeof(MainWindow).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion)!;
            Assert.Equal(current.ToString(3), persisted.LastTaglineVersion);
            Assert.NotEmpty(persisted.HeaderTaglineHistory);
            Assert.Equal(displayed, subtitle.Text);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheVisibleTaglineKeepsItsMenuOpenForBothKeysAndRestoresFocus(bool reattach) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, HeaderTagline = "PerStart" }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Height = 600, Classes = { MotionPolicy.OffClass } };
            window.Show();
            await window.StartupTimingRestoreTask;
            BooruReviewTestPlatform.Resize(window, 1800);
            TextBlock subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
            if (reattach)
            {
                ContextGestures.MenuKey(subtitle);
                ContextMenu oldMenu = Assert.IsType<ContextMenu>(subtitle.ContextMenu);
                Assert.True(oldMenu.IsOpen);
                Panel host = window.FindControl<Panel>("WorkspaceTaglineHost")!;
                host.Children.Remove(subtitle);
                ContextGestures.Settle(window);
                Assert.False(oldMenu.IsOpen);
                Assert.Null(subtitle.ContextMenu);
                host.Children.Add(subtitle);
                ContextGestures.Settle(window);
            }
            Assert.True(subtitle.Focus(NavigationMethod.Tab));
            foreach (Action<Control> open in new Action<Control>[] { ContextGestures.MenuKey, ContextGestures.ShiftF10 })
            {
                open(subtitle);
                ContextMenu menu = Assert.IsType<ContextMenu>(subtitle.ContextMenu);
                Assert.True(menu.IsOpen);
                Assert.Equal(new[] { "tagline.another", "tagline.hide", "tagline.settings" }, MenuProbe.Entries(menu).Select(item => item.Id));
                TopLevel popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(menu));
                popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                popup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                ContextGestures.Settle(window);
                Assert.False(menu.IsOpen);
                Assert.Same(subtitle, window.FocusManager?.GetFocusedElement());
            }
        }
    });

    [Theory]
    [InlineData("Off", true)]
    [InlineData("Daily", false)]
    [InlineData("Daily", true)]
    [InlineData("PerStart", false)]
    [InlineData("Interval", false)]
    [InlineData("Mixed", false)]
    public void TheMainWindowUsesTheSavedModeAndRotatesOnlyInTimedModes(string mode, bool updated) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            Version current = TaglineCatalog.ParseVersion(typeof(MainWindow).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion)!;
            Version seen = current;
            if (updated)
                seen = current == new Version(1, 1, 1) ? new Version(1, 1, 0) : new Version(1, 1, 1);
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, Language = "en",
                HeaderTagline = mode, HeaderTaglineIntervalMinutes = 17, LastTaglineVersion = seen.ToString(3)
            }.SaveConfig(profile.Path);
            BooruComponentDispatcher.Wait(Exercise());

            async Task Exercise()
            {
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                var clock = new ManualTaglineClock();
                await using MainWindow window = new(session) { TaglineClock = clock, Height = 600, Classes = { MotionPolicy.OffClass } };
                Panel host = window.FindControl<Panel>("WorkspaceTaglineHost")!;
                if (updated && mode != TaglinePicker.ModeOff) host.Width = 0;
                window.Show();
                await window.StartupTimingRestoreTask;
                BooruReviewTestPlatform.Resize(window, 1800);
                if (updated && mode != TaglinePicker.ModeOff)
                {
                    Assert.Equal(HeaderTaglineStage.None, window.TaglineStage);
                    Assert.Equal(seen.ToString(3), session.Config.LastTaglineVersion);
                    Assert.Empty(session.Config.HeaderTaglineHistory);
                    host.ClearValue(Layoutable.WidthProperty);
                }
                ContextGestures.Settle(window);
                await session.FlushPreferencesAsync();
                var subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
                var timer = (DispatcherTimer?)typeof(MainWindow).GetField("_taglineRotationTimer",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
                if (mode == TaglinePicker.ModeOff)
                {
                    Assert.Equal(HeaderTaglineStage.None, window.TaglineStage);
                    Assert.False(subtitle.IsVisible);
                    Assert.Null(timer);
                    Assert.Equal(seen.ToString(3), session.Config.LastTaglineVersion);
                    return;
                }

                IReadOnlyList<TaglineEntry> pool = TaglineCatalog.Available();
                DateOnly today = DateOnly.FromDateTime(DateTime.Now);
                Assert.True(subtitle.IsVisible);
                string quip = subtitle.Text![(subtitle.Text!.IndexOf("— ", StringComparison.Ordinal) + 2)..];
                if (mode == TaglinePicker.ModeDaily)
                {
                    TaglinePick expected = TaglinePicker.Pick(mode, "cats", pool, today, current, seen, atStart: true, new Random(3));
                    // TaglinePicker.ReleaseCandidates: quips "introduced after lastSeen … and not after current".
                    bool hasUnseenReleaseQuip = pool.Any(e => e.Category == TaglineCategory.Release && e.Since > seen && e.Since <= current);
                    Assert.Equal(hasUnseenReleaseQuip, expected.ReleaseHighlight);
                    Assert.Equal(expected.Entry!.Text, quip);
                    Assert.Equal((hasUnseenReleaseQuip ? current : seen).ToString(3), session.Config.LastTaglineVersion);
                    Assert.Equal(expected.Entry!.Id, TaglineHistory.Decode(session.Config.HeaderTaglineHistory).DailyId(today));
                }
                else Assert.Contains(pool, entry => entry.Text == quip);

                if (TaglinePicker.HasInterval(mode))
                {
                    Assert.NotNull(timer);
                    Assert.True(timer.IsEnabled);
                    Assert.Equal(TimeSpan.FromMinutes(17), timer.Interval);
                    string? initial = subtitle.Text;
                    // The real dispatcher timer delivers its tick without waiting seventeen minutes in the suite.
                    clock.Advance(TimeSpan.FromMinutes(17));
                    timer.Interval = TimeSpan.FromMilliseconds(25);
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
                    while (subtitle.Text == initial) await Task.Delay(10, timeout.Token);
                    Assert.Equal(17, session.Config.HeaderTaglineIntervalMinutes);
                    await window.DisposeAsync();
                    Assert.False(timer.IsEnabled);
                }
                else Assert.Null(timer);
            }
        });

    [Theory]
    [InlineData(TaglinePicker.ModeInterval, false)]
    [InlineData(TaglinePicker.ModeInterval, true)]
    [InlineData(TaglinePicker.ModeMixed, false)]
    [InlineData(TaglinePicker.ModeMixed, true)]
    [InlineData(TaglinePicker.ModePerReopen, false)]
    [InlineData(TaglinePicker.ModePerReopen, true)]
    [InlineData(TaglinePicker.ModePerStart, true)]
    public void OnlyAnEligibleWindowReturnChangesTheVisibleTaglineOnce(string mode, bool tray) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, Language = "en",
                HeaderTagline = mode, HeaderTaglineIntervalMinutes = 15, LastTaglineVersion = "999.0.0"
            }.SaveConfig(profile.Path);
            BooruComponentDispatcher.Wait(Exercise());

            async Task Exercise()
            {
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                var clock = new ManualTaglineClock();
                await using MainWindow window = new(session) { TaglineClock = clock, Height = 600, Classes = { MotionPolicy.OffClass } };
                window.Show();
                await window.StartupTimingRestoreTask;
                BooruReviewTestPlatform.Resize(window, 1800);
                ContextGestures.Settle(window);

                var subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
                Assert.NotEqual(HeaderTaglineStage.None, window.TaglineStage);
                string? original = subtitle.Text;

                window.WindowState = WindowState.Maximized;
                window.WindowState = WindowState.Normal;
                window.Show();
                window.Activate();
                ContextGestures.Settle(window);
                Assert.Equal(original, subtitle.Text);

                if (mode == TaglinePicker.ModeMixed)
                {
                    OpenAgainAfter(TimeSpan.FromSeconds(119));
                    Assert.Equal(original, subtitle.Text);
                    Assert.Equal(1, VisibleCount());
                    clock.Advance(TimeSpan.FromSeconds(1));
                    TickRotation();
                    Assert.Equal(original, subtitle.Text); // Two minutes alone do not rotate an open window.
                    OpenAgainAfter(TimeSpan.Zero);
                    Assert.NotEqual(original, subtitle.Text);
                    Assert.Equal(2, VisibleCount());
                    original = subtitle.Text;
                    OpenAgainAfter(TimeSpan.Zero);
                    Assert.Equal(original, subtitle.Text);
                    Assert.Equal(2, VisibleCount());
                }

                int beforeShortReturn = VisibleCount();
                OpenAgainAfter(TimeSpan.FromMinutes(2));
                bool shortReturnChanges = mode is TaglinePicker.ModePerReopen or TaglinePicker.ModeMixed;
                Assert.Equal(!shortReturnChanges, original == subtitle.Text);
                int shortReturnCount = beforeShortReturn + (shortReturnChanges ? 1 : 0);
                Assert.Equal(shortReturnCount, VisibleCount());

                string? beforeLongReturn = subtitle.Text;
                OpenAgainAfter(TimeSpan.FromHours(4));
                bool longReturnChanges = mode != TaglinePicker.ModePerStart;
                Assert.Equal(!longReturnChanges, beforeLongReturn == subtitle.Text);
                string? afterLongReturn = subtitle.Text;
                window.Show();
                window.Activate();
                window.WindowState = WindowState.Maximized;
                window.WindowState = WindowState.Normal;
                ContextGestures.Settle(window);
                Assert.Equal(afterLongReturn, subtitle.Text);
                Assert.Equal(shortReturnCount + (longReturnChanges ? 1 : 0), VisibleCount());

                int VisibleCount() => ((TaglineHistory)typeof(MainWindow).GetField("_taglineHistory",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Recent.Count;

                void TickRotation() => typeof(MainWindow).GetMethod("OnTaglineRotationTick", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [null, EventArgs.Empty]);

                void OpenAgainAfter(TimeSpan elapsed)
                {
                    window.WindowState = WindowState.Minimized;
                    if (tray)
                    {
                        window.Hide();
                        window.ShowInTaskbar = false;
                    }
                    ContextGestures.Settle(window);
                    string? hidden = subtitle.Text;
                    int hiddenCount = VisibleCount();
                    clock.Advance(elapsed);
                    TickRotation();
                    Assert.Equal(hidden, subtitle.Text);
                    Assert.Equal(hiddenCount, VisibleCount());
                    if (tray)
                    {
                        window.ShowInTaskbar = true;
                        window.Show();
                    }
                    window.WindowState = WindowState.Normal;
                    ContextGestures.Settle(window);
                }
            }
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MixedTaglineResumesAtItsOriginalDeadlineAfterTheTitleReturns(bool detach, bool overdue) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, Language = "en",
            HeaderTagline = TaglinePicker.ModeMixed, HeaderTaglineIntervalMinutes = 15, LastTaglineVersion = "999.0.0"
        }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(Exercise());

        async Task Exercise()
        {
            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            var clock = new ManualTaglineClock();
            await using MainWindow window = new(session) { TaglineClock = clock, Height = 600, Classes = { MotionPolicy.OffClass } };
            window.Show();
            await window.StartupTimingRestoreTask;
            BooruReviewTestPlatform.Resize(window, 1800);
            ContextGestures.Settle(window);

            Panel host = window.FindControl<Panel>("WorkspaceTaglineHost")!;
            Border frame = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
            TextBlock subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
            var historyField = typeof(MainWindow).GetField("_taglineHistory", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var timerField = typeof(MainWindow).GetField("_taglineRotationTimer", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var rotationTick = typeof(MainWindow).GetMethod("OnTaglineRotationTick", BindingFlags.Instance | BindingFlags.NonPublic)!;
            TaglineHistory History() => (TaglineHistory)historyField.GetValue(window)!;
            DispatcherTimer? Timer() => (DispatcherTimer?)timerField.GetValue(window);
            void Tick() => rotationTick.Invoke(window, [null, EventArgs.Empty]);

            Assert.True(subtitle.IsEffectivelyVisible);
            string original = Assert.IsType<string>(subtitle.Text);
            string initialId = Assert.Single(History().Recent);
            AssertArmedFor(TimeSpan.FromMinutes(15));

            clock.Advance(TimeSpan.FromMinutes(5));
            if (detach) host.Children.Remove(subtitle);
            else frame.IsVisible = false;
            ContextGestures.Settle(window);
            Assert.Equal(!detach, subtitle.IsAttachedToVisualTree());
            if (!detach) Assert.False(subtitle.IsEffectivelyVisible);
            Assert.False(Timer()?.IsEnabled ?? false);
            // In the overdue case pass two deadlines while hidden, including a stale dispatcher tick.
            clock.Advance(TimeSpan.FromMinutes(overdue ? 31 : 4));
            Tick();
            ContextGestures.Settle(window);
            Assert.Equal(original, subtitle.Text);
            Assert.Equal(initialId, Assert.Single(History().Recent));
            Assert.False(Timer()?.IsEnabled ?? false);

            if (detach) host.Children.Add(subtitle);
            else frame.IsVisible = true;
            ContextGestures.Settle(window);
            Assert.True(subtitle.IsEffectivelyVisible);
            if (!overdue)
            {
                Assert.Equal(original, subtitle.Text);
                Assert.Equal(initialId, Assert.Single(History().Recent));
                AssertArmedFor(TimeSpan.FromMinutes(6));

                clock.Advance(TimeSpan.FromMinutes(6) - TimeSpan.FromSeconds(1));
                Tick();
                Assert.Equal(initialId, Assert.Single(History().Recent));
                AssertArmedFor(TimeSpan.FromSeconds(1));
                clock.Advance(TimeSpan.FromSeconds(1));
                Tick();
                ContextGestures.Settle(window);
            }

            string next = Assert.IsType<string>(subtitle.Text);
            Assert.NotEqual(original, next);
            Assert.Equal(2, History().Recent.Count);
            Assert.Contains(initialId, History().Recent);
            AssertArmedFor(TimeSpan.FromMinutes(15));

            // Refit through a hidden layout and exercise the deactivate/activate route used by Alt+Tab.
            clock.Advance(TimeSpan.FromMinutes(3));
            host.Width = 0;
            ContextGestures.Settle(window);
            Assert.Equal(HeaderTaglineStage.None, window.TaglineStage);
            Assert.False(Timer()?.IsEnabled ?? false);
            host.ClearValue(Layoutable.WidthProperty);
            ContextGestures.Settle(window);
            Window other = new();
            try
            {
                other.Show();
                other.Activate();
                window.Activate();
                ContextGestures.Settle(window);
            }
            finally { other.Close(); }
            Assert.True(subtitle.IsEffectivelyVisible);
            Assert.Equal(next, subtitle.Text);
            Assert.Equal(2, History().Recent.Count);
            AssertArmedFor(TimeSpan.FromMinutes(12));

            void AssertArmedFor(TimeSpan remaining)
            {
                DispatcherTimer timer = Assert.IsType<DispatcherTimer>(Timer());
                Assert.True(timer.IsEnabled);
                Assert.Equal(remaining, timer.Interval);
            }
        }
    });

    private sealed class ManualTaglineClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        internal void Advance(TimeSpan elapsed) => _timestamp += elapsed.Ticks;
    }

    [Theory]
    [InlineData(TaglinePicker.ModePerStart)]
    [InlineData(TaglinePicker.ModeDaily)]
    public void RotationAcrossWindowRestartsUsesTheVisibleHistoryAndKeepsTheDailyChoice(string mode) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            string current = TaglineCatalog.NormalizeVersion(typeof(MainWindow).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, Language = "en",
                HeaderTagline = mode, LastTaglineVersion = current
            }.SaveConfig(profile.Path);
            BooruComponentDispatcher.Wait(Exercise());

            async Task Exercise()
            {
                var first = await Visit(manual: true);
                TaglineHistory saved = TaglineHistory.Decode(Config.LoadConfig(profile.Path).HeaderTaglineHistory);
                Assert.Equal(2, saved.Recent.Count);
                var restarted = await Visit(manual: false);
                if (mode == TaglinePicker.ModeDaily) Assert.Equal(first.Initial, restarted.Initial);
                else
                {
                    Assert.NotEqual(first.Initial, restarted.Initial);
                    Assert.NotEqual(first.Following, restarted.Initial);
                }
            }

            async Task<(string? Initial, string? Following)> Visit(bool manual)
            {
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                await using MainWindow window = new(session) { Height = 600, Classes = { MotionPolicy.OffClass } };
                window.Show();
                await window.StartupTimingRestoreTask;
                BooruReviewTestPlatform.Resize(window, 1800);
                ContextGestures.Settle(window);
                TextBlock subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
                Assert.True(subtitle.IsVisible);
                string? initial = subtitle.Text;
                if (manual)
                {
                    ContextGestures.MenuKey(subtitle);
                    MenuItem entry = Assert.Single(subtitle.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, "tagline.another"));
                    entry.Command!.Execute(entry.CommandParameter);
                    subtitle.ContextMenu?.Close();
                    ContextGestures.Settle(window);
                    Assert.NotEqual(initial, subtitle.Text);
                }
                return (initial, subtitle.Text);
            }
        });

    [Theory]
    [InlineData("booru", "booru", true, false)]
    [InlineData("removed-quip", "cats", true, false)]
    [InlineData("sortedquips", "cats", true, false)]
    [InlineData("fetchthem", "cats", true, false)]
    [InlineData("booru", "booru", false, false)]
    [InlineData("removed-quip", "cats", false, false)]
    [InlineData("booru", "booru", true, true)]
    [InlineData("removed-quip", "cats", true, true)]
    public void HostedFixedPickerKeepsTheProfileChoiceAndSavesTheNewQuip(string storedId, string effectiveId, bool overlayPopups, bool pendingEmptySearch) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups);
            TransientPopupPolicy.Install();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, Language = "en",
                HeaderTagline = TaglinePicker.ModeFixed, HeaderTaglineFixedId = storedId
            }.SaveConfig(profile.Path);
            BooruComponentDispatcher.Wait(Exercise());

            async Task Exercise()
            {
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                await using MainWindow window = new(session) { Height = 800, Classes = { MotionPolicy.OffClass } };
                window.Show();
                BooruReviewTestPlatform.Resize(window, 1400);
                window.SetRenderScaling(1.5);
                var subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
                Assert.EndsWith(Texts.T(BuiltInTaglineProvider.KeyFor(effectiveId)), subtitle.Text);
                await window.StartupTimingRestoreTask;
                Settle();
                BooruResultActionsTests.Click(window.FindControl<Button>("SettingsNavigationButton")!);
                Assert.True(window.SettingsPageVisible);
                SettingsEditor editor = window.SettingsEditor;
                // Getting the editor can replace the startup placeholder. Arrange its
                // template before looking for the search box in the visual tree.
                Settle();
                Assert.Same(window, TopLevel.GetTopLevel(editor));
                SearchBox search = Assert.Single(editor.GetVisualDescendants().OfType<SearchBox>(),
                    field => AutomationProperties.GetAutomationId(field) == "SettingsSearchBox");
                if (pendingEmptySearch)
                {
                    search.Text = "tagline";
                    search.Text = string.Empty;
                    Assert.True(search.IsQueryPending);
                }
                Assert.True(editor.RevealSetting(nameof(Config.HeaderTaglineFixedId)));
                Settle();
                ComboBox picker = Assert.Single(editor.GetVisualDescendants().OfType<ComboBox>(),
                    input => AutomationProperties.GetAutomationId(input) == "HeaderTaglineFixedIdInput");
                Assert.Equal(effectiveId, Assert.IsType<SettingsChoice>(picker.SelectedItem).Value);
                Assert.True(picker.Focus());
                Assert.Same(picker, window.FocusManager?.GetFocusedElement());
                window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
                if (pendingEmptySearch) search.FlushQuery();
                Settle();
                Assert.True(picker.IsDropDownOpen, $"F4: focus={window.FocusManager?.GetFocusedElement()}, visible={picker.IsEffectivelyVisible}, active={window.IsActive}");
                AssertGroups("en");
                Assert.True(picker.IsDropDownOpen, "Revealing option groups closed the picker.");

                try
                {
                    Texts.SetLanguage("de");
                    Settle();
                    Assert.True(picker.IsDropDownOpen, $"Language refresh: focus={window.FocusManager?.GetFocusedElement()}, visible={picker.IsEffectivelyVisible}, active={window.IsActive}");
                    AssertGroups("de");
                    Assert.Equal(effectiveId, Assert.IsType<SettingsChoice>(picker.SelectedItem).Value);
                    Assert.EndsWith(Texts.T(BuiltInTaglineProvider.KeyFor(effectiveId)), subtitle.Text);
                    Texts.SetLanguage("en");
                    Settle();

                    Assert.True(picker.IsDropDownOpen, "Switching back to English closed the picker.");
                    Assert.Equal(effectiveId, Assert.IsType<SettingsChoice>(picker.SelectedItem).Value);
                    Assert.EndsWith(Texts.T(BuiltInTaglineProvider.KeyFor(effectiveId)), subtitle.Text);
                    // Tom's final selection, B1: replace fetchthem with "gotta archive 'em all".
                    ComboBoxItem archive = RevealChoice(editor.HeaderTaglineFixedChoices.Single(choice => choice.Value == "archiveemall"));
                    Assert.True(picker.IsDropDownOpen, "Revealing the new quip closed the picker.");
                    Assert.Contains(archive.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "gotta archive 'em all");
                    BooruResultActionsTests.Click(archive);
                    Assert.False(picker.IsDropDownOpen);
                    Assert.Equal("archiveemall", Assert.IsType<SettingsChoice>(picker.SelectedItem).Value);
                    BooruResultActionsTests.Click(editor.FindControl<Button>("SaveSettingsButton")!);
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
                    while (editor.IsBusy) await Task.Delay(10, timeout.Token);
                    Assert.False(editor.HasError, editor.ErrorMessage);
                    Assert.Equal("archiveemall", Config.LoadConfig(profile.Path).HeaderTaglineFixedId);
                    Assert.EndsWith("gotta archive 'em all", subtitle.Text);
                }
                finally { Texts.SetLanguage("en"); }

                void Settle()
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                }

                void AssertGroups(string language)
                {
                    Assert.Equal(language, Texts.Language);
                    Assert.Equal(editor.HeaderTaglineFixedLabel, AutomationProperties.GetName(picker));
                    var groups = TaglineCatalog.Available().ToDictionary(entry => entry.Id, entry => entry.Category);
                    Assert.Equal(groups.Count, editor.HeaderTaglineFixedChoices.Count);
                    Assert.Equal(groups.Count, editor.HeaderTaglineFixedChoices.Select(choice => choice.Value).Distinct().Count());
                    Assert.Equal(Enum.GetValues<TaglineCategory>(), editor.HeaderTaglineFixedChoices.Select(choice => groups[choice.Value]).Distinct());
                    foreach (TaglineCategory category in Enum.GetValues<TaglineCategory>())
                    {
                        SettingsChoice choice = editor.HeaderTaglineFixedChoices.First(item => groups[item.Value] == category);
                        var item = RevealChoice(choice);
                        string label = Texts.T("settings.headerTagline.category." + category.ToString().ToLowerInvariant());
                        var header = Assert.Single(item.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == label);
                        var quip = Assert.Single(item.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == choice.Label);
                        Assert.True(header.Bounds.Height > 0 && quip.Bounds.Height > 0);
                        var origin = header.TranslatePoint(default, item)!.Value;
                        var quipOrigin = quip.TranslatePoint(default, item)!.Value;
                        Assert.True(origin.Y + header.Bounds.Height <= quipOrigin.Y + 1);
                        Assert.InRange(quipOrigin.Y + quip.Bounds.Height, 0, item.Bounds.Height + 1);
                    }
                }

                ComboBoxItem RevealChoice(SettingsChoice choice)
                {
                    picker.ScrollIntoView(choice);
                    Settle();
                    var item = Assert.IsType<ComboBoxItem>(picker.ContainerFromItem(choice));
                    item.BringIntoView();
                    Settle();
                    return item;
                }
            }
        });

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void EveryLocalizedTaglineFitsTheActualHeaderAtSeveralWindowWidths(double scale) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        AvaloniaLocator.CurrentMutable.Bind<FontManagerOptions>().ToConstant(ReaderFonts.ManagerOptions());
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1,
            HeaderTagline = TaglinePicker.ModeFixed, HeaderTaglineFixedId = "offline"
        }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(Exercise());

        async Task Exercise()
        {
            await using DesktopSessionHost session = new(profile.Path, Array.Empty<MeowChan.Interfaces.IImageBoard>(),
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Height = 600, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.SetRenderScaling(scale);
            await window.StartupTimingRestoreTask;
            Assert.Equal(scale, window.RenderScaling);
            Panel host = window.FindControl<Panel>("WorkspaceTaglineHost")!;
            TextBlock subtitle = window.FindControl<TextBlock>("WorkspaceSubtitle")!;
            Assert.Equal(FontStyle.Normal, subtitle.FontStyle);
            Assert.True(host.ClipToBounds);

            // Drive the same preference handler the Settings page uses, with the real header and star column.
            Action apply = typeof(MainWindow).GetMethod("ApplyHeaderTaglineSetting", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Action>(window);
            IReadOnlyList<string> ids = BuiltInTaglineProvider.Ids;
            string[] languages = ["en", "de", .. Texts.BundledPackCodes()];
            Assert.Equal(12, languages.Length);
            HeaderTaglineMeasurer measurer = new();
            try
            {
                foreach (string language in languages)
                {
                    ReaderFonts.Apply(Application.Current!, language);
                    Texts.SetLanguage(language);
                    Assert.Equal(language, Texts.Language);
                    string lead = Assert.IsType<string>(Texts.Own("shell.tagline.lead"));
                    foreach (double width in WindowWidths)
                    {
                        BooruReviewTestPlatform.Resize(window, width);
                        // Rendering the first visible tagline can start a history write.
                        // Its completion copies the saved config over our in-memory fixed ID.
                        await session.FlushPreferencesAsync();
                        Assert.InRange(window.Bounds.Width, width - 1 / scale, width + 1 / scale);
                        foreach (string id in ids)
                        {
                            string key = BuiltInTaglineProvider.KeyFor(id);
                            var entry = Assert.IsType<string>(Texts.Own(key));
                            session.Config.HeaderTaglineFixedId = id;
                            apply();
                            Assert.Equal(id, session.Config.HeaderTaglineFixedId);
                            window.UpdateLayout();
                            string context = $"{language}/{key} at {width} DIP, {scale}×";
                            double fullWidth = measurer.Measure(lead + " — " + entry, subtitle, scale).Width;
                            double quipWidth = measurer.Measure("— " + entry, subtitle, scale).Width;
                            double usableWidth = host.Bounds.Width - Math.Max(HeaderTaglineFit.Tolerance, 1 / scale);
                            Assert.True(fullWidth > 0 && quipWidth > 0, $"{context}: missing glyph measurements");
                            HeaderTaglineStage expected = fullWidth <= usableWidth ? HeaderTaglineStage.Full
                                : quipWidth <= usableWidth ? HeaderTaglineStage.Quip : HeaderTaglineStage.None;
                            Assert.True(window.TaglineStage == expected,
                                $"{context}: expected {expected}, got {window.TaglineStage}; full {fullWidth}, quip {quipWidth}, usable {usableWidth} DIP");
                            CheckVisibleForm(window, host, subtitle, lead, entry, context);
                        }
                    }
                }

                ReaderFonts.Apply(Application.Current!, "en");
                Texts.SetLanguage("en");
                session.Config.HeaderTaglineFixedId = "offline";
                apply();
                window.UpdateLayout();
                string offline = Texts.T("shell.tagline.quip.offline"), englishLead = Texts.T("shell.tagline.lead");
                Assert.Equal(HeaderTaglineStage.Full, window.TaglineStage);

                // A column as wide as the untrimmed advance still lacks room for the reserve.
                host.MaxWidth = subtitle.TextLayout.WidthIncludingTrailingWhitespace;
                window.UpdateLayout();
                Assert.Equal(HeaderTaglineStage.Quip, window.TaglineStage);
                CheckVisibleForm(window, host, subtitle, englishLead, offline, $"offline as a quip, {scale}×");

                host.MaxWidth = subtitle.TextLayout.WidthIncludingTrailingWhitespace;
                window.UpdateLayout();
                Assert.Equal(HeaderTaglineStage.None, window.TaglineStage);
                CheckVisibleForm(window, host, subtitle, englishLead, offline, $"offline hidden, {scale}×");

                host.MaxWidth = double.PositiveInfinity;
                window.UpdateLayout();
                Assert.Equal(HeaderTaglineStage.Full, window.TaglineStage);
                CheckVisibleForm(window, host, subtitle, englishLead, offline, $"offline restored in full, {scale}×");
            }
            finally
            {
                ReaderFonts.Apply(Application.Current!, "en");
                Texts.SetLanguage("en");
            }
        }
    });

    private static void CheckVisibleForm(MainWindow window, Panel host, TextBlock subtitle, string lead, string quip, string context)
    {
        context += $"; {window.ActualThemeVariant}, {subtitle.Name} {subtitle.Bounds} (clip {subtitle.ClipToBounds}), host {host.Bounds} (clip {host.ClipToBounds})";
        if (window.TaglineStage == HeaderTaglineStage.None)
        {
            Assert.False(subtitle.IsVisible, context);
            Assert.Null(ToolTip.GetTip(subtitle));
            return;
        }

        string shortText = "— " + quip, fullText = lead + " " + shortText;
        string expected = window.TaglineStage == HeaderTaglineStage.Full ? fullText : shortText;
        Assert.True(subtitle.IsVisible && subtitle.Text == expected, $"{context}: stage {window.TaglineStage}, text '{subtitle.Text}'");
        Assert.True(AutomationProperties.GetName(subtitle) == expected, $"{context}: expected accessible name '{expected}', got '{AutomationProperties.GetName(subtitle)}'");
        Assert.Equal(window.TaglineStage == HeaderTaglineStage.Quip ? fullText : null, ToolTip.GetTip(subtitle));
        TextLine line = Assert.Single(subtitle.TextLayout.TextLines);
        Assert.False(line.HasCollapsed, context);

        // Inspect the shaped glyphs the TextBlock actually draws, including runs in the fallback fonts.
        Thickness padding = subtitle.UseLayoutRounding ? LayoutHelper.RoundLayoutThickness(subtitle.Padding, window.RenderScaling) : subtitle.Padding;
        double x = padding.Left + line.Start;
        int shapedLength = 0;
        foreach (ShapedTextRun run in line.TextRuns.OfType<ShapedTextRun>())
        {
            Rect ink = run.GlyphRun.InkBounds.Translate(new Vector(x, padding.Top + line.Baseline - run.Baseline));
            Point inHost = subtitle.TranslatePoint(ink.Position, host)!.Value;
            Rect inColumn = new(inHost, ink.Size);
            Assert.True(new Rect(host.Bounds.Size).Contains(inColumn), $"{context}: ink {inColumn}, column {host.Bounds.Size}");
            Assert.True(!subtitle.ClipToBounds || new Rect(subtitle.Bounds.Size).Contains(ink),
                $"{context}: ink {ink}, TextBlock clip {subtitle.Bounds.Size}");
            x += run.Size.Width;
            shapedLength += run.Length;
        }
        Assert.True(shapedLength == expected.Length, $"{context}: shaped {shapedLength} of {expected.Length} characters");
    }
}
