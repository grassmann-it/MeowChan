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
            FooterStatisticsLine counts = fixture.Find<FooterStatisticsLine>("WorkspaceCounts");
            TextBlock progress = fixture.Find<TextBlock>("WorkspaceStatusProgress");
            TextBlock status = fixture.Find<TextBlock>("WorkspaceStatus");
            Assert.False(counts.IsVisible);

            DesktopThreadEntry thread = DownloadWindowFixture.Thread(1, status: MediaWorkStatus.NeedsIntervention);
            fixture.ShowThreads([thread with { Snapshot = thread.Snapshot with { Downloads = new(3, 2) } }]);
            fixture.Find<TextBox>("DownloadSearchInput").Text = "No matching watch";
            fixture.CallWindow("RefreshSession");
            fixture.Layout();
            Assert.Empty(window.VisibleThreads);

            using CancellationTokenSource check = new();
            SetWindowField("_storageCheck", check);
            SetWindowField("_storageProgress", (0, 1));
            try
            {
                string totals = Texts.T("downloads.statusSummary", 1, 0, 3, 2);
                string expectedProgress = Texts.T("footer.statistics.progress", 0, 1);
                string expectedStorage = Texts.T("footer.statistics.storage");
                foreach (bool detailed in new[] { false, true })
                {
                    window.SessionHost.Config.FooterStatisticsDetailed = detailed;
                    window.ApplyFooterDisplayPreferences();
                    foreach (double width in new[] { 800d, 1280d, 1920d })
                    {
                        BooruReviewTestPlatform.Resize(window, width);
                        fixture.Layout();
                        Assert.True(progress.IsEffectivelyVisible && progress.Opacity == 1);
                        Assert.Equal(expectedProgress, progress.Text);
                        Assert.Equal(expectedStorage, status.Text);
                        Assert.True(progress.TranslatePoint(default, statistics)!.Value.Y
                            < counts.TranslatePoint(default, statistics)!.Value.Y);
                        string[] lines = Assert.IsType<string>(ToolTip.GetTip(statistics)).Split(Environment.NewLine);
                        Assert.Contains(totals, lines);
                        Assert.Contains(expectedStorage + " " + expectedProgress, lines);
                        Assert.Contains(Texts.T("footer.statistics.problems") + " · 1", lines);
                        Assert.Contains(totals, AutomationProperties.GetName(statistics));

                        TextBlock[] painted = statistics.GetVisualDescendants().OfType<TextBlock>()
                            .Where(text => text.IsEffectivelyVisible && text.GetSelfAndVisualAncestors().All(visual => visual.Opacity > 0)).ToArray();
                        Assert.Contains(painted, text => text.Text == "1");
                        Assert.Contains(painted, text => text.Text == "2");
                        Assert.Contains(painted, text => text.Text == "3");
                        Assert.All(painted, text =>
                        {
                            Assert.Same(TextTrimming.None, text.TextTrimming);
                            Rect bounds = new(text.TranslatePoint(default, statistics)!.Value, text.Bounds.Size);
                            Assert.True(bounds.Width + 1 >= text.DesiredSize.Width);
                            Assert.True(new Rect(statistics.Bounds.Size).Inflate(1).Contains(bounds));
                        });
                        if (width == 1920)
                            Assert.Equal(detailed, painted.Any(text => text.Text == Texts.T("footer.statistics.queued")));
                    }
                }

                Point point = statistics.TranslatePoint(new Point(statistics.Bounds.Width / 2, statistics.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Assert.Equal(MainWindow.WorkspacePage.Status, window.SelectedPage);
                Assert.Equal(StatusSegment.Diagnostics, window.StatusSegmentSelected);
            }
            finally
            {
                SetWindowField("_storageCheck", null);
                SetWindowField("_storageProgress", null);
            }
            return Task.CompletedTask;

            void SetWindowField(string name, object? value) =>
                typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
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
            .Where(key => key.StartsWith("footer.statistics.") || key.StartsWith("settings.footer.statistics")).ToArray();
        Assert.NotEmpty(keys);
        foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(language);
            Assert.Equal(language, Texts.Language);
            Assert.All(keys, key => Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{language}: {key}"));
        }
    }
}
