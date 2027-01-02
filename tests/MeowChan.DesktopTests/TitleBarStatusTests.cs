using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Theming;
using MeowChan.DesktopTests.Support;
using MeowChan.Persistence;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class TitleBarStatusTests : IDisposable
{
    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Theory]
    [InlineData(2, 100)]
    [InlineData(1.5, 125)]
    public void RowGraphsAndCountersAlignAndStayFixedAsCountsChange(double scale, int textPercent) =>
        DownloadWindowFixture.Run(async fixture =>
        {
            MainWindow window = fixture.Window;
            window.SetRenderScaling(scale);
            Assert.Equal(scale, window.RenderScaling);
            BooruReviewTestPlatform.Resize(window, 1920);
            var downloadCount = fixture.Find<TitleBarCount>("TitleBarDownloadCount");
            var problemCount = fixture.Find<TitleBarCount>("TitleBarProblemCount");
            await BooruTestSupport.WaitAsync(() => downloadCount.Text == "0" && problemCount.Text == "0", "ready title bar counts");

            var monitor = fixture.Find<StackPanel>("TitleBarMonitor");
            monitor.Background = Brushes.Black;
            var network = fixture.Find<IoGraph>("TransferSpeedGraph");
            var disk = fixture.Find<IoGraph>("TransferDiskGraph");
            var download = fixture.Find<TextBlock>("TransferSpeedLabel");
            var read = fixture.Find<TextBlock>("TransferDiskReadLabel");
            var downWord = fixture.Find<TextBlock>("TransferDownMark");
            var readWord = fixture.Find<TextBlock>("TransferReadMark");
            var downloadIcon = fixture.Find<ContentControl>("TitleBarDownloadIcon");
            var problemIcon = fixture.Find<ContentControl>("TitleBarProblemIcon");

            using var downCap = SetCapital(download);
            using var readCap = SetCapital(read);
            using var downWordCap = SetCapital(downWord);
            using var readWordCap = SetCapital(readWord);
            using var upRate = fixture.Find<TextBlock>("TransferUploadLabel").SetValue(TextBlock.TextProperty, "0 B/s", BindingPriority.Animation);
            using var writeRate = fixture.Find<TextBlock>("TransferDiskLabel").SetValue(TextBlock.TextProperty, "0 B/s", BindingPriority.Animation);
            // Both rate grids reserve columns from the displayed words. Measure the fixture's H labels
            // now so a later live sample cannot replace the original word widths during the comparison.
            fixture.CallWindow("ApplyHeaderMonitorVisibility");
            downloadIcon.Foreground = problemIcon.Foreground = Brushes.White;
            downloadCount.Foreground = problemCount.Foreground = Brushes.White;
            foreach (IoGraph graph in new[] { network, disk })
            {
                graph.Stroke = Brushes.White;
                graph.SetSeries(IoSeries.Empty);
            }

            Control[] subjects = [network, disk, download, read, downWord, readWord, downloadIcon, problemIcon, downloadCount, problemCount];
            foreach (Control subject in subjects) Assert.True(subject.IsEffectivelyVisible, subject.Name);
            using WriteableBitmap frame = Frame();
            foreach (Control subject in subjects) subject.Opacity = 0;
            using WriteableBitmap background = Frame();

            Rect downCapital = Ink(download).Bounds, readCapital = Ink(read).Bounds;
            AssertNear(downCapital.Bottom, Ink(downWord).Bounds.Bottom, "Down word baseline");
            AssertNear(readCapital.Bottom, Ink(readWord).Bounds.Bottom, "Read word baseline");
            AssertNear(downCapital.Bottom, Ink(network).Centroid.Y, "Network graph zero line");
            AssertNear(readCapital.Bottom, Ink(disk).Centroid.Y, "Disk graph zero line");
            double blockCenter = (downCapital.Center.Y + readCapital.Center.Y) / 2;
            foreach (ContentControl icon in new[] { downloadIcon, problemIcon })
            {
                Rect slot = Bounds(icon);
                Assert.Equal(slot.Width, slot.Height);
                IconInkProbe.Ink ink = Ink(icon);
                AssertNear(blockCenter, ink.Centroid.Y,
                    $"{icon.Name}, {scale:P0} DPI, {textPercent}% text, slot {slot}, ink {ink.Bounds}, rate face {download.FontFamily}",
                    scale == 1.5 ? 0.75 : 0.5);
            }
            AssertNear(blockCenter, Ink(downloadCount).Bounds.Center.Y, downloadCount.Name!);
            AssertNear(blockCenter, Ink(problemCount).Bounds.Center.Y, problemCount.Name!);

            // A sample on the maximum uses the same range as the zero line measured above.
            IoSeries peak = new(2, 2, [0, 65536], [0, 0], [0, 0], [0, 65536], [0, 0]);
            foreach ((IoGraph graph, Rect capital) in new[] { (network, downCapital), (disk, readCapital) })
            {
                graph.SetSeries(peak);
                var (points, _) = graph.Layout(graph.Bounds.Size);
                // The projected point uses layout coordinates. The glyph's ink edge is snapped to device pixels.
                AssertNear(capital.Top, Bounds(graph).Top + points[^1].Y, graph.Name + " cap height",
                    Math.Max(0.5, 1 / scale) + 1e-6);
                AssertNear(capital.Bottom, Bounds(graph).Top + points[0].Y, graph.Name + " sample at zero");
            }

            Assert.True(window.TryFindResource(DesignTokenKeys.LayoutSpaceIconText, out object? spacing));
            double iconTextGap = Assert.IsType<double>(spacing);
            var counters = new[] { (Count: downloadCount, Icon: downloadIcon), (Count: problemCount, Icon: problemIcon) }
                .Select(pair => (pair.Count, pair.Icon, Slot: Bounds(pair.Count),
                    CountInk: Ink(pair.Count).Bounds, IconInk: Ink(pair.Icon).Bounds))
                .ToArray();
            Rect networkSlot = Bounds(network), diskSlot = Bounds(disk);
            Assert.True(Bounds(fixture.Find<StackPanel>("TitleBarStatus")).Right <= networkSlot.Left);
            AssertCounterPixels(frame);
            foreach (var counter in counters) counter.Count.Opacity = counter.Icon.Opacity = 1;
            foreach (int value in new[] { 9, 99, 999 })
            {
                downloadCount.SetCount(value);
                problemCount.SetCount(value);
                using WriteableBitmap updated = Frame();
                AssertCounterPixels(updated);
            }

            void AssertCounterPixels(WriteableBitmap rendered)
            {
                Assert.Equal(networkSlot, Bounds(network));
                Assert.Equal(diskSlot, Bounds(disk));
                foreach (var counter in counters)
                {
                    Rect countSlot = Bounds(counter.Count), iconSlot = Bounds(counter.Icon);
                    Assert.Equal(counter.Slot, countSlot);
                    Assert.Equal(iconTextGap, iconSlot.Left - countSlot.Right, 6);
                    Rect countInk = IconInkProbe.Measure(rendered, countSlot, scale, background).Bounds;
                    Rect iconInk = IconInkProbe.Measure(rendered, iconSlot, scale, background).Bounds;
                    Assert.Equal(counter.IconInk, iconInk);
                    Assert.InRange(Math.Abs(countInk.Right - counter.CountInk.Right), 0, 2 / scale);
                    // Glyph bearings and antialiasing add a small inset to the spacing between slots.
                    Assert.InRange(iconInk.Left - countInk.Right, iconTextGap - 1 / scale, iconTextGap + 4);
                    if (counter.Count.Text.Length > 1) Assert.True(countInk.Left < counter.CountInk.Left);
                }
            }

            IDisposable? SetCapital(TextBlock label)
            {
                label.Foreground = Brushes.White;
                // H has flat edges and no descender. Keep the fixture's rate sampling live.
                return label.SetValue(TextBlock.TextProperty, "H", BindingPriority.Animation);
            }

            WriteableBitmap Frame()
            {
                ContextGestures.Settle(window);
                ContextGestures.CommitRender(window);
                return Assert.IsType<WriteableBitmap>(window.CaptureRenderedFrame());
            }

            Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
            IconInkProbe.Ink Ink(Control control) => IconInkProbe.Measure(frame, Bounds(control), scale, background);
        }, seed: path =>
        {
            Config config = Config.LoadConfig(path);
            config.StatsHeaderGraph = IoStatsDisplay.HeaderGraphNetworkAndDisk;
            config.UiTextPercent = textPercent;
            config.SaveConfig(path);
            return Task.CompletedTask;
        });

    private static void AssertNear(double expected, double actual, string subject, double tolerance = 0.5) =>
        Assert.True(Math.Abs(actual - expected) <= tolerance,
            $"{subject}: expected {expected:F2} DIP, measured {actual:F2} DIP");

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void TitleBarStatusKeepsItsWidthAndRoutesClicks(string language)
    {
        FakeTimeProvider clock = new();
        DownloadWindowFixture.Run(async fixture =>
        {
            MainWindow window = fixture.Window;
            Config config = window.SessionHost.Config;
            await window.SessionHost.SaveViewPreferencesAsync(snapshot => snapshot.StatsHeaderGraph = IoStatsDisplay.HeaderGraphText);
            window.ApplyFooterDisplayPreferences();
            BooruReviewTestPlatform.Resize(window, 1920);
            fixture.Layout();
            StackPanel status = fixture.Find<StackPanel>("TitleBarStatus");
            Grid header = fixture.Find<Grid>("WorkspaceHeader");
            Button rates = fixture.Find<Button>("TransferSpeed");
            Button active = fixture.Find<Button>("TitleBarActiveDownloads");
            TitleBarCount activeCount = fixture.Find<TitleBarCount>("TitleBarDownloadCount");
            TitleBarCount problemCount = fixture.Find<TitleBarCount>("TitleBarProblemCount");
            StackPanel monitor = fixture.Find<StackPanel>("TitleBarMonitor");
            Button progress = fixture.Find<Button>("TitleBarStorageProgress");
            Button problems = fixture.Find<Button>("TitleBarProblems");
            Grid footer = fixture.Find<Grid>("WorkspaceBandGrid");
            Assert.True(config.ShowTitleBarStatus);
            Assert.True(rates.IsEffectivelyVisible);
            await BooruTestSupport.WaitAsync(() => activeCount.Text == "0" && problemCount.Text == "0", "ready title bar counts");
            fixture.Layout();
            Assert.True(status.IsEffectivelyVisible && active.IsEffectivelyVisible && problems.IsEffectivelyVisible);
            Assert.Equal("download", MenuIcons.KeyOf(Assert.IsAssignableFrom<Control>(fixture.Find<ContentControl>("TitleBarDownloadIcon").Content)));
            Assert.Equal("x-circle", MenuIcons.KeyOf(Assert.IsAssignableFrom<Control>(fixture.Find<ContentControl>("TitleBarProblemIcon").Content)));
            StackPanel activeBadge = Assert.IsType<StackPanel>(active.Content);
            StackPanel problemBadge = Assert.IsType<StackPanel>(problems.Content);
            Assert.Equal(1, activeBadge.Opacity);
            Assert.Equal(1, problemBadge.Opacity);
            Assert.Contains("titlebar-badge-idle", activeBadge.Classes);
            Assert.Contains("titlebar-badge-idle", problemBadge.Classes);
            Assert.True(window.TryFindResource("Workspace.SubtleText", window.ActualThemeVariant, out object? subtleResource));
            Color subtle = Assert.IsAssignableFrom<ISolidColorBrush>(subtleResource).Color;
            Assert.Equal(subtle, Assert.IsAssignableFrom<ISolidColorBrush>(TextElement.GetForeground(activeBadge)).Color);
            Assert.Equal(subtle, Assert.IsAssignableFrom<ISolidColorBrush>(TextElement.GetForeground(problemBadge)).Color);
            Assert.Equal(subtle, Assert.IsAssignableFrom<ISolidColorBrush>(activeCount.Foreground).Color);
            Assert.Equal(subtle, Assert.IsAssignableFrom<ISolidColorBrush>(problemCount.Foreground).Color);
            Assert.True(BoundsIn(status, header).Right <= BoundsIn(rates, header).Left);
            Rect initialActive = BoundsIn(active, header), initialProblems = BoundsIn(problems, header), initialRates = BoundsIn(rates, header);
            foreach (int count in new[] { 1, 9, 99, 999, 1000, 0 })
            {
                activeCount.SetCount(count);
                problemCount.SetCount(count);
                Assert.Equal(count > 999 ? "999+" : count.ToString(), activeCount.Text);
                Assert.Equal(activeCount.Text, problemCount.Text);
                Assert.True(activeCount.IsMeasureValid && problemCount.IsMeasureValid && monitor.IsMeasureValid);
                fixture.Layout();
                Assert.Equal(initialActive, BoundsIn(active, header));
                Assert.Equal(initialProblems, BoundsIn(problems, header));
                Assert.Equal(initialRates, BoundsIn(rates, header));
            }
            Assert.Equal(2, footer.ColumnDefinitions.Count);

            using CancellationTokenSource check = new();
            SetWindowField("_storageCheck", check);
            try
            {
                SetWindowField("_storageProgress", (0, 74));
                DesktopThreadEntry queuedOnly = DownloadWindowFixture.Thread(1);
                queuedOnly = queuedOnly with { Snapshot = queuedOnly.Snapshot with { Downloads = new(3, 0) } };
                fixture.ShowThreads([queuedOnly]);
                Assert.True(status.IsVisible);
                Assert.Equal("0", activeCount.Text);

                DesktopThreadEntry failed = DownloadWindowFixture.Thread(2, status: MediaWorkStatus.NeedsIntervention);
                fixture.ShowThreads([queuedOnly with { Snapshot = queuedOnly.Snapshot with { Downloads = new(3, 2) } }, failed]);
                AdvanceActivityInterval();
                AssertCounter(active, activeCount, "2", Texts.Count("footer.statistics.active.count", 2) + Environment.NewLine
                    + Texts.Count("footer.statistics.queued.count", 3));
                AssertCounter(problems, problemCount, "1", Texts.Count("footer.statistics.problems.count", 1));
                Assert.Equal(1, activeBadge.Opacity);
                Assert.Equal(1, problemBadge.Opacity);
                Assert.DoesNotContain("titlebar-badge-idle", activeBadge.Classes);
                Assert.DoesNotContain("titlebar-badge-idle", problemBadge.Classes);
                Assert.Contains("has-problems", problems.Classes);
                Assert.True(window.TryFindResource("Workspace.Warning", window.ActualThemeVariant, out object? warningResource));
                Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(active.Foreground).Color,
                    Assert.IsAssignableFrom<ISolidColorBrush>(activeCount.Foreground).Color);
                Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(warningResource).Color,
                    Assert.IsAssignableFrom<ISolidColorBrush>(problemCount.Foreground).Color);
                Assert.Equal(initialRates, BoundsIn(rates, header));
                Assert.False(progress.IsEffectivelyVisible);

                SetWindowField("_storageProgress", (1, 74));
                fixture.CallWindow("RefreshWorkspaceStatusText");
                fixture.Layout();
                string fraction = Texts.T("footer.statistics.progress", 1, 74);
                AssertBadge(progress, fraction, Texts.T("footer.statistics.storage") + " " + fraction);
                Assert.True(BoundsIn(status, header).Right <= BoundsIn(rates, header).Left);

                Click(problems);
                Assert.Equal(MainWindow.WorkspacePage.Status, window.SelectedPage);
                Assert.Equal(StatusSegment.Diagnostics, window.StatusSegmentSelected);
                Click(active);
                Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
                Click(problems);
                Click(progress);
                Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);

                await SetStatusAsync(false);
                fixture.Layout();
                Assert.False(status.IsVisible);
                Assert.False(progress.IsEffectivelyVisible);
                Assert.Equal(2, footer.ColumnDefinitions.Count);

                await SetStatusAsync(true);
                fixture.Layout();
                Assert.True(status.IsEffectivelyVisible);
                Assert.Equal(2, footer.ColumnDefinitions.Count);

                SetWindowField("_storageProgress", (int.MaxValue - 1, int.MaxValue));
                fixture.ShowThreads([queuedOnly with { Snapshot = queuedOnly.Snapshot with { Downloads = new(0, int.MaxValue) } }, failed]);
                fixture.Layout();
                Assert.True(progress.IsEffectivelyVisible);
                ContentControl compactIcon = fixture.Find<ContentControl>("TransferCompactIcon");
                // Derive the available slot from the fixed chrome. A wide, stretched tagline
                // leaves unused space that cannot be counted as part of the chrome.
                var (room, fixedParts, gap) = Assert.IsType<ValueTuple<double, double, double>>(
                    fixture.CallWindow("HeaderDisplayRoom"));
                double chromeWidth = window.ClientSize.Width - room + fixedParts + gap;
                double compactWidth = compactIcon.Width + rates.Padding.Left + rates.Padding.Right
                    + rates.BorderThickness.Left + rates.BorderThickness.Right;
                double narrowWidth = Math.Max(window.MinWidth, Math.Ceiling(chromeWidth + compactWidth + 8));
                Assert.True(narrowWidth < MainWindow.HeaderMonitorMinimumWidth);
                // Give the compact rate action the measured slot without competing with the status badges.
                await SetStatusAsync(false);
                BooruReviewTestPlatform.Resize(window, narrowWidth);
                fixture.Layout();
                Assert.Equal(narrowWidth, window.ClientSize.Width);
                Assert.Equal(2, footer.ColumnDefinitions.Count);
                Assert.True(compactIcon.IsEffectivelyVisible);
                Assert.False(fixture.Find<Grid>("TransferLayoutGrid").IsEffectivelyVisible);
                Assert.Equal("activity", MenuIcons.KeyOf(compactIcon.Content as Control));
                Assert.Equal(compactWidth, rates.Bounds.Width);
                string compactTip = Assert.IsType<string>(ToolTip.GetTip(rates));
                Assert.NotEmpty(compactTip);
                AssertBadgeTip(rates, compactTip);
                Assert.False(status.IsVisible);
                Assert.True(new Rect(header.Bounds.Size).Inflate(1).Contains(BoundsIn(rates, header)));
                Rect compactBounds = BoundsIn(rates, header);
                Click(rates);
                Assert.Equal(MainWindow.WorkspacePage.Status, window.SelectedPage);
                Assert.Equal(StatusSegment.Statistics, window.StatusSegmentSelected);
                Assert.Equal(compactBounds.Width, rates.Bounds.Width);

                BooruReviewTestPlatform.Resize(window, window.MinWidth);
                fixture.Layout();
                Assert.Equal(window.MinWidth, window.ClientSize.Width);
                Assert.Equal(2, footer.ColumnDefinitions.Count);
                if (compactIcon.IsEffectivelyVisible)
                    Assert.True(new Rect(header.Bounds.Size).Contains(BoundsIn(rates, header)));
                await SetStatusAsync(true);
                BooruReviewTestPlatform.Resize(window, 1920);
                fixture.Layout();
                Assert.True(status.IsEffectivelyVisible);
                Assert.False(compactIcon.IsEffectivelyVisible);
                Click(fixture.Find<Button>("DownloadsNavigationButton"));
                Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);

                SetWindowField("_storageProgress", (0, 74));
                fixture.ShowThreads([]);
                Assert.Equal(0, window.SessionHost.Projection.StatusActivity.Active);
                Assert.Equal(0, window.SessionHost.Projection.StatusActivity.Problems);
                AdvanceActivityInterval();
                Assert.Equal("0", activeCount.Text);
                Assert.Equal("0", problemCount.Text);
                Assert.True(status.IsEffectivelyVisible && active.IsEffectivelyVisible && problems.IsEffectivelyVisible);
                Assert.False(progress.IsEffectivelyVisible);
            }
            finally
            {
                SetWindowField("_storageCheck", null);
                SetWindowField("_storageProgress", null);
            }

            void AdvanceActivityInterval()
            {
                // Only advance the coalescer's clock. Its callback still has to run on the real dispatcher.
                clock.Advance(TimeSpan.FromSeconds(1));
                fixture.Layout();
            }

            async Task SetStatusAsync(bool visible)
            {
                // Page navigation and resizing also queue preferences. Commit this
                // option through the same writer before measuring the resulting chrome.
                await window.SessionHost.SaveViewPreferencesAsync(snapshot => snapshot.ShowTitleBarStatus = visible);
                Assert.Equal(visible, config.ShowTitleBarStatus);
                window.ApplyFooterDisplayPreferences();
            }

            void SetWindowField(string name, object? value) =>
                typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);

            static Rect BoundsIn(Control control, Visual root) =>
                new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

            void AssertCounter(Button button, TitleBarCount count, string value, string tip)
            {
                AssertBadgeTip(button, tip);
                Assert.Equal(value, count.Text);
                StackPanel content = Assert.IsType<StackPanel>(button.Content);
                Assert.Same(count, content.Children[0]);
                Control icon = Assert.IsType<ContentControl>(content.Children[1]);
                Assert.Equal(WorkspaceMetrics.IconCompact, BoundsIn(icon, window).Width);
                Assert.True(button.TryFindResource(DesignTokenKeys.LayoutSpaceIconText, out object? spacing));
                AssertBadgeGeometry(button, count, icon, Assert.IsType<double>(spacing));
            }

            void AssertBadgeTip(Button button, string tip)
            {
                Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable);
                Assert.Equal(tip, ToolTip.GetTip(button));
                Assert.Equal(tip, AutomationProperties.GetName(button));
            }

            void AssertBadge(Button button, string value, string tip)
            {
                AssertBadgeTip(button, tip);
                IconLabel content = Assert.IsType<IconLabel>(button.Content);
                Assert.Equal(value, content.Text);
                Assert.Contains(content.Label.FontFeatures!, feature => feature.Tag == "tnum");
                Control icon = content.Children[0];
                Assert.Equal(WorkspaceMetrics.IconCompact, BoundsIn(icon, window).Width);
                AssertBadgeGeometry(button, icon, content.Label, WorkspaceMetrics.IconTextGapCompact);
            }

            void AssertBadgeGeometry(Button button, Control leftControl, Control rightControl, double gap)
            {
                Rect left = BoundsIn(leftControl, window), right = BoundsIn(rightControl, window);
                Assert.InRange(Math.Abs(right.Left - left.Right - gap), 0, 1);
                Assert.InRange(Math.Abs(left.Center.Y - right.Center.Y), 0, 1);
                Assert.True(new Rect(header.Bounds.Size).Inflate(1).Contains(BoundsIn(button, header)));
            }

            void Click(Button button)
            {
                Point point = BoundsIn(button, window).Center;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                fixture.Layout();
            }
        }, language: language, titleBarStatusClock: clock);
    }

    [Fact]
    public void AllBuiltInAndBundledLanguagesSupplyTheStatisticsTexts()
    {
        Texts.Initialize();
        string[] keys = FooterSettingsCatalog.Entries.Select(entry => entry.Key)
            .Where(key => key.StartsWith("footer.statistics.") || key.StartsWith("settings.titleBar.")).ToArray();
        Assert.NotEmpty(keys);
        foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(language);
            Assert.Equal(language, Texts.Language);
            Assert.All(keys.Where(key => !key.EndsWith(".one") || PluralRules.Category(language, 1) == "one"),
                key => Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{language}: {key}"));
            foreach (string metric in new[] { "problems", "active", "queued" })
                Assert.Contains("17", Texts.Count($"footer.statistics.{metric}.count", 17));
            if (language == "de")
            {
                Assert.Equal("17 Probleme", Texts.Count("footer.statistics.problems.count", 17));
                Assert.Equal("1 aktiver Download", Texts.Count("footer.statistics.active.count", 1));
            }
        }
    }
}
