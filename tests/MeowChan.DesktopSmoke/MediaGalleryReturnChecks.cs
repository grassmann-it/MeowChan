using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

// MEOWCHAN_MEDIA_PAGE_ONLY, fourth part (MEDIA103-NAV P1): the gallery way back in a real MainWindow.
// (a) Medien -> gallery ("Back to media" on its close action) -> show in thread (only "Back to gallery") -> back to the gallery ->
//     Escape -> the same Medien tile focused, no media return left behind.
// (b) Medien -> show in thread ("Back to media") -> gallery from the reader ("Close gallery") -> show in thread -> back to the gallery
//     -> close -> the archive reader again with "Back to media" visible and working.
// Each origin is restored once and in order: the gallery's own first, then the Medien return it had only hidden.
internal static partial class MediaPageChecks
{
    private static async Task GalleryReturnPathAsync(MainWindow owner, string profile, string? filteredCaptures = null)
    {
        new Config { DownloadsPaused = true, SaveUrlsOnExit = false, CloseToTray = false, MinimizeToTray = false, WorkspaceMode = "Simple" }.SaveConfig(profile);
        await SeedReturnAsync(profile);
        DesktopSessionHost? session = null;
        try
        {
            await using DesktopSessionHost ownedSession = new(profile, Array.Empty<IImageBoard>());
            session = ownedSession;
            await using (MainWindow shell = new(session) { Width = 1400, Height = 900 })
            {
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
            ContentControl galleryHost = shell.FindControl<ContentControl>("GalleryHost")!;
            await UntilAsync(() => mediaHost.IsVisible && mediaHost.Content is MediaPage);
            MediaPage page = (MediaPage)mediaHost.Content!;
            await page.BuildTask.WaitAsync(Deadline);
            Require(page.Tiles.Count == ReturnThreads + 2, "The return fixture must give " + (ReturnThreads + 2) + " tiles: " + page.Tiles.Count);
            // The page is the durable origin contract, not the identity of a control that may be detached or replaced while
            // the gallery is being retired. A reader-origin request still wins even if it carries a stale media control.
            Require(shell.GalleryReturnTargetFor(new Border(), readerOrigin: false, MainWindow.WorkspacePage.Media) == GalleryReturnTarget.Media,
                "A non-reader gallery from the Media page must retain the Media target without its originating control.");
            Require(shell.GalleryReturnTargetFor(page.Grid, readerOrigin: true, MainWindow.WorkspacePage.Media) == GalleryReturnTarget.Thread,
                "Reader-origin must retain the Thread target even when a stale Media control is supplied.");
            ArchivePage archive = shell.ArchivePage;
            Button mediaReturn = archive.FindControl<Button>("ArchiveMediaReturn")!, galleryReturn = archive.FindControl<Button>("ArchiveGalleryReturn")!;
            ListBox posts = archive.FindControl<ListBox>("ArchivePosts")!;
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
            Button Close(GalleryViewer viewer) => viewer.GetGalleryVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryClose");
            string Shown(Button button) => string.Join(" ", button.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));
            async Task<GalleryViewer> GalleryAsync(string post)
            {
                await UntilAsync(() => galleryHost.IsVisible && galleryHost.Content is GalleryViewer);
                GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
                await UntilAsync(() => viewer.CaptureState().PostId == post);
                return viewer;
            }
            void RequireCloseLabel(GalleryViewer viewer, string label, string context)
            {
                Button close = Close(viewer);
                string tip = ToolTip.GetTip(close)?.ToString() ?? string.Empty;
                Require(viewer.CloseLabel == label && AutomationProperties.GetName(close) == label
                    && tip == CommandBindings.Tooltip("gallery.close", visibleLabel: label) && AutomationProperties.GetHelpText(close) == tip,
                    context + ": the close action must be named '" + label + "': name '" + AutomationProperties.GetName(close) + "', tip '" + tip + "'.");
                // The same command and key: the tooltip keeps the gallery.close shortcut.
                Require(CommandCatalog.ShortcutDisplay("gallery.close") is not { } key || tip.Contains(key, StringComparison.Ordinal),
                    context + ": the close tooltip lost its shortcut: " + tip);
            }
            async Task InArchiveAsync(string thread, string post)
            {
                await UntilAsync(() => archiveHost.IsVisible && !galleryHost.IsVisible && archive.CurrentThread?.Summary.Id.Thread == thread && ReaderPost() == post);
                Require(!mediaHost.IsVisible, "The Medien page must be hidden behind the archive.");
            }
            async Task CloseToAsync(GalleryViewer viewer)
            {
                // The same gallery.close binding as for every other gallery; an open context panel takes the first Escape.
                for (int press = 0; press < 3 && galleryHost.IsVisible; press++)
                {
                    viewer.Focus();
                    Key(viewer, Avalonia.Input.Key.Escape);
                    for (int turn = 0; turn < 3; turn++) await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                }
                await UntilAsync(() => !galleryHost.IsVisible);
                await shell.GalleryCleanupTask.WaitAsync(Deadline);
            }

            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1")
            {
                using MediaNativeInput native = new(shell);
                TextBox nameFilter = C<TextBox>(page, "MediaNameFilter");
                nameFilter.Text = "r-";
                await UntilAsync(() => page.Tiles.Count == ReturnThreads);
                MediaTilePanel panel = page.Grid.GetVisualDescendants().OfType<MediaTilePanel>().Single();
                await UntilAsync(() => panel.Columns > 1 && panel.Columns + 1 < page.Tiles.Count);
                int nextRow = panel.Columns;
                MediaLibraryEntry[] results = page.Tiles.Select(tile => tile.Entry).ToArray();
                MediaLibraryTileKey origin = MediaLibraryTileKey.Of(results[nextRow]);
                await ShowTileAsync(page, nextRow - 1);
                Control endOfRow = Tile(nextRow - 1);
                await native.ClickAsync(endOfRow, new Point(endOfRow.Bounds.Width / 2, 55));
                await UntilAsync(() => FocusOn(nextRow - 1) && page.Grid.SelectedIndex == nextRow - 1);
                await native.KeyAsync(MediaNativeInput.Right);
                await UntilAsync(() => FocusOn(nextRow) && page.Grid.SelectedIndex == nextRow);
                await native.KeyAsync(MediaNativeInput.Left);
                await UntilAsync(() => FocusOn(nextRow - 1) && page.Grid.SelectedIndex == nextRow - 1);
                await native.KeyAsync(MediaNativeInput.Right);
                await UntilAsync(() => FocusOn(nextRow) && page.Grid.SelectedIndex == nextRow);
                await native.KeyAsync(MediaNativeInput.Enter);
                GalleryViewer filtered = await GalleryAsync(results[nextRow].PostId!);
                await UntilAsync(() => filtered.IsFilmstripVisible && filtered.Filmstrip.Count == results.Length
                    && filtered.Filmstrip.CurrentIndex == nextRow);
                Require(Enumerable.Range(0, results.Length).All(index => filtered.Filmstrip.EntryAt(index)?.Post?.PostId == results[index].PostId),
                    "The gallery filmstrip must contain the filtered media in grid order, with no excluded results.");
                await UntilAsync(() => filtered.IsKeyboardFocusWithin);
                if (filteredCaptures != null)
                    Program.CaptureWindow(shell, "gallery-filtered-filmstrip.png", filteredCaptures);
                await MoveInFilmstripAsync(MediaNativeInput.Left, nextRow - 1);
                await MoveInFilmstripAsync(MediaNativeInput.Right, nextRow);
                await MoveInFilmstripAsync(MediaNativeInput.Right, nextRow + 1);

                async Task MoveInFilmstripAsync(ulong key, int index)
                {
                    Require(filtered.IsKeyboardFocusWithin,
                        "The visible gallery did not own keyboard focus before its arrow key: "
                        + shell.FocusManager?.GetFocusedElement()?.GetType().Name);
                    MediaLibraryEntry expected = results[index];
                    await native.KeyAsync(key);
                    try
                    {
                        await UntilAsync(() => filtered.CurrentEntry?.Key.AssetId == expected.AssetId
                            && filtered.CurrentEntry?.Post?.PostId == expected.PostId);
                    }
                    catch (TimeoutException error)
                    {
                        throw new InvalidOperationException($"Gallery key {key:x} should display post {expected.PostId}, asset {expected.AssetId}; "
                            + $"actual post {filtered.CurrentEntry?.Post?.PostId}, asset {filtered.CurrentEntry?.Key.AssetId}, "
                            + $"filmstrip index {filtered.Filmstrip.CurrentIndex}, gallery focus {filtered.IsKeyboardFocusWithin}.", error);
                    }
                    try { await UntilAsync(() => filtered.Filmstrip.CurrentIndex == index); }
                    catch (TimeoutException error)
                    {
                        throw new InvalidOperationException($"Gallery key {key:x} displayed the expected asset, "
                            + $"but filmstrip index was {filtered.Filmstrip.CurrentIndex} instead of {index}.", error);
                    }
                    Require(filtered.Filmstrip.EntryAt(index)?.EntryKey == filtered.CurrentEntry?.EntryKey,
                        "The filmstrip selected a different occurrence than the gallery displayed.");
                }
                Require(filtered.IsKeyboardFocusWithin, "The gallery lost keyboard focus before Escape.");
                await native.KeyAsync(MediaNativeInput.Escape);
                await UntilAsync(() => !galleryHost.IsVisible && mediaHost.IsVisible);
                await shell.GalleryCleanupTask.WaitAsync(Deadline);
                await shell.MediaReturnTask.WaitAsync(Deadline);
                await UntilAsync(() => FocusOn(nextRow) && page.Grid.SelectedItem is MediaLibraryTileRow row && MediaLibraryTileKey.Of(row.Entry) == origin);
                Require(nameFilter.Text == "r-" && page.Tiles.Count == results.Length,
                    "Closing the filtered gallery must keep the original filter and focus the original result, even after moving in the filmstrip.");
                Console.WriteLine($"SMOKE media gallery filtered return: X11 filter={nameFilter.Text} results={results.Length}; row wrap both ways; filmstrip result order and navigation; Escape to focused post {results[nextRow].PostId}, asset {results[nextRow].AssetId}.");

                if (filteredCaptures != null)
                    Program.CaptureWindow(shell, "gallery-filtered-grid-return.png", filteredCaptures);

                nameFilter.Text = "dup-700";
                await UntilAsync(() => page.Tiles.Count == 1 && page.Tiles[0].Entry.PostId == "700");
                Require(page.Tiles[0].Occurrences.Count == 2, "The filtered duplicate must keep both occurrences available to the media page.");
                MediaLibraryEntry occurrence = page.Tiles[0].Entry;
                await ShowTileAsync(page, 0);
                Control duplicate = Tile(0);
                await native.ClickAsync(duplicate, new Point(duplicate.Bounds.Width / 2, 55));
                await UntilAsync(() => FocusOn(0) && page.Grid.SelectedIndex == 0);
                await native.KeyAsync(MediaNativeInput.Enter);
                GalleryViewer oneMatch = await GalleryAsync("700");
                // V4: one medium has no filmstrip band; the strip still holds the matching occurrence for when the list grows.
                await UntilAsync(() => !oneMatch.IsFilmstripVisible && oneMatch.Filmstrip.Count == 1
                    && oneMatch.Filmstrip.EntryAt(0)?.EntryKey == oneMatch.CurrentEntry?.EntryKey);
                Require(oneMatch.Filmstrip.EntryAt(0)?.Key.AssetId == occurrence.AssetId,
                    "The filmstrip must show the matching occurrence, not its filtered-out duplicate.");
                await UntilAsync(() => oneMatch.IsKeyboardFocusWithin);
                await native.KeyAsync(MediaNativeInput.Escape);
                await UntilAsync(() => !galleryHost.IsVisible && mediaHost.IsVisible);
                await shell.GalleryCleanupTask.WaitAsync(Deadline);
                await shell.MediaReturnTask.WaitAsync(Deadline);
                await UntilAsync(() => FocusOn(0) && page.Grid.SelectedItem is MediaLibraryTileRow row && row.Entry == occurrence);
                Console.WriteLine($"SMOKE media gallery filtered occurrence: X11 filter={nameFilter.Text}; one filmstrip entry for post {occurrence.PostId}, asset {occurrence.AssetId}; Escape returned to the same focused occurrence.");
                if (filteredCaptures == null)
                {
                    page.ResetFilters();
                    await UntilAsync(() => page.Tiles.Count == ReturnThreads + 2);
                }
            }
            else Console.WriteLine("SMOKE media gallery filtered return: X11 input unavailable; skipped the native filtered gallery checks.");

            if (filteredCaptures != null) return;

            // (a) Medien -> gallery -> show in thread -> back to the gallery -> Escape -> the Medien tile.
            int viaGallery = IndexOf("r-612.png");
            await ShowTileAsync(page, viaGallery);
            await ClickTileAsync(page, shell, viaGallery);
            Require(Selected() == "r-612.png", "The click did not select the gallery tile.");
            page.Grid.Focus();
            Key(page.Grid, Avalonia.Input.Key.Enter);
            GalleryViewer fromMedia = await GalleryAsync("612");
            RequireCloseLabel(fromMedia, "Back to media", "Gallery from Medien");
            Require(Shown(Close(fromMedia)).Contains("Back to media", StringComparison.Ordinal), "The visible close label must say 'To media': " + Shown(Close(fromMedia)));
            // The Help tool opens the shortcuts window on the Gallery group; its note keeps the way back to media (the former panel's
            // Escape line) (KS3).
            GalleryViewerChecksAccess.Click(fromMedia, "GalleryHelp");
            MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow? helpWindow = null;
            await UntilAsync(() => (helpWindow = MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(shell)) is { IsVisible: true });
            string help = helpWindow!.PlainText;
            Require(help.Contains(Texts.T("viewer.help.escape.media"), StringComparison.Ordinal)
                && helpWindow.Editor.Context.NoteKeys!.Contains("viewer.help.escape.media", StringComparer.Ordinal),
                "The help must name the way back to media: " + help);
            helpWindow.CloseWithoutAsking();
            // A language switch keeps the media name (in that language).
            Texts.SetLanguage("de");
            await UntilAsync(() => AutomationProperties.GetName(Close(fromMedia)) == "Zurück zu Medien");
            RequireCloseLabel(fromMedia, "Zurück zu Medien", "Gallery from Medien (de)");
            Texts.SetLanguage("en");
            await UntilAsync(() => AutomationProperties.GetName(Close(fromMedia)) == "Back to media");
            fromMedia.Focus();
            Key(fromMedia, Avalonia.Input.Key.T);
            await InArchiveAsync("612", "612");
            await UntilAsync(() => galleryReturn.IsEffectivelyVisible);
            Require(!mediaReturn.IsVisible && !shell.MediaReturnAvailableForTests, "(a) While the gallery waits, only its own return is offered.");
            // One Back gesture answers for the innermost return: with the gallery waiting it leads back into that gallery,
            // never past it to the Medien page (the Medien return is not offered while a gallery is open or suspended).
            Control post = posts.ContainerFromItem(posts.SelectedItem!) as Control ?? throw new InvalidOperationException("The focused post is not realized.");
            post.Focus();
            Key(post, Avalonia.Input.Key.Left, KeyModifiers.Alt);
            await UntilAsync(() => galleryHost.IsVisible && !galleryReturn.IsVisible);
            Require(!mediaHost.IsVisible && !shell.MediaReturnAvailableForTests, "(a) Alt+Left must not bypass the waiting gallery.");
            Require(ReferenceEquals(galleryHost.Content, fromMedia) && fromMedia.CaptureState().PostId == "612", "(a) The same gallery must come back at the same position.");
            RequireCloseLabel(fromMedia, "Back to media", "Gallery from Medien after the reader");
            await CloseToAsync(fromMedia);
            await UntilAsync(() => mediaHost.IsVisible && !archiveHost.IsVisible && FocusOn(viaGallery));
            Require(Selected() == "r-612.png" && page.SelectedTiles.Count == 1, "(a) Closing the gallery must return to the same Medien tile: " + Selected());
            Require(!shell.MediaReturnAvailableForTests && !mediaReturn.IsVisible && !galleryReturn.IsVisible && !note.IsVisible,
                "(a) No stray return state may be left after closing the gallery.");
            // The tile keeps the focus: no late restore or second focus pass moves it.
            for (int turn = 0; turn < 5; turn++) await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(FocusOn(viaGallery) && Selected() == "r-612.png", "(a) The focus must stay on the Medien tile after closing.");

            // (b) Medien -> show in thread -> gallery from the reader -> show in thread -> back -> close -> archive with "Back to media".
            int chosen = IndexOf("r-618.png");
            await ShowTileAsync(page, chosen);
            await ClickTileAsync(page, shell, chosen);
            Require(Selected() == "r-618.png", "The click did not select the jump tile.");
            Key(Tile(chosen), Avalonia.Input.Key.T);
            await InArchiveAsync("618", "618");
            await UntilAsync(() => mediaReturn.IsEffectivelyVisible);
            Require(shell.MediaReturnAvailableForTests && !galleryReturn.IsVisible, "(b) The jump must offer only 'Back to media'.");
            archive.FindControl<Button>("ArchiveOpenGallery")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            GalleryViewer fromReader = await GalleryAsync("618");
            // The way back names the thread (large reader) or the Archive (embedded reader) it returns to.
            Require(fromReader.ReturnTarget is GalleryReturnTarget.Thread or GalleryReturnTarget.Archive,
                "(b) The gallery from the archive reader must name the thread or the Archive as its way back: " + fromReader.ReturnTarget);
            RequireCloseLabel(fromReader, Texts.T(fromReader.ReturnTarget == GalleryReturnTarget.Thread
                ? "command.gallery.close.thread" : "command.gallery.close.archive"), "Gallery from the archive reader");
            Require(!fromReader.ClosesToMedia && !mediaReturn.IsVisible && shell.MediaReturnAvailableForTests,
                "(b) The open gallery hides the Medien return but must keep it.");
            fromReader.Focus();
            Key(fromReader, Avalonia.Input.Key.T);
            await InArchiveAsync("618", "618");
            await UntilAsync(() => galleryReturn.IsEffectivelyVisible);
            await ReaderQuickSettingsChecks.CheckSettingsRoundTripAsync(shell, "618");
            Require(!mediaReturn.IsVisible && shell.MediaReturnAvailableForTests, "(b) The reader must show only 'Back to gallery' while the gallery waits.");
            galleryReturn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => galleryHost.IsVisible && !galleryReturn.IsVisible);
            Require(ReferenceEquals(galleryHost.Content, fromReader), "(b) The same gallery must come back.");
            await CloseToAsync(fromReader);
            await UntilAsync(() => archiveHost.IsVisible && !mediaHost.IsVisible && mediaReturn.IsEffectivelyVisible);
            Require(!galleryReturn.IsVisible && shell.MediaReturnAvailableForTests && archive.CurrentThread?.Summary.Id.Thread == "618",
                "(b) Closing the gallery must leave the archive reader with 'Back to media' again.");
            mediaReturn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => mediaHost.IsVisible && !archiveHost.IsVisible);
            await shell.MediaReturnTask.WaitAsync(Deadline);
            Require(!shell.MediaReturnAvailableForTests && !mediaReturn.IsVisible, "(b) The return point must end with the return.");
            await UntilAsync(() => FocusOn(chosen));
            Require(Selected() == "r-618.png" && page.SelectedTiles.Count == 1 && !note.IsVisible, "(b) 'Back to media' must lead to the same Medien tile: " + Selected());
            await DirectGalleryOpenGuardAsync(shell, page);
            Console.WriteLine("SMOKE media gallery return [en]: real main window -> (a) Medien tile -> gallery whose close action is 'To media' (name, tooltip with Esc, visible label, help entry and Escape line; 'Zu Medien' after a switch to German) -> T -> thread with only 'Back to gallery', Alt+Left kept in the archive -> back to the same gallery -> Escape -> the same Medien tile focused and selected, no return state left, focus stable; (b) Medien tile -> T -> 'Back to media' -> gallery from the reader ('Close gallery') hides it -> T -> only 'Back to gallery' -> back -> close -> archive reader with 'Back to media' again -> the same Medien tile.");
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
                    }, exception => Console.Error.WriteLine("SMOKE cleanup failed in MediaGalleryReturnChecks: " + exception));
                }
            }
            Require(session.IsProfileReleased, "The gallery return host did not release its private profile.");
        }
        finally
        {
            if (session != null && !session.IsProfileReleased) await session.DisposeAsync().AsTask().WaitAsync(Deadline);
        }
    }
}
