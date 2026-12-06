using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class PostBookmarksDialogValidationTests
{
    private const string ThreadTitle = "Bookmark note validation fixture";
    private static readonly PostBookmarkKey Key = new(new ResourceId("4chan", "g", "7900"), "7901");

    [Fact]
    public void ValidNoteAfterOverflowClearsValidationStripAndMatchesSaveButton() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string profile = await CreateSeededProfileAsync(temp.Path, BooruComponentDispatcher.Cancellation);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        await host.SavePostBookmarkAsync(Key, "original note", 0, false, BooruComponentDispatcher.Cancellation);

        using (PostBookmarksDialog dialog = new(host, (_, _) => Task.FromResult(false)))
        {
            dialog.Show();
            await dialog.InitializeAsync();
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();

            Button open = dialog.FindControl<Button>("OpenTarget")!;
            Button save = dialog.FindControl<Button>("Save")!;
            TextBox note = dialog.FindControl<TextBox>("Note")!;
            TextBlock status = dialog.FindControl<TextBlock>("Status")!;
            TextBlock statusError = dialog.FindControl<TextBlock>("StatusError")!;
            Border errorStrip = dialog.FindControl<Border>("DialogFrameErrorStrip")!;
            ScrollViewer statusHost = dialog.FindControl<ScrollViewer>("StatusHost")!;
            ListBox list = dialog.FindControl<ListBox>("Bookmarks")!;

            await BooruTestSupport.WaitAsync(
                () => open.IsEnabled
                    && status.Text == Texts.T("bookmarks.available", ThreadTitle)
                    && list.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Text == Texts.T("bookmarks.available", ThreadTitle)),
                "loaded bookmark");
            Dispatcher.UIThread.RunJobs();

            Assert.False(errorStrip.IsVisible);
            Assert.True(statusHost.IsVisible);
            Assert.True(save.IsEnabled);
            Assert.True(save.Command!.CanExecute(null));

            // A normal valid edit keeps the loaded availability status intact.
            await EditNoteAsync(note, "valid draft");
            Assert.False(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.available", ThreadTitle), status.Text);
            Assert.True(statusHost.IsVisible);
            Assert.True(save.IsEnabled);

            string tooLong = new('a', 8_001);
            await EditNoteAsync(note, tooLong);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.invalidNote"), statusError.Text);
            Assert.Equal(Texts.T("bookmarks.invalidNote"), status.Text);
            Assert.False(statusHost.IsVisible);
            Assert.False(save.IsEnabled);
            Assert.False(save.Command!.CanExecute(null));

            // Deleting one character makes the note valid again; error strip and Save match without saving or reloading.
            await EditNoteAsync(note, tooLong[..8_000]);
            Assert.False(errorStrip.IsVisible);
            Assert.Equal(string.Empty, statusError.Text);
            Assert.Equal(string.Empty, status.Text);
            Assert.False(statusHost.IsVisible);
            Assert.True(save.IsEnabled);
            Assert.True(save.Command!.CanExecute(null));

            PostBookmarkSnapshot snapshot = await host.ReadPostBookmarksAsync(BooruComponentDispatcher.Cancellation);
            Assert.Equal(1, snapshot.Revision);
            Assert.Equal("original note", Assert.Single(snapshot.Bookmarks).Note);
        }
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public void ValidNoteAfterOverflowRestoresRemovedDraftNoticeForExternallyRemovedBookmark() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string profile = await CreateSeededProfileAsync(temp.Path, BooruComponentDispatcher.Cancellation);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        await host.SavePostBookmarkAsync(Key, "original note", 0, false, BooruComponentDispatcher.Cancellation);

        using (PostBookmarksDialog dialog = new(host, (_, _) => Task.FromResult(false)))
        {
            dialog.Show();
            await dialog.InitializeAsync(Key);
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();

            Button save = dialog.FindControl<Button>("Save")!;
            Button reload = dialog.FindControl<Button>("Reload")!;
            TextBox note = dialog.FindControl<TextBox>("Note")!;
            TextBlock status = dialog.FindControl<TextBlock>("Status")!;
            TextBlock statusError = dialog.FindControl<TextBlock>("StatusError")!;
            Border errorStrip = dialog.FindControl<Border>("DialogFrameErrorStrip")!;
            ScrollViewer statusHost = dialog.FindControl<ScrollViewer>("StatusHost")!;

            Assert.Equal(Texts.T("bookmarks.available", ThreadTitle), status.Text);
            Assert.True(save.IsEnabled);

            await host.RemovePostBookmarkAsync(Key, 1, BooruComponentDispatcher.Cancellation);
            reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(
                () => reload.IsEnabled && status.Text == Texts.T("bookmarks.removedDraft"),
                "externally removed bookmark reload");
            Dispatcher.UIThread.RunJobs();

            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.removedDraft"), statusError.Text);
            Assert.False(save.IsEnabled);
            Assert.False(save.Command!.CanExecute(null));

            string tooLong = new('a', 8_001);
            await EditNoteAsync(note, tooLong);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.invalidNote"), statusError.Text);
            Assert.Equal(Texts.T("bookmarks.invalidNote"), status.Text);
            Assert.False(statusHost.IsVisible);
            Assert.False(save.IsEnabled);
            Assert.False(save.Command!.CanExecute(null));

            await EditNoteAsync(note, tooLong[..8_000]);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.removedDraft"), statusError.Text);
            Assert.Equal(Texts.T("bookmarks.removedDraft"), status.Text);
            Assert.False(statusHost.IsVisible);
            Assert.False(save.IsEnabled);
            Assert.False(save.Command!.CanExecute(null));
        }
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public void ValidNoteAfterOverflowRestoresConflictNoticeWhenSaveConflicted() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string profile = await CreateSeededProfileAsync(temp.Path, BooruComponentDispatcher.Cancellation);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        await host.SavePostBookmarkAsync(Key, "original note", 0, false, BooruComponentDispatcher.Cancellation);

        using (PostBookmarksDialog dialog = new(host, (_, _) => Task.FromResult(false)))
        {
            dialog.Show();
            await dialog.InitializeAsync();
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();

            Button open = dialog.FindControl<Button>("OpenTarget")!;
            Button save = dialog.FindControl<Button>("Save")!;
            Button reload = dialog.FindControl<Button>("Reload")!;
            TextBox note = dialog.FindControl<TextBox>("Note")!;
            TextBlock status = dialog.FindControl<TextBlock>("Status")!;
            TextBlock statusError = dialog.FindControl<TextBlock>("StatusError")!;
            Border errorStrip = dialog.FindControl<Border>("DialogFrameErrorStrip")!;
            ScrollViewer statusHost = dialog.FindControl<ScrollViewer>("StatusHost")!;
            ListBox list = dialog.FindControl<ListBox>("Bookmarks")!;

            await BooruTestSupport.WaitAsync(
                () => open.IsEnabled
                    && status.Text == Texts.T("bookmarks.available", ThreadTitle)
                    && list.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Text == Texts.T("bookmarks.available", ThreadTitle)),
                "loaded bookmark");
            Dispatcher.UIThread.RunJobs();

            await host.SavePostBookmarkAsync(Key, "updated elsewhere", 1, true, BooruComponentDispatcher.Cancellation);
            await EditNoteAsync(note, "stale local draft");
            Assert.True(save.Command!.CanExecute(null));
            save.Command.Execute(null);
            await BooruTestSupport.WaitAsync(
                () => reload.IsEnabled && status.Text == Texts.T("bookmarks.conflict"),
                "bookmark save conflict");
            Dispatcher.UIThread.RunJobs();

            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.conflict"), statusError.Text);
            Assert.False(save.IsEnabled);
            Assert.False(save.Command!.CanExecute(null));

            string tooLong = new('a', 8_001);
            await EditNoteAsync(note, tooLong);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.invalidNote"), statusError.Text);
            Assert.Equal(Texts.T("bookmarks.invalidNote"), status.Text);
            Assert.False(statusHost.IsVisible);
            Assert.False(save.IsEnabled);
            Assert.False(save.Command!.CanExecute(null));

            await EditNoteAsync(note, tooLong[..8_000]);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.conflict"), statusError.Text);
            Assert.Equal(Texts.T("bookmarks.conflict"), status.Text);
            Assert.False(statusHost.IsVisible);
            Assert.False(save.IsEnabled);
            Assert.False(save.Command!.CanExecute(null));

            PostBookmarkSnapshot snapshot = await host.ReadPostBookmarksAsync(BooruComponentDispatcher.Cancellation);
            Assert.Equal(2, snapshot.Revision);
            Assert.Equal("updated elsewhere", Assert.Single(snapshot.Bookmarks).Note);
        }
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public void ValidNoteAfterOverflowRestoresConflictNoticeForDraftKeptOnReload() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        CancellationToken token = BooruComponentDispatcher.Cancellation;
        string profile = await CreateSeededProfileAsync(temp.Path, token);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        await host.SavePostBookmarkAsync(Key, "original note", 0, false, token);

        using (PostBookmarksDialog dialog = new(host, (_, _) => Task.FromResult(false)))
        {
            dialog.Show();
            await dialog.InitializeAsync(Key);
            Dispatcher.UIThread.RunJobs();

            Button save = dialog.FindControl<Button>("Save")!;
            Button reload = dialog.FindControl<Button>("Reload")!;
            TextBox note = dialog.FindControl<TextBox>("Note")!;
            TextBlock status = dialog.FindControl<TextBlock>("Status")!;
            TextBlock statusError = dialog.FindControl<TextBlock>("StatusError")!;
            Border errorStrip = dialog.FindControl<Border>("DialogFrameErrorStrip")!;
            ScrollViewer statusHost = dialog.FindControl<ScrollViewer>("StatusHost")!;

            Assert.Equal(Texts.T("bookmarks.available", ThreadTitle), status.Text);
            await EditNoteAsync(note, "local draft");
            await host.SavePostBookmarkAsync(Key, "updated elsewhere", 1, true, token);

            reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(
                () => reload.IsEnabled && status.Text == Texts.T("bookmarks.conflict"),
                "existing bookmark reloaded with local draft");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("local draft", note.Text);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.conflict"), statusError.Text);
            Assert.True(save.IsEnabled);
            Assert.True(save.Command!.CanExecute(null));

            string tooLong = new('a', 8_001);
            await EditNoteAsync(note, tooLong);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.invalidNote"), statusError.Text);
            Assert.Equal(Texts.T("bookmarks.invalidNote"), status.Text);
            Assert.False(statusHost.IsVisible);
            Assert.False(save.IsEnabled);
            Assert.False(save.Command!.CanExecute(null));

            await EditNoteAsync(note, tooLong[..8_000]);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(Texts.T("bookmarks.conflict"), statusError.Text);
            Assert.Equal(Texts.T("bookmarks.conflict"), status.Text);
            Assert.False(statusHost.IsVisible);
            Assert.True(save.IsEnabled);
            Assert.True(save.Command!.CanExecute(null));

            PostBookmarkSnapshot snapshot = await host.ReadPostBookmarksAsync(token);
            Assert.Equal(2, snapshot.Revision);
            Assert.Equal("updated elsewhere", Assert.Single(snapshot.Bookmarks).Note);
        }
        Dispatcher.UIThread.RunJobs();
    });

    private static async Task<string> CreateSeededProfileAsync(string root, CancellationToken token)
    {
        string profile = Path.Combine(root, "profile");
        Directory.CreateDirectory(profile);
        new Config
        {
            DownloadPath = Path.Combine(root, "downloads"),
            DownloadsPaused = true,
            SaveUrlsOnExit = false,
            AutomaticUpdateChecks = false,
            MinimumFreeSpaceGiB = 0
        }.SaveConfig(profile);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (MeowChan.Archive.ArchiveCatalog catalog = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile, lease, token))
        {
            await catalog.CaptureAsync(
                new CapturedThreadSnapshot(
                    Key.Thread,
                    "https://offline.invalid/g/thread/7900",
                    ThreadTitle,
                    ThreadSourceState.Archived,
                    DateTimeOffset.UtcNow,
                    Path.Combine(profile, "media"),
                    [new CapturedPost(Key.Post, 0, PostFieldPresence.Html, Html: "<p>Exact local post.</p>")]),
                token);
        }
        return profile;
    }

    private static async Task EditNoteAsync(TextBox note, string text)
    {
        bool changed = false;
        void OnChanged(object? sender, TextChangedEventArgs args)
        {
            if (note.Text == text) changed = true;
        }
        note.TextChanged += OnChanged;
        try
        {
            note.Text = text;
            await BooruTestSupport.WaitAsync(() => changed, "bookmark note text change");
            Dispatcher.UIThread.RunJobs();
        }
        finally { note.TextChanged -= OnChanged; }
    }
}
