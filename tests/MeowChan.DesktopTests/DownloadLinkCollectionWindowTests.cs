using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class DownloadLinkCollectionWindowTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StoppingTheCurrentReviewPreservesEarlierSelectionAndAllowsRetry(bool useEscape)
        => BooruComponentDispatcher.Run(async () =>
        {
            const string first = "https://boards.4chan.org/g/thread/123";
            const string second = "https://boards.4chan.org/g/thread/124";
            const string draft = "https://boards.4chan.org/g/thread/125";
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            var late = new TaskCompletionSource<DownloadLinkResolution?[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken stoppedToken = default;
            int draftChecks = 0;
            DownloadLinkResolution?[] Resolve(IEnumerable<string> entries) => entries
                .Select(entry => (DownloadLinkResolution?)new DownloadLinkResolution(DownloadLinkState.Ready, new(entry, "4chan", "g")))
                .ToArray();

            using var dialog = new DownloadLinkCollectionWindow(first + "\n" + second, (entries, token) =>
            {
                if (entries.SequenceEqual(new[] { draft }) && ++draftChecks == 1)
                {
                    stoppedToken = token;
                    return late.Task; // Deliberately return an answer even after cancellation.
                }
                Assert.False(token.IsCancellationRequested);
                return Task.FromResult(Resolve(entries));
            }, () => Task.FromResult<string?>(null));
            Window owner = new() { Width = 900, Height = 650 };
            try
            {
                owner.Show();
                Task<string[]?> result = dialog.ShowDialog<string[]?>(owner);
                var editor = Find<TextBox>("DownloadsLinkCollectionDraft");
                var rows = Find<ListBox>("DownloadsLinkCollectionRows");
                var review = Find<Button>("DownloadsLinkCollectionReview");
                var stop = Find<Button>("DownloadsLinkCollectionCancel");
                var submit = Find<Button>("DownloadsLinkCollectionSubmit");
                await BooruTestSupport.WaitAsync(() => submit.IsEnabled && rows.Items.Count == 2, "first batch reviewed");
                dialog.UpdateLayout();
                var firstCheck = rows.GetVisualDescendants().OfType<CheckBox>()
                    .Single(box => AutomationProperties.GetName(box) == first);
                Assert.True(firstCheck.IsChecked == true);
                firstCheck.IsChecked = false;
                AssertSelection(false, true);

                editor.Text = draft;
                await BooruTestSupport.WaitAsync(() => review.IsEnabled, "second draft ready to review");
                Click(review);
                Assert.Equal(1, draftChecks);
                Assert.Equal(Texts.T("downloads.collectLinks.stop"), stop.Content);
                Assert.False(submit.IsEnabled);

                if (useEscape) Escape();
                else Click(stop);
                Assert.True(stoppedToken.IsCancellationRequested);
                Assert.True(dialog.IsVisible);

                late.SetResult(Resolve(new[] { draft }));
                await BooruTestSupport.WaitAsync(() => review.IsEnabled, "canceled check settled");
                Assert.Equal(draft, editor.Text);
                Assert.False(editor.IsReadOnly);
                Assert.Equal(new[] { first, second }, rows.Items.Cast<DownloadLinkReviewRow>().Select(row => row.Entry));
                AssertSelection(false, true);
                Assert.False(submit.IsEnabled);
                Assert.False(result.IsCompleted); // No selection handed off to Downloads.

                Click(review);
                Assert.Equal(2, draftChecks);
                Assert.True(string.IsNullOrEmpty(editor.Text));
                Assert.Equal(new[] { first, second, draft }, rows.Items.Cast<DownloadLinkReviewRow>().Select(row => row.Entry));
                Assert.Equal(DownloadLinkState.Ready, rows.Items.Cast<DownloadLinkReviewRow>().Last().State);
                AssertSelection(false, true, true);
                Assert.True(submit.IsEnabled);
                Assert.False(result.IsCompleted);

                Escape();
                Assert.Null(await result); // Idle Escape still closes without submitting.

                T Find<T>(string id) where T : Control => dialog.GetVisualDescendants().OfType<T>()
                    .Single(control => AutomationProperties.GetAutomationId(control) == id);
                void AssertSelection(params bool[] expected) => Assert.Equal(expected,
                    rows.Items.Cast<DownloadLinkReviewRow>().Select(row => row.Selected));
                void Escape() => editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                late.TrySetResult([]);
                owner.Close();
            }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StoppingClipboardReadAllowsRetryBeforeTheOldReadReturns(bool useEscape)
        => BooruComponentDispatcher.Run(async () =>
        {
            const string first = "https://boards.4chan.org/g/thread/123";
            const string stale = "https://boards.4chan.org/g/thread/124";
            const string retry = "https://boards.4chan.org/g/thread/125";
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            // Only completed by this test, regardless of what the dialog does.
            var oldRead = new TaskCompletionSource<string?>();
            int reads = 0;
            var classified = new List<string>();
            using var dialog = new DownloadLinkCollectionWindow(first, (entries, _) =>
            {
                classified.AddRange(entries);
                return Task.FromResult(entries.Select(entry => (DownloadLinkResolution?)new DownloadLinkResolution(
                    DownloadLinkState.Ready, new(entry, "4chan", "g"))).ToArray());
            }, () => ++reads == 1 ? oldRead.Task : Task.FromResult<string?>(retry));
            Window owner = new() { Width = 900, Height = 650 };
            try
            {
                owner.Show();
                Task<string[]?> result = dialog.ShowDialog<string[]?>(owner);
                var editor = Find<TextBox>("DownloadsLinkCollectionDraft");
                var rows = Find<ListBox>("DownloadsLinkCollectionRows");
                var paste = Find<Button>("DownloadsLinkCollectionClipboard");
                var stop = Find<Button>("DownloadsLinkCollectionCancel");
                var submit = Find<Button>("DownloadsLinkCollectionSubmit");
                await BooruTestSupport.WaitAsync(() => submit.IsEnabled && rows.Items.Count == 1, "initial link reviewed");
                var earlierRow = Assert.Single(rows.Items.Cast<DownloadLinkReviewRow>());

                Click(paste);
                Assert.Equal(1, reads);
                Assert.False(paste.IsEnabled);
                Assert.Equal(Texts.T("downloads.collectLinks.stop"), stop.Content);

                if (useEscape) Escape();
                else Click(stop);
                await BooruTestSupport.WaitAsync(() => paste.IsEnabled, "clipboard action re-enabled while the old read is pending");
                Assert.False(oldRead.Task.IsCompleted);
                Assert.True(dialog.IsVisible);
                Assert.True(stop.IsEnabled);
                Assert.Equal(Texts.T("action.cancel"), stop.Content);
                Assert.False(editor.IsReadOnly);
                Assert.True(submit.IsEnabled);
                Assert.Same(earlierRow, Assert.Single(rows.Items.Cast<DownloadLinkReviewRow>()));

                Click(paste);
                await BooruTestSupport.WaitAsync(() => submit.IsEnabled && rows.Items.Count == 2, "fresh clipboard link reviewed");
                Assert.False(oldRead.Task.IsCompleted);
                Assert.Equal(2, reads);
                oldRead.SetResult(stale);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.Equal(new[] { first, retry }, classified);
                Assert.Equal(new[] { first, retry }, rows.Items.Cast<DownloadLinkReviewRow>().Select(row => row.Entry));
                Assert.True(paste.IsEnabled);
                Assert.True(submit.IsEnabled);
                Assert.False(result.IsCompleted);

                Escape();
                Assert.Null(await result);

                T Find<T>(string id) where T : Control => dialog.GetVisualDescendants().OfType<T>()
                    .Single(control => AutomationProperties.GetAutomationId(control) == id);
                void Escape() => editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                oldRead.TrySetResult(null);
                owner.Close();
            }
        });

    [Fact]
    public void ReviewShortcutRefreshesStaleButtonStateAndRespectsComposition() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string link = "https://boards.4chan.org/g/thread/123";
        int checks = 0;
        using var dialog = new DownloadLinkCollectionWindow(null, (entries, _) =>
        {
            checks++;
            return Task.FromResult(entries.Select(entry => (DownloadLinkResolution?)new DownloadLinkResolution(
                DownloadLinkState.Ready, new(entry, "4chan", "g"))).ToArray());
        }, () => Task.FromResult<string?>(null));
        Window owner = new();
        try
        {
            owner.Show();
            _ = dialog.ShowDialog<string[]?>(owner);
            TextBox editor = dialog.GetVisualDescendants().OfType<TextBox>()
                .Single(control => AutomationProperties.GetAutomationId(control) == "DownloadsLinkCollectionDraft");
            Button review = dialog.GetVisualDescendants().OfType<Button>()
                .Single(control => AutomationProperties.GetAutomationId(control) == "DownloadsLinkCollectionReview");
            editor.Text = link;
            review.IsEnabled = false; // The stale state left by a queued post-paste refresh.
            KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            KeyEventArgs shortcut = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Return, KeyModifiers = primary };
            editor.RaiseEvent(shortcut);
            await BooruTestSupport.WaitAsync(() => checks == 1 && string.IsNullOrEmpty(editor.Text), "shortcut reviewed the current draft");
            Assert.True(shortcut.Handled);
            Assert.True(review.IsEnabled == false); // No draft remains.

            editor.Text = link;
            review.IsEnabled = false;
            editor.UpdateLayout();
            TextPresenter presenter = Assert.Single(editor.GetVisualDescendants().OfType<TextPresenter>());
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "candidate");
            KeyEventArgs composing = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Return, KeyModifiers = primary };
            editor.RaiseEvent(composing);
            Dispatcher.UIThread.RunJobs();
            Assert.False(composing.Handled);
            Assert.Equal(1, checks);
            Assert.Equal(link, editor.Text);
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            owner.Close();
        }
    });

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
