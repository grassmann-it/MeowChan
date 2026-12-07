using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan;

public partial class MainWindow
{
    private sealed class DownloadsWatcherFindingsVisit(DesktopSessionHost session, WatcherRow target)
    {
        internal DesktopSessionHost Session { get; } = session;
        internal WatcherSource Owner { get; } = target.Owner;
        internal DownloadsWatcherKey Key { get; } = target.Key;
        internal BooruWatcherVisitKey StoreKey => new(Key.SourceId, Key.InstanceId, Key.WatcherId);
        internal BooruWatcherVisitBaseline? Baseline { get; set; }
        internal bool Unavailable { get; set; }
        internal bool OnlyNew { get; set; }
        internal bool SnapshotQueued { get; set; }
        internal DownloadsWatcherFindings? Presented { get; set; }
        internal DownloadsWatcherFindings? Projected { get; set; }
        internal DownloadsWatcherFinding[] NewRows { get; set; } = [];
        internal DownloadsWatcherFinding[] OrderedRows { get; set; } = [];
        internal HashSet<string> QueuedPostIds { get; } = new(StringComparer.Ordinal);

        internal bool IsNew(DownloadsWatcherFinding finding) =>
            Baseline is { HasVisited: true } baseline && !baseline.PostIds.Contains(finding.Post.PostId);
    }

    private sealed record DownloadsWatcherArrival(WatcherRow Target, IInputElement? Fallback);

    private DownloadsWatcherFindingsVisit? _downloadsWatcherFindingsVisit;
    private DownloadsWatcherArrival? _downloadsWatcherArrival;
    private Task _downloadsWatcherVisitWrite = Task.CompletedTask;
    private bool _downloadsWatcherVisitCheckQueued;

