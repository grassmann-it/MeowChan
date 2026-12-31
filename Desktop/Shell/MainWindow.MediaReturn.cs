using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

// "Show in thread" from Media or Tagging keeps a return point for that visit.
// One transient return point per jump; a newer jump, leaving the archive or returning ends it. While a gallery is open or
// suspended for the reader, the gallery owns the way back and this one is hidden.
public partial class MainWindow
{
    /// <summary>Where the jump's way back goes: the Media page's view (tile, selection, scroll) or the Tagging page's row.</summary>
    private abstract record PageReturn
    {
        internal Func<bool, Task<bool>>? RestoreArchiveSearch { get; set; }
        internal FeedbackToastContent? ArchiveSearchToast { get; set; }
        internal ResourceId? Thread { get; set; }
        internal Action? ResumePlayback { get; init; }
    }
    private sealed record MediaPageReturn(MediaLibraryReturnPoint Point) : PageReturn;
    private sealed record TaggingPageReturn(TagQueueKey Key, Action? RestoreQueuePlace) : PageReturn;

    private PageReturn? _mediaReturn;
    private int _mediaJumpRequest;

    internal bool MediaReturnAvailableForTests => _mediaReturn != null;
    internal bool TaggingReturnAvailableForTests => _mediaReturn is TaggingPageReturn;
    internal Task MediaReturnTask { get; private set; } = Task.CompletedTask;

    private MediaPostReadingOptions? CurrentMediaPostReadingOptions() => InspectorPostFiltersReady
        ? new(InspectorPostFilters, ReaderSettingsPreferences.DateStyle(_config), ReaderSettingsPreferences.Spoilers(_config)) : null;

    private bool CanReturnToMediaPostDock => _largeReaderOpen && _readerOriginPage == WorkspacePage.Media && _gallery == null;

    private async Task OpenMediaPanelPostAsync(MediaPostCapture capture, Control origin)
    {
        if (_isClosing || _selectedPage != WorkspacePage.Media || _largeReaderOpen || _gallery != null) return;
        ArchivePage archive = ArchivePage;
        if (CurrentMediaPostReadingOptions() is not { } options) return;
        ResourceId thread = capture.Thread.Summary.Id;
        bool Current() => !_isClosing && _selectedPage == WorkspacePage.Media && _gallery == null
            && options == CurrentMediaPostReadingOptions() && AllowsInspectorThread(thread);
        if (await archive.OpenReaderAtPostAsync(capture.Thread, capture.Post.PostId, () =>
        {
            OpenLargeReader(origin, [thread]);
            return _largeReaderOpen;
        }, Current)) archive.EnsureLargeReaderFocus();
    }

    private async Task ShowMediaLibraryEntryInThreadAsync(MediaLibraryEntry entry)
    {
        if (_isClosing || entry.Thread.Thread == null || entry.SourceKind != MediaSourceKind.Imageboard || _mediaPage == null) return;
        MediaLibraryReturnPoint point = _mediaPage.CaptureReturnPoint(entry);
        int request = ++_mediaJumpRequest;
        // F1: a thread the archive does not hold leaves the page and the archive's loaded thread as they are.
        if (!await ArchiveHoldsJumpTargetAsync(entry.Thread, JumpStillRequested(request))) return;
        Action? resumePlayback = _mediaPage.PanelVideo?.CapturePlayingReturn();
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        _mediaReturn = new MediaPageReturn(point) { ResumePlayback = resumePlayback };
        UpdateMediaReturn();
        await ShowThreadPostInLargeReaderAsync(entry.Thread, entry.PostId, request);
    }

    /// <summary>A jump started on the page shown now still owns it: no later jump, no other page meanwhile.</summary>
    private Func<bool> JumpStillRequested(int request)
    {
        WorkspacePage page = _selectedPage;
        return () => request == _mediaJumpRequest && !_isClosing && _selectedPage == page;
    }

    /// <summary>
    /// F1 (16.11.2026): "Show in thread" checks that the archive holds the thread before it navigates, sets a return point or suspends a
    /// gallery. A missing thread opened an empty large reader ("Select an archived thread") and cleared the thread the archive showed. Now it
    /// says so and stays where it was (an open gallery shows the note itself: the shell's toasts wait while it covers the window).
    /// </summary>
    private async Task<bool> ArchiveHoldsJumpTargetAsync(ResourceId thread, Func<bool> stillRequested)
    {
        if (_archivePage is not { } archive) return true; // no archive page: the jump's own steps refuse
        bool missing = await archive.ThreadMissingAsync(thread);
        if (!stillRequested()) return false;
        if (!missing) return true;
        string message = Texts.T("archive.showInThread.missing");
        bool galleryCovers = GallerySuppressesFeedback;
        ShowNotification(Texts.T("nav.archive"), message, NotificationType.Warning,
            context: thread.Source + "/" + thread.Board + "/" + thread.Thread, operation: "archive.showInThread");
        if (galleryCovers) _gallery?.SetNotice(message);
        return false;
    }

