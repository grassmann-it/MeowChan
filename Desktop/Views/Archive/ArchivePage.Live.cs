using MeowChan.Desktop.WorkViews;
using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Diagnostics;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private DispatcherTimer? _readerUpdateTimer;
    private bool _readerUpdateTimerParked;
    private bool _checkingReaderUpdate;
    private bool _readerUpdateCatchUp;
    private long _readerCoverageRevision;
    // P-043 counters. ReaderSummaryChecks counts poll rounds that touched the catalog; since the poll is a
    // revision probe it equals ReaderRevisionProbes. ReaderThreadReads counts the full reads (summary with its
    // post COUNT plus all posts) that only a changed revision starts. ReaderHiddenSkips counts polls refused
    // because the reader's window was minimised, hidden in the tray or the pane was not shown.
    internal long ReaderSummaryChecks { get; private set; }
    internal long ReaderRevisionProbes { get; private set; }
    internal long ReaderThreadReads { get; private set; }
    internal long ReaderHiddenSkips { get; private set; }
    internal long ReaderSummaryCoveredSkips { get; private set; }
    internal long ReaderSummaryStaleResults { get; private set; }
    internal long ReaderUpdateTargetLookups { get; private set; }
    private Window? _readerVisibilityWindow;
    private bool _readerWindowShown;
    /// <summary>The catch-up poll started when the reader's window became visible again (tests await it).</summary>
    internal Task ReaderVisibilityCatchUpTask { get; private set; } = Task.CompletedTask;
    internal bool HasPendingReaderUpdate => _pendingReaderUpdate != null;
    private bool _followReader;
    private ResourceId? _liveReaderId;
    private ArchivedThreadView? _readerChangesBaseline;
    private PreparedReaderUpdate? _preparedReaderUpdate;
    // The catalog revision the reader last inspected (shown or fully read); null once the thread left the catalog.
    private long? _inspectedReaderRevision;
    private ArchiveThreadSummary? _pendingReaderUpdate;
    private ArchiveThreadSummary? _latestReaderSummary;
    internal Func<ResourceId, bool>? CanFollowLive { get; set; }
    internal Func<bool>? ReaderRefreshAllowed { get; set; }

    private sealed record PreparedReaderUpdate(ArchivedThreadView Displayed, ArchivedThreadView Candidate,
        string? FirstNew, string? LastNew)
    {
        internal static PreparedReaderUpdate? Compare(ArchivedThreadView displayed, ArchivedThreadView candidate,
            CancellationToken token)
        {
            var changes = MeowChan.Desktop.ReaderThreadChanges.Compare(displayed, candidate, token);
            if (changes.Count == 0) return null;
            string? first = null, last = null;
            foreach (var change in changes)
            {
                token.ThrowIfCancellationRequested();
                if (!change.New) continue;
                first ??= change.PostId;
                last = change.PostId;
            }
            return new(displayed, candidate, first, last);
        }
    }

    private void InitializeReaderUpdates()
    {
        _readerUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _readerUpdateTimer.Tick += async (_, _) => await CheckReaderUpdatesAsync();
        _readerUpdateTimerParked = true; // An unattached reader has no visible window to poll for.
        // R3: following live is "Show new posts automatically" of the settings popover (the command keeps its id and its Ctrl+Shift+L,
        // which the shell routes to ToggleFollowLiveByShortcut); the shortcut must not also toggle through the menu's key handler.
        RegisterViewOption("watch.follow-live", () => _followReader, () => _ = SetFollowLiveAsync(!_followReader),
            isEnabled: () => CanChangeFollowLive, note: FollowLiveNote, shortcutViaRouter: true);
        ArchiveReaderPane.AttachedToVisualTree += (_, _) => WatchReaderVisibilityWindow(TopLevel.GetTopLevel(ArchiveReaderPane) as Window);
        ArchiveReaderPane.DetachedFromVisualTree += (_, _) => WatchReaderVisibilityWindow(null);
        WatchReaderVisibilityWindow(TopLevel.GetTopLevel(ArchiveReaderPane) as Window);
        LocalizeReaderUpdates();
    }

    private void LocalizeReaderUpdates()
    {
        ReaderShowNewPosts.Content = Texts.T("reader.view.show");
        AutomationProperties.SetName(ReaderShowNewPosts, CommandCatalog.Label("reader.show-new-posts"));
        ToolTip.SetTip(ReaderShowNewPosts, CommandBindings.Tooltip("reader.show-new-posts"));
        LocalizeReaderUnread();
        LocalizeReaderLink();
        UpdateReaderUpdateControls();
    }

    private void ReaderSnapshotLoaded()
    {
        ClearBookmarkHighlight();
        _readerChangesDialog?.Close();
        ResourceId? id = _thread?.Summary.Id;
        if (_liveReaderId != id)
        {
            _followReader = false;
            _liveReaderId = id;
        }
        if (_thread?.Summary.Id != _readerChangesBaseline?.Summary.Id || _readerChangesBaseline is null)
            _readerChangesBaseline = _thread;
        _pendingReaderUpdate = null;
        _preparedReaderUpdate = null;
        _inspectedReaderRevision = _thread?.Summary.Revision;
        _latestReaderSummary = _thread?.Summary;
        UpdateReaderUpdateControls();
    }

    private bool MayFollow(ArchiveThreadSummary? summary) => summary != null && summary.CaptureEnabled
        && summary.SourceState == ThreadSourceState.Active && CanFollowLive?.Invoke(summary.Id) == true;

    /// <summary>Why following live is impossible for this thread, or null when nothing but a transient state is in the way.</summary>
    internal static string? FollowLiveReason(ArchiveThreadSummary? summary, bool watched)
    {
        if (summary == null) return null;
        if (!watched) return Texts.T("reader.live.reason.notWatched");
        if (!summary.CaptureEnabled) return Texts.T("reader.live.reason.captureOff");
        return summary.SourceState switch
        {
            ThreadSourceState.Archived => Texts.T("reader.live.reason.sourceArchived"),
            ThreadSourceState.NotFound => Texts.T("reader.live.reason.sourceGone"),
            _ => null
        };
    }

    private void UpdateReaderUpdateControls()
    {
        ArchiveThreadSummary? summary = _latestReaderSummary;
        if (!MayFollow(summary)) _followReader = false;
        // The status line says whether the new posts are shown automatically (the switch itself is in the settings popover, section Thread).
        RefreshReaderSettings();
        TextBlock liveState = ReaderLiveState;
        liveState.Text = Texts.T("reader.live.stateOn");
        WorkViewGate.Apply(liveState, ArchiveWorkView, _followReader);
        bool pending = _pendingReaderUpdate != null;
        WorkViewGate.Apply(ReaderShowNewPosts, ArchiveWorkView, pending);
        ReaderShowNewPosts.IsEnabled = !_busy;
        TextBlock notice = ReaderNewPostsNotice;
        WorkViewGate.Apply(notice, ArchiveWorkView, pending);
        ReaderNewPostsBar.IsVisible = ReaderShowNewPosts.IsVisible || notice.IsVisible;
        int added = (_pendingReaderUpdate?.PostCount ?? 0) - (_thread?.PostCount ?? 0);
        string text = !pending ? string.Empty
            : added > 0 ? Texts.Count("reader.newPostsCount", added) : Texts.T("reader.savedUpdate");
        if (notice.Text != text) notice.Text = text;
    }

    /// <summary>Whether the open thread's new saved posts are shown without a click (session-wide, reset on a thread switch).</summary>
    internal bool FollowLive => _followReader;

    /// <summary>The switch is usable: the thread is watched with post capture on and an active source, and nothing is running.</summary>
    internal bool CanChangeFollowLive => !_ended && !IsFilenameSearchOpen && !_busy && MayFollow(_latestReaderSummary);

    /// <summary>The tip of the menu entry: what it does and the one cause that is missing right now (also shown while disabled).</summary>
    private string FollowLiveNote()
    {
        ArchiveThreadSummary? summary = _latestReaderSummary;
        string tip = Texts.T("reader.liveHint");
        bool watched = summary != null && CanFollowLive?.Invoke(summary.Id) == true;
        if (FollowLiveReason(summary, watched) is { } reason) tip += Environment.NewLine + reason;
        return tip;
    }

    /// <summary>Switches "Show new posts automatically" for the open thread; refused (and off) where following is impossible.</summary>
    internal async Task SetFollowLiveAsync(bool enabled)
    {
        if (_ended) return;
        _followReader = enabled && MayFollow(_latestReaderSummary);
        UpdateReaderUpdateControls();
        if (_followReader) await CheckReaderUpdatesAsync();
    }

    // The coverage epoch also rejects a read that returns after cover -> uncover. Keep one
    // catch-up flag while that read still owns the slot; its completion starts the latest query.
    private void ReaderCoverageChanged()
    {
        ++_readerCoverageRevision;
        _readerUpdateCatchUp = true;
        if (!_obscuredByGallery && !_checkingReaderUpdate) _ = CheckReaderUpdatesAsync();
    }

    // P-043: only a reader that can be seen polls. The pane moves between the archive page and the large reader,
    // so the window is the pane's current top level; minimised or hidden (tray) means no poll at all.
    private bool ReaderWindowShown => _readerVisibilityWindow is { IsVisible: true } window
        && window.WindowState != WindowState.Minimized;
    private bool ReaderPaneShown => ArchiveReaderPane.IsEffectivelyVisible && ReaderWindowShown;

    private void WatchReaderVisibilityWindow(Window? window)
    {
        if (_ended) window = null;
        if (!ReferenceEquals(window, _readerVisibilityWindow))
        {
            if (_readerVisibilityWindow != null) _readerVisibilityWindow.PropertyChanged -= OnReaderVisibilityWindowPropertyChanged;
            _readerVisibilityWindow = window;
            if (window != null) window.PropertyChanged += OnReaderVisibilityWindowPropertyChanged;
        }
        ReaderVisibilityChanged();
    }

    private void OnReaderVisibilityWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty) ReaderVisibilityChanged();
    }

    // Hiding rejects a probe that is still running (same epoch as gallery coverage) and parks the 2 s timer itself;
    // showing starts it again and catches up once.
    private void ReaderVisibilityChanged()
    {
        bool shown = ReaderWindowShown;
        if (shown == _readerWindowShown) return;
        _readerWindowShown = shown;
        // Only a timer this visibility rule parked is restarted: a caller that stopped it deliberately keeps it stopped.
        if (_readerUpdateTimer != null)
        {
            if (shown)
            {
                if (_readerUpdateTimerParked)
                {
                    _readerUpdateTimerParked = false;
                    _readerUpdateTimer.Start();
                }
            }
            else if (_readerUpdateTimer.IsEnabled)
            {
                _readerUpdateTimerParked = true;
                _readerUpdateTimer.Stop();
            }
        }
        ++_readerCoverageRevision;
        _readerUpdateCatchUp = true;
        if (shown && !_ended && !_obscuredByGallery && !_checkingReaderUpdate) ReaderVisibilityCatchUpTask = CheckReaderUpdatesAsync();
    }

    private bool CanCheckReaderUpdate => !_ended && !IsFilenameSearchOpen && _available && !_busy && !_obscuredByGallery
        && _thread != null && _openReader != null && ReaderPaneShown && _showReader;

    // One poll at a time. Ordinary timer ticks do not pile up follow-up queries. A poll reads only the thread's
    // revision by primary key; posts are read (and compared with the shown snapshot) only when it changed.
    internal async Task CheckReaderUpdatesAsync()
    {
        if (_obscuredByGallery)
        {
            _readerUpdateCatchUp = true;
            ReaderSummaryCoveredSkips++;
            PerformanceDiagnostics.Record("archive.reader.summary", "covered-skip", revision: _readerCoverageRevision);
        }
        else if (!_ended && _thread != null && !ReaderPaneShown)
        {
            _readerUpdateCatchUp = true;
            ReaderHiddenSkips++;
        }
        if (_checkingReaderUpdate || !CanCheckReaderUpdate) return;
        _checkingReaderUpdate = true;
        try
        {
            do
            {
                _readerUpdateCatchUp = false;
                ArchivedThreadView displayed = _thread!;
                ResourceId id = displayed.Summary.Id;
                int request = _contentRequest;
                int interaction = _readerInteractionRevision;
                long coverage = _readerCoverageRevision;
                long? inspected = _inspectedReaderRevision;
                long diagnostic = PerformanceDiagnostics.NextId();
                bool Current() => !_ended && !IsFilenameSearchOpen && !_obscuredByGallery && coverage == _readerCoverageRevision
                    && request == _contentRequest && ReferenceEquals(_thread, displayed) && _showReader;
                using var measurement = PerformanceDiagnostics.Measure("archive.reader.summary", diagnostic,
                    revision: coverage);
                try
                {
                    ReaderSummaryChecks++;
                    ReaderRevisionProbes++;
                    await using ArchiveReader reader = await _openReader!(_lifetime.Token);
                    long? revision = await reader.ReadThreadRevisionAsync(id, _lifetime.Token);
                    ArchivedThreadView? prepared = null;
                    // A different revision (also a thread that reappeared) starts one full read. Without a
                    // per-post revision in the catalog an edit or deletion is only visible in the posts themselves.
                    bool scanned = revision != null && revision != inspected && Current();
                    PreparedReaderUpdate? update = null;
                    if (scanned)
                    {
                        ReaderThreadReads++;
                        prepared = await reader.ReadThreadAsync(id, _lifetime.Token);
                        if (Current() && prepared is { } candidate)
                            update = await Task.Run(() => PreparedReaderUpdate.Compare(displayed, candidate, _lifetime.Token),
                                _lifetime.Token);
                    }
                    if (!Current())
                    {
                        ReaderSummaryStaleResults++;
                        PerformanceDiagnostics.Record("archive.reader.summary", "stale", diagnostic, revision: coverage);
                    }
                    else
                    {
                        if (revision == null || (scanned && prepared == null))
                        {
                            // The thread left the catalog: nothing to offer or follow until it returns.
                            _latestReaderSummary = null;
                            _inspectedReaderRevision = null;
                            _pendingReaderUpdate = null;
                            _preparedReaderUpdate = null;
                            _followReader = false;
                        }
                        else if (scanned)
                        {
                            _latestReaderSummary = prepared!.Summary;
                            _inspectedReaderRevision = prepared.Summary.Revision;
                            _preparedReaderUpdate = update;
                            _pendingReaderUpdate = update?.Candidate.Summary;
                        }
                        // A stable revision keeps the inspected summary: capture switch and source state bump the
                        // revision too. Whether the thread is still watched is asked live through CanFollowLive.
                        if (!MayFollow(_latestReaderSummary)) _followReader = false;
                        UpdateReaderUpdateControls();
                        if (_followReader && _pendingReaderUpdate != null && interaction == _readerInteractionRevision && MayRefreshReaderNow)
                            await ShowReaderUpdatesAsync(deliberate: false);
                    }
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
                catch (Exception error)
                {
                    if (Current()) Message(Texts.T("reader.updateFailed", error.Message), true);
                    PerformanceDiagnostics.Record("archive.reader.summary", "failed", diagnostic, revision: coverage);
                }
            } while (_readerUpdateCatchUp && CanCheckReaderUpdate);
        }
        finally { _checkingReaderUpdate = false; }
    }

    private bool MayRefreshReaderNow => !_ended && !_obscuredByGallery && ReaderShowsPosts
        && !IsReaderDialogOpen && (ReaderRefreshAllowed?.Invoke() ?? true);

    private async void OnShowReaderUpdates(object? sender, RoutedEventArgs e) => await ShowReaderUpdatesAsync();

    // The two shortcuts act where the live bar is shown: when the switch or the button is not usable, nothing happens.
    internal bool CanToggleFollowLiveByShortcut => !_ended && !IsReaderDialogOpen && ReaderStatusLine.IsEffectivelyVisible
        && CanChangeFollowLive;
    internal void ToggleFollowLiveByShortcut()
    {
        if (CanToggleFollowLiveByShortcut) _ = SetFollowLiveAsync(!_followReader);
    }
    internal bool CanShowNewPostsByShortcut => MayRefreshReaderNow && ReaderShowNewPosts.IsEffectivelyVisible
        && ReaderShowNewPosts.IsEnabled;

    internal async Task ShowReaderUpdatesAsync(bool deliberate = true)
    {
        if (_ended || _busy || _thread == null || _preparedReaderUpdate is not { } update || !MayRefreshReaderNow) return;
        ArchivedThreadView previous = _thread;
        ArchivedThreadView prepared = update.Candidate;
        ResourceId id = previous.Summary.Id;
        int interactionRevision = _readerInteractionRevision;
        string? target;
        if (ReferenceEquals(previous, update.Displayed))
            target = _followReader ? update.LastNew : update.FirstNew;
        else
        {
            target = MeowChan.Desktop.ReaderThreadChanges.NewPostForRefresh(previous, prepared, latest: _followReader, out int lookups);
            ReaderUpdateTargetLookups += lookups;
        }
        // Guard the inner anchor restoration as well as the final follow target. Capturing
        // permission after LoadThreadAsync returns would already be too late for its focus write.
        using ReaderFocusIntent? focusIntent = deliberate ? null : new(this, requireRefreshAllowed: true);
        // A manual refresh with new IDs marks where the old view ended. Edit-only
        // refreshes begin with the same scroll and focus as the previous view.
        if (deliberate && target != null && previous.PostCount > 0)
            _unreadMark = (id, previous.Posts[^1].PostId);
        await LoadThreadAsync(id, resetPage: false, preparedThread: prepared, focusIntent: focusIntent);
        if (_ended || !ReferenceEquals(_thread, prepared) || target == null
            || (!deliberate && (interactionRevision != _readerInteractionRevision || !MayRefreshReaderNow))) return;
        await FocusPostAsync(target, deliberate ? null : interactionRevision, focusIntent: focusIntent);
    }
}
