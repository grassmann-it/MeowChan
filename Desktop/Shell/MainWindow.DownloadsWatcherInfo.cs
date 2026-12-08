using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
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
    private readonly TextBlock[] _watcherMetricValues = new TextBlock[5];
    private readonly TextBlock[] _watcherMetricLabels = new TextBlock[5];
    private readonly TextBlock[] _watcherFactLabels = new TextBlock[5];
    private readonly SelectableTextBlock[] _watcherFacts = new SelectableTextBlock[5];
    private readonly TextBlock _watcherRulesTitle = new() { Classes = { "card-title" }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _watcherCheckTitle = new() { Classes = { "card-title" } };
    private readonly TextBlock _watcherCheckStatus = new() { Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _watcherCheckNotice = new() { Name = "DownloadsWatcherCheckNotice", Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap };
    private readonly Button _watcherRules = new()
    {
        Classes = { "subtle" },
        [!Button.MinHeightProperty] = new DynamicResourceExtension("Workspace.Size.ControlCompact"),
        Padding = new Thickness(8, 2)
    };
    private readonly Button _watcherSettings = new()
    {
        Classes = { "subtle" },
        [!Button.MinHeightProperty] = new DynamicResourceExtension("Workspace.Size.ControlCompact"),
        Padding = new Thickness(8, 2)
    };
    private readonly Button _watcherShowCheckFindings = new()
    {
        Name = "DownloadsWatcherShowCheckFindings",
        Classes = { "subtle" },
        [!Button.MinHeightProperty] = new DynamicResourceExtension("Workspace.Size.ControlCompact"),
        Padding = new Thickness(8, 2)
    };
    private readonly (TextBlock Label, TextBlock Value)[] _watcherCheckMetrics = new (TextBlock, TextBlock)[5];
    private Border _watcherCheckCard = null!;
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
            foreach (var action in new[] { InspectorReadPosts, InspectorPauseButton, InspectorCheckButton, InspectorFolderAction,
                         InspectorBrowserAction, InspectorRetryAction, InspectorRemoveAction })
            {
                ActionLabelRow.SetOffered(action, false);
                action.IsVisible = false;
            }
        }
        else
        {
            _downloadsWatcherDetailsMenu?.Close();
            InspectorMoreActions.Flyout = _threadInspectorMoreFlyout;
            foreach (var action in WatcherHeaderButtons)
            {
                ActionLabelRow.SetOffered(action, false);
                action.IsVisible = false;
            }
            InspectorStatus.MinWidth = 0;
            InspectorProgressBar.IsIndeterminate = false;
            InspectorProgressBar.Opacity = 1;
            InspectorMoreActions.IsEnabled = true;
        }
    }

    private void PresentWatcherHeader(WatcherRow selected, BooruWatcherRowView row, DownloadsWatcherFindings? findings)
    {
        SetWatcherInspectorMode(true);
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
        bool retrying = DownloadsWatcherProjection.RetryAt(watcher, selected.Owner.Services.Clock.GetUtcNow()).HasValue;
        string statusText = (watcher.PauseUntilUtc is not null || retrying) && selected.Next is { } timing ? timing : selected.Status;
        InspectorStatusChip.IsVisible = true;
        SetInspectorText(InspectorStatus, statusText);
        AutomationProperties.SetName(InspectorStatus, statusText);
        SetInspectorTip(InspectorStatusChip, statusText == selected.Next ? statusText
            : statusText + (selected.Next is null ? string.Empty : " · " + selected.Next));
        InspectorStatusChip.Classes.Set("workspace-status-success", false);
        bool active = selected.State is DownloadsWatcherFilter.Waiting or DownloadsWatcherFilter.Checking;
        bool pausedOrRetry = selected.State == DownloadsWatcherFilter.Paused || retrying;
        bool blockedState = selected.State == DownloadsWatcherFilter.Blocked && !retrying;
        bool neutralState = !active && !pausedOrRetry && !blockedState;
        InspectorStatusChip.Classes.Set("workspace-status-active", active);
        InspectorStatusChip.Classes.Set("workspace-status-accent", active);
        InspectorStatusChip.Classes.Set("workspace-status-warning", pausedOrRetry);
        InspectorStatusChip.Classes.Set("workspace-status-error", blockedState);
        InspectorStatusChip.Classes.Set("status-success", false);
        InspectorStatusChip.Classes.Set("status-watching", active);
        InspectorStatusChip.Classes.Set("status-paused", pausedOrRetry);
        InspectorStatusChip.Classes.Set("status-error", blockedState);
        InspectorStatusChip.Classes.Set("status-neutral", neutralState);
        var face = new Typeface(InspectorStatus.FontFamily, InspectorStatus.FontStyle, InspectorStatus.FontWeight, InspectorStatus.FontStretch);
        InspectorStatus.MinWidth = Math.Min(96, Math.Ceiling(Enum.GetValues<DownloadsWatcherFilter>()
            .Where(state => state != DownloadsWatcherFilter.All)
            .Max(state => new FormattedText(Texts.T("downloads.watcher.state." + state), Texts.Culture, InspectorStatus.FlowDirection,
                face, InspectorStatus.FontSize, InspectorStatus.Foreground).Width)));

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
        if (selected.Next is { } next)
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

    private void InitializeDownloadsWatcherInfo()
    {
        for (int i = 0; i < _watcherMetricValues.Length; i++)
        {
            var value = new TextBlock { Name = "DownloadsWatcherMetric" + i, Classes = { "stats-value", "tnum" }, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
            var label = new TextBlock { Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
            var content = new StackPanel { Children = { value, label } };
            _watcherMetricValues[i] = value;
            _watcherMetricLabels[i] = label;
            AutomationProperties.SetLabeledBy(value, label);
            if (i == 4)
                DownloadsWatcherInfoMetrics.Children.Add(new Border { Classes = { "inspector-info-metric", "inspector-info-check" }, Child = content });
            else
            {
                var metric = new Button { Classes = { "inspector-info-metric" }, Content = content };
                if (i == 3)
                {
                    metric.Classes.Add("inspector-info-check");
                    metric.Click += (_, _) =>
                    {
                        if (_downloadsWatcherReport.IsVisible) _downloadsWatcherReport.IsExpanded = true;
                        _watcherCheckCard.BringIntoView();
                    };
                }
                else
                {
                    FindingFilter filter = (FindingFilter)i;
                    metric.Click += (_, _) => ShowWatcherFindings(filter);
                }
                DownloadsWatcherInfoMetrics.Children.Add(metric);
            }
        }

        var activities = new MinLineWrapPanel { ItemSpacing = 4, LineSpacing = 4, Children = { _watcherRules, _watcherSettings } };
        CommandBindings.EnsureIconBeforeText(_watcherRules, "shield", wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(_watcherSettings, "sliders", wrapLabel: true);
        _watcherRules.Click += (_, _) => RequestBooruContentChoice();
        _watcherSettings.Click += (_, _) => ShowSettingsAt(nameof(Config.BooruWatcherIntervalMinutes));
        var facts = new StackPanel { Spacing = WorkspaceMetrics.Space4 };
        for (int i = 0; i < _watcherFacts.Length; i++)
        {
            var label = new TextBlock { Classes = { "workspace-meta", "inspector-info-label" }, TextWrapping = TextWrapping.Wrap };
            var value = new SelectableTextBlock { Classes = { "media-fact-value" }, TextWrapping = TextWrapping.Wrap };
            _watcherFactLabels[i] = label;
            _watcherFacts[i] = value;
            var fact = new Grid { Classes = { "inspector-info-fact" }, ColumnDefinitions = new("*,2*,Auto"), ColumnSpacing = WorkspaceMetrics.Space4,
                Children = { label, value } };
            Grid.SetColumn(value, 1);
            AutomationProperties.SetLabeledBy(value, label);
            if (i is 0 or 4)
            {
                int index = i;
                var copy = new Button { Classes = { "ghost", "icon-square" } };
                IconButtons.Apply(copy, "copy", Texts.T(i == 0 ? "downloads.watcher.details.copyQuery" : "detail.copyDirectory"));
                copy.Click += (_, _) => CopyWatcherText(_watcherFacts[index].Text);
                Grid.SetColumn(copy, 2);
                fact.Children.Add(copy);
            }
            facts.Children.Add(fact);
        }
        var rulesCard = new Border { Classes = { "dialog-section-card" }, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Spacing = 8, Children = { _watcherRulesTitle, activities, facts } } };

        var checkMetrics = new MinLineWrapPanel { ItemSpacing = 8, LineSpacing = 4 };
        for (int i = 0; i < _watcherCheckMetrics.Length; i++)
        {
            var label = new TextBlock { Classes = { "workspace-meta" } };
            var value = new TextBlock { Name = "DownloadsWatcherCheckMetric" + i, Classes = { "tnum" } };
            _watcherCheckMetrics[i] = (label, value);
            AutomationProperties.SetLabeledBy(value, label);
            checkMetrics.Children.Add(new Border { Classes = { "inspector-info-metric" }, Padding = new Thickness(8, 2),
                Child = new StackPanel { Children = { value, label } } });
        }
        _watcherShowCheckFindings.HorizontalAlignment = HorizontalAlignment.Left;
        _watcherShowCheckFindings.Click += (_, _) => ShowWatcherReportFindings();
        _downloadsWatcherReport.OpenFinding = id => ShowWatcherReportFindings(id);
        _watcherCheckCard = new Border { Classes = { "dialog-section-card" }, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Spacing = 8, Children =
                { _watcherCheckTitle, _watcherCheckStatus, checkMetrics, _watcherCheckNotice, _downloadsWatcherReport, _watcherShowCheckFindings } } };
        DownloadsWatcherInfoSections.Children.Add(rulesCard);
        Grid.SetRow(_watcherCheckCard, 1);
        DownloadsWatcherInfoSections.Children.Add(_watcherCheckCard);
        DeferredLayoutUpdate resizeInfo = new(() =>
        {
            if (!_isClosing) LayoutWatcherInfo();
        });
        InspectorLayout.SizeChanged += (_, e) => { if (e.WidthChanged) resizeInfo.Request(); };
    }

    private void LayoutWatcherInfo()
    {
        if (!DownloadsWatcherInspector.IsVisible) return;
        bool wide = InspectorLayout.Bounds.Width >= InspectorInfoMediumWidth;
        ArrangeInspectorInfoMetrics(DownloadsWatcherInfoMetrics, wide);
        SetInspectorInfoGridSize(DownloadsWatcherInfoSections, wide ? 2 : 1, wide ? 1 : 2);
        Grid.SetColumn(_watcherCheckCard, wide ? 1 : 0);
        Grid.SetRow(_watcherCheckCard, wide ? 0 : 1);
    }

    private void RenderDownloadsWatcherInfo(WatcherRow selected, BooruWatcherRowView row, DownloadsWatcherFindings? findings,
        BooruWatcherCheckReportView? report)
    {
        if (!DownloadsWatcherInspector.IsVisible) return;
        var watcher = row.Watcher;
        LayoutWatcherInfo();
        string[] labels = [Texts.T("downloads.watcher.findings"), FindingFilterText(FindingFilter.Saved), FindingFilterText(FindingFilter.Pending),
            Texts.T("detail.infoLastCheck"), Texts.T("detail.infoNextCheck")];
        string[] values = [Count(findings?.Hits), Count(findings?.Count(DownloadsWatcherFindingState.Local)),
            Count(findings?.Count(DownloadsWatcherFindingState.Pending)), BooruText.Time(watcher.LastCheckedAt, "booru.ui.watcher.never"),
            WatcherNextTime(selected, watcher)];
        for (int i = 0; i < labels.Length; i++)
        {
            SetInspectorText(_watcherMetricLabels[i], labels[i]);
            SetInspectorText(_watcherMetricValues[i], values[i]);
            AutomationProperties.SetName(DownloadsWatcherInfoMetrics.Children[i], labels[i] + " · " + values[i]);
        }

        _watcherRulesTitle.Text = Texts.T("downloads.watcher.details.rules");
        _watcherRules.Content = Texts.T("booru.content.title");
        _watcherRules.IsEnabled = CanUseDownloadsWatchers;
        _watcherSettings.Content = Texts.T("detail.watchSettings");
        _watcherSettings.IsEnabled = CanUseDownloadsWatchers;
        string[] factKeys = ["downloads.watcher.details.query", "downloads.watcher.details.source", "booru.content.title",
            "detail.infoCheckInterval", "detail.directory"];
        var contentProfile = _downloadsWatcherContent?.Snapshot;
        var activeProfile = contentProfile is null ? null : contentProfile.Profiles.FirstOrDefault(profile => profile.Id == contentProfile.ActiveProfileId);
        string rulesProfile = activeProfile is not null ? BooruNamedContentProfileDialog.DisplayName(activeProfile)
            : _downloadsWatcherContent?.HasChoice == true ? Texts.T("booru.content.profiles.default") : "—";
        string[] factValues = [ watcher.Query, ToolTip.GetTip(InspectorSource) as string ?? selected.Source,
            rulesProfile + " · "
                + (findings is null ? "…" : Texts.T("downloads.watcher.details.hidden", findings.HiddenCount)),
            Texts.T("downloads.watcher.details.interval", (int)_session.GetBooruWatcherInterval().TotalMinutes),
            _session.ConfirmedDownloadRoot?.Path ?? "—" ];
        for (int i = 0; i < _watcherFacts.Length; i++)
        {
            SetInspectorText(_watcherFactLabels[i], Texts.T(factKeys[i]));
            if (_watcherFacts[i].Text != factValues[i]) _watcherFacts[i].Text = factValues[i];
            if (_watcherFacts[i].Parent is Grid { Children: [_, _, Button copy] })
            {
                copy.IsEnabled = factValues[i] != "—";
                IconButtons.Apply(copy, "copy", Texts.T(i == 0 ? "downloads.watcher.details.copyQuery" : "detail.copyDirectory"));
            }
        }

        var check = watcher.LastCheck;
        _watcherCheckTitle.Text = Texts.T("detail.infoLastCheck");
        var kind = check?.Kind ?? report?.Kind;
        var time = check?.FinishedAtUtc ?? report?.FinishedAtUtc ?? watcher.LastCheckedAt;
        _watcherCheckStatus.Text = kind is { } outcome && time is { } finished
            ? Texts.T("booru.ui.watcher.checkReport.finished", DisplayTime.Exact(finished), Texts.T("booru.ui.watcher.checkReport.kind" + outcome))
            : BooruText.Time(time, "booru.ui.watcher.never");
        var visibleReport = report?.Rows;
        int?[] totals =
        [
            check is null ? visibleReport?.Count : DownloadsWatcherProjection.VisibleNewPosts(check),
            check?.Queued ?? visibleReport?.Count(item => item.State is BooruWatcherCheckRowState.Queued or BooruWatcherCheckRowState.Saved),
            visibleReport?.Count(item => item.State is BooruWatcherCheckRowState.Saved or BooruWatcherCheckRowState.AlreadyQueuedSaved or BooruWatcherCheckRowState.AlreadyLocal),
            check?.HiddenCount,
            check is null ? null : check.Unavailable + check.NotAdmitted + (kind is DanbooruWatcherCheckKind.Failed or DanbooruWatcherCheckKind.SourceUnavailable ? 1 : 0)
        ];
        string[] keys = ["downloads.watcher.details.new", "downloads.watcher.details.queued", "downloads.watcher.finding.Local",
            "downloads.watcher.details.hiddenLabel", "downloads.watcher.details.errors"];
        for (int i = 0; i < totals.Length; i++)
        {
            _watcherCheckMetrics[i].Label.Text = Texts.T(keys[i]);
            _watcherCheckMetrics[i].Value.Text = Count(totals[i]);
            _watcherCheckMetrics[i].Value.Classes.Set("muted", totals[i] == 0);
        }
        _watcherCheckNotice.Text = row.Message is { Key: not "booru.ui.watcher.msg.checked" } message ? BooruText.Notice(message)
            : DownloadsWatcherProjection.CheckNotice(watcher, report, selected.Owner.Services.Clock.GetUtcNow()) is { } notice ? Texts.T(notice) : null;
        _watcherCheckNotice.IsVisible = !string.IsNullOrEmpty(_watcherCheckNotice.Text);
        _presentedWatcherReport = report;
        if (report is null) _downloadsWatcherReport.Clear();
        else _downloadsWatcherReport.Update(watcher with { LastCheckReport = report }, selected.Owner.Model, _downloadsWatcherContent);
        _watcherShowCheckFindings.IsVisible = report?.Rows.Count > 0;
        _watcherShowCheckFindings.Content = Texts.T("downloads.watcher.details.showFindings");

        static string Count(int? value) => value?.ToString("N0", Texts.Culture) ?? "…";
    }

    private string WatcherNextTime(WatcherRow selected, BooruWatcherView watcher)
    {
        if (watcher.PauseUntilUtc is not null || DownloadsWatcherProjection.RetryAt(watcher, selected.Owner.Services.Clock.GetUtcNow()) is not null)
            return selected.Next ?? "—";
        return selected.State is DownloadsWatcherFilter.Waiting or DownloadsWatcherFilter.Checking
            ? BooruText.Time(watcher.NextCheckAt, "booru.ui.watcher.notScheduled")
            : Texts.T("booru.ui.watcher.notScheduled");
    }

    private void ShowWatcherFindings(FindingFilter filter)
    {
        _watcherReportPosts = null;
        ShowDownloadsWatcherFindingTab(filter);
    }

    private void ShowWatcherReportFindings(string? postId = null)
    {
        if (SelectedDownloadsWatcher is not { } target || !HasDownloadsWatcherDetails(target)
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