    // "Show in thread" from the Media and the Tagging page (16.11.2026), like the gallery's: the large reader on the post. First the archive is
    // prepared with the thread, then the large reader opens. Revealing the thread in the list waits until the list is shown
    // or the footer opens the archive. Escape and the origin button return to Media or Tagging.
    // A later jump, a return or leaving the archive meanwhile owns the page (_mediaJumpRequest): this one stops before its next step.
    private async Task ShowThreadPostInLargeReaderAsync(ResourceId thread, string? postId, int request)
    {
        bool Current() => request == _mediaJumpRequest && !_isClosing && _selectedPage == WorkspacePage.Archive;
        ArchivePage archive = ArchivePage;
        if (!Current() || _mediaReturn is not { } target) return;
        target.Thread = thread;
        await archive.LoadThreadAsync(thread);
        if (!Current() || _gallery != null) return;
        if (!_largeReaderOpen) OpenLargeReader(archive.ThreadListFocusTarget, null, includeInScope: thread);
        if (!_largeReaderOpen) return; // a dialog of the reader keeps it inline
        _largeReaderMediaReturn = target;
        Grid.SetRowSpan(ReaderHost, 1); // The footer remains reachable during this reader visit.
        UpdateReaderOriginFooter(target);
        if (postId != null) await archive.FocusPostAsync(postId);
        if (!Current() || !_largeReaderOpen) return;
        archive.EnsureLargeReaderFocus();
        // F6: a post the archived copy does not hold opens the thread at its start, and the reader says why (one note, cleared by the next jump).
        bool postHeld = postId == null || archive.CurrentThread is not { } shown || shown.Summary.Id != thread || shown.FindPostIndex(postId) >= 0;
        archive.ShowReadingPositionMessage(postHeld ? string.Empty : Texts.T("archive.showInThread.postMissing"));
    }

    private void OnLargeReaderListRevealed(ResourceId thread, ArchivePage.ThreadReveal reveal)
    {
        if (_isClosing || !LargeReaderHasMediaOrigin || _largeReaderMediaReturn is not { } target
            || reveal.RestoreSearch is not { } restore) return;
        target.RestoreArchiveSearch ??= restore;
        // This visit can restore the search itself on return. Keep its exact
        // notification so the restore action then disappears, even in overflow.
        if (target.ArchiveSearchToast is { } previous) WorkspaceToasts.Close(previous);
        FeedbackToastContent? notice = null;
        notice = ShowTransientActionNotification(
            () => (Texts.T("nav.archive"), Texts.T("archive.reveal.searchReplaced", ArchivePage.RevealedBoardLabel(thread))),
            TimeSpan.FromSeconds(_config.GetFeedbackLimitOptions().Clamped().ToastActionSeconds),
            [new FeedbackToastAction(() => Texts.T("archive.reveal.restoreSearch"), () => restore(false), "rotate-ccw")],
            () => { if (ReferenceEquals(target.ArchiveSearchToast, notice)) target.ArchiveSearchToast = null; },
            operation: "archive.reveal");
        target.ArchiveSearchToast = notice;
    }

    // Only a thread the archive's search did not find replaces that search (by its board); the toast says so and puts the previous search back.
    private void ShowRevealedSearchToast(ResourceId thread, Func<bool, Task<bool>> restore) => ShowActionNotification(Texts.T("nav.archive"),
        Texts.T("archive.reveal.searchReplaced", ArchivePage.RevealedBoardLabel(thread)), NotificationType.Information,
        new[] { new FeedbackToastAction(Texts.T("archive.reveal.restoreSearch"), () => restore(false), "rotate-ccw") },
        context: ThreadTitlePresentation.WithBoard(thread, ArchivePage.TitleForThreadNotice(thread)), operation: "archive.reveal");

    private void ForgetMediaReturn()
    {
        if (_mediaReturn == null) return;
        _mediaReturn = null;
        ++_mediaJumpRequest;
        UpdateMediaReturn();
    }

    private void UpdateMediaReturn() => _archivePage?.ShowMediaReturn(_mediaReturn != null && !_isClosing
        && _gallery == null && _selectedPage == WorkspacePage.Archive, _mediaReturn is TaggingPageReturn ? "nav.tagging" : "nav.media");

    private bool CanReturnToMedia => _mediaReturn != null && !_isClosing && _gallery == null
        && (_mediaReturn is TaggingPageReturn ? _taggingPage != null : _mediaPage != null)
        && _selectedPage == WorkspacePage.Archive && _archivePage?.IsArchiveCleanupOpen != true && _archivePage?.IsReaderDialogOpen != true;

    private void ReturnToMedia(bool restorePlace = false)
    {
        if (!CanReturnToMedia || _mediaReturn is not { } target) return;
        WorkspacePage destination = target is TaggingPageReturn ? WorkspacePage.Tagging : WorkspacePage.Media;
        if (restorePlace && !CanSelectPage(destination)) return;
        if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
        if (restorePlace) target.ResumePlayback?.Invoke();
        switch (target)
        {
            case TaggingPageReturn tagging:
                ReturnToTaggingPage(tagging.Key, restorePlace ? tagging.RestoreQueuePlace : null);
                break;
            case MediaPageReturn media:
                if (!NavigateWorkspace(WorkspacePage.Media)) return; // also ends the return point and any still running jump
                StartMediaPageReturn(media.Point, "media.return"); // observed: a failure of the restore is logged and shown (F8)
                break;
        }
        if (restorePlace && _selectedPage == destination && target.RestoreArchiveSearch is { } restore)
            OpenActions.Start(async () =>
            {
                if (await restore(true) && target.ArchiveSearchToast is { } toast)
                    WorkspaceToasts.Close(toast);
            }, "archive.reveal.restore");
    }

