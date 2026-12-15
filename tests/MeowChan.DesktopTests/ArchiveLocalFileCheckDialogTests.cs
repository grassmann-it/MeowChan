using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ArchiveLocalFileCheckDialogTests
{
    [Fact]
    public void TheLastFindingIsReachableAndPagingDoesNotRunAnotherCheck() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ResourceId thread = new("stub", "g", "123");
        ArchiveLocalFileIssue[] issues = Enumerable.Range(1, 101).Select(index =>
            new ArchiveLocalFileIssue(thread, $"original-{index:D3}.png", ArchiveLocalFileState.Missing)).ToArray();
        int calls = 0;
        using var dialog = new ArchiveLocalFileCheckDialog(thread with { Thread = null }, (_, _) =>
        {
            calls++;
            return Task.FromResult(new ArchiveLocalFileCheckResult(1, 0, issues.Length, 0, 0, 0, issues));
        });
        dialog.Show();
        try
        {
            BooruComponentDispatcher.WaitUntil(() => dialog.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.Name == "ArchiveLocalFilesRange" && block.IsVisible), "the first findings page");
            T Find<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().Single(item => item.Name == name);
            var results = Find<StackPanel>("ArchiveLocalFilesIssues");
            var summary = Find<TextBlock>("ArchiveLocalFilesStatus");
            var range = Find<TextBlock>("ArchiveLocalFilesRange");
            var next = Find<Button>("ArchiveLocalFilesNext");
            var previous = Find<Button>("ArchiveLocalFilesPrevious");
            string? originalSummary = summary.Text;
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(50, results.Children.Count);
            Assert.False(previous.IsEnabled);
            Assert.True(next.IsEnabled);
            Assert.Equal(Texts.T("archive.localCheck.page", 1, 50, 101), range.Text);
            Click(next);
            Assert.Equal(50, results.Children.Count);
            Assert.Equal(Texts.T("archive.localCheck.page", 51, 100, 101), range.Text);
            Click(next);
            Assert.Contains("original-101.png", Assert.IsType<TextBlock>(Assert.Single(results.Children)).Text);
            Assert.Equal(Texts.T("archive.localCheck.page", 101, 101, 101), range.Text);
            Assert.False(next.IsEnabled);
            Click(previous);
            Assert.Contains("original-051.png", Assert.IsType<TextBlock>(results.Children[0]).Text);
            Assert.Equal(originalSummary, summary.Text);
            Assert.Equal(1, calls);
        }
        finally { dialog.Close(); }
    });
}
