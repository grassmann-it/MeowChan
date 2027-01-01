using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    private bool _sessionRowsApplying;
    private ThreadTitleLookup? _downloadThreadTitles;
    internal event Action? DownloadTitleRulesChanged;

    internal string DownloadThreadTitle(ThreadSnapshot snapshot, string? loadedTitle = null) =>
        ThreadTitlePresentation.ForDownload(snapshot, CurrentMediaPostReadingOptions(), loadedTitle);

    internal bool NeedsDownloadThreadTitle(ThreadSnapshot snapshot) =>
        snapshot.DisplayTitleSource is { } source && string.IsNullOrWhiteSpace(source.Subject)
        && CurrentMediaPostReadingOptions()?.Filters.AppliesTo(snapshot.Id) == true && AllowsInspectorThread(snapshot.Id);

    internal Task<string?> ReadDownloadThreadTitleAsync(ResourceId thread, CancellationToken token) =>
        (_downloadThreadTitles ??= new(_session.OpenArchiveReaderAsync)).ReadAsync(thread, null, CurrentMediaPostReadingOptions(), token);

    private Task<string?> ReadMediaDialogThreadTitleAsync(MediaLibraryEntry entry, CancellationToken token) =>
        AllowsInspectorThread(entry.Thread)
            ? (_downloadThreadTitles ??= new(_session.OpenArchiveReaderAsync)).ReadAsync(entry, CurrentMediaPostReadingOptions(), token)
            : Task.FromResult<string?>(null);
    private bool _rowSlicePosted;
    private DesktopSessionProjection? _applyingSessionProjection;
    private DesktopSessionProjection? _pendingSessionProjection;
    private DesktopSessionProjection? _appliedSessionProjection;
    private IncrementalRowReconciliation<long, DesktopThreadEntry, ThreadRow>? _threadReconciliation;
    private IncrementalRowReconciliation<long, DesktopBoardEntry, BoardRow>? _boardReconciliation;
    private TaskCompletionSource? _sessionRowsApplied;
    private System.Collections.Generic.IReadOnlyList<LanguageInfo>? _appliedRowLanguages;
    private System.Collections.Generic.IReadOnlyList<LanguageInfo>? _applyingRowLanguages;
    internal bool SessionRowsApplying => _sessionRowsApplying;

    private Task AwaitSessionRowsAsync() => _sessionRowsApplied?.Task ?? Task.CompletedTask;

    private void RefreshSession()
    {
        if (_isClosing) return;
        RefreshStartupPreview();
        DesktopSessionProjection projection = _session.Projection;
        if (MeowChan.Diagnostics.PerformanceDiagnostics.Enabled)
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("ui.session.age-us", "observed",
                epoch: projection.Epoch, revision: projection.Version,
                value: (long)System.Diagnostics.Stopwatch.GetElapsedTime(projection.CapturedAtTimestamp).TotalMicroseconds);
        UpdatePauseControls(_restoreCompleted && !WorkspaceEditorBusy);
        RefreshEarlyDownloadsControls();
        _booruPage?.View.SetWatcherSessionPaused(projection.IsPaused);
        RefreshTray();
        NotifyNewWarnings(projection.View);
        RefreshDownloadTargetWaitBanner(projection.TargetWaitStates);
        SyncCompletedThreadsEpoch(projection);
        // P-008: hidden in the tray or minimized only the tray and urgent notices stay current; restore applies once.
        if (DeferSessionWhileHidden()) return;
        NotifyCompletedThreads(projection);
        RefreshWorkspaceStatusText();
        RefreshInspectorMediaFavorites();
        if (_galleryCoversWorkspace)
        {
            _sessionDirtyWhileCovered = true;
            _pendingSessionProjection = projection;
            return;
        }
        if (_archivePage is { } archive) archive.RefreshPublishedThreadFavorites();
        else if (_inspectorThreadFavorite is { } favorite) RefreshInspectorThreadFavorite(favorite.Id);
        if (_sessionRowsApplying)
        {
            if (_applyingSessionProjection!.Version != projection.Version || _applyingSessionProjection.Epoch != projection.Epoch
                || _applyingDownloadSearchRevision != _downloadSearchQueryRevision || !ReferenceEquals(_applyingRowLanguages, Texts.Languages))
                _pendingSessionProjection = projection;
            PostSessionRowSlice();
            return;
        }
        if (DownloadsWarmstartShown && (projection.View.State == DesktopSessionState.Starting
            || projection.View.State == DesktopSessionState.Ready && projection.IsStale))
        {
            RefreshWorkspaceForSessionProgress();
            RefreshDiagnosticPage(projection.View);
            RefreshSourcesPage(projection.View);
            return;
        }
        // Pure presentation invalidations (language, navigation and uncovering) still refresh a complete frame.
        if (_appliedSessionProjection?.Epoch == projection.Epoch && _appliedSessionProjection.Version == projection.Version
            && !DownloadSearchNeedsReconciliation && ReferenceEquals(_appliedRowLanguages, Texts.Languages))
        {
            RefreshWorkspaceForSessionProgress(); RefreshDiagnosticPage(projection.View); RefreshSourcesPage(projection.View);
            return;
        }
        _pendingSessionProjection = null;
        SessionRowFramesBegun++;
        try { BeginSessionRows(projection); }
        catch (Exception error)
        {
            AbandonSessionRows();
            if (!UnhandledErrors.TryRecover(error, "session.rows")) throw;
            return;
        }
        ContinueSessionRows();
    }

    private const int MaxAbandonedRowFrameRetries = 3;
    private int _abandonedRowFramesInARow;

    // A failing frame (a row that cannot be built or updated) must not keep _sessionRowsApplying set: every row command
    // (RowCommandBusy) and every list click guarded by it would stay a silent no-op for the rest of the session. The frame is
    // dropped and the next projection rebuilds the rows from scratch.
    private void AbandonSessionRows()
    {
        _applyingSessionProjection = null;
        _appliedSessionProjection = null;
        _threadReconciliation = null; _boardReconciliation = null;
        _downloadsPromotion?.Dispose();
        _downloadsPromotion = null;
        _sessionRowsApplying = false;
        _sessionRowsApplied?.TrySetResult();
        _sessionRowsApplied = null;
        if (_isClosing) return;
        // Nothing else asks for the next frame: an idle session would keep the half-applied lists until the next engine event.
        // The newest projection is read again by that frame, so the pending one is consumed. A frame that keeps failing is retried a few
        // times only (a deterministic failure must not spin the UI thread); the next engine event starts a fresh frame anyway.
        _pendingSessionProjection = null;
        if (++_abandonedRowFramesInARow <= MaxAbandonedRowFrameRetries) _sessionRefresh.RequestImmediate();
        try { RefreshClipboardMonitor(); RefreshWorkspace(); RefreshStageFavoriteAfterRows(); }
        catch (Exception error) { Log.Warning(error, "The download lists could not be refreshed after a failed row update."); }
    }

    private void BeginSessionRows(DesktopSessionProjection projection)
    {
        _sessionRowsApplying = true;
        _sessionRowsApplied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _applyingSessionProjection = projection;
        _applyingRowLanguages = Texts.Languages;
        CaptureDownloadSearchInput();
        _threadReconciliation = new(projection.View.Threads, _threadRows, UrlList,
            entry => entry.WatchId, row => row.WatchId,
            entry => CreateDownloadsThreadRow(entry, projection),
            (row, entry) => { row.UpdateSnapshot(entry); row.SetPaused(projection.IsPaused); },
            row => { _threadFilterExclusions.Remove(row.WatchId); row.Dispose(); },
            projection.Epoch, projection.Version);
        _boardReconciliation = new(projection.View.Boards, _boardRows, BoardsList,
            entry => entry.WatchId, row => row.WatchId, entry => new BoardRow(entry),
            (row, entry) => row.UpdateSnapshot(entry),
            row => { _boardFilterExclusions.Remove(row.WatchId); row.Dispose(); }, projection.Epoch, projection.Version);
        // Existing selection and focus stay owned by the grids; commands/filter/inspector cannot consume a partial frame.
        RefreshClipboardMonitor();
    }

    private ThreadRow CreateDownloadsThreadRow(DesktopThreadEntry entry, DesktopSessionProjection projection)
    {
        ThreadRow row = new(entry);
        row.SetPaused(projection.IsPaused);
        row.StatusColumnVisible = _statusColumnVisible;
        if (projection.View.State != DesktopSessionState.Ready || projection.IsStale
            || !_cachedThreadsByKey.TryGetValue(DownloadsWarmstartSection.Key(entry), out ThreadRow? cached)
            || !cached.PromoteFromWarmstart(row))
            return row;
        row.Dispose();
        cached.StatusColumnVisible = _statusColumnVisible;
        return cached;
    }

    private void PostSessionRowSlice()
    {
        if (_rowSlicePosted || _isClosing || _galleryCoversWorkspace) return;
        _rowSlicePosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rowSlicePosted = false;
            ContinueSessionRows();
        }, DispatcherPriority.Background);
    }

    private void ContinueSessionRows()
    {
        if (_isClosing || !_sessionRowsApplying) return;
        try { ContinueSessionRowsCore(); }
        catch (Exception error)
        {
            AbandonSessionRows();
            if (!UnhandledErrors.TryRecover(error, "session.rows")) throw;
        }
    }

    private void ContinueSessionRowsCore()
    {
        if (_galleryCoversWorkspace) { _sessionDirtyWhileCovered = true; return; }
        // Exactly one bounded plan step per callback, including filtering/reorder after both source plans.
        if (!_threadReconciliation!.IsCompleted)
        {
            _threadReconciliation.Step(64, TimeSpan.FromMilliseconds(4)); PostSessionRowSlice(); return;
        }
        if (!_boardReconciliation!.IsCompleted)
        {
            _boardReconciliation.Step(64, TimeSpan.FromMilliseconds(4)); PostSessionRowSlice(); return;
        }
        if (!StepDownloadsResultFrame(_applyingSessionProjection!)) { PostSessionRowSlice(); return; }

        DesktopSessionProjection complete = _applyingSessionProjection!;
        _appliedSessionProjection = complete;
        _liveDownloadsDisplayed |= complete.View.State == DesktopSessionState.Ready && !complete.IsStale;
        _appliedRowLanguages = _applyingRowLanguages;
        _applyingSessionProjection = null;
        _threadReconciliation = null; _boardReconciliation = null;
        _sessionRowsApplying = false;
        _abandonedRowFramesInARow = 0;
        // Re-enable an already offered batch when its row-command guard clears;
        // waiting for another clipboard poll would leave a stale disabled action.
        RefreshClipboardMonitor();
        RefreshStartupPreview();
        MeasureThreadStatusColumn();
        RememberDownloadsView();
        if (!SelectedThreads().Any(row => row.WatchId == _threadLeadId)) _threadLeadId = SelectedThreads().FirstOrDefault()?.WatchId;
        if (!SelectedBoards().Any(row => row.WatchId == _boardLeadId)) _boardLeadId = SelectedBoards().FirstOrDefault()?.WatchId;
        _sessionRowsApplied?.TrySetResult();
        _sessionRowsApplied = null;
        RefreshWorkspaceForSessionProgress();
        RefreshStageFavoriteAfterRows();
        TryRevealAdmittedWatch(); // DL-02: a watch that was added a moment ago may only now have its row
        _archivePage?.NotifyArchiveMediaCountsChanged();
        RefreshDiagnosticPage(complete.View); RefreshSourcesPage(complete.View);
        // Keep only the newest pending frame. Yield at a completed frame before beginning it, so inputs can
        // consume complete rows even when progress continues faster than a large reconciliation can finish.
        if (_pendingSessionProjection != null || _appliedSessionProjection == null
            || DownloadSearchNeedsReconciliation || !ReferenceEquals(_appliedRowLanguages, Texts.Languages))
        {
            _pendingSessionProjection = null;
            _sessionRefresh.RequestImmediate();
        }
    }

    private void RefreshStageFavoriteAfterRows()
    {
        // A favorite notification can arrive between row slices. The command guard
        // then hides the selection, disabling the star. An unchanged entry does
        // not rebuild its stage, so recheck availability and the saved value now.
        if (_inspectorStagedEntry != null && _inspectorStageFavorite is { IsEnabled: false } star)
            star.Refresh();
    }

    private bool StepDownloadsResultFrame(DesktopSessionProjection projection)
    {
        // Selection changes caused by collection edits belong to the same guarded slice as the
        // existing search plan. Actual clicks and typing between slices stay with the grids.
        if (DownloadsWarmstartShown && projection.View.State != DesktopSessionState.Starting
            && (projection.View.State != DesktopSessionState.Ready || !projection.IsStale))
        {
            _steppingDownloadSearch = true;
            try { if (!StepPromoteDownloadsWarmstart(projection)) return false; }
            finally { _steppingDownloadSearch = false; }
        }
        if (!StepDownloadSearch(projection)) return false;
        if (_warmstartPromotionCompleted)
        {
            _warmstartPromotionCompleted = false;
            RecordLivePromoted(DownloadsWarmstartSection.Name);
        }
        return true;
    }
}