    private void InitializeDownloadsWatcherFindingsVisit()
    {
        AddHandler(PointerPressedEvent, (_, _) => _downloadsWatcherArrival = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, (_, _) => _downloadsWatcherArrival = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => _downloadsWatcherArrival = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        DownloadsWatcherCounts.EffectiveViewportChanged += (_, _) =>
        {
            QueueDownloadsWatcherVisitCheck();
            if (_downloadsWatcherArrival is { } arrival) QueueDownloadsWatcherArrivalFocus(arrival.Target);
        };
        DownloadsWatcherNewFindings.EffectiveViewportChanged += (_, _) => QueueDownloadsWatcherVisitCheck();
        DownloadsWatcherVisitNotice.EffectiveViewportChanged += (_, _) => QueueDownloadsWatcherVisitCheck();
        DownloadsWatcherQuery.EffectiveViewportChanged += (_, _) =>
        {
            if (_downloadsWatcherArrival is { } arrival) QueueDownloadsWatcherArrivalFocus(arrival.Target);
        };
        Activated += (_, _) => QueueDownloadsWatcherVisitCheck();
        DownloadsWatcherNewFindings.Click += (_, _) =>
        {
            if (!CanUseDownloadsWatchers || !DownloadsWatcherNewFindings.IsEffectivelyVisible || !DownloadsWatcherNewFindings.IsEffectivelyEnabled
                || _downloadsWatcherFindingsVisit is not { Baseline.HasVisited: true } visit)
                return;
            ++_downloadsWatcherNavigationRevision;
            visit.OnlyNew = DownloadsWatcherNewFindings.IsChecked == true;
            _downloadsWatcherFindingsPage = 0;
            RenderDownloadsWatcherInspector();
        };
    }

    private void ResetDownloadsWatcherFindingsVisit()
    {
        _downloadsWatcherArrival = null;
        _downloadsWatcherFindingsVisit = null;
        HideDownloadsWatcherVisitSummary();
    }

    private void HideDownloadsWatcherVisitSummary()
    {
        DownloadsWatcherVisitNotice.IsVisible = false;
        DownloadsWatcherNewFindings.IsVisible = false;
        DownloadsWatcherNoNewFindings.IsVisible = false;
    }

    private DownloadsWatcherFinding[] RenderDownloadsWatcherVisit(WatcherRow target, DownloadsWatcherFindings? findings,
        BooruWatcherView watcher)
    {
        if (findings is null || _downloadsWatcherContent?.HasChoice != true || !_downloadsWatcherDetailsOpen)
        {
            if (findings is null && HasDownloadsWatcherDetailsScope(target)
                && _downloadsWatcherFindingsVisit is { Baseline.HasVisited: true } existing && MatchesDownloadsWatcherVisit(existing, target))
            {
                DownloadsWatcherNewFindings.IsEnabled = false;
                DownloadsWatcherNoNewFindings.IsVisible = false;
            }
            else HideDownloadsWatcherVisitSummary();
            return findings?.Rows ?? [];
        }
        DownloadsWatcherFindingsVisit? visit = _downloadsWatcherFindingsVisit;
        if (visit is null || !MatchesDownloadsWatcherVisit(visit, target))
        {
            DownloadsWatcherFindingsVisit started = new(_session, target);
            visit = started;
            _downloadsWatcherFindingsVisit = visit;
            if (_downloadsWatcherVisit is { } tabVisit)
                OpenActions.Start(() => ReadDownloadsWatcherVisitAsync(started, tabVisit.Token), "booru watcher visit read");
        }

        BooruWatcherVisitBaseline? baseline = visit.Baseline;
        if (baseline is null && !visit.Unavailable)
        {
            HideDownloadsWatcherVisitSummary();
            return findings.Rows;
        }
        DownloadsWatcherNoNewFindings.IsVisible = false;
        DownloadsWatcherVisitNotice.IsVisible = visit.Unavailable || baseline?.HasVisited == false && !watcher.BaselineEstablished
            && watcher.LastCheckedAt is null && watcher.LastCheck is null && watcher.LastCheckReport is null;
        SetInspectorText(DownloadsWatcherVisitNotice, Texts.T(visit.Unavailable
            ? "downloads.watcher.visit.unavailable" : "downloads.watcher.visit.first"));
        DownloadsWatcherNewFindings.IsVisible = baseline?.HasVisited == true;
        if (!ReferenceEquals(visit.Projected, findings))
        {
            visit.Projected = findings;
            visit.NewRows = baseline?.HasVisited == true ? findings.Rows.Where(visit.IsNew).ToArray() : [];
            visit.OrderedRows = visit.NewRows.Length == 0 ? findings.Rows
                : [.. visit.NewRows, .. findings.Rows.Where(finding => !visit.IsNew(finding))];
        }
        if (baseline?.HasVisited == true)
        {
            string label = Texts.T("downloads.watcher.visit.onlyNew", visit.NewRows.Length);
            if (DownloadsWatcherNewFindingsText.Text != label)
            {
                DownloadsWatcherNewFindingsText.Text = label;
                AutomationProperties.SetName(DownloadsWatcherNewFindings, label);
            }
            string description = Texts.T("downloads.watcher.visit.onlyNewHint");
            if (AutomationProperties.GetHelpText(DownloadsWatcherNewFindings) != description)
                AutomationProperties.SetHelpText(DownloadsWatcherNewFindings, description);
            SetInspectorTip(DownloadsWatcherNewFindings, description);
            DownloadsWatcherNewFindings.IsChecked = visit.OnlyNew;
            DownloadsWatcherNewFindings.IsEnabled = CanUseDownloadsWatchers;
            DownloadsWatcherNoNewFindings.IsVisible = visit.OnlyNew && visit.NewRows.Length == 0;
        }
        QueueDownloadsWatcherVisitCheck();
        return visit.OnlyNew ? visit.NewRows : visit.OrderedRows;
    }

    private void FocusDownloadsWatcherArrival(WatcherRow target)
    {
        _ = TryFocusDownloadsWatcherArrivalFallback();
        // The Downloads controls can still be waiting for their first layout after navigation.
        _downloadsWatcherArrival = new(target, FocusManager?.GetFocusedElement());
        QueueDownloadsWatcherArrivalFocus(target);
    }

    private bool TryFocusDownloadsWatcherArrivalFallback()
    {
        if (DownloadsWatcherQuery.IsEffectivelyVisible && DownloadsWatcherQuery.IsEffectivelyEnabled && DownloadsWatcherQuery.Focus())
        {
            DownloadsWatcherQuery.BringIntoView();
            return true;
        }
        FocusDownloadsWatcherList();
        return DownloadsWatcherList.IsKeyboardFocusWithin || DownloadsWatcherList.Focus();
    }

    private void QueueDownloadsWatcherArrivalFocus(WatcherRow target)
    {
        if (_downloadsWatcherArrival is not { } arrival || arrival.Target.Key != target.Key
            || !ReferenceEquals(arrival.Target.Owner, target.Owner) || !HasDownloadsWatcherDetails(target)) return;

        if (_downloadsWatcherFindingsVisit is { Baseline: null, Unavailable: false }) return;

        // Wait for the destination to be laid out, including when there are no new findings.
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_downloadsWatcherArrival, arrival)
                || !CanUseDownloadsWatchers || SelectedDownloadsWatcher is not { } selected || !IsDownloadsWatcherCurrent(selected)
                || arrival.Target.Key != selected.Key || !ReferenceEquals(arrival.Target.Owner, selected.Owner)
                || !HasDownloadsWatcherDetails(selected)) return;
            IInputElement? focused = FocusManager?.GetFocusedElement();
            bool listFallback = ReferenceEquals(focused, DownloadsWatcherList)
                || ReferenceEquals(focused, DownloadsWatcherList.ContainerFromItem(selected));
            if (focused is not null && !ReferenceEquals(focused, arrival.Fallback)
                && !DownloadsWatcherQuery.IsKeyboardFocusWithin && !listFallback)
            {
                _downloadsWatcherArrival = null;
                return;
            }
            if (_downloadsWatcherFindingsVisit is { Baseline: null, Unavailable: false }) return;
            if (_downloadsWatcherFindingsVisit is { NewRows.Length: > 0 } visit && MatchesDownloadsWatcherVisit(visit, selected))
            {
                if (DownloadsWatcherNewFindings.IsEffectivelyVisible && DownloadsWatcherNewFindings.IsEffectivelyEnabled
                    && DownloadsWatcherNewFindings.Focus())
                {
                    _downloadsWatcherArrival = null;
                    DownloadsWatcherNewFindings.BringIntoView();
                }
            }
            else if (TryFocusDownloadsWatcherArrivalFallback()) _downloadsWatcherArrival = null;
        }, DispatcherPriority.Loaded);
    }

    private bool MatchesDownloadsWatcherVisit(DownloadsWatcherFindingsVisit visit, WatcherRow target) =>
        ReferenceEquals(visit.Session, _session) && ReferenceEquals(visit.Owner, target.Owner) && visit.Key == target.Key;

    private async Task ReadDownloadsWatcherVisitAsync(DownloadsWatcherFindingsVisit visit, CancellationToken token)
    {
        await _downloadsWatcherVisitWrite;
        if (token.IsCancellationRequested || !ReferenceEquals(visit, _downloadsWatcherFindingsVisit)) return;
        try
        {
            visit.Baseline = await Task.Run(() => visit.Session.ReadBooruWatcherVisit(visit.StoreKey, token), token);
            visit.Unavailable = visit.Baseline is null;
        }
        catch (Exception error) when (WatcherVisitStorageError(error)) { visit.Unavailable = true; }
        if (token.IsCancellationRequested || !ReferenceEquals(visit, _downloadsWatcherFindingsVisit)) return;
        RenderDownloadsWatcherInspector();
        SetDownloadsWatcherFindingRows(DownloadsWatcherFindingsList.ItemsSource as DownloadsWatcherFinding[] ?? [], force: true);
    }

    private void QueueDownloadsWatcherVisitCheck()
    {
        if (_downloadsWatcherVisitCheckQueued || _downloadsWatcherFindingsVisit is not { Baseline: not null, Unavailable: false }
            || !DownloadsWatcherVisitAnchor.IsEffectivelyVisible)
            return;
        _downloadsWatcherVisitCheckQueued = true;
        // Check the current projection only after the UI has had a chance to lay it out and render it.
        Dispatcher.UIThread.Post(() =>
        {
            _downloadsWatcherVisitCheckQueued = false;
            RecordPresentedDownloadsWatcherFindings();
        }, DispatcherPriority.Background);
    }

    private void RecordPresentedDownloadsWatcherFindings()
    {
        if (_downloadsWatcherFindingsVisit is not { Baseline: { } baseline, Unavailable: false } visit
            || !DownloadsWatcherTabShowing || !_downloadsWatcherDetailsOpen || !IsActive
            || WindowState == WindowState.Minimized || _downloadsWatcherContent?.HasChoice != true
            || SelectedDownloadsWatcher is not { } target || !MatchesDownloadsWatcherVisit(visit, target)
            || !HasDownloadsWatcherDetails(target) || !IsDownloadsWatcherCurrent(target)
            || _downloadsWatcherDetails?.Findings is not { } findings || ReferenceEquals(visit.Presented, findings)
            || !ReferenceEquals(visit.Projected, findings)
            || !IsDownloadsWatcherVisitAnchorOnScreen())
            return;
        // Only the first published snapshot sets a neutral first-visit baseline. Updates later
        // in that visit have no new-since-last-visit indicator, so those arrivals stay new next time.
        if (!baseline.HasVisited && visit.SnapshotQueued) return;
        visit.Presented = findings;
        List<string> ids = new();
        foreach (DownloadsWatcherFinding row in findings.Rows)
            if (!baseline.PostIds.Contains(row.Post.PostId) && visit.QueuedPostIds.Add(row.Post.PostId))
                ids.Add(row.Post.PostId);
        if (ids.Count == 0 && (baseline.HasVisited || visit.SnapshotQueued)) return;
        visit.SnapshotQueued = true;
        Task previous = _downloadsWatcherVisitWrite;
        _downloadsWatcherVisitWrite = OpenActions.StartObserved(() => SaveDownloadsWatcherVisitAsync(previous, visit, ids),
            "booru watcher visit write");
    }

    private Control DownloadsWatcherVisitAnchor => DownloadsWatcherNewFindings.IsVisible ? DownloadsWatcherNewFindings
        : DownloadsWatcherVisitNotice.IsVisible ? DownloadsWatcherVisitNotice : DownloadsWatcherCounts;

    private bool IsDownloadsWatcherVisitAnchorOnScreen()
    {
        Control summary = DownloadsWatcherVisitAnchor;
        if (!summary.IsEffectivelyVisible || summary.Bounds.Height <= 0
            || summary.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport
            || summary.TranslatePoint(default, viewport) is not { } origin)
            return false;
        Rect visible = new Rect(origin, summary.Bounds.Size).Intersect(new Rect(viewport.Bounds.Size));
        return visible.Width > 0 && visible.Height >= summary.Bounds.Height - 0.5;
    }

    private async Task SaveDownloadsWatcherVisitAsync(Task previous, DownloadsWatcherFindingsVisit visit, List<string> ids)
    {
        await previous;
        if (visit.Unavailable) return;
        try
        {
            await visit.Session.RecordBooruWatcherVisitAsync(visit.StoreKey, ids);
        }
        catch (Exception error) when (WatcherVisitStorageError(error))
        {
            visit.Unavailable = true;
            if (ReferenceEquals(visit, _downloadsWatcherFindingsVisit)) RenderDownloadsWatcherInspector();
        }
    }

    private static bool WatcherVisitStorageError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or SqliteException;
}
