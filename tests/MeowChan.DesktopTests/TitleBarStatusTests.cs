using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Persistence;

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
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void TitleBarStatusKeepsItsWidthAndRoutesClicks(string language) =>
        DownloadWindowFixture.Run(async fixture =>
        {
            MainWindow window = fixture.Window;
            Config config = window.SessionHost.Config;
            config.StatsHeaderGraph = IoStatsDisplay.HeaderGraphText;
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
            Assert.Equal(0.55, ((Control)active.Content!).Opacity);
            Assert.Equal(0.55, ((Control)problems.Content!).Opacity);
            Assert.True(BoundsIn(status, header).Right <= BoundsIn(rates, header).Left);
            Rect initialActive = BoundsIn(active, header), initialProblems = BoundsIn(problems, header), initialRates = BoundsIn(rates, header);
            foreach (int count in new[] { 1, 999, 1000, 0 })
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
                await BooruTestSupport.WaitAsync(() => activeCount.Text == "2" && problemCount.Text == "1", "updated title bar counts");
                AssertCounter(active, activeCount, "2", Texts.Count("footer.statistics.active.count", 2) + Environment.NewLine
                    + Texts.Count("footer.statistics.queued.count", 3));
                AssertCounter(problems, problemCount, "1", Texts.Count("footer.statistics.problems.count", 1));
                Assert.Equal(1, ((Control)active.Content!).Opacity);
                Assert.Equal(1, ((Control)problems.Content!).Opacity);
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

                config.ShowTitleBarStatus = false;
                window.ApplyFooterDisplayPreferences();
                fixture.Layout();
                Assert.False(status.IsVisible);
                Assert.False(progress.IsEffectivelyVisible);
                Assert.Equal(2, footer.ColumnDefinitions.Count);

                config.ShowTitleBarStatus = true;
                window.ApplyFooterDisplayPreferences();
                fixture.Layout();
                Assert.True(status.IsEffectivelyVisible);
                Assert.Equal(2, footer.ColumnDefinitions.Count);

                SetWindowField("_storageProgress", (int.MaxValue - 1, int.MaxValue));
                fixture.ShowThreads([queuedOnly with { Snapshot = queuedOnly.Snapshot with { Downloads = new(0, int.MaxValue) } }, failed]);
                BooruReviewTestPlatform.Resize(window, window.MinWidth);
                fixture.Layout();
                Assert.Equal(2, footer.ColumnDefinitions.Count);
                Assert.True(fixture.Find<Control>("TransferCompactIcon").IsEffectivelyVisible);
                Assert.False(status.IsVisible);
                Assert.True(new Rect(header.Bounds.Size).Inflate(1).Contains(BoundsIn(rates, header)));
                BooruReviewTestPlatform.Resize(window, 1920);
                fixture.Layout();
                Assert.True(status.IsEffectivelyVisible);

                SetWindowField("_storageProgress", (0, 74));
                fixture.ShowThreads([]);
                await BooruTestSupport.WaitAsync(() => activeCount.Text == "0" && problemCount.Text == "0", "cleared title bar counts");
                Assert.True(status.IsEffectivelyVisible && active.IsEffectivelyVisible && problems.IsEffectivelyVisible);
                Assert.False(progress.IsEffectivelyVisible);
            }
            finally
            {
                SetWindowField("_storageCheck", null);
                SetWindowField("_storageProgress", null);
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
                AssertBadgeGeometry(button, content.Children[0], count);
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
                AssertBadgeGeometry(button, content.Children[0], content.Label);
            }

            void AssertBadgeGeometry(Button button, Control iconControl, Control labelControl)
            {
                Rect icon = BoundsIn(iconControl, window), label = BoundsIn(labelControl, window);
                Assert.Equal(WorkspaceMetrics.IconCompact, icon.Width);
                Assert.InRange(Math.Abs(label.Left - icon.Right - WorkspaceMetrics.IconTextGapCompact), 0, 1);
                Assert.InRange(Math.Abs(icon.Center.Y - label.Center.Y), 0, 1);
                Assert.True(new Rect(header.Bounds.Size).Inflate(1).Contains(BoundsIn(button, header)));
            }

            void Click(Button button)
            {
                Point point = BoundsIn(button, window).Center;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                fixture.Layout();
            }
        }, language: language);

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