    // One Back gesture (Alt+Left, Command-Left on macOS) for three "back" buttons that are never needed at the same time:
    // the previous reading position, the gallery the reader was opened from and the media page. The innermost one wins;
    // a command rebound to another gesture only answers to its own. It is resolved here, before the archive's lists see
    // it: a post list would otherwise keep the arrow. Text fields, combo boxes, sliders, menus and open popups keep the
    // key; so does an unrelated page.
    private static readonly string[] BackCommands = { "reader.history-back", "gallery.return", "media.return" };

    // F3: an open gallery owns the way back; the reader hidden under it keeps its history (a suspended gallery shows the reader again).
    private bool CanRunBack(string id) => id switch
    {
        "reader.history-back" => (_gallery == null || _gallerySuspended) && _archivePage?.CanGoHistoryBack == true,
        "gallery.return" => _archivePage?.CanReturnToGallery == true,
        _ => CanReturnToMedia || CanReturnToMediaPostDock
    };

    private bool CanRunQuoteForward => (_gallery == null || _gallerySuspended) && _archivePage?.CanGoHistoryForward == true;

    private void RunBack(string id)
    {
        switch (id)
        {
            case "reader.history-back": _archivePage?.GoHistoryBackByShortcut(); break;
            case "gallery.return": _archivePage?.ReturnToGalleryByShortcut(); break;
            default: if (CanReturnToMediaPostDock) CloseLargeReader(); else ReturnToMedia(); break;
        }
    }

    private bool TryRouteMediaReturn(KeyEventArgs e)
    {
        if (e.Handled || _isClosing || ShortcutService.IsCapturing) return false;
        if (CanReturnFromReaderSettings && ShortcutService.Current.Matches(e, "reader.history-back")
            && CommandRouter.IsRoutingContextActive(this, e.Source) && !OwnsArrowKeys(e.Source))
        {
            e.Handled = true;
            ReturnFromReaderSettings();
            return true;
        }
        if (_selectedPage != WorkspacePage.Archive && !_largeReaderOpen) return false;
        bool forward = CanRunQuoteForward && ShortcutService.Current.Matches(e, "reader.history-forward");
        if (!forward && !BackCommands.Any(candidate => ShortcutService.Current.Matches(e, candidate))) return false;
        if (_archivePage?.IsArchiveCleanupOpen == true || _archivePage?.IsReaderDialogOpen == true) return false;
        if (!CommandRouter.IsRoutingContextActive(this, e.Source) || OwnsArrowKeys(e.Source)) return false;
        if (forward)
        {
            e.Handled = true;
            _archivePage!.GoHistoryForwardByShortcut();
            return true;
        }
        // A rebound command is tried only for its own gesture; each of the three has its own availability.
        string? id = BackCommands.FirstOrDefault(candidate => ShortcutService.Current.Matches(e, candidate) && CanRunBack(candidate));
        if (id == null) return false;
        e.Handled = true;
        RunBack(id);
        return true;
    }

    private static bool OwnsArrowKeys(object? source) => CommandRouter.IsNativeInput(source, Key.None)
        || source is Visual visual && visual.GetSelfAndVisualAncestors().Any(v => v is Slider);

    private void OnShellPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || _isClosing || ShortcutService.IsCapturing) return;
        TryRouteReaderMouseNavigation(e);
    }

    private bool TryRouteReaderMouseNavigation(PointerPressedEventArgs e)
    {
        if (e.Handled || _isClosing) return false;
        if (_gallery != null && !_gallerySuspended) return false;
        if (e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.None) return false;
        PointerUpdateKind kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind is not (PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed)) return false;
        if (_archivePage == null || _archivePage.IsArchiveCleanupOpen || _archivePage.IsReaderDialogOpen) return false;
        if (!CommandRouter.IsRoutingContextActive(this, e.Source)) return false;
        if (e.Source is not Visual source || !_archivePage.IsWithinReaderPane(source)) return false;
        if (source.GetSelfAndVisualAncestors().Any(visual => visual is TextBox or ComboBox or Button or Slider)) return false;

        if (kind == PointerUpdateKind.XButton1Pressed)
        {
            if (CanReturnFromReaderSettings)
            {
                ReturnFromReaderSettings();
                e.Handled = true;
                return true;
            }
            string? id = BackCommands.FirstOrDefault(CanRunBack);
            if (id == null) return false;
            e.Handled = true;
            RunBack(id);
            return true;
        }

        if (CanRunQuoteForward)
        {
            _archivePage.GoHistoryForwardByShortcut();
            e.Handled = true;
            return true;
        }
        return false;
    }
}
