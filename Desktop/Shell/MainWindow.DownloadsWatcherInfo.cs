using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private FlyoutBase? _threadInspectorMoreFlyout;
    private bool _watcherInspectorMode;
    private int? _downloadsWatcherFindingCount;
    private readonly (Button Button, TextBlock Value)[] _watcherMetrics = new (Button, TextBlock)[3];
    private readonly (Grid Row, SelectableTextBlock Value)[] _watcherFacts = new (Grid, SelectableTextBlock)[5];
    private readonly Button _watcherInfoCopyQuery = new() { Name = "DownloadsWatcherCopyQuery", Classes = { "ghost", "icon-square" } };
    private readonly Button _watcherInfoCopyDirectory = new() { Name = "DownloadsWatcherCopyDirectory", Classes = { "ghost", "icon-square" } };
    private readonly Button _watcherInfoOpenDirectory = new() { Name = "DownloadsWatcherOpenDirectory", Classes = { "ghost", "icon-square" } };
    private readonly Button _watcherRules = new() { Classes = { "subtle", "inspector-info-button" } };
    private readonly Button _watcherSettings = new() { Classes = { "subtle", "inspector-info-button" } };
    private readonly Button _watcherShowCheckFindings = new()
    {
        Name = "DownloadsWatcherShowCheckFindings",
        Classes = { "subtle", "inspector-info-button", "settings-action-text" },
        HorizontalAlignment = HorizontalAlignment.Left
    };
    private WatcherRow? _presentedWatcherInfo;
    private BooruWatcherCheckReportView? _presentedWatcherReport;

    private Button[] WatcherHeaderButtons =>
        [DownloadsWatcherCheck, DownloadsWatcherPause, DownloadsWatcherOpenBooru, DownloadsWatcherOpenLatestLocal];

    private void SetWatcherInspectorMode(bool watcher)
    {
        if (_watcherInspectorMode == watcher) return;
        _watcherInspectorMode = watcher;
        bool restoring = _restoringInspectorTab;
        _restoringInspectorTab = true;
        try { InspectorPostTab.IsVisible = !watcher; }
        finally { _restoringInspectorTab = restoring; }
        if (watcher)
        {
            InspectorMoreActions.Flyout?.Hide();
            InspectorMoreActions.Flyout = null;
            foreach (var action in new[] { InspectorReadPosts, InspectorCheckButton, InspectorFolderAction,
                         InspectorBrowserAction, InspectorRetryAction, InspectorRemoveAction })
            {
                ActionLabelRow.SetOffered(action, false);
                action.IsVisible = false;
            }
        }
        else
        {
            _downloadsWatcherDetailsMenu?.Close();
            ClearDownloadsWatcherInfoScope();
            InspectorMoreActions.Flyout = _threadInspectorMoreFlyout;
            foreach (var action in WatcherHeaderButtons)
            {
                ActionLabelRow.SetOffered(action, false);
                action.IsVisible = false;
            }
            InspectorProgressBar.IsIndeterminate = false;
            InspectorProgressBar.Opacity = 1;
            InspectorMoreActions.IsEnabled = true;
        }
    }

    private void PresentWatcherHeader(WatcherRow selected, BooruWatcherRowView row, DownloadsWatcherFindings? findings)
    {
        SetWatcherInspectorMode(true);
        // The thread branch hides the row for an empty selection; only the thread branch shows it again.
        InspectorActionRow.IsVisible = true;
        var watcher = row.Watcher;
        if (InspectorTitle.Text != watcher.Query) InspectorTitle.Text = watcher.Query;
        SetInspectorText(InspectorSource, selected.Source);
        string source = selected.Source;
        if (GetWatcherAccount(selected.Owner.Services) is { } account
            && _watcherAccountReads.GetValueOrDefault(account.Scope) is { State: PluginHost.Secrets.BooruAccountState.Ready })
            source += " · " + Texts.T("downloads.watcher.details.account");
        SetInspectorTip(InspectorTitle, watcher.Query + Environment.NewLine + source);
        SetInspectorTip(InspectorSource, source);
        AutomationProperties.SetHelpText(InspectorSource, source);
        InspectorThreadStatus.Present((selected.Owner, selected.Key), WatcherStatus(selected, row));
        InspectorThreadStatus.Fit(compact: false, countOnly: false, separated: selected.Source.Length > 0);

        string? blocked = DownloadsWatcherUnavailable(selected, selected.Owner.Model.View);
        _downloadsWatcherPauseAction = DownloadsWatcherPauseAction(row);
        Present(DownloadsWatcherCheck, WatcherAction.Check, Texts.T(BooruText.WatcherCheckName(watcher), watcher.Query));
        Present(DownloadsWatcherPause, _downloadsWatcherPauseAction,
            Texts.T(_downloadsWatcherPauseAction == WatcherAction.Resume ? "booru.ui.watcher.resumeFor" : "booru.ui.watcher.pauseFor", watcher.Query));
        Present(DownloadsWatcherOpenBooru, WatcherAction.OpenBooru);
        Present(DownloadsWatcherOpenLatestLocal, WatcherAction.OpenLatestLocal);
        InspectorMoreActions.IsVisible = !_downloadsDetailsBar;
        InspectorMoreActions.IsEnabled = blocked is null;
        string more = Texts.T("downloads.watcher.more");
        SetInspectorControlText(InspectorMoreActions, more, blocked ?? more);

        if (findings is null)
        {
            _inspectorStatsShort = "…";
            _inspectorStatsParts = ["…"];
            _inspectorStatsDetails = "…";
        }
        else
        {
            string local = FormatInspectorCount(findings.Count(DownloadsWatcherFindingState.Local));
            string hits = FormatInspectorCount(findings.Hits);
            string pending = Texts.T("downloads.watcher.count.Pending", FormatInspectorCount(findings.Count(DownloadsWatcherFindingState.Pending)));
            _inspectorStatsShort = local + "/" + hits;
            _inspectorStatsParts = [_inspectorStatsShort, pending];
            _inspectorStatsDetails = string.Join(" · ", _inspectorStatsShort, Texts.T("downloads.watcher.findingsCount", hits),
                Texts.T("downloads.watcher.count.Local", local), pending);
        }
        if (selected.Next is { } next && !HasWatcherRetry(selected, watcher))
        {
            _inspectorStatsParts = [.. _inspectorStatsParts, next];
            _inspectorStatsDetails += " · " + next;
        }
        InspectorProgress.IsVisible = false;
        bool updating = !HasDownloadsWatcherDetails(selected) || selected.State == DownloadsWatcherFilter.Checking;
        InspectorMediaSection.IsVisible = !_downloadsDetailsBar;
        InspectorProgressBar.IsVisible = true;
        InspectorProgressBar.IsIndeterminate = updating;
        InspectorProgressBar.Opacity = updating ? 1 : 0;
        AutomationProperties.SetName(InspectorProgressBar, Texts.T("downloads.watcher.detailsLoading"));
        ArrangeInspectorHeader();

        void Present(Button button, WatcherAction action, string? name = null)
        {
            string label = Texts.T(DownloadsWatcherActionLabelKey(action));
            string command = DownloadsWatcherIconCommand(action);
            string? why = blocked ?? DownloadsWatcherActionProblem(selected.Owner, row, action);
            // Pause and Resume use different icon bindings of the same command.
            if (!Equals(button.Tag, action))
            {
                button.Tag = action;
                button.Content = new GalleryToolbarActionContent(CommandBindings.NamedIcon(
                    action == WatcherAction.Resume ? "play" : CommandCatalog.Get(command).Icon, 16), label);
            }
            PresentInspectorAction(button, command, label, name ?? label, why ?? name ?? label);
            ToolTip.SetShowOnDisabled(button, true);
            button.IsEnabled = why is null;
            bool primary = action == WatcherAction.Check;
            ActionLabelRow.SetOptional(button, !primary);
            SetInspectorCoreAction(button, !_downloadsDetailsBar || primary);
        }
    }

    private static bool HasWatcherRetry(WatcherRow selected, BooruWatcherView watcher) =>
        watcher.PauseUntilUtc == null && DownloadsWatcherProjection.RetryAt(watcher, selected.Owner.Services.Clock.GetUtcNow()).HasValue;

    private ThreadStatusPresentation WatcherStatus(WatcherRow selected, BooruWatcherRowView row)
    {
        bool retrying = HasWatcherRetry(selected, row.Watcher);
        (ThreadStatusTone tone, string icon) = (selected.State, retrying) switch
        {
            (_, true) => (ThreadStatusTone.Warning, "clock"),
            (DownloadsWatcherFilter.Paused, _) => (ThreadStatusTone.Warning, "pause"),
            (DownloadsWatcherFilter.Blocked, _) => (ThreadStatusTone.Error, WorkspaceIcons.SeverityError),
            (DownloadsWatcherFilter.Checking, _) => (ThreadStatusTone.Active, WorkspaceIcons.Refresh),
            (DownloadsWatcherFilter.Waiting, _) => (ThreadStatusTone.Active, "clock"),
            _ => (ThreadStatusTone.Quiet, ThreadStatusPresenter.Dot)
        };
        // The table owns the deadline. Keep it in the header when the table or its time column is hidden.
        bool showRetry = retrying && (_downloadsDetailsFit.ListHidden || _workspaceInspectorOverlayStyle || !WatcherColumnVisible(WatcherColumn.Next));
        string label = showRetry ? selected.Next ?? selected.Status : selected.Status;
        return new(ThreadStatusKind.Watcher, tone, icon, label, selected.Source + " · " + row.Watcher.Query,
            Tip: selected.Next ?? selected.Status);
    }

    private ContextMenu? BuildWatcherStatusMenu()
    {
        if (SelectedDownloadsWatcher is not { } target || FindDownloadsWatcher(target, target.Owner.Model.View) is not { } row)
            return null;
        var builder = new ContextMenuBuilder();
        bool Allowed(WatcherAction action) => DownloadsWatcherUnavailable(target, target.Owner.Model.View) == null
            && FindDownloadsWatcher(target, target.Owner.Model.View) is { } current
            && DownloadsWatcherActionProblem(target.Owner, current, action) == null;
        void Add(WatcherAction action)
        {
            if (!Allowed(action)) return;
            string key = DownloadsWatcherActionLabelKey(action);
            builder.Item(key, Texts.T(key), () =>
            {
                if (SelectedDownloadsWatcher is { } selected && selected.Key == target.Key
                    && ReferenceEquals(selected.Owner, target.Owner) && Allowed(action))
                    RunDownloadsWatcherAction(target, action, fromDetails: true);
            }, icon: action == WatcherAction.Resume ? "play" : CommandCatalog.Get(DownloadsWatcherIconCommand(action)).Icon);
        }

        if (target.State == DownloadsWatcherFilter.Paused) Add(WatcherAction.Resume);
        Add(WatcherAction.Check);
        ThreadStatusPresentation status = WatcherStatus(target, row);
        string related = target.Next == status.Label ? string.Empty : target.Next ?? string.Empty;
        return ThreadStatus.BuildMenu(new(status.NoteLine1, related, null, status), builder.ComposeItems());
    }

    private void InitializeDownloadsWatcherInfo()
    {
        for (int i = 0; i < _watcherMetrics.Length; i++)
        {
            var value = new TextBlock { Name = "DownloadsWatcherMetric" + i, Classes = { "tnum" }, TextWrapping = TextWrapping.Wrap };
            var button = new Button { Classes = { "ghost", "inspector-info-jump", "inspector-info-button" }, Content = value };
            FindingFilter filter = (FindingFilter)i;
            button.Click += (_, _) =>
            {
                if (button.IsEffectivelyVisible && button.IsEffectivelyEnabled && CurrentWatcherInfoFindings() is not null)
                    ShowWatcherFindings(filter);
            };
            _watcherMetrics[i] = (button, value);
            DownloadsWatcherInfoMetrics.Children.Add(button);
        }

        string[] factKeys = ["downloads.watcher.details.query", "downloads.watcher.details.source", "booru.content.title",
            "detail.infoCheckInterval", "detail.directory"];
        for (int i = 0; i < _watcherFacts.Length; i++)
        {
            var label = new TextBlock
            {
                Text = Texts.T(factKeys[i]), Tag = factKeys[i], Classes = { "localized", "workspace-meta", "inspector-info-label" },
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            };
            var value = new SelectableTextBlock
            {
                Classes = { "media-fact-value" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetLabeledBy(value, label);
            var contents = new Grid { Classes = { "inspector-info-value" }, ColumnDefinitions = new("*,Auto,Auto"),
                ColumnSpacing = WorkspaceMetrics.Space4, Children = { value } };
            if (i == 0) AddAction(_watcherInfoCopyQuery, 1);
            if (i == 4)
            {
                AddAction(_watcherInfoCopyDirectory, 1);
                AddAction(_watcherInfoOpenDirectory, 2);
            }
            var fact = new Grid
            {
                Classes = { "inspector-info-fact" }, ColumnDefinitions = new("Auto,*"), RowDefinitions = new("Auto,Auto"),
                Children = { label, contents }
            };
            _watcherFacts[i] = (fact, value);
            DownloadsWatcherInfoFacts.Children.Add(fact);

            void AddAction(Button action, int column)
            {
                Grid.SetColumn(action, column);
                contents.Children.Add(action);
            }
        }

        var activities = new MinLineWrapPanel { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space4,
            Children = { _watcherRules, _watcherSettings } };
        DownloadsWatcherInfoFacts.Children.Add(activities);
        CommandBindings.EnsureIconBeforeText(_watcherRules, "shield", wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(_watcherSettings, "sliders", wrapLabel: true);
        _watcherRules.Click += (_, _) =>
        {
            if (_watcherRules.IsEffectivelyVisible && CurrentWatcherInfoTarget() != null) RequestBooruContentChoice();
        };
        _watcherSettings.Click += (_, _) =>
        {
            if (_watcherSettings.IsEffectivelyVisible && CurrentWatcherInfoTarget() != null)
                ShowSettingsAt(nameof(Config.BooruWatcherIntervalMinutes));
        };
        _watcherInfoCopyQuery.Click += (_, _) =>
        {
            if (_watcherInfoCopyQuery.IsEffectivelyVisible && CurrentWatcherInfoTarget() is { } target
                && WatcherInfoAccessProblem(target) is null && target.Query == _watcherFacts[0].Value.Text)
                CopyWatcherText(target.Query);
        };
        _watcherInfoCopyDirectory.Click += (_, _) =>
        {
            if (_watcherInfoCopyDirectory.IsEffectivelyVisible && CurrentWatcherInfoTarget() is { } target
                && WatcherInfoAccessProblem(target) is null && _session.ConfirmedDownloadRoot?.Path is { } path
                && path == _watcherFacts[4].Value.Text) CopyWatcherText(path);
        };
        _watcherInfoOpenDirectory.Click += (_, _) =>
        {
            if (!_watcherInfoOpenDirectory.IsEffectivelyVisible || CurrentWatcherInfoTarget() is not { } target
                || WatcherInfoAccessProblem(target) is not null || _session.ConfirmedDownloadRoot?.Path is not { } path
                || path != _watcherFacts[4].Value.Text) return;
            long revision = _downloadsWatcherNavigationRevision;
            OpenDirectory(path, localError: null, allowed: () => revision == _downloadsWatcherNavigationRevision
                && CurrentWatcherInfoTarget() is { } current && WatcherInfoAccessProblem(current) is null
                && path == _session.ConfirmedDownloadRoot?.Path);
        };
        _watcherShowCheckFindings.Click += (_, _) =>
        {
            if (_watcherShowCheckFindings.IsEffectivelyVisible && _watcherShowCheckFindings.IsEffectivelyEnabled)
                ShowWatcherReportFindings();
        };
        _downloadsWatcherReport.OpenFinding = id => ShowWatcherReportFindings(id);
        DownloadsWatcherCheckSection.Children.Add(_downloadsWatcherReport);
        DownloadsWatcherCheckSection.Children.Add(_watcherShowCheckFindings);
    }

    private void RenderDownloadsWatcherInfo(WatcherRow selected, BooruWatcherRowView row, DownloadsWatcherFindings? findings,
        BooruWatcherCheckReportView? report)
    {
        if (!DownloadsWatcherInspector.IsVisible) return;
        Control? focus = DownloadsWatcherInfoBody.IsKeyboardFocusWithin ? FocusManager?.GetFocusedElement() as Control : null;
        bool selectionChanged = _presentedWatcherInfo is { } prior
            && (prior.Key != selected.Key || !ReferenceEquals(prior.Owner, selected.Owner));
        _presentedWatcherInfo = selected;
        var watcher = row.Watcher;
        bool available = DownloadsWatcherUnavailable(selected, selected.Owner.Model.View) is null;
        string? accessProblem = WatcherInfoAccessProblem(selected);
        bool hasCurrentFindings = HasDownloadsWatcherDetails(selected) && findings != null;
        int?[] counts = [findings?.Hits, findings?.Count(DownloadsWatcherFindingState.Local), findings?.Count(DownloadsWatcherFindingState.Pending)];
        string[] countKeys = ["downloads.watcher.findingsCount", "downloads.watcher.count.Local", "downloads.watcher.count.Pending"];
        for (int i = 0; i < _watcherMetrics.Length; i++)
        {
            var (button, value) = _watcherMetrics[i];
            string? text = counts[i] is { } count ? Texts.T(countKeys[i], FormatInspectorCount(count)) : null;
            SetInspectorInfoValue(button, value, text);
            button.IsEnabled = hasCurrentFindings && accessProblem is null;
            if (text != null)
            {
                string tip = accessProblem ?? Texts.T(hasCurrentFindings ? "downloads.watcher.details.showFindings" : "downloads.watcher.detailsLoading");
                SetInspectorControlText(button, text, tip);
                ToolTip.SetShowOnDisabled(button, true);
            }
        }
        DownloadsWatcherInfoMetrics.IsVisible = findings != null;

        var contentProfile = _downloadsWatcherContent?.Snapshot;
        var activeProfile = contentProfile is null ? null
            : contentProfile.Profiles.FirstOrDefault(profile => profile.Id == contentProfile.ActiveProfileId);
        string? profileName = activeProfile != null ? BooruNamedContentProfileDialog.DisplayName(activeProfile)
            : _downloadsWatcherContent?.HasChoice == true ? Texts.T("booru.content.profiles.default") : null;
        string? hidden = findings != null ? Texts.T("downloads.watcher.details.hidden", findings.HiddenCount) : null;
        string profileText = string.Join(" · ", new[] { profileName, hidden }.OfType<string>());
        string interval = Texts.T("downloads.watcher.details.interval", (int)_session.GetBooruWatcherInterval().TotalMinutes);
        string?[] values = [watcher.Query, ToolTip.GetTip(InspectorSource) as string ?? selected.Source,
            profileText, interval, _session.ConfirmedDownloadRoot?.Path];
        for (int i = 0; i < _watcherFacts.Length; i++)
        {
            var (fact, value) = _watcherFacts[i];
            if (fact.Children[0] is TextBlock { Tag: string key } label) SetInspectorText(label, Texts.T(key));
            SetInspectorInfoValue(fact, value, values[i]);
        }

        PresentValueAction(_watcherInfoCopyQuery, "copy", "downloads.watcher.details.copyQuery");
        PresentValueAction(_watcherInfoCopyDirectory, "copy", "detail.copyDirectory");
        PresentValueAction(_watcherInfoOpenDirectory, "folder", "command.location.open-folder");
        SetDownloadsWatcherButton(_watcherRules, "booru.content.title", Texts.T("booru.content.title"), available ? null : accessProblem);
        SetDownloadsWatcherButton(_watcherSettings, "downloads.watcher.details.globalSettings",
            Texts.T("downloads.watcher.details.globalSettings"), available ? null : accessProblem);

        PresentWatcherLastCheck(selected, row, report, accessProblem == null, hasCurrentFindings);
        SetInspectorInfoValue(DownloadsWatcherNextCheck, DownloadsWatcherMetric4, WatcherNextTime(selected, watcher));
        DownloadsWatcherInfoLead.IsVisible = DownloadsWatcherInfoMetrics.IsVisible || DownloadsWatcherCheckSection.IsVisible
            || DownloadsWatcherNextCheck.IsVisible;
        UpdateInspectorInfoSectionsLayout();
        if (focus != null && (selectionChanged || !focus.IsEffectivelyVisible || !focus.IsEffectivelyEnabled))
            FocusInspectorPreviewTabs();

        void PresentValueAction(Button button, string icon, string labelKey)
        {
            SetInspectorIcon(button, icon, labelKey);
            button.IsEnabled = accessProblem is null;
            if (accessProblem == null) return;
            SetInspectorControlText(button, Texts.T(labelKey), accessProblem);
            ToolTip.SetShowOnDisabled(button, true);
        }
    }

    private void PresentWatcherLastCheck(WatcherRow target, BooruWatcherRowView row, BooruWatcherCheckReportView? report,
        bool contentAllowed, bool hasCurrentFindings)
    {
        BooruWatcherView watcher = row.Watcher;
        var check = watcher.LastCheck;
        // The saved report can predate the most recent attempt.
        bool reportIsLatest = report != null && (check == null && (watcher.LastCheckedAt is not { } last || last <= report.FinishedAtUtc)
            || check != null && check.FinishedAtUtc == report.FinishedAtUtc && check.Kind == report.Kind);
        var kind = check?.Kind ?? (reportIsLatest ? report?.Kind : null);
        var time = check?.FinishedAtUtc ?? (reportIsLatest ? report?.FinishedAtUtc : watcher.LastCheckedAt);
        string? outcome = kind is { } result ? Texts.T("booru.ui.watcher.checkReport.kind" + result) : null;
        string? status = time is { } finished
            ? outcome != null ? Texts.T("booru.ui.watcher.checkReport.finished", DisplayTime.Exact(finished), outcome) : DisplayTime.Exact(finished)
            : outcome;
        SetInspectorInfoValue(DownloadsWatcherCheckStatus, DownloadsWatcherCheckStatus, status);

        var visibleRows = reportIsLatest && hasCurrentFindings ? report?.Rows : null;
        int?[] totals =
        [
            check is null ? visibleRows?.Count : DownloadsWatcherProjection.VisibleNewPosts(check),
            check?.Queued ?? visibleRows?.Count(item => item.State is BooruWatcherCheckRowState.Queued or BooruWatcherCheckRowState.Saved),
            visibleRows?.Count(item => item.State is BooruWatcherCheckRowState.Saved or BooruWatcherCheckRowState.AlreadyQueuedSaved or BooruWatcherCheckRowState.AlreadyLocal),
            check?.HiddenCount,
            check is null ? null : check.Unavailable + check.NotAdmitted + (kind is DanbooruWatcherCheckKind.Failed or DanbooruWatcherCheckKind.SourceUnavailable ? 1 : 0)
        ];
        string[] keys = ["downloads.watcher.details.new", "downloads.watcher.details.queued", "downloads.watcher.finding.Local",
            "downloads.watcher.details.hiddenLabel", "downloads.watcher.details.errors"];
        string? numbers = contentAllowed ? string.Join(" · ", totals.Select((count, i) => count is { } value
            ? Texts.T(keys[i]) + " " + FormatInspectorCount(value) : null).OfType<string>()) : null;
        SetInspectorInfoValue(DownloadsWatcherCheckNumbers, DownloadsWatcherCheckNumbers, numbers);
        string? notice = row.Message is { Key: not "booru.ui.watcher.msg.checked" } message ? BooruText.Notice(message)
            : DownloadsWatcherProjection.CheckNotice(watcher, report, target.Owner.Services.Clock.GetUtcNow()) is { } key ? Texts.T(key) : null;
        SetInspectorInfoValue(DownloadsWatcherCheckNotice, DownloadsWatcherCheckNotice, notice);
        DownloadsWatcherCheckTitle.IsVisible = status != null || DownloadsWatcherCheckNumbers.IsVisible || DownloadsWatcherCheckNotice.IsVisible;

        _presentedWatcherReport = contentAllowed && hasCurrentFindings ? report : null;
        if (_presentedWatcherReport is not { } visibleReport) _downloadsWatcherReport.Clear();
        else _downloadsWatcherReport.Update(watcher with { LastCheckReport = visibleReport }, target.Owner.Model, _downloadsWatcherContent);
        _watcherShowCheckFindings.IsVisible = _downloadsWatcherReport.IsVisible && _presentedWatcherReport?.Rows.Count > 0;
        SetDownloadsWatcherButton(_watcherShowCheckFindings, "downloads.watcher.details.showFindings",
            Texts.T("downloads.watcher.details.showFindings"), null);
        DownloadsWatcherCheckSection.IsVisible = DownloadsWatcherCheckTitle.IsVisible || _downloadsWatcherReport.IsVisible;
    }

    private string? WatcherNextTime(WatcherRow selected, BooruWatcherView watcher)
    {
        if (HasWatcherRetry(selected, watcher)) return null;
        if (watcher.PauseUntilUtc != null) return selected.Next;
        if (_session.Projection.IsPaused || selected.State == DownloadsWatcherFilter.Paused) return Texts.T("detail.infoPaused");
        return selected.State is DownloadsWatcherFilter.Waiting or DownloadsWatcherFilter.Checking
            && watcher.NextCheckAt is { } next ? BooruText.Time(next) : null;
    }

    private string? WatcherInfoAccessProblem(WatcherRow target)
    {
        BooruWatcherListView view = target.Owner.Model.View;
        if ((DownloadsWatcherUnavailable(target, view) ?? DownloadsWatcherContentProblem()) is { } problem) return problem;
        var account = GetWatcherAccountState(target.Owner.Services);
        string? key = account.CheckProblem ?? (FindDownloadsWatcher(target, view) is { } row
            ? BooruWatcherPresentation.AccountProblem(row.Watcher, account.GrantProblem) : null);
        return key != null ? Texts.T(key) : null;
    }

    private WatcherRow? CurrentWatcherInfoTarget() =>
        DownloadsWatcherInspector.IsEffectivelyVisible && SelectedDownloadsWatcher is { } selected
        && _presentedWatcherInfo is { } presented && selected.Key == presented.Key && ReferenceEquals(selected.Owner, presented.Owner)
        && DownloadsWatcherUnavailable(selected, selected.Owner.Model.View) is null
        && FindDownloadsWatcher(selected, selected.Owner.Model.View)?.Watcher.Query == presented.Query ? selected : null;

    private WatcherRow? CurrentWatcherInfoFindings() =>
        CurrentWatcherInfoTarget() is { } selected && HasDownloadsWatcherDetails(selected)
        && WatcherInfoAccessProblem(selected) == null ? selected : null;

    private void ClearDownloadsWatcherInfoScope()
    {
        _presentedWatcherInfo = null;
        _presentedWatcherReport = null;
        _downloadsWatcherReport.Clear();
    }

    private void ShowWatcherFindings(FindingFilter filter)
    {
        _watcherReportPosts = null;
        ShowDownloadsWatcherFindingTab(filter);
    }

    private void ShowWatcherReportFindings(string? postId = null)
    {
        if (CurrentWatcherInfoFindings() is not { } target || !_downloadsWatcherReport.IsEffectivelyVisible
            || FindDownloadsWatcher(target, target.Owner.Model.View)?.Watcher.LastCheckReport is not { } report
            || _presentedWatcherReport is not { } presented || presented.FinishedAtUtc != report.FinishedAtUtc
            || presented.Kind != report.Kind) return;
        _watcherReportPosts = presented.Rows.Select(item => item.PostId).ToHashSet(StringComparer.Ordinal);
        ShowDownloadsWatcherFindingTab(FindingFilter.All);
        if (postId is not null && _watcherReportPosts.Contains(postId))
            DownloadsWatcherFindingGrid.SelectPost(new BooruPostKey(target.Key.SourceId, target.Key.InstanceId, postId), focus: true);
    }

    private void ShowDownloadsWatcherFindingTab(FindingFilter filter)
    {
        if (_downloadsWatcherFindingsVisit is { } visit) visit.OnlyNew = false;
        _findingFilter = filter;
        _watcherFilterChanged = true;
        _watcherNewArrivals = 0;
        InspectorPreviewTabs.SelectedItem = InspectorMediaTab;
        RenderDownloadsWatcherInspector();
        DownloadsWatcherFindingGrid.ScrollKeyedToStart();
        FocusInspectorPreviewTabs();
    }

    private void CopyWatcherText(string? value)
    {
        if (!string.IsNullOrEmpty(value))
            OpenActions.Start(() => MenuClipboard.CopyAsync(this, value), "downloads.watcher.copy");
    }

    private string? WatcherSearchLink(WatcherRow target)
    {
        var search = new BooruSearchView(target.Key.SourceId, target.Source, BooruInputMode.Tags, target.Query, default!,
            BooruSearchStatus.Idle, target.Query, null, 1, false, [], null, null, null, InstanceId: target.Key.InstanceId);
        return BooruSearchLinks.ForSearch(search);
    }
}
