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
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FooterStatisticsTests : IDisposable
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
    public void WholeStatisticsFitAtAllWidthsAndOpenDiagnosticsFromAProblem(string language) =>
        DownloadWindowFixture.Run(fixture =>
        {
            MainWindow window = fixture.Window;
            Button statistics = fixture.Find<Button>("WorkspaceStatisticsButton");
            Grid group = fixture.Find<Grid>("WorkspaceStatisticsGroup");
            FooterStatisticsLine counts = fixture.Find<FooterStatisticsLine>("WorkspaceCounts");
            TextBlock progress = fixture.Find<TextBlock>("WorkspaceStatusProgress");
            TextBlock status = fixture.Find<TextBlock>("WorkspaceStatus");
            Button downloads = fixture.Find<Button>("DownloadsNavigationButton");
            Border strip = fixture.Find<Border>("WorkspaceStatusBar");
            Assert.False(counts.IsVisible);
            window.SessionHost.Config.FooterStatusMinWidth = Config.FooterStatusMinWidthMinimum;

            DesktopThreadEntry[] threads = Enumerable.Range(1, 17)
                .Select(id => DownloadWindowFixture.Thread(id, status: MediaWorkStatus.NeedsIntervention)).ToArray();
            threads[0] = threads[0] with { Snapshot = threads[0].Snapshot with { Downloads = new(3, 1) } };
            fixture.ShowThreads(threads);
            fixture.Find<TextBox>("DownloadSearchInput").Text = "No matching watch";
            fixture.CallWindow("RefreshSession");
            fixture.Layout();
            Assert.Empty(window.VisibleThreads);

            using CancellationTokenSource check = new();
            SetWindowField("_storageCheck", check);
            SetWindowField("_storageProgress", (0, 1));
            try
            {
                string totals = Texts.T("downloads.statusSummary", 17, 0, 3, 1);
                string expectedProgress = Texts.T("footer.statistics.progress", 0, 1);
                string expectedStorage = Texts.T("footer.statistics.storage");
                foreach (bool detailed in new[] { false, true })
                {
                    window.SessionHost.Config.FooterStatisticsDetailed = detailed;
                    window.ApplyFooterDisplayPreferences();
                    foreach (double width in new[] { 800d, 1280d, 1920d })
                    {
                        window.SessionHost.Config.FooterIoMode = width == 800 ? "Always" : "Auto";
                        window.ApplyFooterDisplayPreferences();
                        BooruReviewTestPlatform.Resize(window, width);
                        fixture.Layout();
                        Assert.Equal(width, window.ClientSize.Width, precision: 1);
                        Assert.True(progress.IsEffectivelyVisible && progress.Opacity == 1);
                        Assert.Equal(expectedProgress, progress.Text);
                        Assert.Equal(expectedStorage, status.Text);
                        Assert.True(progress.TranslatePoint(default, group)!.Value.Y
                            < counts.TranslatePoint(default, group)!.Value.Y);
                        string[] lines = Assert.IsType<string>(ToolTip.GetTip(statistics)).Split(Environment.NewLine);
                        Assert.Contains(totals, lines);
                        Assert.Contains(expectedStorage + " " + expectedProgress, lines);
                        Assert.Contains(Texts.T("footer.statistics.problems") + " · 17", lines);
                        Assert.Contains(totals, AutomationProperties.GetName(statistics));

                        TextBlock[] painted = group.GetVisualDescendants().OfType<TextBlock>()
                            .Where(text => text.IsEffectivelyVisible && text.GetSelfAndVisualAncestors().All(visual => visual.Opacity > 0)).ToArray();
                        Assert.Contains(painted, text => text.Text == "1");
                        Assert.Contains(painted, text => text.Text == "17");
                        Assert.Contains(painted, text => text.Text == "3");
                        Assert.All(painted, text =>
                        {
                            Assert.Same(TextTrimming.None, text.TextTrimming);
                            Rect bounds = new(text.TranslatePoint(default, strip)!.Value, text.Bounds.Size);
                            Assert.True(bounds.Width + 1 >= text.DesiredSize.Width);
                            Assert.True(new Rect(strip.Bounds.Size).Inflate(1).Contains(bounds));
                        });
                        Button[] chips = counts.Children.OfType<Button>().Where(chip => chip.IsEffectivelyVisible).ToArray();
                        Assert.Equal(3, chips.Length);
                        AssertChip(chips[0], "17", Texts.Count("footer.statistics.problems.count", 17));
                        AssertChip(chips[1], "1", Texts.Count("footer.statistics.active.count", 1));
                        AssertChip(chips[2], "3", Texts.Count("footer.statistics.queued.count", 3));
                        if (width == 1920)
                            Assert.Equal(detailed, painted.Any(text => text.Text == Texts.T("footer.statistics.queued")));
                    }
                }

                Click(statistics);
                AssertDiagnosticsOpen();
                Click(Assert.IsType<Button>(counts.Children[2]));
                Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
                Click(Assert.IsType<Button>(counts.Children[0]));
                AssertDiagnosticsOpen();
                Click(Assert.IsType<Button>(counts.Children[1]));
                Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);

                fixture.ShowThreads([]);
                Assert.False(counts.IsVisible);
                Assert.All(counts.Children, chip => Assert.False(chip.IsVisible));
            }
            finally
            {
                SetWindowField("_storageCheck", null);
                SetWindowField("_storageProgress", null);
            }
            return Task.CompletedTask;

            void SetWindowField(string name, object? value) =>
                typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);

            void AssertDiagnosticsOpen()
            {
                Assert.Equal(MainWindow.WorkspacePage.Status, window.SelectedPage);
                Assert.Equal(StatusSegment.Diagnostics, window.StatusSegmentSelected);
            }

            void AssertChip(Button chip, string number, string tip)
            {
                Assert.Equal(1, chip.Opacity);
                Assert.True(chip.Focusable && chip.IsHitTestVisible);
                Assert.Equal(tip, ToolTip.GetTip(chip));
                Assert.Equal(tip, AutomationProperties.GetName(chip));
                FooterStatisticsLine content = Assert.IsType<FooterStatisticsLine>(chip.Content);
                StackPanel compact = Assert.IsType<StackPanel>(content.Children[0]);
                Control icon = compact.Children[0];
                TextBlock value = Assert.IsType<TextBlock>(compact.Children[1]);
                Assert.Equal(number, value.Text);
                Assert.Equal(downloads.FontSize, value.FontSize);
                Assert.Equal(14, icon.Bounds.Width);
                Assert.Equal(14, icon.Bounds.Height);
                Assert.InRange(Math.Abs(icon.TranslatePoint(new Point(0, 7), chip)!.Value.Y
                    - value.TranslatePoint(new Point(0, value.Bounds.Height / 2), chip)!.Value.Y), 0, 1);
                Assert.DoesNotContain(value.GetVisualAncestors(), ancestor => ancestor is Viewbox);
            }

            void Click(Button button)
            {
                Point point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                fixture.Layout();
            }
        }, language: language);

    [Fact]
    public void ALineKeepsWholeItemsWhenAValueIsWiderThanTheAvailableSpace() => BooruComponentDispatcher.Run(() =>
    {
        FooterStatisticsLine line = new();
        Border progress = new() { Width = 24, Height = 14 };
        Border longLabel = new() { Width = 180, Height = 14 };
        line.Children.Add(progress);
        line.Children.Add(longLabel);
        line.Measure(new Size(80, 14));
        line.Arrange(new Rect(0, 0, 80, 14));
        Assert.Equal(24, progress.Bounds.Width);
        Assert.Equal(1, progress.Opacity);
        Assert.Equal(0, longLabel.Opacity);

        line.Measure(new Size(240, 14));
        line.Arrange(new Rect(0, 0, 240, 14));
        Assert.Equal(180, longLabel.Bounds.Width);
        Assert.Equal(1, longLabel.Opacity);
    });

    [Fact]
    public void AllBuiltInAndBundledLanguagesSupplyTheStatisticsTexts()
    {
        Texts.Initialize();
        string[] keys = FooterSettingsCatalog.Entries.Select(entry => entry.Key)
            .Where(key => key.StartsWith("footer.statistics.") || key.StartsWith("settings.footer.statistics")
                || key.StartsWith("settings.footer.io")).ToArray();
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
