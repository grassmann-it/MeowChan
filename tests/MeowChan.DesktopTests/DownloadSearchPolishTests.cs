using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadSearchPolishTests
{
    [Theory]
    [InlineData("en", "170 results")]
    [InlineData("de", "170 Treffer")]
    [InlineData("ru", "Результатов: 170")]
    public void OpenSearchSummaryUses220DipMaxWidthCalmMetaTypographyAndTabularFigures(string language, string expectedSummary)
    {
        string previous = Texts.Language;
        try
        {
            DownloadWindowFixture.Run(async fixture =>
            {
                MainWindow window = fixture.Window;
                fixture.ShowThreads(Enumerable.Range(1, 170).Select(id => DownloadWindowFixture.Thread(id)).ToArray());

                window.FocusDownloadSearch();
                TrimTipTextBlock summary = fixture.Find<TrimTipTextBlock>("DownloadSearchSummary");
                await WaitUntilAsync(() => window.VisibleThreads.Count == 170 && summary.Text == expectedSummary);
                fixture.Layout();

                Assert.True(summary.IsVisible);
                Assert.Equal(220, summary.MaxWidth);
                Assert.Contains("workspace-meta", summary.Classes);
                Assert.Contains("tnum", summary.Classes);
                Assert.NotNull(summary.FontFeatures);
                Assert.NotEmpty(summary.FontFeatures);
                Assert.True(summary.TryFindResource("Workspace.Text.Meta", summary.ActualThemeVariant, out object? meta));
                Assert.Equal(Assert.IsType<double>(meta), summary.FontSize);
                Assert.True(summary.TryFindResource("Workspace.Muted", summary.ActualThemeVariant, out object? muted));
                ISolidColorBrush mutedBrush = Assert.IsAssignableFrom<ISolidColorBrush>(muted);
                Assert.Equal(mutedBrush.Color, Assert.IsAssignableFrom<ISolidColorBrush>(summary.Foreground).Color);
                Assert.Equal(expectedSummary, summary.Text);
                Assert.False(summary.IsTrimmed, $"Expected '{summary.Text}' not to trim at 220 DIP (width={summary.Bounds.Width}).");
                Assert.True(summary.Bounds.Width > 0 && summary.Bounds.Width <= 220);
            }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), language: language);
        }
        finally
        {
            Texts.SetLanguage(previous);
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void BoardsEmptyStateUsesBoardGuidanceAndAvoidsNoDownloadsTitleWhenThreadsExist(string language)
    {
        string previous = Texts.Language;
        try
        {
            DownloadWindowFixture.Run(async fixture =>
            {
                MainWindow window = fixture.Window;
                TabControl tabs = fixture.Find<TabControl>("DownloadsTabs");
                WorkspaceEmptyState boardsPanel = fixture.Find<WorkspaceEmptyState>("BoardsEmptyPanel");
                TextBlock boardsState = fixture.Find<TextBlock>("BoardsEmptyState");
                Button boardsImport = fixture.Find<Button>("BoardsEmptyImportButton");

                tabs.SelectedItem = fixture.Find<TabItem>("BoardsTab");
                fixture.Layout();

                // Completely empty Downloads (no threads, no boards): keep the general title, but give board-specific guidance.
                Assert.Equal(Texts.T("emptyState.downloads.title"), boardsPanel.Title);
                Assert.Equal(Texts.T("downloads.boardsEmpty"), boardsState.Text);
                Assert.True(boardsImport.IsVisible);

                // Once threads exist, an empty Boards tab must not claim "No downloads yet".
                fixture.ShowThreads([DownloadWindowFixture.Thread(1), DownloadWindowFixture.Thread(2)]);
                Assert.Equal(Texts.T("downloads.boards"), boardsPanel.Title);
                Assert.NotEqual(Texts.T("emptyState.downloads.title"), boardsPanel.Title);
                Assert.Equal(Texts.T("downloads.boardsEmpty"), boardsState.Text);
                Assert.True(boardsImport.IsVisible);

                // An active search with zero board matches keeps the search empty-state copy and hides the import action.
                window.FocusDownloadSearch();
                fixture.Layout();
                fixture.Find<TextBox>("DownloadSearchInput").Text = "unmatched-board-query";
                await WaitUntilAsync(() => window.VisibleThreads.Count == 0
                    && window.VisibleBoards.Count == 0
                    && boardsPanel.Title == Texts.T("emptyState.downloads.searchTitle"));
                fixture.Layout();

                Assert.Equal(Texts.T("emptyState.downloads.searchTitle"), boardsPanel.Title);
                Assert.Equal(Texts.T("emptyState.downloads.searchDescription"), boardsState.Text);
                Assert.False(boardsImport.IsVisible);
            }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), language: language);
        }
        finally
        {
            Texts.SetLanguage(previous);
        }
    }

    [Fact]
    public void BoardsEmptyTitleAndSummaryCountKeysExistInAllTwelveLanguages()
    {
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            Assert.Empty(Texts.Warnings);
            Assert.Equal(10, Texts.BundledPackCodes().Count);

            string[] keys = ["downloads.boards", "downloads.boardsEmpty", "emptyState.downloads.title"];
            foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
            {
                Texts.SetLanguage(code);
                foreach (string key in keys)
                {
                    string own = Texts.Own(key);
                    Assert.False(string.IsNullOrWhiteSpace(own), $"Missing {code}/{key}");
                    Assert.NotEqual(key, own);
                }

                string count = Texts.Count("downloads.searchCount", 170);
                Assert.Contains("170", count, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", count, StringComparison.Ordinal);
            }
        }
        finally
        {
            Texts.SetLanguage(previous);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, deadline.Token);
    }
}
