using System;
using MeowChan.Archive;
using MeowChan.Desktop;

namespace MeowChan;

public partial class ArchivePage
{
    private bool _readerProjectionParked;
    private ReaderAnchor? _parkedReaderAnchor;
    private bool _parkedReaderFocus;

    internal Func<long>? ReaderProjectionBudget { get; set; }
    private long ReaderProjectionLimit => ReaderProjectionBudget?.Invoke() ?? Config.ReaderProjectionMiBDefault * 1048576L;

    internal void ParkReaderProjections()
    {
        if (_ended || _readerProjectionParked || !_showReader || _selectedThread == null || IsFilenameSearchOpen) return;
        _parkedReaderAnchor = CaptureReaderAnchor() ?? _projectionAnchor;
        _parkedReaderFocus = ArchivePosts.IsKeyboardFocusWithin;
        _readerProjectionParked = true;
        if (_thread == null && _busy && _runningList == null)
        {
            ++_contentRequest;
            _contentCancellation?.Cancel();
            _busy = false;
        }
        CancelProjectionBuild();
        _projection = null;
        _quoteGraph = null;
        _projectionAnchor = null;
        _projectionAnchorFocus = false;
        _failedProjectionInputs = null;
        CancelReferences();
        CloseQuotePreview();
        CloseThreadFind();
        DismissReaderThreadInfo();
        _readerChangesDialog?.Close();
        _preparedReaderUpdate = null;
        _inspectedReaderRevision = null;
        TrimQuoteHistory(_history, 0);
        TrimQuoteHistory(_forwardHistory, 0);
        CancelInlineReplies();
        _legacyReplyCounts = null;
        _replyCountSnapshot = null;
        _postInteraction = new();
        _postInteractionThread = null;
        CancelPreviewWork();
        _retainedMediaPosition = CaptureMediaPosition(compact: true);
        CancelMediaLoad();
        _mediaMenuPresenter.Invalidate();
        _displayedSidebarMedium = null;
        _savedMediaSidebarRow = null;
        _assets = _shownMedia = Array.Empty<ArchiveAssetRow>();
        _threadMediaTarget = null;
        _pendingMediaSelection.Clear();
        _rebindingMedia = true;
        try
        {
            ArchiveMediaGrid.ItemsSource = null;
            ArchiveMediaTiles.ItemsSource = null;
        }
        finally { _rebindingMedia = false; }
        ArchivePosts.ItemsSource = null;

        if (_thread is { } thread && _openReader != null && ReaderProjectionMemory.Estimate(thread) > ReaderProjectionLimit)
            _thread = null;
        if (!ReferenceEquals(_readerChangesBaseline, _thread)) _readerChangesBaseline = null;
        AnnounceProjection();
    }

    private void ResumeReaderProjections()
    {
        if (!_readerProjectionParked) return;
        _readerProjectionParked = false;
        ReaderAnchor? anchor = _parkedReaderAnchor;
        bool focus = _parkedReaderFocus;
        _parkedReaderAnchor = null;
        _parkedReaderFocus = false;
        if (_thread is { } thread)
        {
            _mediaProjectionPending = true;
            RenderThread();
            MediaLoadTask = LoadMediaAsync(thread);
            if (anchor != null) ReaderViewTask = RestoreReaderAnchorAsync(anchor, restoreFocus: focus, preserveTab: true);
        }
        else if (_selectedThread is { } selected && _showReader)
            OpenActions.Start(() => LoadThreadAsync(selected, resetPage: false, null, null, entryAnchor: anchor,
                restoreAnchorFocus: focus), "archive.reader.restore-hidden");
    }
}
