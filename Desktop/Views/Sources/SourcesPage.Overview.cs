using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;

namespace MeowChan;

public partial class SourcesPage
{
    private sealed record SourceOverviewAction(string Id, string Name, string Reason, PluginNextAction Next, string? Label);
    private IReadOnlyList<PluginListRow> _sourceListRows = Array.Empty<PluginListRow>();
    private SourceOverviewAction[] _overviewActive = [];
    private SourceOverviewAction[] _overviewInactive = [];
    private bool _overviewActiveNarrow;
    private bool _overviewInactiveNarrow;
    private string? _overviewWorkersSignature;

    private void RenderSourceOverview()
    {
        SynchronizeSourceActionReadiness();
        var panel = this.FindControl<Border>("SourceOverviewPanel")!;
        var noMatches = this.FindControl<TextBlock>("SourcesListNoMatches")!;
        bool showingDetails = this.FindControl<Border>("SourceDetailsPanel")!.IsVisible || SourcePluginManagement.ShowingSourcePluginDetails;
        bool overviewHadFocus = panel.IsKeyboardFocusWithin;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        panel.IsVisible = !showingDetails && _sourceListRows.Count > 0;
        var disclosure = this.FindControl<ToggleButton>("SourceOverviewDisclosure")!;
        disclosure.IsVisible = _narrow;
        var scroll = this.FindControl<ScrollViewer>("SourceOverviewScroll")!;
        scroll.IsVisible = !_narrow || disclosure.IsChecked == true;
        noMatches.Text = Texts.T("sources.overview.noMatches");
        noMatches.IsVisible = _sourceListRows.Count > 0 && SourceList.Matches.Count == 0;
        if (!panel.IsVisible)
        {
            if (overviewHadFocus && !showingDetails) SourcePluginManagement.FocusListOrFilter();
            return;
        }

        // The repair actions follow the saved activation state, independently of the list filters.
        var byId = _rows.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var issues = _sourceListRows.Where(row => row.Warning)
            .Select(row => (Row: row, Action: DescribeAttention(byId[row.Id]))).ToArray();
        SourceOverviewAction[] active = issues.Where(item => item.Row.Enabled ?? item.Row.Active).Select(item => item.Action).ToArray();
        SourceOverviewAction[] inactive = issues.Where(item => !(item.Row.Enabled ?? item.Row.Active)).Select(item => item.Action).ToArray();
        PluginListRow[] activeSources = _sourceListRows.Where(row => row.Active).ToArray();
        int lastErrors = activeSources.Count(row => byId[row.Id].Source.LastError != null);
        string summary = _restoringDownloads ? Texts.T("reader.sidebar.loading")
            : issues.Length == 0 && lastErrors == 0
                ? Texts.T("sources.overview.allGood", activeSources.Length, _sourceListRows.Count)
                : Texts.T("sources.overview.lastErrors", activeSources.Length, _sourceListRows.Count, lastErrors);
        string activeText = Texts.Count("sources.overview.attentionActive", active.Length);
        string inactiveText = Texts.Count("sources.overview.attentionOff", inactive.Length);

        this.FindControl<TextBlock>("SourceOverviewTitle")!.Text = Texts.T("sources.overview.title");
        this.FindControl<TextBlock>("SourceOverviewTitle")!.IsVisible = !_narrow;
        var status = this.FindControl<TextBlock>("SourceOverviewStatus")!;
        status.Text = string.Join(" · ", new[] { active.Length > 0 ? activeText : null,
            inactive.Length > 0 ? inactiveText : null }.OfType<string>());
        status.IsVisible = issues.Length > 0;
        var attention = this.FindControl<TextBlock>("SourceOverviewAttention")!;
        attention.Text = summary;
        attention.IsVisible = !_narrow;
        status.Classes.Set("workspace-status-warning", active.Length > 0);
        this.FindControl<TextBlock>("SourceOverviewSummary")!.Text = summary;
        this.FindControl<IconGlyph>("SourceOverviewChevron")!.Role = disclosure.IsChecked == true
            ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        AutomationProperties.SetName(disclosure, summary);

        var table = this.FindControl<DataGrid>("SourceOverviewTable")!;
        var idle = this.FindControl<ToggleButton>("SourceOverviewIdle")!;
        int idleCount = 0;
        bool showBoards = false, showWatchers = false;
        List<SourceOverviewRow> visible = [];
        foreach (var item in activeSources)
        {
            SourceListRow row = byId[item.Id];
            bool supportsWatchers = row.SupportsPostSearch && row.SupportsBooruWatchers;
            int? watchers = supportsWatchers ? GetBooruWatcherCount?.Invoke(row.Id) : 0;
            long boards = row.Stats?.Boards ?? 0;
            if (!_restoringDownloads && row.Watches.Count == 0 && watchers == 0
                && row.Source.LastError == null && !item.Warning && !item.Problem)
            {
                idleCount++;
                if (idle.IsChecked != true) continue;
            }

            showBoards |= boards > 0;
            showWatchers |= supportsWatchers;
            string statusText = item.Warning ? item.Status : Texts.T("sources.badge.status.active");
            string? error = row.Source.LastError is { } failure
                ? DiagnosticFailurePresentation.Line(failure.Failure, failure.Operation) : item.Problem ? item.Details : null;
            string threads = _restoringDownloads ? "—" : Texts.Number(row.Stats?.Threads ?? 0);
            visible.Add(new(item.Name, statusText, threads, _restoringDownloads ? "—" : Texts.Number(boards),
                _restoringDownloads || !supportsWatchers || watchers == null ? "—" : Texts.Number(watchers.Value), error ?? "—"));
        }
        idle.IsVisible = idleCount > 0;
        string idleLabel = Texts.Count("sources.overview.idle", idleCount);
        this.FindControl<TextBlock>("SourceOverviewIdleLabel")!.Text = idleLabel;
        this.FindControl<IconGlyph>("SourceOverviewIdleChevron")!.Role = idle.IsChecked == true
            ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        AutomationProperties.SetName(idle, idleLabel);

        SourceOverviewRow[] rows = visible.ToArray();
        table.Columns[0].Header = Texts.T("folderSource.add.name");
        table.Columns[1].Header = Texts.T("column.status");
        table.Columns[2].Header = Texts.T("sources.stat.threads");
        table.Columns[3].Header = Texts.T("sources.stat.boards");
        table.Columns[3].IsVisible = showBoards;
        table.Columns[4].Header = Texts.T("booru.tabs.watchers");
        table.Columns[4].IsVisible = showWatchers;
        table.Columns[5].Header = Texts.T("sources.overview.lastError");
        AutomationProperties.SetName(table, Texts.T("sources.overview.title"));
        if (table.ItemsSource is not SourceOverviewRow[] displayed || !displayed.SequenceEqual(rows)) table.ItemsSource = rows;
        table.IsVisible = rows.Length > 0;

        var empty = this.FindControl<Grid>("SourceOverviewEmpty")!;
        empty.IsVisible = scroll.IsVisible && activeSources.Length == 0 && !_restoringDownloads && (!_earlySourcesStateActive || _available);
        Grid.SetRow(scroll, empty.IsVisible ? 1 : 2);
        scroll.MaxHeight = _narrow || empty.IsVisible ? 220 : double.PositiveInfinity;
        this.FindControl<TextBlock>("SourceOverviewEmptyHint")!.Text = Texts.T("sources.overview.noActive");
        if (empty.IsVisible) UpdateSourceAddButton(this.FindControl<Button>("SourceOverviewAdd")!);

        var inactiveGroup = this.FindControl<Expander>("SourceOverviewInactive")!;
        this.FindControl<TextBlock>("SourceOverviewInactiveLabel")!.Text = inactiveText;
        if (inactive.Length == 0 && inactiveGroup.IsKeyboardFocusWithin)
        {
            if (!_narrow || !disclosure.Focus()) SourcePluginManagement.FocusListOrFilter();
        }
        inactiveGroup.IsVisible = inactive.Length > 0;

        RenderOverviewActions(this.FindControl<StackPanel>("SourceOverviewActions")!, active, ref _overviewActive, ref _overviewActiveNarrow);
        RenderOverviewActions(this.FindControl<StackPanel>("SourceOverviewInactiveActions")!, inactive, ref _overviewInactive, ref _overviewInactiveNarrow);
        RenderSourceOverviewWorkers();
        if (overviewHadFocus && focused?.IsEffectivelyVisible == false)
        {
            if (_narrow) FocusSourceControlAfterLayout(disclosure);
            else SourcePluginManagement.FocusListOrFilter();
        }
    }

