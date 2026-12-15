using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class PostBookmarksDialogValidationTests
{
    private const string ThreadTitle = "Bookmark note validation fixture";
    private static readonly PostBookmarkKey BookmarkKey = new(new ResourceId("4chan", "g", "7900"), "7901");

    [Fact]
    public void ValidNoteAfterOverflowClearsValidationStripAndMatchesSaveButton() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string profile = await CreateSeededProfileAsync(temp.Path, BooruComponentDispatcher.Cancellation);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        await host.SavePostBookmarkAsync(BookmarkKey, "original note", 0, false, BooruComponentDispatcher.Cancellation);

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
    public void FlyoutRetainsAnOrphanedDraftWithoutRecreatingTheBookmark() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        CancellationToken token = BooruComponentDispatcher.Cancellation;
        string profile = await CreateSeededProfileAsync(temp.Path, token);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        await host.SavePostBookmarkAsync(BookmarkKey, "original note", 0, false, token);
        Button trigger = new();
        Window window = new() { Content = trigger };
        window.Show();
        try
        {
            using PostBookmarkPopover editor = new(host, BookmarkKey, trigger, trigger);
            await editor.ShowAsync();
            Button save = FlyoutControl<Button>(editor, "PostBookmarkSave");
            Button retry = FlyoutControl<Button>(editor, "PostBookmarkRetry");
            TextBlock status = FlyoutControl<TextBlock>(editor, "PostBookmarkStatus");
            Assert.True(save.IsEnabled);
            Assert.False(retry.IsVisible);

            await host.RemovePostBookmarkAsync(BookmarkKey, 1, token);
            editor.Note.Text = "draft on removed bookmark";
            Click(save);
            await BooruTestSupport.WaitAsync(() => retry.IsVisible && retry.IsEnabled, "bookmark revision conflict");
            Assert.Equal(Texts.T("bookmarks.conflict"), status.Text);
            Assert.False(save.IsEnabled);
            Click(retry);
            await BooruTestSupport.WaitAsync(() => status.Text == Texts.T("bookmarks.removedDraft"), "externally removed bookmark");
            Assert.Equal("draft on removed bookmark", editor.Note.Text);
            Assert.False(save.IsEnabled);
            Assert.False(retry.IsVisible);
            Assert.False(FlyoutControl<Button>(editor, "PostBookmarkRemove").IsVisible);

            editor.Note.Text = new string('a', 8_001);
            Assert.False(save.IsEnabled);
            Assert.True(FlyoutControl<TextBlock>(editor, "PostBookmarkCount").Classes.Contains("workspace-error"));
            editor.Note.Text = new string('a', 8_000);
            Assert.Equal(Texts.T("bookmarks.removedDraft"), status.Text);
            Assert.False(save.IsEnabled);
            Assert.Empty((await host.ReadPostBookmarksAsync(token)).Bookmarks);
        }
        finally { window.Close(); }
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
        await host.SavePostBookmarkAsync(BookmarkKey, "original note", 0, false, BooruComponentDispatcher.Cancellation);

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

            await host.SavePostBookmarkAsync(BookmarkKey, "updated elsewhere", 1, true, BooruComponentDispatcher.Cancellation);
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
    public void MinimumSizeStackedLayoutKeepsNoteUsableAndActionsOnOneRowInGerman() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("de");
        try
        {
            using TempDirectory temp = new();
            string profile = await CreateSeededProfileAsync(temp.Path, BooruComponentDispatcher.Cancellation);
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            await host.SavePostBookmarkAsync(BookmarkKey, "original note", 0, false, BooruComponentDispatcher.Cancellation);

            using (PostBookmarksDialog dialog = new(host, (_, _) => Task.FromResult(false)))
            {
                dialog.Show();
                await dialog.InitializeAsync();
                Settle(dialog);

                Button open = dialog.FindControl<Button>("OpenTarget")!;
                Button remove = dialog.FindControl<Button>("Remove")!;
                TextBlock status = dialog.FindControl<TextBlock>("Status")!;
                TextBlock noteLabel = dialog.FindControl<TextBlock>("NoteLabel")!;
                TextBox note = dialog.FindControl<TextBox>("Note")!;
                ListBox list = dialog.FindControl<ListBox>("Bookmarks")!;
                Grid populated = dialog.FindControl<Grid>("BookmarksPopulated")!;
                Border detail = dialog.FindControl<Border>("BookmarksDetail")!;
                Border header = dialog.FindControl<Border>("DialogFrameHeader")!;
                ScrollViewer body = dialog.FindControl<ScrollViewer>("DialogFrameBody")!;
                Border footer = dialog.FindControl<Border>("DialogFrameFooter")!;

                await BooruTestSupport.WaitAsync(
                    () => open.IsEnabled && status.Text == Texts.T("bookmarks.available", ThreadTitle),
                    "loaded bookmark for minimum-size check");
                Settle(dialog);

                Size minimum = WorkspaceMetrics.DialogMinimumSize(DialogSize.L);
                Resize(dialog, minimum);

                // Stacked layout uses 2*:3*, keeps at least 3 lines for Note without colliding with NoteLabel,
                // places Open and Remove on one line, and keeps header/body/footer non-overlapping inside 480x400.
                Assert.Single(populated.ColumnDefinitions);
                Assert.Equal(2, populated.RowDefinitions.Count);
                Assert.Equal(new GridLength(2, GridUnitType.Star), populated.RowDefinitions[0].Height);
                Assert.Equal(new GridLength(3, GridUnitType.Star), populated.RowDefinitions[1].Height);
                Assert.Equal(0, Grid.GetColumn(detail));
                Assert.Equal(1, Grid.GetRow(detail));
                Assert.Equal(ScrollBarVisibility.Auto, body.VerticalScrollBarVisibility);
                Assert.True(note.MinHeight >= 72);
                Assert.True(note.Bounds.Height >= 72, $"Expected at least 3 lines (>= 72 DIP) for Note, got {note.Bounds.Height:0.##} DIP.");

                Point labelPos = Assert.IsType<Point>(noteLabel.TranslatePoint(default, detail));
                Point notePos = Assert.IsType<Point>(note.TranslatePoint(default, detail));
                Assert.True(notePos.Y >= labelPos.Y + noteLabel.Bounds.Height - 0.5,
                    $"Note ({notePos.Y:0.##}) overlapped NoteLabel ({labelPos.Y:0.##} + {noteLabel.Bounds.Height:0.##}).");
                Assert.True(notePos.Y + note.Bounds.Height <= detail.Bounds.Height + 0.5,
                    $"Note bottom ({notePos.Y + note.Bounds.Height:0.##}) overflowed detail card ({detail.Bounds.Height:0.##}).");

                Point openPos = Assert.IsType<Point>(open.TranslatePoint(default, detail));
                Point removePos = Assert.IsType<Point>(remove.TranslatePoint(default, detail));
                Assert.True(Math.Abs(openPos.Y - removePos.Y) <= 1,
                    $"OpenTarget (Y={openPos.Y:0.##}) and Remove (Y={removePos.Y:0.##}) did not stay on one line.");
                Assert.True(openPos.X + open.Bounds.Width <= removePos.X + 0.5,
                    $"OpenTarget ({openPos.X + open.Bounds.Width:0.##}) overlapped Remove ({removePos.X:0.##}).");

                Point headerPos = Assert.IsType<Point>(header.TranslatePoint(default, dialog));
                Point bodyPos = Assert.IsType<Point>(body.TranslatePoint(default, dialog));
                Point footerPos = Assert.IsType<Point>(footer.TranslatePoint(default, dialog));
                Assert.True(headerPos.Y + header.Bounds.Height <= bodyPos.Y + 0.5);
                Assert.True(bodyPos.Y + body.Bounds.Height <= footerPos.Y + 0.5);
                Assert.True(footerPos.Y + footer.Bounds.Height <= dialog.Bounds.Height + 0.5);

                // A taller narrow window stays stacked 2*:3* without outer scrolling and gives detail more height than the list.
                Resize(dialog, new Size(minimum.Width, 600));
                Assert.Equal(ScrollBarVisibility.Disabled, body.VerticalScrollBarVisibility);
                Assert.Equal(new GridLength(2, GridUnitType.Star), populated.RowDefinitions[0].Height);
                Assert.Equal(new GridLength(3, GridUnitType.Star), populated.RowDefinitions[1].Height);
                Assert.True(detail.Bounds.Height > list.Bounds.Height);
                Assert.True(note.Bounds.Height >= 72);

                // Widening back restores the side-by-side layout and unbounded list height.
                Resize(dialog, WorkspaceMetrics.DialogPreferredSize(DialogSize.L));
                Assert.Equal(2, populated.ColumnDefinitions.Count);
                Assert.Single(populated.RowDefinitions);
                Assert.Equal(ScrollBarVisibility.Disabled, body.VerticalScrollBarVisibility);
                Assert.True(double.IsPositiveInfinity(list.MaxHeight));

                // Escape closes an unmodified dialog cleanly.
                KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                dialog.RaiseEvent(escape);
                Dispatcher.UIThread.RunJobs();
                Assert.True(escape.Handled);
                Assert.False(dialog.IsVisible);
            }
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }

        static void Settle(Window window)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        static void Resize(Window window, Size size)
        {
            window.PlatformImpl!.Resize(size, WindowResizeReason.User);
            Settle(window);
        }
    });

    [Fact]
    public void FlyoutRetryKeepsDraftAndUsesTheFreshRevisionOnExplicitSave() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        CancellationToken token = BooruComponentDispatcher.Cancellation;
        string profile = await CreateSeededProfileAsync(temp.Path, token);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        await host.SavePostBookmarkAsync(BookmarkKey, "original note", 0, false, token);
        Button trigger = new();
        Window window = new() { Content = trigger };
        window.Show();
        try
        {
            using PostBookmarkPopover editor = new(host, BookmarkKey, trigger, trigger);
            await editor.ShowAsync();
            Button save = FlyoutControl<Button>(editor, "PostBookmarkSave");
            Button retry = FlyoutControl<Button>(editor, "PostBookmarkRetry");
            TextBlock status = FlyoutControl<TextBlock>(editor, "PostBookmarkStatus");
            TextBlock count = FlyoutControl<TextBlock>(editor, "PostBookmarkCount");
            await host.SavePostBookmarkAsync(BookmarkKey, "updated elsewhere", 1, true, token);
            editor.Note.Text = "local draft";
            Click(save);
            await BooruTestSupport.WaitAsync(() => retry.IsVisible && retry.IsEnabled, "bookmark revision conflict");
            Assert.Equal(Texts.T("bookmarks.conflict"), status.Text);
            Assert.False(save.IsEnabled);

            Click(retry);
            await BooruTestSupport.WaitAsync(() => save.IsEnabled, "reloaded bookmark ready to save");
            Assert.Equal("local draft", editor.Note.Text);
            Assert.False(retry.IsVisible);

            string limit = string.Concat(Enumerable.Repeat("🐱", 8_000));
            editor.Note.Text = limit + "a";
            Assert.Equal(Texts.T("bookmarks.flyout.count", 8_001, 8_000), count.Text);
            Assert.False(save.IsEnabled);
            editor.Note.Text = limit;
            Assert.Equal(Texts.T("bookmarks.flyout.count", 8_000, 8_000), count.Text);
            Assert.True(save.IsEnabled);

            Assert.Equal("updated elsewhere", Assert.Single((await host.ReadPostBookmarksAsync(token)).Bookmarks).Note);
            editor.Note.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.Control });
            Assert.True(await editor.Result.WaitAsync(token));
            PostBookmarkSnapshot snapshot = await host.ReadPostBookmarksAsync(token);
            Assert.Equal(3, snapshot.Revision);
            Assert.Equal(limit, Assert.Single(snapshot.Bookmarks).Note);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void FlyoutKeepsMultilineDraftAcrossDismissalAndRestoresFocusAfterSave() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        CancellationToken token = BooruComponentDispatcher.Cancellation;
        string profile = await CreateSeededProfileAsync(temp.Path, token);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Button trigger = new() { Content = "Post", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Window window = new() { Content = trigger, Width = 620, Height = 500 };
        window.Show();
        try
        {
            // Headless Show queues activation, which sets the window's focus scope.
            ContextGestures.Settle(window);
            Assert.True(window.IsActive);
            Assert.True(trigger.Focus(NavigationMethod.Tab));
            Assert.Same(trigger, window.FocusManager?.GetFocusedElement());

            using (PostBookmarkPopover editor = new(host, BookmarkKey, trigger, trigger))
            {
                await editor.ShowAsync();
                AssertEditorReceivesKeys(editor);
                Point noteCenter = new(editor.Note.Bounds.Width / 2, editor.Note.Bounds.Height / 2);
                Point pointerInside = Assert.IsType<Point>(editor.Note.TranslatePoint(noteCenter, window));
                window.MouseMove(pointerInside);
                Assert.True(editor.Flyout.IsOpen);

                double initialHeight = editor.Note.Bounds.Height;
                editor.Note.Text = string.Join("\n", Enumerable.Repeat("More text", 30));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.InRange(editor.Note.Bounds.Height, initialHeight + 1, editor.Note.MaxHeight);

                editor.Note.Text = "first line";
                editor.Note.CaretIndex = editor.Note.Text.Length;
                AssertEditorReceivesKeys(editor);
                Press(PhysicalKey.Enter, RawInputModifiers.Shift);
                Assert.Equal("first line\n", editor.Note.Text);

                Press(PhysicalKey.Escape);
                Assert.True(editor.Flyout.IsOpen);
                Button keep = FlyoutControl<Button>(editor, "PostBookmarkKeepEditing");
                Assert.True(keep.IsVisible);
                Click(keep);
                Assert.Equal("first line\n", editor.Note.Text);
                AssertEditorReceivesKeys(editor);
                Assert.Empty((await host.ReadPostBookmarksAsync(token)).Bookmarks);

                editor.Flyout.Hide();
                Assert.True(editor.Flyout.IsOpen);
                Button discard = FlyoutControl<Button>(editor, "PostBookmarkConfirm");
                Assert.True(discard.IsVisible);
                Click(discard);
                Assert.False(await editor.Result.WaitAsync(token));
                Assert.Same(trigger, window.FocusManager?.GetFocusedElement());
            }

            using (PostBookmarkPopover editor = new(host, BookmarkKey, trigger, trigger))
            {
                await editor.ShowAsync();
                AssertEditorReceivesKeys(editor);
                window.KeyTextInput("first line");
                Press(PhysicalKey.Enter, RawInputModifiers.Shift);
                window.KeyTextInput("second line");
                Assert.Equal("first line\nsecond line", editor.Note.Text);
                Press(PhysicalKey.Enter);
                Assert.True(await editor.Result.WaitAsync(token));
                Assert.Same(trigger, window.FocusManager?.GetFocusedElement());
                Assert.Equal("first line\nsecond line", Assert.Single((await host.ReadPostBookmarksAsync(token)).Bookmarks).Note);
            }

            using (PostBookmarkPopover editor = new(host, BookmarkKey, trigger, trigger))
            {
                await editor.ShowAsync();
                AssertEditorReceivesKeys(editor);
                Press(PhysicalKey.Escape);
                Assert.True(editor.Result.IsCompletedSuccessfully);
                Assert.False(await editor.Result);
            }
        }
        finally { window.Close(); }

        void AssertEditorReceivesKeys(PostBookmarkPopover editor)
        {
            ContextGestures.Settle(window);
            Assert.True(window.IsActive);
            Assert.True(editor.Flyout.IsOpen);
            Assert.Same(trigger, editor.Flyout.Target);
            var popup = Assert.Single(window.OpenedPopups, popup => ReferenceEquals(popup.PlacementTarget, trigger));
            Assert.True(popup.IsOpen && popup.IsUsingOverlayLayer);
            Assert.Same(window, TopLevel.GetTopLevel(editor.Note));
            Assert.Same(editor.Note, window.FocusManager?.GetFocusedElement());
        }

        void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPressQwerty(key, modifiers);
            window.KeyReleaseQwerty(key, modifiers);
        }
    });

    [Fact]
    public void ReaderPostAndBookmarkListAnchorTheSameEditorInANarrowReader() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        CancellationToken token = BooruComponentDispatcher.Cancellation;
        string profile = await CreateSeededProfileAsync(temp.Path, token);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        ArchivePage page = new(host.OpenArchiveReaderAsync, (_, _) => Task.CompletedTask, _ => { }) { IsAvailable = true };
        Control reader = page.DetachReader();
        Window window = new() { Content = reader, Width = 620, Height = 540 };
        PostBookmarkPopover? current = null;
        page.EditPostBookmark = async (target, anchor) =>
        {
            Assert.Equal(BookmarkKey, target);
            Assert.NotNull(anchor);
            using PostBookmarkPopover editor = new(host, target, anchor, anchor);
            current = editor;
            await editor.ShowAsync();
            return await editor.Result;
        };
        window.Show();
        try
        {
            Assert.True(await page.OpenPostBookmarkAsync(BookmarkKey, () => { }, token));
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.FocusedBookmarkAnchor is ReaderPostItem;
            }, "materialized post card");
            ReaderPostItem card = Assert.IsType<ReaderPostItem>(page.FocusedBookmarkAnchor);
            ContextMenu menu = page.BuildPostMenu(Assert.IsType<ArchivePostRow>(card.DataContext), card);
            MenuItem bookmark = Assert.Single(menu.Items.OfType<MenuItem>(), item =>
                AutomationProperties.GetAutomationId(item) == "post-bookmarks.edit-post");
            Assert.True(bookmark.Command!.CanExecute(bookmark.CommandParameter));
            bookmark.Command.Execute(bookmark.CommandParameter);
            await BooruTestSupport.WaitAsync(() => current?.Note.IsEnabled == true && current.Flyout.IsOpen, "post editor open");
            PostBookmarkPopover fromPost = current!;
            Assert.Same(card, fromPost.Flyout.Target);
            fromPost.Note.Text = "saved from post";
            Click(FlyoutControl<Button>(fromPost, "PostBookmarkSave"));
            Assert.True(await fromPost.Result.WaitAsync(token));

            Assert.True(page.CanShowReaderBookmarks);
            await page.ShowReaderBookmarksAsync(host.ReadPostBookmarksAsync);
            ListBox list = reader.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "ReaderPostBookmarkList");
            Button edit = reader.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "ReaderPostBookmarkEdit");
            Assert.True(edit.Command!.CanExecute(null));
            edit.Command.Execute(null);
            await BooruTestSupport.WaitAsync(() => current != fromPost && current?.Note.IsEnabled == true
                && current.Flyout.IsOpen, "bookmark list editor open");
            PostBookmarkPopover fromList = current!;
            Assert.Same(edit, fromList.Flyout.Target);
            Assert.Equal("saved from post", fromList.Note.Text);
            Assert.Empty(window.OwnedWindows);
            fromList.Note.Text = "edited from list";
            Click(FlyoutControl<Button>(fromList, "PostBookmarkSave"));
            Assert.True(await fromList.Result.WaitAsync(token));
            await BooruTestSupport.WaitAsync(() => list.SelectedItem is PostBookmark { Note: "edited from list" },
                "bookmark list refreshed after edit");
        }
        finally
        {
            current?.Dispose();
            page.EndLifetime();
            window.Close();
        }
    });

    private static T FlyoutControl<T>(PostBookmarkPopover editor, string name) where T : Control =>
        editor.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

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
                    BookmarkKey.Thread,
                    "https://offline.invalid/g/thread/7900",
                    ThreadTitle,
                    ThreadSourceState.Archived,
                    DateTimeOffset.UtcNow,
                    Path.Combine(profile, "media"),
                    [new CapturedPost(BookmarkKey.Post, 0, PostFieldPresence.Html, Html: "<p>Exact local post.</p>")]),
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
