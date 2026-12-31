using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

// MEOWCHAN_MEDIA_PAGE_ONLY, third part (MEDIA103-NAV P0): Medien -> "show in thread" -> archive -> back to the same Medien view,
// in a real MainWindow: T and the context menu, the return button and Alt+Left, a duplicate's occurrence, a tile that is gone,
// a file without a post, the gallery's own way back, text input keeping Alt+Left, and a jump overtaken by leaving the archive.
internal static partial class MediaPageChecks
{
    private const int ReturnThreads = 30;

    private static async Task ReturnPathAsync(MainWindow owner, string profile)
    {
        new Config { DownloadsPaused = true, SaveUrlsOnExit = false, CloseToTray = false, MinimizeToTray = false, WorkspaceMode = "Simple" }.SaveConfig(profile);
        await SeedReturnAsync(profile);
        await using DesktopSessionHost session = new(profile, Array.Empty<IImageBoard>());
        await using MainWindow shell = new(session) { Width = 1400, Height = 900 };
        Exception? failureBeforeCleanup = null;
        try
        {
            shell.Show(owner);
            await UntilAsync(() => session.State == DesktopSessionState.Ready && shell.FindControl<Button>("AddUrlButton")!.IsEnabled);
            Button mediaNavigation = shell.FindControl<Button>("MediaNavigationButton")!;
            await UntilAsync(() => mediaNavigation.IsVisible && mediaNavigation.IsEffectivelyEnabled);
            mediaNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContentControl mediaHost = shell.FindControl<ContentControl>("MediaPageHost")!;
            ContentControl archiveHost = shell.FindControl<ContentControl>("ArchivePageHost")!;
            await UntilAsync(() => mediaHost.IsVisible && mediaHost.Content is MediaPage);
            MediaPage page = (MediaPage)mediaHost.Content!;
            await WaitForMediaIndexAsync(page);
            Require(page.Tiles.Count == ReturnThreads + 2, "The return fixture must give " + (ReturnThreads + 2) + " tiles: " + page.Tiles.Count);
            ArchivePage archive = shell.ArchivePage;
            Button mediaReturn = archive.FindControl<Button>("ArchiveMediaReturn")!, galleryReturn = archive.FindControl<Button>("ArchiveGalleryReturn")!;
            ListBox posts = archive.FindControl<ListBox>("ArchivePosts")!;
            MediaTilePanel panel = page.Grid.GetVisualDescendants().OfType<MediaTilePanel>().Single();
            ComboBox sort = C<ComboBox>(page, "MediaSort");
            TextBox name = C<TextBox>(page, "MediaNameFilter");
            TextBlock note = C<TextBlock>(page, "MediaSelectionNote");
            shell.Activate();
            await UntilAsync(() => shell.IsActive);

            int IndexOf(string file) => page.Tiles.Select((tile, index) => (tile, index)).Single(pair => pair.tile.Occurrences.Any(entry => entry.Name == file)).index;
            string? Selected() => page.Grid.SelectedItem is MediaLibraryTileRow row ? row.Entry.Name : null;
            bool FocusOn(int index) => shell.FocusManager?.GetFocusedElement() is Control focused
                && page.Grid.ContainerFromIndex(index) is Control container && (focused == container || focused.GetVisualAncestors().Contains(container));
            string? ReaderPost() => (posts.SelectedItem as ArchivePostRow)?.Id;
            void Key(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
                target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
            Control Tile(int index) => page.Grid.ContainerFromIndex(index) as Control ?? throw new InvalidOperationException("Tile " + index + " is not realized.");
            ContentControl readerHost = shell.FindControl<ContentControl>("ReaderHost")!;
            ListBox threadCards = archive.FindControl<ListBox>("ArchiveThreads")!;
            async Task InArchiveAsync(string thread, string post, bool largeReader = true)
            {
                await UntilAsync(() => archiveHost.IsVisible && archive.CurrentThread?.Summary.Id.Thread == thread && ReaderPost() == post);
                Require(!mediaHost.IsVisible, "The Medien page must be hidden behind the archive.");
                if (!largeReader) return;
                // The jump opens the reader first. The list reveals the exact thread
                // when it is visible, including when a search has to be replaced.
                await UntilAsync(() => readerHost.IsVisible && posts.GetVisualAncestors().Contains(readerHost)
                    && shell.FocusManager?.GetFocusedElement() is Visual focused && focused.GetSelfAndVisualAncestors().Contains(readerHost));
                try
                {
                    await UntilAsync(() => archive.IsThreadListVisible && !archive.IsSearchLoading
                        && threadCards.SelectedItems!.OfType<ArchiveThreadRow>().Select(row => row.Summary.Id.Thread).SequenceEqual(new[] { thread }));
                }
                catch (TimeoutException error)
                {
                    throw new InvalidOperationException($"Reader list must select {thread} at {shell.Width}: "
                        + $"edge={archive.ArchiveThreadListEdgePreference}, visible={archive.IsThreadListVisible}, "
                        + $"loading={archive.IsSearchLoading}, rows={threadCards.ItemCount}, selected={threadCards.SelectedIndex}.", error);
                }
                Require(archive.CurrentThread?.Summary.Id.Thread == thread && ReaderPost() == post,
                    "Revealing the single selected thread must preserve the reader's post.");
            }
            async Task BackOnMediaAsync()
            {
                await UntilAsync(() => mediaHost.IsVisible && !archiveHost.IsVisible);
                await shell.MediaReturnTask.WaitAsync(Deadline);
                Require(!shell.MediaReturnAvailableForTests && !mediaReturn.IsVisible, "The return point must end with the return.");
            }

            // 1. T from a scrolled, sorted and filtered view; Alt+Left from a post brings back the same view.
            sort.SelectedIndex = 1; // newest first
            name.Text = "r-";
            await UntilAsync(() => page.Tiles.Count == ReturnThreads);
            panel.RestoreAnchor(panel.Columns * 2, -40);
            await UntilAsync(() => panel.CaptureAnchor() is { Index: > 0 });
            (int Index, double Offset) anchor = panel.CaptureAnchor()!.Value;
            int chosen = anchor.Index + 1;
            string chosenName = page.Tiles[chosen].Entry.Name;
            await ClickTileAsync(page, shell, chosen);
            Require(Selected() == chosenName, "The click did not select " + chosenName);
            anchor = panel.CaptureAnchor()!.Value; // a click can nudge a partly visible row into view
            MediaLibraryEntry target = page.Tiles[chosen].Entry;
            // The post reader opens over Media, preserving both the grid place and the Archive's search.
            TextBox archiveSearch = archive.FindControl<TextBox>("ArchiveSearchText")!;
            archiveSearch.Text = "preserved archive query";
            await UntilAsync(() => page.PostDock is { HasPost: true } && page.PanelRow?.Entry == target);
            Key(Tile(chosen), Avalonia.Input.Key.P);
            await UntilAsync(() => page.PostDock?.Replies.Opening?.Post.PostId == target.PostId);
            Control OpeningRow() => page.PostDock!.Replies.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(row => row.DataContext is InspectorRecentPost { Id: "opening" });
            Key(OpeningRow(), Avalonia.Input.Key.Enter);
            await UntilAsync(() => readerHost.IsVisible && ReaderPost() == target.PostId);
            Button origin = archive.FindControl<Button>("ArchiveCloseReader")!;
            HeaderBar originHeader = archive.FindControl<HeaderBar>("ReaderHeaderBar")!;
            await UntilAsync(() => origin.IsEffectivelyVisible && origin.Bounds.Height > 0 && originHeader.Bounds.Height > 0);
            await Dispatcher.UIThread.InvokeAsync(shell.UpdateLayout, DispatcherPriority.Background);
            Require(origin.IsEffectivelyVisible && originHeader.BackChildren.First(control => control.IsVisible) == origin
                && Avalonia.Automation.AutomationProperties.GetName(origin) == Texts.T("nav.media")
                && Math.Abs(origin.Bounds.Height - 28) < 1 && Math.Abs(originHeader.Bounds.Height - WorkspaceMetrics.CompactRowHeight) < 1,
                $"The enlarged reader must put Media first: {Avalonia.Automation.AutomationProperties.GetName(origin)}, "
                + $"button {origin.Bounds}, header {originHeader.Bounds}, first {originHeader.BackChildren.First(c => c.IsVisible).Name}.");
            Require(!archiveHost.IsVisible && archiveSearch.Text == "preserved archive query",
                "The post reader changed the Archive search or selected Archive.");
            Control returnPost = posts.ContainerFromItem(posts.SelectedItem!) as Control
                ?? throw new InvalidOperationException("The selected post is not realized.");
            Key(returnPost, Avalonia.Input.Key.Escape);
            await UntilAsync(() => !readerHost.IsVisible && mediaHost.IsVisible && FocusOn(chosen));
            Require(archiveSearch.Text == "preserved archive query" && Selected() == chosenName
                && panel.CaptureAnchor() is { } sameAnchor && sameAnchor.Index == anchor.Index
                && Math.Abs(sameAnchor.Offset - anchor.Offset) < 1.5,
                "Escape must return to the same tile and scroll anchor with the Archive search intact.");
            Key(OpeningRow(), Avalonia.Input.Key.Enter);
            await UntilAsync(() => readerHost.IsVisible && origin.IsEffectivelyVisible && ReaderPost() == target.PostId);
            origin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => !readerHost.IsVisible && mediaHost.IsVisible && FocusOn(chosen));
            Require(Selected() == chosenName && panel.CaptureAnchor() is { } clickAnchor && clickAnchor.Index == anchor.Index
                && Math.Abs(clickAnchor.Offset - anchor.Offset) < 1.5, "The origin button must restore the same tile and scroll anchor as Escape.");
            // The rest of the smoke exercises the existing reveal-and-return command with its usual search.
            archiveSearch.Text = string.Empty;
            archive.ReaderLargeThreadListShownPreference = true;

            Key(Tile(chosen), Avalonia.Input.Key.T);
            await InArchiveAsync(target.Thread.Thread!, target.PostId!);
            await UntilAsync(() => mediaReturn.IsEffectivelyVisible);
            await ReaderQuickSettingsChecks.CheckSettingsRoundTripAsync(shell, target.PostId!);
            Require(!galleryReturn.IsVisible && !origin.IsVisible && shell.MediaReturnAvailableForTests,
                "The Media return is the only origin for this jump.");
            Require(Avalonia.Automation.AutomationProperties.GetName(mediaReturn) == Texts.T("nav.media"),
                "The return button must use the localized Media page name.");
            // Text input keeps Alt+Left (word/caret movement), the archive stays.
            TextBox search = archive.FindControl<TextBox>("ArchiveSearchText")!;
            search.Focus();
            Key(search, Avalonia.Input.Key.Left, KeyModifiers.Alt);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(archiveHost.IsVisible && shell.MediaReturnAvailableForTests, "Alt+Left in a text field must not leave the archive.");
            // The hidden page loses its position (as a re-presented grid can); only the return point can bring it back.
            ScrollViewer gridScroll = page.Grid.GetVisualDescendants().OfType<ScrollViewer>().First();
            gridScroll.Offset = default;
            Control post = posts.ContainerFromItem(posts.SelectedItem!) as Control ?? throw new InvalidOperationException("The focused post is not realized.");
            post.Focus();
            Key(post, Avalonia.Input.Key.Left, KeyModifiers.Alt);
            await BackOnMediaAsync();
            Require(sort.SelectedIndex == 1 && name.Text == "r-" && page.Tiles.Count == ReturnThreads, "Order and filter must be unchanged after the return.");
            await UntilAsync(() => FocusOn(chosen));
            Require(Selected() == chosenName && page.SelectedTiles.Count == 1, "The opened tile must be selected again: " + Selected());
            (int Index, double Offset) back = panel.CaptureAnchor()!.Value;
            Require(back.Index == anchor.Index && Math.Abs(back.Offset - anchor.Offset) < 1.5, "The view must stand where it stood: " + anchor + " -> " + back);
            Require(!note.IsVisible, "No note when the tile is still there.");

            // 1b. A library above the background threshold presents off the UI thread. A presentation still running when the page
            // comes back replaces the rows just restored, so the return must wait for it, then restore selection, focus and view.
            page.BackgroundPresentEntries = 0;
            TaskCompletionSource releasePresent = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int heldRuns = 0;
            page.PresentGate = (_, _) => { Interlocked.Increment(ref heldRuns); return releasePresent.Task; };
            try
            {
                anchor = panel.CaptureAnchor()!.Value;
                Key(Tile(chosen), Avalonia.Input.Key.T);
                await InArchiveAsync(target.Thread.Thread!, target.PostId!);
                await UntilAsync(() => mediaReturn.IsEffectivelyVisible);
                // An unchanged warm index can return without a presentation. Change
                // the selected file's rating while away so the new rows must publish.
                await session.SetMediaRatingAsync(MediaLibraryFilterEngine.AssetKey(target)!, 3).WaitAsync(Deadline);
                gridScroll.Offset = default;
                Control heldPost = posts.ContainerFromItem(posts.SelectedItem!) as Control ?? throw new InvalidOperationException("The focused post is not realized.");
                heldPost.Focus();
                Key(heldPost, Avalonia.Input.Key.Left, KeyModifiers.Alt);
                await UntilAsync(() => mediaHost.IsVisible && !archiveHost.IsVisible && Volatile.Read(ref heldRuns) > 0);
                Require(!page.PresentTask.IsCompleted, "The gated presentation must still be running.");
                await Task.Delay(300);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Require(!shell.MediaReturnTask.IsCompleted, "The return must wait for the presentation that is still running.");
                releasePresent.SetResult();
                await BackOnMediaAsync();
                await page.PresentTask.WaitAsync(Deadline);
                await UntilAsync(() => FocusOn(chosen));
                Require(Selected() == chosenName && page.SelectedTiles.Count == 1, "The opened tile must be selected after a background presentation: " + Selected());
                Require(page.Grid.SelectedItem is MediaLibraryTileRow { State.UserRating: 3 },
                    "The restored tile must carry the rating saved while the reader was open.");
                back = panel.CaptureAnchor()!.Value;
                Require(back.Index == anchor.Index && Math.Abs(back.Offset - anchor.Offset) < 1.5,
                    "The view must stand where it stood after a background presentation: " + anchor + " -> " + back);
            }
            finally
            {
                releasePresent.TrySetResult();
                page.PresentGate = null;
                page.BackgroundPresentEntries = 2000;
                await page.PresentTask.WaitAsync(Deadline);
            }

            MediaPageLayout originalLayout = page.PageLayout;
            page.ApplyLayout(originalLayout with { Panel = true, TileSize = MediaTileSize.Large }, save: false);
            await SetHeaderWindowWidthAsync(shell, page, 1440);
            await UntilAsync(() => page.IsPanelShown && !page.IsPanelAtBottom);
            panel.RestoreAnchor(panel.Columns * 3, 0);
            await SmokeDispatcher.SettleAsync();
            ScrollContentPresenter viewport = panel.FindAncestorOfType<ScrollContentPresenter>()!;
            bool IsInGrid(Control tile) => tile.TranslatePoint(default, viewport) is { } offset
                && new Rect(offset, tile.Bounds.Size).Intersects(new Rect(viewport.Bounds.Size));
            int lowerVisibleTile = page.Grid.GetRealizedContainers()
                .Where(IsInGrid).Select(tile => ((MediaLibraryTileRow)tile.DataContext!).Index).Max();
            page.Grid.SelectedIndex = lowerVisibleTile;
            await SmokeDispatcher.SettleAsync();
            string DockState()
            {
                Control? current = page.Grid.ContainerFromIndex(lowerVisibleTile);
                return $"bottom={page.IsPanelAtBottom}, shown={page.IsPanelShown}, selected={page.Grid.SelectedIndex}/{lowerVisibleTile}, "
                    + $"columns={panel.Columns}, tile={current?.Bounds} at {current?.TranslatePoint(default, viewport)}, "
                    + $"offset={viewport.Offset}, viewport={viewport.Viewport}, extent={viewport.Extent}, "
                    + $"same presenter={ReferenceEquals(panel.FindAncestorOfType<ScrollContentPresenter>(), viewport)}";
            }
            string beforeDock = DockState();
            Require(page.Grid.ContainerFromIndex(lowerVisibleTile) is Control beforeTile && IsInGrid(beforeTile),
                "The selected lower tile must be visible before redocking: " + beforeDock);
            await SetHeaderWindowWidthAsync(shell, page, 760);
            try
            {
                await UntilAsync(() => page.IsPanelAtBottom
                    && page.Grid.ContainerFromIndex(lowerVisibleTile) is Control tile && IsInGrid(tile));
            }
            catch (TimeoutException error)
            {
                throw new InvalidOperationException($"Redocking from {beforeDock} to {DockState()}.", error);
            }
            Require(page.Grid.SelectedIndex == lowerVisibleTile, "Redocking the panel must keep the selection in view.");

            // A3: start from both the keyboard shortcut and the pointer menu at both widths.
            using MediaNativeInput? native = OperatingSystem.IsLinux()
                && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1" ? new(shell) : null;
            WorkspaceNavigationTab archiveNavigation = shell.FindControl<WorkspaceNavigationTab>("ArchiveNavigationButton")!;
            ArchiveSearchSpec originalSearch = new(text: "a3 absent phrase", sort: ArchiveThreadSort.Title);

            FeedbackToastContent[] SearchNotices(ResourceId thread)
            {
                string message = Texts.T("archive.reveal.searchReplaced", ArchivePage.RevealedBoardLabel(thread));
                return shell.GetVisualDescendants().OfType<FeedbackToastContent>().Where(t => t.Message == message).ToArray();
            }

            async Task<FeedbackToastContent> NewSearchNoticeAsync(ResourceId thread, FeedbackToastContent[] previous)
            {
                FeedbackToastContent? notice = null;
                await UntilAsync(() => (notice = SearchNotices(thread).Except(previous).SingleOrDefault(t => t.IsEffectivelyVisible)) != null);
                return notice!;
            }

            const string showId = "gallery.show-in-thread";
            async Task<ContextMenu> TileMenuAsync(int index, bool pointer)
            {
                Control tile = Tile(index);
                var target = MediaMenuTarget.Of(page.Tiles[index].Entry);
                Require(page.MediaMenu?.IsOpen != true, "A previous tile menu is still open.");
                if (!pointer) Key(tile, Avalonia.Input.Key.F10, KeyModifiers.Shift);
                else if (native != null) await native.RightClickAsync(tile, new Point(tile.Bounds.Width / 2, 55));
                else await RightContractClickAsync(tile, shell);
                await UntilAsync(() => page.MediaMenu is { IsOpen: true } && page.MediaMenuSession?.Target == target);
                return page.MediaMenu!;
            }

            static MenuItem ThreadCommand(ContextMenu menu)
            {
                MenuItem item = menu.Items.OfType<MenuItem>().Single(item => CommandBindings.ActionId(item) == showId);
                Require(item.IsEnabled && item.Command?.CanExecute(item.CommandParameter) == true
                    && Equals(item.Header, CommandBindings.LiteralMenuHeader(CommandCatalog.Label(showId)))
                    && item.InputGesture?.Key == Avalonia.Input.Key.T, "The menu must name the available jump with its T shortcut.");
                return item;
            }

            async Task EscapeAsync(Control target)
            {
                if (native != null) await native.KeyAsync(MediaNativeInput.Escape);
                else Key(target, Avalonia.Input.Key.Escape);
            }

            foreach ((int width, int height) in new[] { (1920, 1080), (900, 920) })
            {
                // At 900 DIP the strip can show the same thread list above the reader.
                archive.ArchiveThreadListEdgePreference = width == 900 ? ThreadListEdge.Top : ThreadListEdge.Left;
                shell.Height = height;
                await SetHeaderWindowWidthAsync(shell, page, width);
                foreach (bool keyboard in new[] { true, false })
                {
                    // Changing from the side list to the top strip can reload the
                    // archive at a new page size. Search is unavailable during it.
                    await UntilAsync(() => !archive.IsBusy && !archive.IsSearchLoading);
                    Require(await archive.ApplySearchSpecAsync(originalSearch),
                        $"A3 could not apply the archive's original search at {width}, keyboard={keyboard}.");
                    await UntilAsync(() => !archive.IsBusy && !archive.IsSearchLoading
                        && originalSearch.Equals(archive.AppliedSearchSpec) && threadCards.ItemCount == 0);
                    int rowStart = panel.Columns * 2;
                    panel.RestoreAnchor(rowStart, -15);
                    await SmokeDispatcher.SettleAsync();
                    int selected = rowStart + 1;
                    // A nonzero anchor can still belong to the previous return. On a
                    // tall grid the final page can also clamp the requested scroll.
                    bool ReadyToSelect()
                    {
                        if (panel.CaptureAnchor() is not { Index: > 0 } current
                            || page.Grid.ContainerFromIndex(selected) is not Control
                                { IsArrangeValid: true, DataContext: MediaLibraryTileRow row } item || row.Index != selected) return false;
                        bool requested = current.Index == rowStart && Math.Abs(current.Offset + 15) <= 1;
                        bool atEnd = Math.Abs(viewport.Offset.Y + viewport.Viewport.Height - viewport.Extent.Height) <= 1
                            && panel.RowOffsetInViewport(rowStart) >= -16;
                        if (!requested && !atEnd) return false;
                        if (item.TranslatePoint(new Point(item.Bounds.Width / 2, 55), shell) is not { } point
                            || shell.InputHitTest(point) is not Visual hit) return false;
                        return hit.GetSelfAndVisualAncestors().Contains(item)
                            && !hit.GetSelfAndVisualAncestors().TakeWhile(c => c != item).OfType<Button>().Any();
                    }
                    try { await UntilAsync(ReadyToSelect); }
                    catch (TimeoutException error)
                    {
                        Control? item = page.Grid.ContainerFromIndex(selected);
                        Point? at = item?.TranslatePoint(new Point(item.Bounds.Width / 2, 55), shell);
                        var hit = at is { } point ? shell.InputHitTest(point) as Control : null;
                        throw new InvalidOperationException($"A3 width {width}, keyboard={keyboard}, row {rowStart}, "
                            + $"anchor={panel.CaptureAnchor()}, scroll={viewport.Offset}/{viewport.Viewport}/{viewport.Extent}, "
                            + $"tile={item?.Bounds}, point={at}, hit={hit?.GetType().Name}/{hit?.Name}.", error);
                    }
                    MediaLibraryEntry opened = page.Tiles[selected].Entry;
                    if (keyboard)
                    {
                        page.Grid.SelectedIndex = selected;
                        Tile(selected).Focus(NavigationMethod.Tab);
                    }
                    else if (native != null)
                        await native.ClickAsync(Tile(selected), new Point(Tile(selected).Bounds.Width / 2, 55));
                    else
                        await ClickTileAsync(page, shell, selected);
                    try { await UntilAsync(() => FocusOn(selected) && page.Grid.SelectedIndex == selected); }
                    catch (TimeoutException error)
                    {
                        Control? focus = shell.FocusManager?.GetFocusedElement() as Control;
                        throw new InvalidOperationException($"A3 width {width}, keyboard={keyboard}, expected tile {selected}, "
                            + $"selected={page.Grid.SelectedIndex}, focus={focus?.GetType().Name}/{focus?.Name}, "
                            + $"anchor={panel.CaptureAnchor()}, media={mediaHost.IsVisible}, active={shell.IsActive}.", error);
                    }
                    await SmokeDispatcher.SettleAsync();
                    var savedAnchor = panel.CaptureAnchor()!.Value;
                    Require(savedAnchor.Index > 0 && FocusOn(selected) && page.Grid.SelectedIndex == selected,
                        "A3 must leave a scrolled grid with the selected tile focused.");
                    var previousNotices = SearchNotices(opened.Thread);
                    if (keyboard && native != null)
                        await native.KeyAsync('t');
                    else if (keyboard)
                        Key(Tile(selected), Avalonia.Input.Key.T);
                    else
                    {
                        MenuItem show = ThreadCommand(await TileMenuAsync(selected, pointer: true));
                        if (native != null) await native.ClickAsync(show);
                        else show.Command!.Execute(show.CommandParameter);
                    }

                    await InArchiveAsync(opened.Thread.Thread!, opened.PostId!);
                    Require(archive.IsThreadListStripAtTop == (width == 900), "A3 must cover both the side list and the top strip.");
                    Require(!originalSearch.Equals(archive.AppliedSearchSpec) && archive.AppliedSearchSpec!.Boards.Count == 1,
                        "A3 must exercise an archive search that was replaced by the jump.");
                    FeedbackToastContent revealToast = await NewSearchNoticeAsync(opened.Thread, previousNotices);
                    HeaderBar header = archive.FindControl<HeaderBar>("ReaderHeaderBar")!;
                    Require(ReferenceEquals(header.Children.First(), mediaReturn) && mediaReturn.IsEffectivelyVisible && !archiveNavigation.IsSelected,
                        "A3 must put the Media pill at the left of the header and keep the footer on the origin.");

                    archive.OpenReaderQuickSettings();
                    await UntilAsync(() => archive.IsQuickSettingsOpen);
                    await EscapeAsync(archive.ReaderQuickSettings!.Surface);
                    await UntilAsync(() => !archive.IsQuickSettingsOpen);
                    Require(readerHost.IsVisible && archiveHost.IsVisible && shell.MediaReturnAvailableForTests,
                        "The first Escape must only dismiss the reader flyout.");
                    await UntilAsync(() => shell.FocusManager?.GetFocusedElement() is Control control
                        && control.GetSelfAndVisualAncestors().Contains(readerHost));
                    gridScroll.Offset = default;
                    await EscapeAsync((Control)shell.FocusManager!.GetFocusedElement()!);
                    await BackOnMediaAsync();
                    await UntilAsync(() => originalSearch.Equals(archive.AppliedSearchSpec) && !archive.IsSearchLoading);
                    await UntilAsync(() => FocusOn(selected));
                    await SmokeDispatcher.SettleAsync();
                    var restoredAnchor = panel.CaptureAnchor()!.Value;
                    Require(!readerHost.IsVisible && FocusOn(selected) && Selected() == opened.Name && page.SelectedTiles.Count == 1
                        && restoredAnchor.Index == savedAnchor.Index && Math.Abs(restoredAnchor.Offset - savedAnchor.Offset) < 1.5,
                        $"A3 width {width}, keyboard={keyboard}: expected {opened.Name} at {savedAnchor}, got {Selected()} "
                        + $"({page.SelectedTiles.Count} selected, focused={FocusOn(selected)}) at {restoredAnchor}.");
                    Require(search.Text == originalSearch.Text && threadCards.ItemCount == 0,
                        "The original archive search must be restored in the editor and results.");
                    Require(archive.CurrentThread == null, "The restored search must clear the jumped thread from the inline reader.");
                    Require(!revealToast.IsAttachedToVisualTree(),
                        "The temporary board-search toast must close when the original search is restored.");
                }

                // Choosing Archive in the footer commits the visit. A reader opened there closes back to Archive.
                MediaLibraryEntry stay = page.Tiles[page.Grid.SelectedIndex].Entry;
                var previous = SearchNotices(stay.Thread);
                Key(Tile(page.Grid.SelectedIndex), Avalonia.Input.Key.T);
                await InArchiveAsync(stay.Thread.Thread!, stay.PostId!);
                FeedbackToastContent readerNotice = await NewSearchNoticeAsync(stay.Thread, previous);
                await UntilAsync(() => archiveNavigation.TranslatePoint(new Point(archiveNavigation.Bounds.Width / 2,
                        archiveNavigation.Bounds.Height / 2), shell) is { } at && shell.InputHitTest(at) is Visual hit
                    && hit.GetSelfAndVisualAncestors().Contains(archiveNavigation));
                if (native != null) await native.ClickButtonAsync(archiveNavigation);
                else await LeftContractClickAsync(archiveNavigation, shell);
                await UntilAsync(() => archiveHost.IsVisible && !readerHost.IsVisible && archiveNavigation.IsSelected);
                Require(!shell.MediaReturnAvailableForTests && !mediaReturn.IsVisible,
                    "The Archive click must discard the Media return point.");
                // Closing the reader restores its origin first. The footer then
                // reveals the exact thread in the archive list asynchronously.
                ArchiveSearchSpec board = ArchivePage.BoardSearch(stay.Thread, originalSearch.Sort);
                await UntilAsync(() => !archive.IsSearchLoading && board.Equals(archive.AppliedSearchSpec)
                    && threadCards.SelectedItems!.OfType<ArchiveThreadRow>().Select(row => row.Summary.Id).SequenceEqual(new[] { stay.Thread }));
                Require(!readerNotice.IsAttachedToVisualTree(), "The Archive click must retire the reader's obsolete search action.");
                await NewSearchNoticeAsync(stay.Thread, previous);
                ClickRaise(archive.FindControl<Button>("ArchiveReadPosts")!);
                await UntilAsync(() => readerHost.IsVisible && archive.CurrentThread?.Summary.Id == stay.Thread);
                archive.EnsureLargeReaderFocus();
                await UntilAsync(() => shell.FocusManager?.GetFocusedElement() is Control focused
                    && focused.GetSelfAndVisualAncestors().Contains(readerHost));
                await EscapeAsync((Control)shell.FocusManager!.GetFocusedElement()!);
                await UntilAsync(() => !readerHost.IsVisible && !archive.IsBusy && !archive.IsSearchLoading);
                Require(archiveHost.IsVisible && archiveNavigation.IsSelected && !mediaReturn.IsVisible
                    && board.Equals(archive.AppliedSearchSpec),
                    "Escape from an Archive-origin reader must stay in Archive.");
                ClickRaise(mediaNavigation);
                await UntilAsync(() => mediaHost.IsVisible);
                await page.BuildTask.WaitAsync(Deadline);
            }
            shell.Height = 900;
            archive.ArchiveThreadListEdgePreference = ThreadListEdge.Left;
            await SetHeaderWindowWidthAsync(shell, page, 1400);
            page.ApplyLayout(originalLayout, save: false);

            // 2. A duplicate: the occurrences list opens the second thread; the button brings back the one tile of those bytes.
            page.ResetFilters();
            sort.SelectedIndex = 0;
            await UntilAsync(() => page.Tiles.Count == ReturnThreads + 2);
            int group = IndexOf("dup-701.png");
            Require(page.Tiles[group].IsGroup && page.Tiles[group].Occurrences.Count == 2, "The duplicate fixture must be one tile with two occurrences.");
            await ShowTileAsync(page, group);
            await ClickTileAsync(page, shell, group);
            page.ShowOccurrences(page.Tiles[group]);
            await UntilAsync(() => page.OccurrencesWindow?.IsVisible == true);
            Window occurrences = page.OccurrencesWindow!;
            await UntilAsync(() => occurrences.GetVisualDescendants().OfType<StackPanel>().Count(row => row.Name == "MediaOccurrence") == 2);
            StackPanel secondRow = occurrences.GetVisualDescendants().OfType<StackPanel>().Single(row => row.Name == "MediaOccurrence"
                && row.Children.OfType<TextBlock>().Any(text => text.Name == "MediaOccurrenceFile" && text.Text?.StartsWith("dup-701.png", StringComparison.Ordinal) == true));
            Button second = secondRow.Children.OfType<Button>().Single(button => button.Name == "MediaOccurrenceShow");
            Func<MediaLibraryEntry, Task> showOccurrence = page.ShowInThread!;
            page.ShowInThread = entry =>
            {
                Require(!occurrences.IsVisible && page.OccurrencesWindow == null,
                    "The originating occurrences window must close before reader navigation can take focus.");
                return showOccurrence(entry);
            };
            try
            {
                second.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await InArchiveAsync("701", "701");
            }
            finally { page.ShowInThread = showOccurrence; }
            await UntilAsync(() => page.OccurrencesWindow == null);
            await UntilAsync(() => mediaReturn.IsEffectivelyVisible);
            mediaReturn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BackOnMediaAsync();
            await UntilAsync(() => FocusOn(IndexOf("dup-701.png")));
            Require(page.SelectedTiles.Single().IsGroup && page.SelectedTiles.Single().Occurrences.Count == 2,
                "The return must select the one tile of those bytes, with both occurrences kept.");

            // 3. The tile is gone on return (its favorite was removed in the archive): the note says so, the filter stays, nothing else is selected.
            MediaLibraryEntry liked = page.Tiles[IndexOf("r-605.png")].Entry;
            FavoriteEntry favorite = new(MediaLibraryFilterEngine.AssetKey(liked)!, liked.Length ?? 0, liked.Name);
            Require(await session.SetFavoriteAsync(favorite, true).WaitAsync(Deadline), "The favorite was not saved.");
            page.RefreshUserData();
            // The shell builds the filter fields on their first open.
            FilterToggleButton filters = C<FilterToggleButton>(page, "MediaFilters");
            filters.IsChecked = true;
            CheckBox favoritesOnly = C<CheckBox>(page, "MediaFavoritesOnly");
            await UntilAsync(() => favoritesOnly.IsEffectivelyVisible && favoritesOnly.IsEffectivelyEnabled);
            favoritesOnly.IsChecked = true;
            page.CloseFilterSurface(restoreFocus: false);
            await UntilAsync(() => page.Tiles.Count == 1);
            await ShowTileAsync(page, 0);
            await ClickTileAsync(page, shell, 0);
            ContextMenu favoriteMenu = await TileMenuAsync(0, pointer: false);
            ThreadCommand(favoriteMenu);
            favoriteMenu.Close();
            await UntilAsync(() => !favoriteMenu.IsOpen && FocusOn(0));
            Key(Tile(0), Avalonia.Input.Key.T);
            await InArchiveAsync(liked.Thread.Thread!, liked.PostId!);
            Require(await session.SetFavoriteAsync(favorite, false).WaitAsync(Deadline), "The favorite was not removed.");
            await UntilAsync(() => mediaReturn.IsEffectivelyVisible);
            Control focusedPost = posts.ContainerFromItem(posts.SelectedItem!) as Control ?? throw new InvalidOperationException("The focused post is not realized.");
            focusedPost.Focus();
            Key(focusedPost, Avalonia.Input.Key.Left, KeyModifiers.Alt);
            await BackOnMediaAsync();
            await UntilAsync(() => note.IsVisible);
            Require(note.Text == Texts.T("media.return.missing", liked.Name), "The note must name the gone tile: " + note.Text);
            Require(favoritesOnly.IsChecked == true && page.Tiles.Count == 0 && page.SelectedTiles.Count == 0,
                "The filter must stay and no other tile may stand in for the gone one.");

            // 4. A file without a post: T and the menu do nothing.
            page.ResetFilters();
            await UntilAsync(() => page.Tiles.Count == ReturnThreads + 2);
            int loose = IndexOf("loose-r.png");
            await ShowTileAsync(page, loose);
            await ClickTileAsync(page, shell, loose);
            Require(page.Tiles[loose].Entry.PostId == null, "The loose fixture must have no post.");
            Key(Tile(loose), Avalonia.Input.Key.T);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(mediaHost.IsVisible && !shell.MediaReturnAvailableForTests, "A file without a post must not jump anywhere.");
            ContextMenu looseMenu = await TileMenuAsync(loose, pointer: false);
            Require(!MediaMenuBuilder.MenuItems(looseMenu).Any(item => CommandBindings.ActionId(item) == showId
                || item.Tag is showId || Equals(item.Header, CommandBindings.LiteralMenuHeader(CommandCatalog.Label(showId)))),
                "The menu must omit the jump for a file without a post.");
            looseMenu.Close();
            await UntilAsync(() => !looseMenu.IsOpen && FocusOn(loose));

            // 5. The gallery owns its way back: T in the gallery, back to the gallery, close it, the Medien tile has the focus.
            int viaGallery = IndexOf("r-610.png");
            await ShowTileAsync(page, viaGallery);
            await ClickTileAsync(page, shell, viaGallery);
            Require(Selected() == "r-610.png", "The click did not select the gallery tile.");
            page.Grid.Focus();
            Key(page.Grid, Avalonia.Input.Key.Enter);
            ContentControl galleryHost = shell.FindControl<ContentControl>("GalleryHost")!;
            await UntilAsync(() => galleryHost.IsVisible && galleryHost.Content is GalleryViewer);
            GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
            await UntilAsync(() => viewer.CaptureState().PostId == "610");
            viewer.Focus();
            if (!viewer.CaptureState().ContextOpen) Key(viewer, Avalonia.Input.Key.P, KeyModifiers.Shift);
            await UntilAsync(() => viewer.GetVisualDescendants().OfType<InspectorRecentPostList>()
                .Any(list => list.IsEffectivelyVisible && list.Items.OfType<InspectorRecentPost>()
                    .Select(reply => reply.ReplyNumber).SequenceEqual(new[] { "#6101" })));
            Require(galleryHost.IsVisible && !archiveHost.IsVisible, "Reading replies must keep the gallery open.");
            Key(viewer, Avalonia.Input.Key.T);
            await InArchiveAsync("610", "610", largeReader: false); // the gallery's own path (its reader is checked by the gallery smokes)
            await UntilAsync(() => galleryReturn.IsEffectivelyVisible);
            Require(!mediaReturn.IsVisible && !shell.MediaReturnAvailableForTests, "While the gallery waits, only its own return is offered.");
            galleryReturn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => galleryHost.IsVisible);
            GalleryViewerChecksAccess.Click(viewer, "GalleryClose");
            await UntilAsync(() => !galleryHost.IsVisible);
            await shell.GalleryCleanupTask.WaitAsync(Deadline);
            await UntilAsync(() => mediaHost.IsVisible && FocusOn(viaGallery));
            Require(Selected() == "r-610.png", "Closing the gallery must return to the Medien tile.");

            // 6. Leaving during target admission or archive loading ends the jump: no late focus or return point.
            int late = IndexOf("r-615.png");
            await ShowTileAsync(page, late);
            await ClickTileAsync(page, shell, late);
            Task jump = page.ShowSelectedInThreadAsync();
            // The archive existence check is asynchronous. A return point is published only
            // after that check succeeds and navigation commits, never speculatively at invocation.
            Require(!shell.MediaReturnAvailableForTests || archiveHost.IsVisible,
                "The jump published a return point before archive navigation.");
            shell.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await jump.WaitAsync(Deadline);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(!archiveHost.IsVisible && !mediaHost.IsVisible && !shell.MediaReturnAvailableForTests,
                "A jump overtaken by leaving the archive must not come back or keep a return point.");
            Console.WriteLine("SMOKE media return [en]: real main window -> Medien sorted newest, name filter, scrolled -> T on a tile -> exact thread and post -> 'Back to media' shown, gallery return hidden -> Alt+Left kept by the archive search field -> Alt+Left on the post -> same order, filter, selection, focus and view (anchor " + anchor + " -> " + back + "); duplicate: occurrences list opens the second thread -> button -> the one byte tile selected; gone tile (favorite removed in the archive) -> note, filter kept, nothing selected; file without post: T and menu do nothing; gallery: T -> thread -> back to gallery -> close -> Medien tile focused; leaving the archive during a jump ends it.");
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                foreach (Window child in shell.OwnedWindows.Where(window => window.IsVisible).ToArray()) child.Close();
                await shell.DisposeAsync();
                await UntilAsync(() => !shell.IsVisible);
                await shell.GalleryCleanupTask;
                owner.Activate();
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in MediaPageReturnChecks: " + exception));
        }
    }

    // Scrolls the tile's row to the top through the panel's own offset and waits until a pointer would reach the tile.
    // RestoreAnchor puts the row at the top; ListBox.ScrollIntoView only scrolls as far as needed (after a refill it works too, see MediaTileRefillChecks).
    private static async Task ShowTileAsync(MediaPage page, int index)
    {
        MediaTilePanel panel = page.Grid.GetVisualDescendants().OfType<MediaTilePanel>().Single();
        Window window = (Window)TopLevel.GetTopLevel(page)!;
        await UntilAsync(() =>
        {
            panel.RestoreAnchor(index - index % Math.Max(1, panel.Columns), 0);
            page.Grid.UpdateLayout();
            ListBoxItem? item = page.GetVisualDescendants().OfType<ListBoxItem>()
                .FirstOrDefault(candidate => candidate.DataContext is MediaLibraryTileRow row && row.Index == index && candidate.IsArrangeValid);
            return item?.TranslatePoint(new Point(item.Bounds.Width / 2, 55), window) is { } at
                && window.InputHitTest(at) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(item);
        });
    }

    // Thirty threads with one bound file each (r-600 ... r-629), a loose file in 600, and the same bytes in 700 and 701.
    // The size journey gives the shared bytes two filename extensions and adds one saved preview variant.
    private static async Task SeedReturnAsync(string profile, bool sizeOverview = false)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        async Task ThreadAsync(string id, int hour, params (string Name, string MediaId, string? Post)[] files)
        {
            string directory = Path.Combine(profile, "media", id);
            ResourceId resource = new("media-fixture", "g", id);
            CapturedAttachment bound = await WriteVariantAsync(directory, resource, id == "702" ? "preview" : "original", files);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(resource, "https://offline.invalid/" + id, "Return " + id,
                ThreadSourceState.Archived, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).AddHours(hour), directory,
                [new CapturedPost(id, 0, PostFieldPresence.All, Html: "op " + id, Attachments: [bound]),
                 new CapturedPost(id + "1", 1, PostFieldPresence.All, Html: id == "610" ? ">>610 reply" : "reply " + id)]));
        }
        for (int index = 0; index < ReturnThreads; index++)
        {
            string id = (600 + index).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (index == 0) await ThreadAsync(id, index, ("r-" + id + ".png", "r" + id, id), ("loose-r.png", "rloose", null));
            else await ThreadAsync(id, index, ("r-" + id + ".png", "r" + id, id));
        }
        await ThreadAsync("700", ReturnThreads, ("dup-700.png", "d700", "700"));
        await ThreadAsync("701", ReturnThreads + 1, (sizeOverview ? "dup-701.jpg" : "dup-701.png", "d701", "701"));
        if (sizeOverview)
            await ThreadAsync("702", ReturnThreads + 2, ("preview-702.png", "p702", "702"));
    }
}