    private void OnOverviewDisclosureChanged(object? sender, RoutedEventArgs e) => RenderSourceOverview();

    private void RenderSourceOverviewWorkers()
    {
        Border workersPanel = this.FindControl<Border>("SourceOverviewWorkersPanel")!;
        bool show = SourcePluginManagement.HasPluginInventory;
        workersPanel.IsVisible = show;
        if (!show) return;
        this.FindControl<TextBlock>("SourceOverviewWorkersTitle")!.Text = Texts.T("plugins.workerHost.title");
        IReadOnlyList<PluginWorkerHostGroup> groups = SourcePluginManagement.CurrentWorkerHostGroups();
        int limit = SourcePluginManagement.EffectiveSharedPluginsPerWorker;
        string signature = Texts.Language + "|" + limit + "|" + string.Join("|",
            groups.Select(group => group.ProcessId + ":" + group.EffectiveCapacity + ":" + group.IsSharedHost + ":" + string.Join(",", group.MemberLabels)));
        if (signature == _overviewWorkersSignature) return;
        _overviewWorkersSignature = signature;
        PluginsPage.RenderWorkerHostRows(this.FindControl<StackPanel>("SourceOverviewWorkers")!, groups, limit);
    }

    private SourceOverviewAction DescribeAttention(SourceListRow row)
    {
        var (reason, next) = row.Plugin is { } entry ? SourcePluginManagement.DescribeSourceAttention(entry)
            : (Texts.T("sources.overview.conflict"), PluginNextAction.FixProblem);
        string? label = next switch
        {
            PluginNextAction.ReviewRepair => Texts.T("plugins.repair.review"),
            PluginNextAction.ApproveSdkTransition => Texts.T("plugins.sdkTransition.action"),
            PluginNextAction.RestartToRegister or PluginNextAction.RestartToUse or PluginNextAction.SavedChangesApplyAtRestart => null,
            _ => CommandCatalog.Label("plugins.details")
        };
        return new(row.Id, row.Name, reason, next, label);
    }

