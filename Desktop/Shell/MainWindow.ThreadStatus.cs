using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    internal ThreadRow? FindPublishedThreadStatusRow(DesktopThreadEntry entry) =>
        !_sessionRowsApplying && _threadRows.TryGetValue(entry.WatchId, out ThreadRow? row)
            && ReferenceEquals(row.Snapshot, entry.Snapshot) ? row : null;

    internal ContextMenu? BuildThreadStatusMenu(ThreadRow row, DesktopSessionProjection projection, DiagnosticTarget target,
        Func<bool> scopeCurrent, Action? showDownloads, string context, bool archiveBusy = false)
    {
        if (_isClosing || row.IsHistorical) return null;

        ThreadStatusCommand Available(DesktopSessionProjection frame)
        {
            if (!_restoreCompleted || frame.IsStale || frame.View.State != DesktopSessionState.Ready
                || frame.View.Threads.FirstOrDefault(entry => entry.WatchId == target.WatchId) is not { } watch)
                return ThreadStatusCommand.None;
            ThreadStatusCommand commands = showDownloads == null ? ThreadStatusCommand.None : ThreadStatusCommand.ShowInDownloads;
            if (frame.IsPaused && !frame.IsPauseTransitioning) commands |= ThreadStatusCommand.Resume;
            if (DesktopSessionHost.CanRequestCheck(frame, target)) commands |= ThreadStatusCommand.Check;
            if (DesktopSessionHost.HasRetriableMedia(watch.Snapshot.Work))
                commands |= ThreadStatusCommand.Retry;
            return commands;
        }

        bool Busy() => WorkspaceCommandBusy || RowCommandBusy || _massRetryConfirming || _selectionCommandRunning;
        ThreadStatusPresentation status = ThreadStatusPresenter.Present(row, projection.IsPaused);
        ThreadStatusCommand available = archiveBusy || !Busy() ? Available(projection) : ThreadStatusCommand.None;
        ThreadStatusCommand offered = ThreadStatusPresenter.Commands(status, row, available);
        return ThreadStatus.BuildMenu(ThreadStatusPresenter.MenuNote(row, projection.IsPaused, DateTimeOffset.UtcNow),
            offered, Execute, context, archiveBusy);

        void Execute(ThreadStatusCommand command)
        {
            if (!scopeCurrent() || Busy()) return;
            DesktopSessionProjection frame = _session.Projection;
            if ((Available(frame) & command) == 0) return;
            switch (command)
            {
                case ThreadStatusCommand.Resume:
                    OnPauseClick(InspectorThreadStatus.MenuButton, new RoutedEventArgs());
                    break;
                case ThreadStatusCommand.Check:
                case ThreadStatusCommand.Retry:
                    bool retry = command == ThreadStatusCommand.Retry;
                    OpenActions.Start(() => RunCheckTargetsAsync([target], retry,
                        _ => scopeCurrent() && (Available(_session.Projection) & command) != 0),
                        retry ? "watch.retry-media" : "watch.check");
                    break;
                case ThreadStatusCommand.ShowInDownloads:
                    showDownloads?.Invoke();
                    break;
            }
        }
    }

    private ContextMenu? BuildInspectorThreadStatusMenu()
    {
        if (IsDownloadsWatcherTab) return BuildWatcherStatusMenu();
        if (GetWorkspaceSelection() is not ThreadRow { IsHistorical: false } row || SelectedThreads().Length != 1)
            return null;
        var target = new DiagnosticTarget(DiagnosticTargetKind.Thread, row.WatchId);
        return BuildThreadStatusMenu(row, _session.Projection, target,
            () => InspectorThreadStatus.IsEffectivelyVisible && ReferenceEquals(GetWorkspaceSelection(), row)
                && SelectedThreads().Length == 1, null, "downloads");
    }

    private void PresentInspectorThreadStatus(object? selection, bool single)
    {
        var frame = _session.Projection;
        ThreadStatusPresentation? status = single ? selection switch
        {
            ThreadRow row => ThreadStatusPresenter.Present(row, frame.IsPaused, row.SourceState,
                row.Warmstart?.ConfirmedAtUtc, loading: row.IsHistorical),
            BoardRow board => ThreadStatusPresenter.Passive(ThreadStatusKind.Board,
                board.ErrorDetails.Length > 0 ? WorkspaceIcons.SeverityError : "circle",
                frame.IsPaused ? Texts.T("work.paused") : board.Status,
                board.ErrorDetails.Length > 0 ? board.ErrorDetails : board.Status),
            _ => null
        } : null;
        InspectorThreadStatus.Present(selection, status, announce: !_largeReaderOpen);
        InspectorThreadStatus.Fit(compact: false, countOnly: false, separated: InspectorOriginLinks.IsVisible || !string.IsNullOrEmpty(InspectorSource.Text));
    }
}
