using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Import;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReadingHistoryAndYtDlpDialogTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 1, 0, 0, TimeSpan.Zero);
    private readonly string _language = Texts.Language;

    public ReadingHistoryAndYtDlpDialogTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void FilterEntriesMatchesTitleSourceBoardThreadAndPostNumber()
    {
        LocalReadingHistoryEntry[] entries =
        [
            Entry("4chan", "g", "10042", "10099", "Linux Audio Thread"),
            Entry("2ch", "b", "20088", "20111", "Café & Tea Notes"),
            Entry("4chan", "diy", "30055", "30123", null)
        ];

        Assert.Equal(3, ReadingHistoryWindow.FilterEntries(entries, null, CultureInfo.InvariantCulture.CompareInfo).Count);
        Assert.Equal(3, ReadingHistoryWindow.FilterEntries(entries, "   ", CultureInfo.InvariantCulture.CompareInfo).Count);
        Assert.Same(entries[0], Assert.Single(ReadingHistoryWindow.FilterEntries(entries, "audio", CultureInfo.InvariantCulture.CompareInfo)));
        Assert.Same(entries[1], Assert.Single(ReadingHistoryWindow.FilterEntries(entries, "2ch", CultureInfo.InvariantCulture.CompareInfo)));
        Assert.Same(entries[1], Assert.Single(ReadingHistoryWindow.FilterEntries(entries, "cafe", CultureInfo.InvariantCulture.CompareInfo)));
        Assert.Same(entries[2], Assert.Single(ReadingHistoryWindow.FilterEntries(entries, "/diy/", CultureInfo.InvariantCulture.CompareInfo)));
        Assert.Same(entries[0], Assert.Single(ReadingHistoryWindow.FilterEntries(entries, "10042", CultureInfo.InvariantCulture.CompareInfo)));
        Assert.Same(entries[2], Assert.Single(ReadingHistoryWindow.FilterEntries(entries, "30123", CultureInfo.InvariantCulture.CompareInfo)));
        Assert.Same(entries[0], Assert.Single(ReadingHistoryWindow.FilterEntries(entries, "4chan /g/ 10099", CultureInfo.InvariantCulture.CompareInfo)));
        Assert.Empty(ReadingHistoryWindow.FilterEntries(entries, "nonexistent", CultureInfo.InvariantCulture.CompareInfo));
    }

    [Fact]
    public void ReadingHistoryWindowFiltersLiveClearsOnFirstEscapeAndRefreshesLanguage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Delegate[] before = BooruComponentDispatcher.LanguageSubscribers();
        LocalReadingHistoryEntry[] entries =
        [
            Entry("4chan", "g", "10042", "10099", "Linux Audio Thread"),
            Entry("4chan", "diy", "30055", "30123", "Woodworking Bench")
        ];
        List<LocalReadingPosition> chosen = [];
        Window dialog = ReadingHistoryWindow.CreateWindow(entries, Now, chosen.Add);
        bool closed = false;
        dialog.Closed += (_, _) => closed = true;
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            SearchBox search = Assert.Single(dialog.GetVisualDescendants().OfType<SearchBox>());
            ListBox list = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(), l => l.Name == ReadingHistoryWindow.ListName);
            WorkspaceEmptyState empty = Assert.Single(dialog.GetVisualDescendants().OfType<WorkspaceEmptyState>(), e => e.Name == ReadingHistoryWindow.EmptyStateName);

            Assert.Equal(Texts.T("readerGroups.searchAccessible"), search.PlaceholderText);
            Assert.True(list.IsVisible);
            Assert.False(empty.IsVisible);
            Assert.Equal(2, list.ItemCount);

            // Filter by board and title.
            search.Text = "/diy/";
            Dispatcher.UIThread.RunJobs();
            Assert.True(list.IsVisible);
            Assert.False(empty.IsVisible);
            Assert.Equal(1, list.ItemCount);
            Assert.Equal(entries[1], list.SelectedItem);

            search.Text = "audio";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, list.ItemCount);
            Assert.Equal(entries[0], list.SelectedItem);

            // Filtered empty state with clear action.
            search.Text = "no-such-thread";
            Dispatcher.UIThread.RunJobs();
            Assert.False(list.IsVisible);
            Assert.True(empty.IsVisible);
            Assert.Equal(Texts.T("diagnostics.noMatch"), empty.Sentence?.Text);
            Button clear = Assert.IsType<Button>(empty.Action);
            Assert.Equal(Texts.T("search.clear"), clear.Content);
            Assert.DoesNotContain("primary", clear.Classes);

            // Live language refresh while filtered empty.
            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("resume.history.menu"), dialog.Title);
            Assert.Equal(Texts.T("readerGroups.searchAccessible"), search.PlaceholderText);
            Assert.Equal(Texts.T("diagnostics.noMatch"), empty.Sentence?.Text);
            Assert.Equal(Texts.T("search.clear"), clear.Content);

            // First Escape clears the search field without closing the window.
            search.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.True(search.IsKeyboardFocusWithin);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            dialog.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(closed);
            Assert.True(dialog.IsVisible);
            Assert.False(search.HasText);
            Assert.True(list.IsVisible);
            Assert.False(empty.IsVisible);
            Assert.Equal(2, list.ItemCount);

            // Second Escape with empty search closes the window.
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            dialog.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(closed);
            Assert.Empty(chosen);
            Assert.Equal(before, BooruComponentDispatcher.LanguageSubscribers());
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
        }
    });

    [Fact]
    public void ReadingHistoryWindowWithoutEntriesOmitsSearchBoxAndShowsEmptyState() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Delegate[] before = BooruComponentDispatcher.LanguageSubscribers();
        Window dialog = ReadingHistoryWindow.CreateWindow([], Now, _ => { });
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(dialog.GetVisualDescendants().OfType<SearchBox>());
            ListBox list = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(), l => l.Name == ReadingHistoryWindow.ListName);
            WorkspaceEmptyState empty = Assert.Single(dialog.GetVisualDescendants().OfType<WorkspaceEmptyState>(), e => e.Name == ReadingHistoryWindow.EmptyStateName);
            Assert.False(list.IsVisible);
            Assert.True(empty.IsVisible);
            Assert.Equal(Texts.T("resume.history.empty"), empty.Sentence?.Text);
            Assert.Null(empty.Action);

            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("resume.history.empty"), empty.Sentence?.Text);

            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, BooruComponentDispatcher.LanguageSubscribers());
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void ReadingHistoryWindowAndFlyoutShareBodyStrongRowTypographyAndCenteredEmptyState() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        LocalReadingHistoryEntry entry = Entry("4chan", "g", "10042", "10099", "Linux Audio Thread");
        ListBox list = ReadingHistoryWindow.BuildList([entry], Now, _ => { });
        Control windowRow = list.ItemTemplate!.Build(entry)!;
        TextBlock[] windowTexts = windowRow.GetLogicalDescendants().OfType<TextBlock>().ToArray();
        Assert.Equal(2, windowTexts.Length);
        Assert.Equal(Avalonia.Media.FontWeight.SemiBold, windowTexts[0].FontWeight);
        Assert.DoesNotContain("section-title", windowTexts[0].Classes);
        Assert.Contains("workspace-meta", windowTexts[1].Classes);
        Assert.Contains("tnum", windowTexts[1].Classes);

        ReadingHistoryPanel panel = new();
        panel.Refresh(new ReadingHistoryFlyoutContent([], CanJump: true, HasHistory: false), new(800, 600));
        WorkspaceEmptyState flyoutEmpty = Assert.Single(panel.GetLogicalDescendants().OfType<WorkspaceEmptyState>(), e => e.Name == "ReadingHistoryFlyoutEmpty");
        Assert.Equal(Texts.T("resume.history.empty"), flyoutEmpty.Sentence?.Text);
        Assert.Empty(panel.PlaceButtons);

        IReadOnlyList<ReadingHistoryRow> rows = ReadingHistoryMenu.Rows([entry], 10, 50, Now);
        panel.Refresh(new ReadingHistoryFlyoutContent(rows, CanJump: true, HasHistory: true), new(800, 600));
        Button rowButton = Assert.Single(panel.PlaceButtons);
        TextBlock[] flyoutTexts = rowButton.GetLogicalDescendants().OfType<TextBlock>().ToArray();
        Assert.Equal(2, flyoutTexts.Length);
        Assert.Equal(Avalonia.Media.FontWeight.SemiBold, flyoutTexts[0].FontWeight);
        Assert.Contains("workspace-meta", flyoutTexts[1].Classes);
        Assert.Contains("tnum", flyoutTexts[1].Classes);
    });

    [Fact]
    public void YtDlpImportDialogKeepsSingleTextBoxPastesClipboardIntoUrlAndShowsFooterProgress() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Delegate[] before = BooruComponentDispatcher.LanguageSubscribers();
        const string validUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
        string? clipboardText = "  " + validUrl + "\r\n";
        TaskCompletionSource<ManualImportBatch> importGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        YtDlpImportDialog dialog = new("/tmp/import",
            async (_, progress, token) =>
            {
                progress.Report(new(YtDlpImportStage.Downloading, 42));
                using CancellationTokenRegistration registration = token.Register(() => importGate.TrySetCanceled(token));
                return await importGate.Task;
            },
            () => Task.FromResult(clipboardText));
        void SettleLayout()
        {
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
        }
        try
        {
            dialog.Show();
            SettleLayout();

            double initialWindowHeight = dialog.Bounds.Height;
            double initialClientHeight = dialog.ClientSize.Height;
            Assert.InRange(initialWindowHeight, WorkspaceMetrics.DialogContentMinimumHeight + 1,
                WorkspaceMetrics.DialogPreferredSize(DialogSize.M).Height - 1);
            Assert.Equal(initialClientHeight, initialWindowHeight, precision: 1);

            TextBox url = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>());
            Assert.Equal("VideoImportUrl", url.Name);
            Assert.Equal(YtDlpImportDialog.UrlPlaceholder, url.PlaceholderText);
            Assert.True(string.IsNullOrEmpty(url.Text));

            Button paste = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "VideoImportPaste");
            Button primary = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "VideoImportConfirm");
            Assert.Equal("clipboard", IconButtons.KeyOf(paste));
            Assert.Equal(Texts.T("clipboard.title"), ToolTip.GetTip(paste));
            Assert.Equal(Texts.T("clipboard.title"), AutomationProperties.GetName(paste));

            // Disabled primary explains why it is unavailable.
            Assert.False(primary.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(primary));
            Assert.Equal(Texts.T("ytdlp.error.url"), ToolTip.GetTip(primary));

            // Progress and status sit in a height-reserved footer status slot, not inside the scrolling body.
            ScrollViewer body = Assert.Single(dialog.GetVisualDescendants().OfType<ScrollViewer>(), s => s.Name == DialogFrame.BodyName);
            Assert.Empty(body.GetVisualDescendants().OfType<ProgressBar>());
            Border footer = Assert.Single(dialog.GetVisualDescendants().OfType<Border>(), b => b.Name == DialogFrame.FooterName);
            StackPanel statusPanel = Assert.Single(footer.GetVisualDescendants().OfType<StackPanel>(), s => s.Name == DialogFooter.StatusName);
            ProgressBar progressBar = Assert.Single(statusPanel.GetVisualDescendants().OfType<ProgressBar>(), p => p.Name == YtDlpImportDialog.ProgressName);
            TextBlock statusText = Assert.Single(statusPanel.GetVisualDescendants().OfType<TextBlock>(), t => t.Name == YtDlpImportDialog.StatusName);
            Assert.True(statusPanel.IsVisible);
            Assert.True(statusPanel.Bounds.Height > 0);
            Assert.False(statusText.IsVisible);
            Assert.True(progressBar.IsVisible);
            Assert.True(progressBar.Bounds.Height > 0);
            Assert.Equal(0d, progressBar.Opacity);
            Assert.False(progressBar.IsIndeterminate);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(progressBar));
            double initialFooterHeight = footer.Bounds.Height;

            // Empty clipboard reports a localized error and keeps primary disabled.
            Border errorStrip = Assert.Single(dialog.GetVisualDescendants().OfType<Border>(), b => b.Name == DialogFrame.ErrorStripName);
            TextBlock errorText = Assert.Single(errorStrip.GetLogicalDescendants().OfType<TextBlock>());
            Assert.False(errorStrip.IsVisible);
            clipboardText = "   ";
            paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(primary.IsEnabled);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("clipboard.empty"), errorText.Text);

            // Valid clipboard text populates the URL, clears the error and enables the primary button.
            clipboardText = "  " + validUrl + "\r\n";
            paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SettleLayout();
            Assert.Equal(validUrl, url.Text);
            Assert.Equal(string.Empty, errorText.Text);
            Assert.False(errorStrip.IsVisible);
            Assert.True(primary.IsEnabled);
            Assert.Null(ToolTip.GetTip(primary));

            double idleWindowHeight = dialog.Bounds.Height;
            double idleClientHeight = dialog.ClientSize.Height;
            double idleFooterHeight = footer.Bounds.Height;
            Assert.Equal(initialWindowHeight, idleWindowHeight, precision: 1);
            Assert.Equal(initialClientHeight, idleClientHeight, precision: 1);
            Assert.Equal(initialFooterHeight, idleFooterHeight, precision: 1);

            // Starting import displays status and progress in the footer without changing the window or footer height.
            primary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => statusText.IsVisible && progressBar.Opacity == 1d && !progressBar.IsIndeterminate,
                "video import progress in the footer");
            SettleLayout();
            Assert.Equal(idleWindowHeight, dialog.Bounds.Height, precision: 1);
            Assert.Equal(idleClientHeight, dialog.ClientSize.Height, precision: 1);
            Assert.Equal(idleFooterHeight, footer.Bounds.Height, precision: 1);
            Assert.Equal(AccessibilityView.Default, AutomationProperties.GetAccessibilityView(progressBar));
            Assert.Equal(42d, progressBar.Value, precision: 1);
            Assert.Equal(Texts.T("ytdlp.downloading.percent", (42d / 100).ToString("P0", Texts.Culture)), statusText.Text);
            Assert.False(paste.IsEnabled);
            Assert.False(primary.IsEnabled);
            Assert.Null(ToolTip.GetTip(primary));

            // Live language change refreshes dialog chrome, footer progress and labels.
            Texts.SetLanguage("de");
            SettleLayout();
            double runningGermanWindowHeight = dialog.Bounds.Height;
            double runningGermanClientHeight = dialog.ClientSize.Height;
            double runningGermanFooterHeight = footer.Bounds.Height;
            Assert.Equal(Texts.T("ytdlp.title"), dialog.Title);
            Assert.Equal(Texts.T("clipboard.title"), ToolTip.GetTip(paste));
            Assert.Equal(Texts.T("ytdlp.downloading.percent", (42d / 100).ToString("P0", Texts.Culture)), statusText.Text);

            // Cancelling settles progress, shows cancelled status in the footer and keeps the window height steady.
            Assert.True(dialog.CancelRun());
            await BooruTestSupport.WaitAsync(() => progressBar.Opacity == 0d && paste.IsEnabled, "video import cancellation to finish");
            SettleLayout();
            Assert.True(statusPanel.IsVisible);
            Assert.True(statusText.IsVisible);
            Assert.Equal(Texts.T("ytdlp.cancelled"), statusText.Text);
            Assert.False(progressBar.IsIndeterminate);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(progressBar));
            Assert.Equal(runningGermanWindowHeight, dialog.Bounds.Height, precision: 1);
            Assert.Equal(runningGermanClientHeight, dialog.ClientSize.Height, precision: 1);
            Assert.Equal(runningGermanFooterHeight, footer.Bounds.Height, precision: 1);

            // Clearing URL refreshes the disabled tooltip in the active language.
            url.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            Assert.False(primary.IsEnabled);
            Assert.Equal(Texts.T("ytdlp.error.url"), ToolTip.GetTip(primary));

            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, BooruComponentDispatcher.LanguageSubscribers());
        }
        finally
        {
            importGate.TrySetCanceled();
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void LateClipboardFailureCannotReplaceNewerImportStatusOrFocus() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string validUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
        TaskCompletionSource<string?> clipboard = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ManualImportBatch> importGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ManualImportBatch completed = new(Guid.NewGuid(), "video", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            ManualImportBatchState.Completed, "/tmp/video", null, false, false, [], false, []);
        using var dialog = new YtDlpImportDialog("/tmp/import", (_, _, _) => importGate.Task, () => clipboard.Task);
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            TextBox url = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>());
            Button paste = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "VideoImportPaste");
            Button primary = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "VideoImportConfirm");
            Button secondary = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "VideoImportCancel");
            url.Text = validUrl;
            paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(paste.IsEnabled);
            primary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => !primary.IsEnabled && secondary.IsFocused, "new import owns focus");
            string progress = Texts.T("ytdlp.resolving");

            clipboard.SetException(new IOException("late clipboard failure"));
            var pasting = typeof(YtDlpImportDialog).GetField("_pasting",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            await BooruTestSupport.WaitAsync(() => !(bool)pasting.GetValue(dialog)!, "old clipboard read settled");
            Dispatcher.UIThread.RunJobs();
            TextBlock status = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Name == YtDlpImportDialog.StatusName);
            Border errorStrip = Assert.Single(dialog.GetVisualDescendants().OfType<Border>(), b => b.Name == DialogFrame.ErrorStripName);
            Assert.Equal(progress, status.Text);
            Assert.False(errorStrip.IsVisible);
            Assert.True(secondary.IsFocused);
            Assert.False(url.IsFocused);
            Assert.False(importGate.Task.IsCompleted);
            Assert.True(dialog.IsVisible);

            importGate.SetResult(completed);
            await BooruTestSupport.WaitAsync(() => primary.IsEnabled, "import finished");
        }
        finally
        {
            clipboard.TrySetResult(null);
            importGate.TrySetResult(completed);
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    private static LocalReadingHistoryEntry Entry(string source, string board, string thread, string postId, string? title) =>
        new(new LocalReadingPosition(source, board, thread, postId, 0, null, title), Now.AddMinutes(-5));
}