    private void RenderOverviewActions(StackPanel panel, SourceOverviewAction[] actions, ref SourceOverviewAction[] previous, ref bool previousNarrow)
    {
        panel.IsEnabled = !IsBusy && !SourcePluginManagement.IsDiscardConfirmationOpen;
        if (previous.SequenceEqual(actions) && previousNarrow == _narrow) return;
        previous = actions;
        previousNarrow = _narrow;
        bool hadFocus = panel.IsKeyboardFocusWithin;
        string? focusedId = (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button)?.Tag as string;
        panel.Children.Clear();
        Button? restoreFocus = null;
        foreach (SourceOverviewAction action in actions)
        {
            var name = new TextBlock { Text = action.Name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
            var reason = new TextBlock { Text = action.Reason, TextWrapping = TextWrapping.Wrap };
            Button? button = null;
            if (action.Label is { } label)
            {
                var buttonLabel = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                button = new Button
                {
                    Content = action.Next == PluginNextAction.ApproveSdkTransition
                        ? WorkspaceIcons.WithFlyoutChevron(buttonLabel) : buttonLabel,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 180,
                    Tag = action.Id
                };
                AutomationProperties.SetName(button, action.Name + " · " + label);
                AutomationProperties.SetHelpText(button, action.Reason);
                button.Click += (_, _) => OpenOverviewAction(action);
                if (action.Id == focusedId) restoreFocus = button;
            }
            Control rowContent;
            if (_narrow)
            {
                var stacked = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { name, reason } };
                if (button != null)
                {
                    button.HorizontalAlignment = HorizontalAlignment.Left;
                    stacked.Children.Add(button);
                }
                rowContent = stacked;
            }
            else
            {
                // Keep wide rows aligned in a readable measure (150 dip name + up to 680 dip reason + action button).
                var grid = new Grid { ColumnDefinitions = new("150,*,Auto"), ColumnSpacing = WorkspaceMetrics.Space12, Children = { name, reason } };
                grid.ColumnDefinitions[1].MaxWidth = 680;
                name.VerticalAlignment = reason.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(reason, 1);
                if (button != null)
                {
                    button.HorizontalAlignment = HorizontalAlignment.Right;
                    Grid.SetColumn(button, 2);
                    grid.Children.Add(button);
                }
                rowContent = grid;
            }
            panel.Children.Add(new Border
            {
                [!Layoutable.MinHeightProperty] = new DynamicResourceExtension("Workspace.Layout.RowHeight.Comfortable"),
                Child = rowContent, Padding = new Thickness(0, WorkspaceMetrics.Space8),
                Classes = { "source-overview-row" }
            });
        }
        if (hadFocus)
        {
            if (restoreFocus != null) FocusSourceControlAfterLayout(restoreFocus);
            else SourcePluginManagement.FocusListOrFilter();
        }
    }

    private void OpenOverviewAction(SourceOverviewAction action)
    {
        if (IsBusy || SourcePluginManagement.IsDiscardConfirmationOpen || !_rows.Any(row => row.Id == action.Id)) return;
        SelectSource(action.Id);
        if (Selected?.Plugin is not { } entry || Selected.Id != action.Id) return;
        entry = SourcePluginManagement.RepresentativeOrSelf(entry);
        switch (action.Next)
        {
            case PluginNextAction.ReviewRepair:
                SourcePluginManagement.ReviewSourceRepair(entry.ChangeReview);
                break;
            case PluginNextAction.ApproveSdkTransition:
                SourcePluginManagement.ApproveSourceSdk();
                break;
            default:
                SourcePluginManagement.SelectSourcePlugin(entry.Key, details: true);
                break;
        }
    }

    private void RenderSourceAttention(SourceListRow row)
    {
        var banner = this.FindControl<WorkspaceBanner>("SourceAttentionBanner")!;
        banner.IsVisible = _sourceListRows.Any(item => item.Id == row.Id && item.Warning);
        if (!banner.IsVisible) return;
        SourceOverviewAction action = DescribeAttention(row);
        this.FindControl<TextBlock>("SourceAttentionReason")!.Text = action.Reason;
        Button details = this.FindControl<Button>("SourceAttentionDetails")!;
        details.IsVisible = row.Plugin != null && action.Label != null
            && action.Next is not (PluginNextAction.ReviewRepair or PluginNextAction.ApproveSdkTransition);
        details.IsEnabled = !IsBusy;
        CommandBindings.ApplyLabeled(details, "plugins.details", CommandCatalog.Label("plugins.details"));
    }
}
