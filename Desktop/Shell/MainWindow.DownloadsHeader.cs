using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Desktop.Commands;

namespace MeowChan;

public partial class MainWindow
{
    private readonly DispatcherTimer _copyListUrlsStatusTimeout = new() { Interval = TimeSpan.FromSeconds(3) };

    private void InitializeDownloadsHeader()
    {
        WorkspaceListActions.FitToMeasuredSlot = true;
        WorkspaceListActions.UseLabelPlan(WorkViewPolicy.DownloadsListLabels);
        DetailsToggleButton.PropertyChanged += (_, e) =>
        {
            if (ActionToolBar.IsActionSizeProperty(e.Property)) WorkspaceListActions.InvalidateActionMetrics();
        };
        InitializeDownloadsWarmstartColumns();
        _copyListUrlsStatusTimeout.Tick += (_, _) => ClearCopyListUrlsStatus();
        DownloadsColumnsButton.Command = new DelegateCommand(ToggleDownloadColumnsFromShortcut, () => !_isClosing);
        CopyListUrlsButton.Command = new DelegateCommand(
            () => OpenActions.Start(CopyListUrlsAsync, "watch.copy-all-links"), () => CanCopyListUrls);
        AutomationProperties.SetName(WorkspaceListActions, Texts.T("toolbar.name.WorkspaceListActions"));
        BindShellPopup(DownloadFilterButton, DownloadFilterButton.Flyout);
        RestoreDownloadsMenuFocus(DownloadFilterButton);
        RestoreDownloadsMenuFocus(InspectorMoreActions);
        DownloadFilterButtonContent.Icon = CommandBindings.ButtonIcon("filter", 16, DownloadFilterButtonLabel, byKey: true);
        DownloadFilterButton.Flyout!.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            // Avalonia applies its standard flyout focus after raising Opened.
            if (DownloadFilterButton.Flyout?.IsOpen != true) return;
            DownloadStatusFilterBar.Children.OfType<RadioButton>()
                .FirstOrDefault(row => row.IsChecked == true)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        DownloadStatusFilterBar.AddHandler(KeyDownEvent, OnDownloadStatusFilterKeyDown, RoutingStrategies.Tunnel);
        DownloadsTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, DownloadsTabs)) return;
            Control? infoOrigin = InspectorInfoBody.IsKeyboardFocusWithin || DownloadsWatcherInfoBody.IsKeyboardFocusWithin
                ? FocusManager?.GetFocusedElement() as Control : null;
            if (WorkspaceListActions.More is { } more) more.IsChecked = false;
            DownloadsIntakeMenuButton.Flyout?.Hide();
            DownloadFilterButton.Flyout?.Hide();
            InspectorMoreActions.Flyout?.Hide();
            ArrangeDownloadsInspectorInset();
            RememberDownloadsView(pageChanged: true);
            if (infoOrigin == null) return;
            int tab = DownloadsTabs.SelectedIndex;
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosing || _selectedPage != WorkspacePage.Downloads || DownloadsTabs.SelectedIndex != tab
                    || FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true } focused
                        && !ReferenceEquals(focused, infoOrigin) && !ReferenceEquals(focused, this)) return;
                if (!FocusInspectorPreviewTabs() && DownloadsTabs.SelectedItem is TabItem selectedTab)
                    selectedTab.Focus();
            }, DispatcherPriority.Loaded);
        };
        ThreadsDataGrid.Sorting += (_, _) => PostRememberDownloadsView();
        BoardsDataGrid.Sorting += (_, _) => PostRememberDownloadsView();
        WorkspaceBody.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !WorkspaceBody.IsVisible) _session.FlushDownloadsWarmstart();
        };
        ThreadsDataGrid.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => PostRememberDownloadsView(), handledEventsToo: true);
        BoardsDataGrid.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => PostRememberDownloadsView(), handledEventsToo: true);
        RefreshWorkspaceModeDescriptions();
    }

    private void InitializeDownloadsWarmstartColumns()
    {
        foreach (DataGridTemplateColumn column in ThreadsDataGrid.Columns.OfType<DataGridTemplateColumn>())
        {
            string? property = column.SortMemberPath switch
            {
                nameof(ThreadRow.Active) => nameof(ThreadRow.ActiveDisplay),
                nameof(ThreadRow.Queued) => nameof(ThreadRow.QueuedDisplay),
                _ => null
            };
            if (property == null) continue;
            column.CellTemplate = new FuncDataTemplate<ThreadRow>((row, _) =>
            {
                TextBlock text = new()
                {
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
                };
                text.Bind(TextBlock.TextProperty, new Binding(property) { Source = row });
                return text;
            });
        }

        DataGridTemplateColumn? boardStatus = BoardsDataGrid.Columns.OfType<DataGridTemplateColumn>()
            .FirstOrDefault(column => column.SortMemberPath == nameof(BoardRow.Status));
        if (boardStatus == null) return;
        boardStatus.CellTemplate = new FuncDataTemplate<BoardRow>((row, _) =>
        {
            TextBlock text = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            if (row != null && _cachedBoardRows.TryGetValue(row, out DownloadsWarmstartRow? saved))
            {
                text.Classes.Add("muted");
                text.Text = WarmstartStatus(saved);
                ToolTip.SetTip(text, DownloadsEarlyCatalog.T("snapshotStatus", TimestampText.Detail(saved.ConfirmedAtUtc)));
            }
            else
            {
                text.Bind(TextBlock.TextProperty, new Binding(nameof(BoardRow.Status)) { Source = row });
                text.Bind(ToolTip.TipProperty, new Binding(nameof(BoardRow.ErrorDetails)) { Source = row });
            }
            return text;
        });
    }

    private void OnDownloadStatusFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            DownloadFilterButton.Flyout?.Hide();
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Up or Key.Down) || e.Source is not RadioButton row) return;

        // Move focus independently from the applied radio selection. Enter or Space invokes the row's click.
        var choices = DownloadStatusFilterBar.Children;
        int next = Math.Clamp(choices.IndexOf(row) + (e.Key == Key.Down ? 1 : -1), 0, choices.Count - 1);
        choices[next].Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private void RestoreDownloadsMenuFocus(Button owner)
    {
        if (owner.Flyout is not { } flyout) return;
        flyout.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _selectedPage != WorkspacePage.Downloads || _largeReaderOpen || _galleryCoversWorkspace
                || flyout.IsOpen || !owner.IsEffectivelyVisible) return;
            if (FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true } focused
                || !focused.IsAttachedToVisualTree())
                owner.Focus();
        }, DispatcherPriority.Input);
    }

    private bool CanCopyListUrls => CanCopyDownloadResults && ListUrlCandidates().Any(url => !string.IsNullOrWhiteSpace(url));

    private bool CanCopyDownloadResults => _selectedPage == WorkspacePage.Downloads && !_largeReaderOpen && !_galleryCoversWorkspace
        && !IsDownloadsWatcherTab && DownloadResultsCurrent;

    private string DownloadsResultScope() => Texts.T(DownloadsTabs.SelectedIndex == 1 ? "downloads.boards" : "downloads.threads");

    // Both tables bind to their filtered collections even with the search editor folded.
    private IEnumerable<string> ListUrlCandidates() => DownloadsTabs.SelectedIndex == 1
        ? VisibleBoards.Select(row => row.Url)
        : VisibleThreads.Select(row => row.Url);

    private string[] GetListUrls() => CanCopyDownloadResults
        ? ListUrlCandidates().Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.Ordinal).ToArray()
        : [];

    private void RefreshCopyListUrlsButton()
    {
        bool filtered = HasActiveDownloadFilter;
        int count = GetListUrls().Length;
        // Avalonia caches command eligibility until CanExecuteChanged is raised.
        CommandBindings.Refresh(CopyListUrlsButton);
        // A disabled action says why: the startup preview has no live rows yet, otherwise the list (or the search) shows no URL.
        string? reason = count > 0 ? null : CanCopyDownloadResults
            ? Texts.T("downloads.copyListUrlsNone") : DownloadResultsPendingText;
        string scope = DownloadsResultScope();
        string label = Texts.T(filtered ? "downloads.copyResultUrls" : "downloads.copyListUrls", count);
        bool changedLabel = AutomationProperties.GetName(CopyListUrlsButton) != label;
        CommandBindings.ApplyLabeled(CopyListUrlsButton, "watch.copy-all-links", label,
            tip => tip + "\n" + scope + (reason is null ? string.Empty : "\n" + reason));
        if (changedLabel) WorkspaceListActions.InvalidateLabelWidths();
    }

    private async Task CopyListUrlsAsync()
    {
        int tab = DownloadsTabs.SelectedIndex;
        long queryRevision = _downloadSearchQueryRevision;
        string[] urls = GetListUrls();
        if (urls.Length == 0) return;
        int copied = await CopyUrlsAsync(urls, null);
        if (copied == 0 || _isClosing || !DownloadsPanel.IsEffectivelyVisible
            || tab != DownloadsTabs.SelectedIndex || queryRevision != _downloadSearchQueryRevision) return;

        _copyListUrlsStatusTimeout.Stop();
        CopyListUrlsStatus.Text = Texts.T("downloads.listUrlsCopied", copied);
        CopyListUrlsStatus.IsVisible = true;
        _copyListUrlsStatusTimeout.Start();
    }

    private void ClearCopyListUrlsStatus()
    {
        _copyListUrlsStatusTimeout.Stop();
        CopyListUrlsStatus.IsVisible = false;
        CopyListUrlsStatus.Text = null;
    }

    internal static void RefreshWorkspaceModeSelectionPresentation(ComboBox modes)
    {
        modes.SelectionBoxItemTemplate = modes.Classes.Contains("view-icon-only")
            ? new FuncDataTemplate<object>((_, _) =>
            {
                var icon = new IconGlyph { Role = "columns" };
                icon.Bind(IconGlyph.ForegroundProperty, modes.GetObservable(ComboBox.ForegroundProperty));
                return icon;
            })
            : new FuncDataTemplate<object>((value, _) => new TextBlock { Text = WorkspaceModeSelectionText(value) });
    }

    private static void RefreshWorkspaceModeTooltip(ComboBox modes)
    {
        string title = Texts.T("shell.mode");
        ToolTip.SetTip(modes, WorkspaceModeSelectionText(modes.SelectedItem) is { Length: > 0 } selected
            ? title + " · " + selected : title);
    }

    private static string? WorkspaceModeSelectionText(object? value) => value switch
    {
        StackPanel panel => panel.Children.OfType<TextBlock>().FirstOrDefault()?.Text,
        ComboBoxItem { Tag: string mode } => Texts.T("mode." + mode.ToLowerInvariant()),
        _ => value?.ToString()
    };

    internal static void ApplyWorkspaceModeDescriptions(ComboBox modes)
    {
        string sameSession = Texts.T("mode.sameSession");
        foreach (ComboBoxItem item in modes.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is not string rawMode) continue;
            string mode = rawMode.ToLowerInvariant();
            string title = Texts.T("mode." + mode);
            string description = Texts.T("workview.description." + mode);
            item.Content = title;
            item.ContentTemplate = new FuncDataTemplate<string>((label, _) =>
                new StackPanel { Spacing = 4, MaxWidth = 320, Children =
                {
                    new TextBlock { Text = label, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new TextBlock { Text = description, TextWrapping = Avalonia.Media.TextWrapping.Wrap }.MetaText()
                }});
            AutomationProperties.SetName(item, title);
            AutomationProperties.SetHelpText(item, description);
        }
        ComboBoxPopup.SetFooterText(modes, sameSession);
        AutomationProperties.SetHelpText(modes, sameSession);
        // The selected item object stays the same when its label is localized. Avalonia
        // can keep its cached selection box content until the template changes.
        RefreshWorkspaceModeSelectionPresentation(modes);
        RefreshWorkspaceModeTooltip(modes);
    }

    private void RefreshWorkspaceModeDescriptions() => ApplyWorkspaceModeDescriptions(WorkspaceModeComboBox);

    private static readonly string[] DownloadsHeaderCommandButtons = ["DownloadSearchButton", "DownloadsColumnsButton"];
    private (WorkView View, object? Languages, object Shortcuts)? _downloadsHeaderLayoutKey;
    private bool _downloadsToolbarCustomizable;

    /// <summary>Toolbar measure passes that were requested (diagnostics and tests).</summary>
    internal int DownloadsHeaderLayoutInvalidations { get; private set; }

    /// <summary>
    /// P-008: a session frame refreshes the workspace many times a second; the toolbar only needs a new measure pass
    /// when its geometry, its view, its language or its shortcuts changed. Size and language changes pass
    /// <paramref name="geometryChanged"/>; every other caller is skipped while those inputs are unchanged.
    /// </summary>
    private void UpdateDownloadsHeaderLayout(bool geometryChanged = false)
    {
        if (!_workspaceInitialized) return;
        if (WorkspaceListActions.More is { } more)
        {
            string scope = IsDownloadsWatcherTab ? Texts.T("downloads.watcher.tab") : DownloadsResultScope();
            AutomationProperties.SetHelpText(more, Texts.T("toolbar.name.WorkspaceListActions") + " · " + scope);
        }
        if (!_downloadsToolbarCustomizable)
        {
            _downloadsToolbarCustomizable = true;
            ToolbarCustomizer.Attach(WorkspaceListActions, () => ConfiguredWorkView); // R15
        }
        var key = (ConfiguredWorkView, (object?)Texts.Languages, (object)ShortcutService.CurrentSection);
        ActionToolBar toolbar = WorkspaceListActions;
        if (_downloadsHeaderLayoutKey == key)
        {
            if (geometryChanged)
            {
                DownloadsHeaderLayoutInvalidations++;
                toolbar.InvalidateMeasure();
            }
            return;
        }
        // A resize changes the measure slot but keeps the command content and policy.
        foreach (string name in DownloadsHeaderCommandButtons)
            CommandBindings.Refresh(WorkspaceControl<Button>(name));
        _downloadsHeaderLayoutKey = key;
        DownloadsHeaderLayoutInvalidations++;
        WorkViewPresenter.ApplyToolBar(toolbar, ConfiguredWorkView);
        if (Ursa.Controls.ToolBar.GetOverflowMode(DownloadSearchButton) == Ursa.Controls.OverflowMode.AsNeeded)
            Ursa.Controls.ToolBar.SetOverflowMode(DownloadSearchButton, Ursa.Controls.OverflowMode.Never);
        if (!ActionToolBar.GetOmitted(DownloadsColumnsButton))
            Ursa.Controls.ToolBar.SetOverflowMode(DownloadsColumnsButton, Ursa.Controls.OverflowMode.Never);
        AutomationProperties.SetName(toolbar, Texts.T("toolbar.name.WorkspaceListActions"));
        toolbar.RefreshOverflowLabel();
        toolbar.InvalidateMeasure();
    }

    private void RefreshDownloadsFilterButton()
    {
        bool active = _downloadStatusFilter != DownloadStatusFilter.All;
        string label = active ? DownloadStatusFilterLabel(_downloadStatusFilter) : Texts.T("media.filters");
        string name = active ? Texts.Count("media.filters.countName", 1) + " · " + label : label;
        if (AutomationProperties.GetName(DownloadFilterButton) == name) return;
        DownloadFilterButtonLabel.Text = label;
        DownloadFilterBadgeText.Text = 1.ToString(Texts.Culture);
        DownloadFilterBadge.IsVisible = active;
        AutomationProperties.SetName(DownloadFilterButton, name);
        ToolTip.SetTip(DownloadFilterButton, name);
        WorkspaceListActions.InvalidateLabelWidths();
    }

    private void ArrangeDownloadsInspectorInset()
    {
        // The narrow inspector overlays the table. Leave its toolbar and the open search and filter controls exposed.
        double top = _workspaceInspectorOverlayStyle && !IsDownloadsWatcherTab
            ? DownloadsResultsHeader.Bounds.Height : 0;
        DownloadsInspectorSurface.Margin = new Thickness(0, top, 0, 0);
    }

    private static bool IsAdvancedWorkColumn(DataGridColumn column) => column.SortMemberPath is nameof(ThreadRow.MissingMedia) or nameof(ThreadRow.EarliestRetry);
}
