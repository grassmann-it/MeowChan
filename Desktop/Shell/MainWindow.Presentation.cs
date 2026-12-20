using System;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using MeowChan.Interfaces;

namespace MeowChan;

public partial class MainWindow
{
    private bool _workspaceInitialized;
    private bool _updatingWorkspacePreferences;
    private bool _updatingWorkspaceLayout;
    private bool _workspaceInspectorVisible;
    private WideSidebarLayout? _wideDownloadsInspector;
    private bool _normalWorkspaceInspectorVisible;
    private bool _workspaceNarrowLayout;
    private bool _workspaceInspectorOverlayStyle;
    private CoalescedUiUpdate? _workspaceRefresh;
    private string? _appliedWorkspaceMode;
    private double? _workspaceInspectorWidth;
    private readonly BarebonesWindowGeometry _barebonesGeometry = new();

    private void InitializeWorkspace()
    {
        if (_workspaceInitialized) return;
        _workspaceInspectorWidth = _config.DownloadsInspectorDockWidth;
        _workspaceInitialized = true;
        _wideDownloadsInspector = new(WorkspaceContentGrid,
            () => (_config.WideSidebarAutoOpen, _config.WideSidebarThreshold), () =>
            {
                if (_isClosing || IsDownloadsWatcherTab || _selectedPage != WorkspacePage.Downloads) return;
                UpdateWorkspaceLayout();
                RefreshWorkspaceInspector();
            });
        _workspaceRefresh = new CoalescedUiUpdate(RefreshWorkspaceForSessionProgress);
        UrlList.CollectionChanged += OnWorkspaceCollectionChanged;
        BoardsList.CollectionChanged += OnWorkspaceCollectionChanged;
        Texts.Changed += OnWorkspaceLanguageChanged;
        SizeChanged += OnWorkspaceSizeChanged;
        WorkspaceBody.SizeChanged += OnWorkspaceBodySizeChanged;
        WorkspaceContentGrid.SizeChanged += OnWorkspaceContentSizeChanged;
        ThreadsDataGrid.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) FitThreadCounters(e.NewSize.Width);
        };
        ThemeRuntime.FollowApplied(this, UpdateWorkspaceLayout);
        ActualThemeVariantChanged += OnWorkspaceThemeVariantChanged;
        DownloadsListHeader.SizeChanged += OnDownloadsListHeaderSizeChanged;
        ShellActionErrorBanner.PropertyChanged += OnShellFeedbackVisibilityChanged;
        ApplyWindowChrome();
        PropertyChanged += OnWindowChromePropertyChanged;
        InitializeShellPresentation();
        InitializeFooterDisplays();
        InitializeDownloadsHeader();
        InitializeDownloadsWatchers();
        InitializeWorkViews();
        WorkspaceHeader.SizeChanged += OnWorkspaceHeaderSizeChanged;
        InitializeInspectorMedia();
        InitializeInspectorActions();
        InitializeDownloadsDetailsDock();
        InitializeDownloadsDockLayout();
        InspectorLayout.SizeChanged += OnInspectorSizeChanged;
        DeferredLayoutUpdate fitInspectorTabs = new(() =>
        {
            if (_isClosing) return;
            ArrangeInspectorTabs();
            RefreshInspectorCondensedStatistics();
        });
        InspectorTabStatistics.SizeChanged += (_, e) => { if (e.WidthChanged) fitInspectorTabs.Request(); };
        InspectorTabProblemActions.SizeChanged += (_, e) => { if (e.WidthChanged) fitInspectorTabs.Request(); };
        InspectorMediaSettings.SizeChanged += (_, e) => { if (e.WidthChanged) fitInspectorTabs.Request(); };
        InspectorHeaderButtons.SizeChanged += (_, _) => { if (!_inspectorSingleLineHead || _downloadsDetailsBar) QueueInspectorHeaderLayout(); };
        InspectorThreadStatus.CreateMenu = BuildInspectorThreadStatusMenu;
        AutomationProperties.SetAutomationId(InspectorThreadStatus.MenuButton, "InspectorThreadStatusMenu");
        InspectorInfoStorage.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) RefreshInspectorCondensedStatistics();
        };
        InspectorLayout.SizeChanged += OnInspectorInfoSizeChanged;
        InspectorInfoBody.SizeChanged += OnInspectorInfoSizeChanged;
        InspectorInfoSections.SizeChanged += OnInspectorInfoSizeChanged;
        ApplyWorkspacePreferences();
        InitializeWindowPreferences();
        InstallMacMenu();
        StartSpeedSampling();
    }

    private void DisposeWorkspace()
    {
        // Pages install this before InitializeWorkspace: also release it on partial construction and before fallible cleanup.
        StopAdmissionStatusTimeout();
        _copyListUrlsStatusTimeout.Stop();
        CloseSimilarPhotosWindow();
        _admissionFlyout.Hide();
        DisposeMediaFocusChrome();
        CloseGallery(restoreOrigin: false);
        DisposeMediaAccent();
        CloseLargeReader(restoreOrigin: false);
        if (!_workspaceInitialized) return;
        EndWatcherAccountVisit();
        EndDownloadsWatcherVisit();
        foreach (var services in _downloadsWatcherSources.Keys.ToArray()) RemoveDownloadsWatcherSource(services);
        _downloadsWatcherMenu?.Dispose();
        _downloadsWatcherDetailsMenu?.Dispose();
        _findingOtherMenu?.Dispose();
        _inspectorStageMenu?.Dispose();
        _downloadsWatcherUpdate?.Dispose();
        _workspaceInitialized = false;
        _downloadsDockDrag?.Cancel();
        ClearInspectorThreadInfo();
        ClearInspectorPreviews();
        WorkspaceHeader.SizeChanged -= OnWorkspaceHeaderSizeChanged;
        InspectorLayout.SizeChanged -= OnInspectorInfoSizeChanged;
        InspectorInfoBody.SizeChanged -= OnInspectorInfoSizeChanged;
        InspectorInfoSections.SizeChanged -= OnInspectorInfoSizeChanged;
        DisposeFooterDisplays();
        StopSpeedSampling();
        DisposeWorkspacePages();
        _workspaceRefresh?.Dispose();
        UrlList.CollectionChanged -= OnWorkspaceCollectionChanged;
        BoardsList.CollectionChanged -= OnWorkspaceCollectionChanged;
        Texts.Changed -= OnWorkspaceLanguageChanged;
        SizeChanged -= OnWorkspaceSizeChanged;
        WorkspaceBody.SizeChanged -= OnWorkspaceBodySizeChanged;
        WorkspaceContentGrid.SizeChanged -= OnWorkspaceContentSizeChanged;
        ActualThemeVariantChanged -= OnWorkspaceThemeVariantChanged;
        DownloadsListHeader.SizeChanged -= OnDownloadsListHeaderSizeChanged;
        ShellActionErrorBanner.PropertyChanged -= OnShellFeedbackVisibilityChanged;
        PropertyChanged -= OnWindowChromePropertyChanged;
        DisposeShellPresentation();
        DisposeWindowPreferences();
    }

    private T WorkspaceControl<T>(string name) where T : Control => this.FindControl<T>(name)
        ?? throw new InvalidOperationException("The workspace control is missing: " + name);

    private void OnWorkspaceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => _workspaceRefresh?.Request();
    // Feedback visibility changes the compact layout, including while Downloads is hidden.
    private void OnShellFeedbackVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) QueueWorkspaceLayout();
    }
    // A persistent shell error or an expanded result report changes the page allocation without resizing the window.
    private void OnWorkspaceBodySizeChanged(object? sender, SizeChangedEventArgs e)
    {
        QueueWorkspaceLayout();
        KeepSelectedDownloadVisible();
    }

    private void OnWorkspaceContentSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) QueueWorkspaceLayout();
    }

    private void OnDownloadsListHeaderSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        QueueWorkspaceLayout();
    }

    private void KeepSelectedDownloadVisible()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _selectedPage != WorkspacePage.Downloads || _downloadsDetailsFullHeight) return;
            if (IsDownloadsWatcherTab)
            {
                if (DownloadsWatcherList.SelectedItem is { } watcher) DownloadsWatcherList.ScrollIntoView(watcher);
                return;
            }
            DataGrid list = DownloadList(DownloadsTabs.SelectedIndex == 1);
            if (list.SelectedItem is { } selected) list.ScrollIntoView(selected, null);
        }, DispatcherPriority.Background);
    }
    private void OnWorkspaceSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        _downloadsDockDrag?.Cancel();
        RefreshWorkspaceMinimumAfterResize();
        RememberNormalGeometry();
        QueueWindowPreferences();
        _workspaceWindowResized = true;
        QueueWorkspaceLayout();
    }

    private void ApplyWorkspaceWindowResize()
    {
        ApplyHeaderGraphMode(); // below 1000 DIPs every graph goes and the labelled values stay; two blocks need 1280
        ApplyHeaderMonitorVisibility(); // gone below 760 DIPs (more with "Continue reading" shown) and with the setting "Off"
        if (ShellHelpOverlay.IsVisible)
            ShellHelpCard.MaxHeight = Math.Min(560, Math.Max(180, ClientSize.Height - 32));
        UpdateDownloadsHeaderLayout(geometryChanged: true);
        // A compact intake/results panel can change the grid viewport without changing
        // the selected item. Keep that item reachable after a resize or an expanded
        // admission report instead of leaving selection below the clipped viewport.
        KeepSelectedDownloadVisible();
    }

    private void OnWorkspaceLanguageChanged(object? sender, EventArgs e)
    {
        if (!_workspaceInitialized) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnWorkspaceLanguageChanged(sender, e));
            return;
        }
        LocalizeWorkspace();
        foreach (ThreadRow row in UrlList) row.UpdateSnapshot(new DesktopThreadEntry(row.WatchId, row.Snapshot, row.HostName, row.BoardName));
        foreach (BoardRow row in BoardsList) row.UpdateSnapshot(new DesktopBoardEntry(row.WatchId, row.Snapshot, row.HostName, row.NiceName)
            { WatchedThreads = row.WatchedThreads, IntervalSeconds = row.IntervalSeconds });
        RefreshWorkspace();
    }

    private void ApplyWorkspacePreferences()
    {
        if (!_workspaceInitialized) return;
        _wideDownloadsInspector?.Request();
        _updatingWorkspacePreferences = true;
        try
        {
            // Both pages exist before InitializeWorkspace. Apply on every save, not only a view change.
            if (_archivePage != null)
            {
                _archivePage.ArchiveTagFilterTagsPerListPreference = _config.ArchiveTagFilterTagsPerList;
                _archivePage.UrlTextExportLimitMiBPreference = _config.UrlTextExportLimitMiB;
                _archivePage.SlashTagSuggestionCountPreference = _config.SlashTagSuggestionCount;
            }
            if (_mediaPage != null) _mediaPage.ArchiveTagFilterTagsPerListPreference = _config.ArchiveTagFilterTagsPerList;
            ApplyFooterDisplayPreferences();
            RefreshSubmitOnPaste();
            UpdateMediaFocusChrome(); // the "hide the app header" setting applies to a focus mode that is already on
            if (_gallery?.TagPanelController is { } tagPanel
                && tagPanel.Suggestions.Options.SlashSuggestionCount != _config.SlashTagSuggestionCount)
            {
                tagPanel.Suggestions.Options = QuickTagSettings.ContextOptions(_config);
                _gallery.ReloadTagPanel(); // re-rank without replacing the session/undo stack
            }
            _barebonesGeometry.DiscardIfDisabled(_config.ShrinkWindowForBarebones);
            string mode = _config.WorkspaceMode;
            WorkView view = WorkViewSetting.Parse(mode);
            bool barebones = WorkViewDensity.Compact(view);
            bool modeChanged = _appliedWorkspaceMode != mode;
            ApplyWorkViewClasses(view);
            ComboBox modeChoice = WorkspaceModeComboBox;
            modeChoice.SelectedItem = modeChoice.Items.OfType<ComboBoxItem>()
                .First(item => string.Equals(item.Tag as string, mode, StringComparison.Ordinal));

            if (modeChanged)
            {
                if (barebones)
                {
                    _normalWorkspaceInspectorVisible = _workspaceInspectorVisible;
                    // Initial mode selects presentation only. Persisted geometry is
                    // already installed before the first native window is opened.
                    if (_barebonesGeometry.Capture(_config.ShrinkWindowForBarebones, _appliedWorkspaceMode != null,
                            Width, Height, WindowState, _lastNormalClient))
                    {
                        WindowState = WindowState.Normal;
                        SetWorkspaceWindowSize(850, 530);
                    }
                    _workspaceInspectorVisible = false;
                }
                else if (_appliedWorkspaceMode != null && WorkViewDensity.Compact(WorkViewSetting.Parse(_appliedWorkspaceMode)))
                {
                    if (_barebonesGeometry.TakeRestore(_config.ShrinkWindowForBarebones) is { } geometry)
                    {
                        SetWorkspaceWindowSize(Math.Max(WorkspaceMinimumSize.Width, geometry.Width),
                            Math.Max(WorkspaceMinimumSize.Height, geometry.Height));
                        WindowState = geometry.State;
                    }
                    _workspaceInspectorVisible = _normalWorkspaceInspectorVisible;
                }
                _appliedWorkspaceMode = mode;
                _workViews.Set(view);
                ApplyArchiveModePreferences();
            }

            UpdatePageNavigation();
            DataGrid threads = ThreadsDataGrid;
            _applyingColumnProfile = true;
            try
            {
            foreach (DataGridColumn column in threads.Columns)
            {
                // Simple keeps task truth visible; Advanced adds independently sortable technical columns (WorkViewPolicy.Downloads).
                string key = "ThreadsDataGrid." + column.SortMemberPath;
                column.IsVisible = WorkViewPolicy.ColumnVisible(WorkViewPolicy.DownloadColumnId("ThreadsDataGrid", column.SortMemberPath), view,
                    _config.ColumnVisibility.TryGetValue(key, out bool visible) ? visible : null);
            }
            foreach (string gridName in new[] { "ThreadsDataGrid", "BoardsDataGrid" })
            {
                foreach (DataGridColumn column in WorkspaceControl<DataGrid>(gridName).Columns)
                {
                    string key = gridName + "." + column.SortMemberPath;
                    if (gridName == "BoardsDataGrid")
                        column.IsVisible = !_config.ColumnVisibility.TryGetValue(key, out bool visible) || visible;
                    if (modeChanged)
                    {
                        if (_config.ColumnWidths.TryGetValue(key, out double width) && double.IsFinite(width) && width >= 32)
                            column.Width = new DataGridLength(Math.Max(column.MinWidth, width));
                        else if (column.SortMemberPath == nameof(ThreadRow.Completion) && gridName == "ThreadsDataGrid")
                            column.Width = new DataGridLength(WorkViewDensity.DownloadCompletionWidth(view));
                        else if (_defaultColumnWidths.TryGetValue(key, out DataGridLength defaultWidth))
                            column.Width = defaultWidth;
                    }
                }
                DataGrid identityGrid = WorkspaceControl<DataGrid>(gridName);
                string? restoreIdentity = RequiredDownloadIdentityToRestore(gridName,
                    identityGrid.Columns.Where(column => column.IsVisible).Select(column => column.SortMemberPath).ToArray());
                if (restoreIdentity != null)
                    identityGrid.Columns.First(column => column.SortMemberPath == restoreIdentity).IsVisible = true;
                if (modeChanged)
                {
                    DataGrid grid = WorkspaceControl<DataGrid>(gridName);
                    DataGridColumn[] ordered = grid.Columns
                        .OrderBy(column => _config.ColumnOrder.TryGetValue(gridName + "." + column.SortMemberPath,
                            out int index) ? index : grid.Columns.IndexOf(column)).ToArray();
                    for (int index = 0; index < ordered.Length; index++)
                        ordered[index].DisplayIndex = index;
                }
            }
            }
            finally { _applyingColumnProfile = false; }
            if (IsDownloadsWatcherTab) RenderDownloadsWatchers();
            ApplyDownloadsDockLock();
            LocalizeWorkspace();
            UpdateWorkspaceLayout();
            RefreshWorkspace();
        }
        finally
        {
            _updatingWorkspacePreferences = false;
        }
    }

    private void LocalizeWorkspace()
    {
        if (!_workspaceInitialized) return;
        foreach (Control control in this.GetLogicalDescendants().OfType<Control>()) LocalizeWorkspaceControl(control);
        if (ToolsNavigationButton.Flyout is MenuFlyout tools)
            foreach (MenuItem item in tools.Items.OfType<MenuItem>()) LocalizeWorkspaceControl(item);
        foreach (string gridName in new[] { "ThreadsDataGrid", "BoardsDataGrid" })
        {
            DataGrid grid = WorkspaceControl<DataGrid>(gridName);
            if (grid.ContextMenu is ContextMenu menu)
            {
                foreach (Control control in menu.GetLogicalDescendants().OfType<Control>()) LocalizeWorkspaceControl(control);
                foreach (MenuItem item in MediaMenuBuilder.MenuItems(menu).Where(item => item.Tag is "watch.check" or "watch.retry-media"))
                    CommandBindings.Refresh(item);
            }
            foreach (DataGridColumn column in grid.Columns)
            {
                string? key = column.SortMemberPath switch
                {
                    nameof(ThreadRow.SourceBoard) => "column.sourceBoard",
                    nameof(ThreadRow.HostName) => "column.source",
                    nameof(ThreadRow.BoardName) or nameof(BoardRow.NiceName) => "column.board",
                    nameof(BoardRow.WatchedThreads) => "downloads.threads",
                    nameof(BoardRow.IntervalSeconds) => "detail.infoCheckInterval",
                    nameof(ThreadRow.ThreadNumber) => "column.threadId",
                    nameof(ThreadRow.Title) => "column.threadTitle",
                    nameof(ThreadRow.Status) => "column.status",
                    nameof(ThreadRow.Completion) => "column.mediaTransfer",
                    nameof(ThreadRow.Queued) => "column.queued",
                    nameof(ThreadRow.Active) => "column.active",
                    nameof(ThreadRow.MissingMedia) => "column.missingMedia",
                    nameof(ThreadRow.EarliestRetry) => "column.earliestRetry",
                    _ => null
                };
                if (key != null) column.Header = Texts.T(key);
                if (grid == ThreadsDataGrid && column.SortMemberPath is nameof(ThreadRow.ThreadNumber) or nameof(ThreadRow.Queued) or nameof(ThreadRow.Active) or nameof(ThreadRow.Completion))
                {
                    // Reserve both header insets and the sort glyph, even for narrow saved R55 widths.
                    TextBlock label = new()
                    {
                        Text = column.Header?.ToString(),
                        FontSize = DesignTokenRuntime.Current(ActualThemeVariant).Typography.Body.SizeDip
                    };
                    label.Measure(Size.Infinity);
                    double minimum = column.SortMemberPath switch
                    {
                        nameof(ThreadRow.ThreadNumber) => 112,
                        nameof(ThreadRow.Completion) => 140,
                        _ => 96
                    };
                    column.MinWidth = Math.Max(minimum, Math.Ceiling(label.DesiredSize.Width) + 2 * DesignTokenRuntime.Current(ActualThemeVariant).Layout.SpacePageInset + 28);
                }
            }
        }
        LocalizeDownloadsIntake();
        LocalizeDownloadsWatchers();
        LocalizeInspectorEmptyState();
        RefreshWorkspaceModeDescriptions();
        RefreshWorkViewNotice();
        AutomationProperties.SetName(WorkspaceModeComboBox, Texts.T("shell.mode"));
        LocalizeInspectorActions();
        LocalizeDownloadsDetailsDock();
        LocalizeDownloadsDockLayout();
        RefreshArchiveBridgeHint();
        RefreshThemeAction();
        RefreshBrandNavigation();
        MeasureThreadStatusColumn();
        LocalizeDownloadsColumnsButton();
        CommandBindings.Apply(ThreadsEmptyImportButton, "watch.import-clipboard", iconWithLabel: true);
        CommandBindings.Apply(BoardsEmptyImportButton, "watch.import-clipboard", iconWithLabel: true);
        CommandBindings.Apply(DownloadSearchButton, "input.focus-download-search", iconWithLabel: true);
        RefreshCopyListUrlsButton();
        // Offers and notices of the shell that carried a word only: the same catalog icons as the rest of the page.
        CommandBindings.EnsureIconBeforeText(ClipboardSuggestionAccept, "plus", wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(ClipboardSuggestionDismiss, "x", wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(DownloadSearchClear, "x");
        CommandBindings.EnsureIconBeforeText(WorkViewNoticeAdvanced, "eye");
        CommandBindings.EnsureIconBeforeText(WorkViewNoticeDismiss, "check");
        RefreshShellFeedbackBanner();
        RefreshShellCommands();
        RefreshSpeedLabel();
        ShowStoreLimitWarning();
        LocalizeHeaderTagline();
        string closeDetails = Texts.T("detail.dock.close");
        string closeDetailsTip = closeDetails + " · " + EscapeKeyDisplay();
        ToolTip.SetTip(InspectorCloseButton, closeDetailsTip);
        AutomationProperties.SetName(InspectorCloseButton, closeDetails);
        AutomationProperties.SetHelpText(InspectorCloseButton, closeDetailsTip);
        string inspectorResize = Texts.T("detail.panel.resize");
        string inspectorResizeToggle = Texts.T("detail.panel.resizeToggle",
            Config.DownloadsInspectorDockWidthDefault, Config.DownloadsInspectorDockWidthWide);
        AutomationProperties.SetName(WorkspaceInspectorSplitter, inspectorResize);
        AutomationProperties.SetHelpText(WorkspaceInspectorSplitter, inspectorResizeToggle);
        ToolTip.SetTip(WorkspaceInspectorSplitter, inspectorResize + " · " + inspectorResizeToggle);
        AutomationProperties.SetName(WorkspaceMenuItem, CommandCatalog.Label("navigation.app-menu")); // A24: the application menu, not "Settings"
        UpdateWindowControls();
        RefreshSourcesPage();
        UpdateDownloadsHeaderLayout(geometryChanged: true);
    }

    private void LocalizeInspectorEmptyState() => InspectorEmptyState.Show(
        Texts.T(DownloadsWatcherTabShowing ? "emptyState.details.watcherDescription" : "detail.empty"),
        title: Texts.T(DownloadsWatcherTabShowing ? "emptyState.details.watcherTitle" : "emptyState.details.title"));

    private static void LocalizeWorkspaceControl(Control control)
    {
        if (!control.Classes.Contains("localized") || control.Classes.Contains("command-icon")
            || control.Tag is not string key) return;
        string label = Texts.T(key);
        switch (control)
        {
            case TextBlock text: text.Text = label; break;
            case MenuItem menu: menu.Header = label; break;
            case Button button: button.Content = label; break;
        }
    }

    private void RefreshWorkspace() => RefreshWorkspaceCore(coalesceWatcherProgress: false);

    private void RefreshWorkspaceForSessionProgress() => RefreshWorkspaceCore(coalesceWatcherProgress: true);

    private void RefreshWorkspaceCore(bool coalesceWatcherProgress)
    {
        if (!_workspaceInitialized) return;
        RefreshWatcherVisits(coalesceWatcherProgress);
        if (_galleryCoversWorkspace || _sessionRowsApplying)
        {
            // Covered by the gallery: only the small always-visible shell state stays current. Filtering,
            // collection reconciliation, counts and the inspector are marked dirty and run once on return.
            _sessionDirtyWhileCovered = true;
            SettingsNavigationButton.IsEnabled = SettingsMenuItem.IsEnabled;
            DownloadsNavigationButton.IsEnabled = SettingsMenuItem.IsEnabled;
            RefreshWorkspaceStatusText();
            return;
        }
        if (DownloadSearchNeedsReconciliation)
        {
            _sessionRefresh.RequestImmediate();
            return;
        }
        RefreshDownloadSearchPresentation();
        if (!IsDownloadsWatcherTab && WorkspaceInspector.IsVisible != ShouldOpenDownloadsInspector)
            QueueWorkspaceLayout();
        RefreshMediaRetryControls();
        RefreshStorageConfirmation();
        DesktopSessionProjection priorityFrame = _appliedSessionProjection ?? _session.Projection;
        foreach (ThreadRow row in UrlList) row.ApplyUserPriority(priorityFrame.HighPriorityWatches.Contains(row.WatchId));
        SettingsNavigationButton.IsEnabled = SettingsMenuItem.IsEnabled;
        DownloadsNavigationButton.IsEnabled = SettingsMenuItem.IsEnabled;
        RefreshDetailsToggleIcon();
        RefreshWorkspaceStatusText();
        if (!coalesceWatcherProgress || !IsDownloadsWatcherTab) RefreshWorkspaceInspector();
        UpdateDownloadsHeaderLayout();
    }

    private void RefreshWorkspaceStatusText()
    {
        ApplyFooterDisplayPreferences(); // a retried view-preference write also publishes a confirmed configuration
        RefreshStatusDisplays();
        RefreshStoreLimitWarning();
    }

    private static string EscapeKeyDisplay() =>
        ShortcutGesture.Parse("Escape").Display(EffectiveShortcutBindings.CurrentPlatform);

    private void RefreshDetailsToggleIcon()
    {
        bool visible = DownloadsDetailsVisible;
        DetailsToggleButton.IsChecked = visible;
        CommandBindings.ApplyLabeled(DetailsToggleButton, "thread.details", Texts.T("detail.title"),
            tip => visible ? Texts.T("action.hideDetails") + " · " + EscapeKeyDisplay() : tip);
        if (_workspaceInitialized) RefreshDownloadsToolbarEmptiness(HasActiveDownloadFilter);
    }

    private bool _statusColumnVisible;

    private double _statusMinimum, _statusMaximum, _statusContentWidth;

    // Auto initially measures the empty grid. Measure the published status text
    // so the title's star column can give up room when the restored rows arrive.
    private void MeasureThreadStatusColumn()
    {
        var column = ThreadsDataGrid.Columns.FirstOrDefault(c => c.SortMemberPath == nameof(ThreadRow.Status));
        if (column == null) return;
        if (_statusMinimum == 0) (_statusMinimum, _statusMaximum) = (column.MinWidth, column.MaxWidth);
        _statusContentWidth = _statusMinimum;
        if (column.Width.IsAuto)
        {
            TextBlock label = new() { FontSize = ThreadsDataGrid.FontSize, FontFamily = ThreadsDataGrid.FontFamily };
            foreach (string status in VisibleThreads.Select(row => row.Status).Distinct(StringComparer.Ordinal)
                .Prepend(column.Header?.ToString() ?? string.Empty))
            {
                label.Text = status;
                label.Measure(Size.Infinity);
                // Cell padding, dot and icon/text gap.
                _statusContentWidth = Math.Max(_statusContentWidth, Math.Ceiling(label.DesiredSize.Width) + 40);
                if (_statusContentWidth >= _statusMaximum) break;
            }
        }
        FitThreadCounters(ThreadsDataGrid.Bounds.Width);
    }

    // The transfer column supplies the status only when the dedicated column is hidden.
    private void InitializeStatusColumnRedundancy()
    {
        DataGridColumn? status = ThreadsDataGrid.Columns.FirstOrDefault(column => column.SortMemberPath == nameof(ThreadRow.Status));
        if (status == null) return;
        void Sync()
        {
            _statusColumnVisible = status.IsVisible;
            foreach (ThreadRow row in _threadRows.Values) row.StatusColumnVisible = _statusColumnVisible;
        }
        status.PropertyChanged += (_, e) => { if (e.Property == DataGridColumn.IsVisibleProperty) Sync(); };
        Sync();
    }

    private object? GetWorkspaceSelection()
    {
        if (_sessionRowsApplying || IsDownloadsWatcherTab) return null;
        if (DownloadsTabs.SelectedIndex == 1)
        {
            BoardRow? board = LeadBoard;
            return board != null && BoardsList.Contains(board) ? board : null;
        }
        ThreadRow? thread = LeadThread;
        return thread != null && UrlList.Contains(thread) ? thread : null;
    }

    private void RefreshWorkspaceInspector()
    {
        if (!_workspaceInitialized || _galleryCoversWorkspace) return;
        if (IsDownloadsWatcherTab)
        {
            PresentDownloadsHeaderLinks(null);
            RefreshInspectorThreadFavorite(null);
            RefreshInspectorThreadInfo(null);
            RefreshInspectorInfoNotice(null, []);
            InspectorInfoActions.IsVisible = false;
            SetWatcherInspectorMode(true);
            InspectorInfoBody.IsVisible = InspectorMediaBody.IsVisible = InspectorPostBody.IsVisible =
                InspectorPreviewSlot.IsVisible = _inspectorPostsWanted = false;
            ApplyInspectorSplit();
            ClearInspectorPreviews();
            BindInspectorCopyValues(null, null, null);
            RenderDownloadsWatcherInspector();
            return;
        }
        InspectorHeading.IsVisible = true;
        SetWatcherInspectorMode(false);
        DownloadsWatcherInspector.IsVisible = DownloadsWatcherResultsBody.IsVisible = false;
        if (_sessionRowsApplying) return;
        RefreshDownloadsDetailsNavigation();
        if (_selectedPage != WorkspacePage.Downloads)
        {
            PresentDownloadsHeaderLinks(null);
            RefreshInspectorThreadFavorite(null);
            ShowInspectorProblems([]);
            ClearInspectorPreviews();
            return;
        }

        object? selected = GetWorkspaceSelection();
        ThreadRow[] threads = selected is ThreadRow ? SelectedThreads() : [];
        BoardRow[] boards = selected is BoardRow ? SelectedBoards() : [];
        int count = threads.Length + boards.Length;
        bool single = count == 1;
        ThreadRow? problemThread = single ? selected as ThreadRow : null;
        InspectorProblem[] problems = single && DownloadsDetailsVisible ? selected switch
        {
            ThreadRow problemRow => ThreadInspectorProblems(problemRow),
            BoardRow { ErrorDetails.Length: > 0 } board => [new(Texts.T("command.watch.check"), board.ErrorDetails, Source: board.Url)],
            _ => []
        } : [];
        ShowInspectorProblems(problems, problemThread?.ActionGuidance, problemThread?.CanRetryMedia == true);
        if (!DownloadsDetailsVisible)
        {
            PresentDownloadsHeaderLinks(null);
            RefreshInspectorThreadFavorite(null);
            RefreshInspectorThreadInfo(null);
            RefreshInspectorInfoNotice(null, []);
            RefreshInspectorPreviews(selected, single);
            return;
        }

        if (InspectorEmptyState.IsVisible != (selected == null) && _workspaceInspectorWidth == null && UseWideDownloadsInspector)
            QueueWorkspaceLayout();
        InspectorEmptyState.IsVisible = selected == null;
        if (selected == null) LocalizeInspectorEmptyState();
        InspectorSelection.IsVisible = selected != null;
        RefreshInspectorThreadFavorite(problemThread is { IsHistorical: false } ? problemThread.Snapshot.Id : null);
        RefreshInspectorPreviews(selected, single);
        // Keep the loaded facts for the same selection when switching tabs or opening its original post.
        bool keepThreadFacts = single && selected is ThreadRow origin && _inspectorThreadInfoKey is { } info
            && origin.WatchId == info.Thread.Watch && origin.Snapshot.Id == info.Thread.Thread;
        bool keepOpeningPostInfo = keepThreadFacts && _largeReaderOpen && ReferenceEquals(_readerOriginFocus, InspectorInfoOpenPost);
        if (!keepOpeningPostInfo && single && InspectorInfoBody.IsVisible && selected is ThreadRow infoThread)
            RefreshInspectorThreadInfo(infoThread);
        else if (!keepThreadFacts)
            RefreshInspectorThreadInfo(null);
        if (single && selected is BoardRow infoBoard) RefreshInspectorBoardInfo(infoBoard);
        if (selected == null)
        {
            PresentDownloadsHeaderLinks(null);
            SetInspectorText(InspectorSource, null);
            SetInspectorTip(InspectorSource, null);
            InspectorThreadStatus.Present(null, null);
            InspectorMediaSection.IsVisible = false;
            InspectorActionRow.IsVisible = false;
            BindInspectorCopyValues(null, null, null);
            InspectorSourceDetails.IsVisible = false;
            RefreshInspectorInfoNotice(null, []);
            UpdateInspectorInfoSectionsLayout();
            RefreshInspectorOptions([], 0, false);
            return;
        }

        InspectorActionRow.IsVisible = true;
        bool isThread = selected is ThreadRow;
        RefreshInspectorLocalActions(single ? selected as ThreadRow : null);
        InspectorMediaSection.IsVisible = isThread || problems.Length > 0;
        InspectorProgressBar.IsVisible = isThread;
        if (!isThread)
        {
            _inspectorStatsParts = [];
            _inspectorStatsShort = null;
            _inspectorStatsDetails = null;
        }
        InspectorBrowserAction.IsEnabled = InspectorOpenBrowserButton.IsEnabled = _restoreCompleted && !WorkspaceCommandBusy;

        string title, source, sourceDetail, url, directory;
        if (selected is ThreadRow thread)
        {
            title = DownloadThreadTitle(thread.Snapshot);
            source = thread.BoardLabel + " · #" + thread.ThreadId;
            sourceDetail = thread.HostName + " · " + thread.BoardName + " · #" + thread.ThreadId;
            (url, directory) = (thread.Url, thread.DownloadDirectory);
            RefreshInspectorProgress(threads);
        }
        else
        {
            BoardRow board = (BoardRow)selected;
            (title, source, url, directory) = (board.NiceName, board.HostName, board.Url, board.DownloadDirectory);
            sourceDetail = source;
        }
        InspectorFolderAction.IsEnabled = InspectorOpenFolderButton.IsEnabled =
            _restoreCompleted && !WorkspaceCommandBusy && !string.IsNullOrWhiteSpace(directory);
        ApplyInspectorOpenFolder(single, directory);

        if (!single)
        {
            title = Texts.Count(isThread ? "detail.threadSelection" : "detail.boardSelection", count);
            source = sourceDetail = string.Empty;
        }
        PresentDownloadsHeaderLinks(single ? selected as ThreadRow : null, title);
        if (InspectorTitle.IsVisible) SetInspectorTip(InspectorTitle, sourceDetail.Length == 0 ? title : title + Environment.NewLine + sourceDetail);
        SetInspectorText(InspectorSource, InspectorSource.IsVisible ? source : null);
        SetInspectorTip(InspectorSource, !InspectorSource.IsVisible || sourceDetail.Length == 0 ? null : sourceDetail);
        ToolTip.SetTip(InspectorOriginLinks, InspectorOriginLinks.IsVisible ? sourceDetail : null);
        PresentInspectorThreadStatus(selected, single);
        ArrangeInspectorHeader();
        BindInspectorCopyValues(single ? selected : null, single ? url : null, single ? directory : null);
        WorkViewGate.Apply(InspectorSourceDetails, ConfiguredWorkView, single && (InspectorUrlRow.IsVisible || InspectorDirectoryRow.IsVisible));

        string? infoContext = problemThread == null ? null : InspectorThreadInfoContext(problemThread);
        SetInspectorText(InspectorContext, infoContext);
        InspectorContext.IsVisible = !string.IsNullOrWhiteSpace(infoContext);
        UpdateInspectorInfoSectionsLayout();
        RefreshInspectorOptions(threads, boards.Length, problems.Length > 0 && problemThread?.CanRetryMedia == true);

        bool canCheck = isThread
            ? threads.Any(row => _session.CanRequestCheck(new(DiagnosticTargetKind.Thread, row.WatchId)))
            : boards.Any(row => _session.CanRequestCheck(new(DiagnosticTargetKind.Board, row.WatchId)));
        InspectorCheckButton.IsEnabled = _restoreCompleted && !WorkspaceCommandBusy && canCheck;
        _inspectorCheckIsThread = isThread;
        ApplyInspectorCheck(canCheck);
        RefreshInspectorInfoNotice(single ? selected : null, problems);
    }

    private void RefreshInspectorProgress(ThreadRow[] threads)
    {
        long saved = threads.Sum(row => (long)row.CompletedMedia);
        long selected = threads.Sum(row => (long)row.SelectedMedia);
        long queued = threads.Sum(row => (long)row.Queued);
        long active = threads.Sum(row => (long)row.Active);
        long excluded = threads.Sum(row => (long)row.ExcludedMedia);
        long known = threads.Sum(row => (long)row.KnownMedia);
        string savedText = FormatInspectorCount(saved), selectedText = FormatInspectorCount(selected);
        string stats = Texts.T("detail.statistics", savedText, selectedText, FormatInspectorCount(Math.Max(0, selected - saved)),
            FormatInspectorCount(queued), FormatInspectorCount(active));
        string availability = excluded > 0 ? Texts.T("detail.knownMedia", FormatInspectorCount(known), FormatInspectorCount(excluded))
            : Texts.T("detail.knownOnly", FormatInspectorCount(known));
        SetInspectorText(InspectorProgress, stats);
        _inspectorStatsParts = stats.Split(" · ", StringSplitOptions.RemoveEmptyEntries);
        _inspectorStatsShort = savedText + "/" + selectedText;
        _inspectorStatsDetails = availability;
        InspectorProgressBar.Value = selected == 0 ? 0 : Math.Min(100, 100d * saved / selected);
        if (AutomationProperties.GetName(InspectorProgressBar) != stats) AutomationProperties.SetName(InspectorProgressBar, stats);
        SetInspectorTip(InspectorProgressBar, availability + Environment.NewLine + Texts.T("detail.knownHint"));
        SetInspectorTip(InspectorProgress, stats + Environment.NewLine + availability);
    }

    private static void SetInspectorText(TextBlock control, string? text)
    {
        if (control.Text != text) control.Text = text;
    }

    private static void SetInspectorTip(Control control, string? tip)
    {
        if (!Equals(ToolTip.GetTip(control), tip)) ToolTip.SetTip(control, tip);
    }

    private void OnWorkspaceThemeVariantChanged(object? sender, EventArgs e) => UpdateWorkspaceLayout();

    private DeferredLayoutUpdate? _workspaceLayoutUpdate;
    private bool _workspaceWindowResized;

    private void QueueWorkspaceLayout() => (_workspaceLayoutUpdate ??= new(() =>
    {
        if (_isClosing) return;
        if (_workspaceWindowResized)
        {
            _workspaceWindowResized = false;
            ApplyWorkspaceWindowResize();
        }
        UpdateWorkspaceLayout();
    })).Request();

    private void UpdateWorkspaceLayout()
    {
        if (!_workspaceInitialized || _updatingWorkspaceLayout) return;
        _updatingWorkspaceLayout = true;
        try
        {
            Grid content = WorkspaceContentGrid;
            Border inspector = WorkspaceInspector;
            GridSplitter splitter = WorkspaceInspectorSplitter;
            bool narrow = Bounds.Width > 0 && Bounds.Width < ThreadPreviewRules.NarrowWidth;
            bool shortWindow = Bounds.Height > 0 && Bounds.Height < 760;
            WorkView view = ConfiguredWorkView;
            bool barebones = WorkViewDensity.Compact(view);
            bool reducedChrome = barebones || shortWindow;
            bool retainedErrorLayout = shortWindow && ShellActionErrorBanner.IsVisible;
            ResolvedDesignTokens tokens = DesignTokenRuntime.Current(ActualThemeVariant);
            LayoutTokens density = tokens.Layout;
            Grid feedbackLayout = ShellFeedbackLayout;
            ScrollViewer shellError = ShellActionErrorScroll;
            MinLineWrapPanel feedbackActions = ShellFeedbackActions;
            bool hasFeedbackActions = feedbackActions.IsVisible;
            // The action sits beside the message at every height (UX round 3); only a very narrow window stacks it below.
            bool feedbackBeside = ShellFeedbackPlacement.ActionBeside(Bounds.Width);
            Grid.SetColumnSpan(shellError, feedbackBeside && hasFeedbackActions ? 1 : 2);
            Grid.SetColumn(feedbackActions, feedbackBeside ? 1 : 0);
            Grid.SetRow(feedbackActions, feedbackBeside ? 0 : 1);
            Grid.SetColumnSpan(feedbackActions, feedbackBeside ? 1 : 2);
            feedbackActions.VerticalAlignment = feedbackBeside ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Stretch;
            feedbackLayout.RowSpacing = !hasFeedbackActions || feedbackBeside ? 0 : 4;
            feedbackLayout.ColumnSpacing = hasFeedbackActions && feedbackBeside ? 8 : 0;
            shellError.MaxHeight = retainedErrorLayout ? 32 : 64;
            ShellActionErrorBanner.Padding = retainedErrorLayout ? new Thickness(8, 4) : new Thickness(12);
            UpdatePageNavigation();
            // All pages and the mode selector remain reachable in compact windows.
            WorkspaceNavigationButtons.IsVisible = true;
            // Keep the shared footer's height and padding from XAML in every view.
            Grid body = WorkspaceBody;
            double sideInset = retainedErrorLayout && barebones ? density.SpaceControlGap : density.SpacePageInset;
            body.Margin = retainedErrorLayout ? new Thickness(sideInset, density.SpacePageInset, sideInset, density.SpaceControlGap)
                : density.PageInset;
            UpdateDownloadsIntakeLayout();
            ArrangeDownloadsTabsHeader();
            double headerHeight = density.TableHeaderHeight(tokens.Typography);
            double feedbackListMinimum = retainedErrorLayout ? Math.Max(40, DownloadsListHeader.Bounds.Height) + headerHeight + ThreadsDataGrid.RowHeight + 2 : 0;
            _workspaceNarrowLayout = narrow;
            bool watchTab = IsDownloadsWatcherTab;
            bool open = watchTab ? _downloadsWatcherDetailsOpen : ShouldOpenDownloadsInspector;
            ThreadPreviewPlacement placement = _config.ThreadPreviewPlacement;
            ThreadPreviewSlot slot = ThreadPreviewRules.Resolve(placement, Bounds.Width, open, _downloadsAutoOnSide);
            bool top = slot == ThreadPreviewSlot.Top;
            bool bottom = slot is ThreadPreviewSlot.Bottom or ThreadPreviewSlot.Top;
            bool left = slot == ThreadPreviewSlot.Left;
            bool visible = slot != ThreadPreviewSlot.None;
            if (placement == ThreadPreviewPlacement.Auto && visible)
            {
                if (PanelDockAvailability.Allows(PanelDragEdge.Right) && PanelDockAvailability.Allows(PanelDragEdge.Bottom)
                    && !_downloadsDetailsOnLeft && bottom != _downloadsDetailsAtBottom && (DownloadsStageOpen || DownloadsSplitInUse)
                    && !DownloadsActivePreviewFits(bottom) && DownloadsActivePreviewFits(_downloadsDetailsAtBottom))
                    bottom = _downloadsDetailsAtBottom;
                if (Bounds.Width > 0) _downloadsAutoOnSide = !bottom;
            }
            else if (placement != ThreadPreviewPlacement.Auto) _downloadsAutoOnSide = null;
            bool overlay = visible && !bottom && narrow && placement is ThreadPreviewPlacement.Right or ThreadPreviewPlacement.Left;
            if (visible && inspector.IsVisible && !bottom && !_downloadsDetailsAtBottom && overlay != _workspaceInspectorOverlayStyle)
                BeginDownloadsDockMove();
            ApplyDownloadsDetailsPlacement(bottom, top, left, visible, headerHeight, feedbackListMinimum);
            if (inspector.IsVisible != visible)
            {
                inspector.IsVisible = visible;
                if (visible)
                {
                    UpdateInspectorPreviewVisibility();
                    MeowChan.Desktop.Motion.CompositionMotion.RevealDock(inspector, top ? MeowChan.Desktop.Motion.DockEdge.Top
                        : bottom ? MeowChan.Desktop.Motion.DockEdge.Bottom : left ? MeowChan.Desktop.Motion.DockEdge.Left : MeowChan.Desktop.Motion.DockEdge.Right);
                }
                else
                {
                    _downloadsDockDrag?.Cancel();
                    MeowChan.Desktop.Motion.CompositionMotion.ResetDock(inspector);
                }
            }
            bool docked = visible && !bottom && !overlay;
            if (_workspaceInspectorOverlayStyle != overlay)
            {
                _workspaceInspectorOverlayStyle = overlay;
                if (overlay)
                {
                    DownloadsInspectorSurface[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Overlay");
                    DownloadsInspectorSurface[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.CardEdge");
                    DownloadsInspectorSurface[!Border.BoxShadowProperty] = new DynamicResourceExtension("Workspace.Shadow.Overlay");
                    DownloadsInspectorSurface.BorderThickness = new Thickness(1);
                }
                else
                {
                    DownloadsInspectorSurface.ClearValue(Border.BackgroundProperty);
                    DownloadsInspectorSurface.ClearValue(Border.BorderBrushProperty);
                    DownloadsInspectorSurface.ClearValue(Border.BoxShadowProperty);
                    DownloadsInspectorSurface.ClearValue(Border.BorderThicknessProperty);
                }
            }
            splitter.IsVisible = docked;
            bool dockedLeft = docked && left;
            int listColumnIndex = dockedLeft ? 2 : 0;
            int inspectorColumnIndex = dockedLeft ? 0 : 2;
            Grid.SetColumn(DownloadsListColumn, listColumnIndex);
            Grid.SetColumn(inspector, bottom || overlay ? 0 : inspectorColumnIndex);
            Grid.SetColumnSpan(inspector, bottom || overlay ? 3 : 1);
            inspector.Classes.Set(ToastHost.RightPaneClass, visible && !bottom && !left);
            inspector.Classes.Set(ToastHost.BottomBarClass, visible && bottom && !top);
            inspector.Classes.Set(ToastHost.TopBarClass, visible && top);
            inspector.HorizontalAlignment = !overlay ? HorizontalAlignment.Stretch
                : left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            double keepWidth = _keepDownloadsDockContent ? DownloadsActivePreviewMinimumWidth(bottom: false) : 0;
            inspector.Width = overlay ? Math.Clamp(Bounds.Width - body.Margin.Left - body.Margin.Right, 0,
                Math.Max(Config.DownloadsInspectorDockWidthDefault, keepWidth)) : double.NaN;
            if (!overlay && !top) inspector.Margin = default;
            ArrangeDownloadsIntake(bottom, overlay, watchTab, density.SpaceControlGap,
                retainedErrorLayout ? density.Inset(4) : density.SpaceControlGap);
            ArrangeDownloadsInspectorInset();
            ColumnDefinition listColumn = content.ColumnDefinitions[listColumnIndex];
            listColumn.MinWidth = 0;
            listColumn.MaxWidth = double.PositiveInfinity;
            listColumn.Width = GridLength.Star;
            content.ColumnDefinitions[1].Width = new GridLength(docked ? splitter.Width : 0);
            ColumnDefinition inspectorColumn = content.ColumnDefinitions[inspectorColumnIndex];
            inspectorColumn.MinWidth = docked ? Config.DownloadsInspectorDockWidthMinimum : 0;
            inspectorColumn.MaxWidth = docked ? ThreadPreviewRules.MaximumDockWidth(content.Bounds.Width) : double.PositiveInfinity;
            // The empty inspector has no stage to fill. Keep the table's counters in
            // view until a selection needs the full preview width. Respect a dragged width.
            double preferredWidth = ThreadPreviewRules.DefaultDockWidth(Bounds.Width);
            if (docked && !watchTab && UseWideDownloadsInspector && InspectorEmptyState.IsVisible)
                preferredWidth = Math.Min(preferredWidth, Config.DownloadsInspectorDockWidthWide);
            inspectorColumn.Width = new GridLength(docked ? Math.Max(_workspaceInspectorWidth ?? preferredWidth, keepWidth) : 0);
            RefreshDetailsToggleIcon();
        }
        finally { _updatingWorkspaceLayout = false; }
    }

    private bool UseWideDownloadsInspector
    {
        get
        {
            ThreadPreviewSlot slot = ThreadPreviewRules.Resolve(_config.ThreadPreviewPlacement, Bounds.Width,
                detailsOpen: true, wasOnSide: _downloadsAutoOnSide);
            bool side = (slot is ThreadPreviewSlot.Left or ThreadPreviewSlot.Right)
                && WorkspaceContentGrid.Bounds.Width >= ThreadPreviewRules.HardSideWidth;
            return _wideDownloadsInspector?.UsesWideChoice(MediaSidebarPlacement.Auto, side) == true;
        }
    }

    private void ChooseDownloadsInspector(bool open)
    {
        _wideDownloadsInspector?.FinishWindowResize();
        bool wide = UseWideDownloadsInspector;
        if (!wide) _workspaceInspectorVisible = open;
        bool closed = WideSidebarRule.ClosedAfterToggle(wide, _config.DownloadsInspectorClosedWide, open);
        if (closed == _config.DownloadsInspectorClosedWide) return;
        _config.DownloadsInspectorClosedWide = closed;
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.DownloadsInspectorClosedWide = closed),
            "downloads.inspector.wide");
    }

    private bool ShouldOpenDownloadsInspector => WideSidebarRule.IsOpen(UseWideDownloadsInspector,
            _config.DownloadsInspectorClosedWide, _workspaceInspectorVisible)
        && ((DownloadsTabs.SelectedIndex == 1 ? BoardsList.Count : UrlList.Count) > 0 || !DownloadResultsCurrent);

    private void ArrangeDownloadsIntake(bool bottom, bool overlay, bool watchTab, double inset, double gap)
    {
        DownloadsIntakeSection.Classes.Set("joined-list", !bottom);
        DownloadsIntakeSection.Padding = bottom ? default : new Thickness(inset, 0, inset, 0);
        DownloadsIntakeSection.Margin = new Thickness(0, 0, 0, gap);
        if (!overlay) return;

        // The narrow side overlay begins below the existing intake field, including its inline notices.
        double top = DownloadsIntakeSection.Bounds.Height + DownloadsIntakeSection.Margin.Bottom;
        if (watchTab) top += DownloadsListHeader.Bounds.Height;
        WorkspaceInspector.Margin = new Thickness(0, top, 0, 0);
    }

    internal static double NextInspectorDockWidth(double current, double contentWidth)
    {
        double maximum = ThreadPreviewRules.MaximumDockWidth(contentWidth);
        double wide = Math.Min(Config.DownloadsInspectorDockWidthWide, maximum);
        double reading = Math.Min(Config.DownloadsInspectorDockWidthReading, maximum);
        if (reading > wide && Math.Abs(current - wide) < 0.5) return reading;
        if (Math.Abs(current - reading) < 0.5 || Math.Abs(current - Config.DownloadsInspectorDockWidthReading) < 0.5) return Math.Min(Config.DownloadsInspectorDockWidthDefault, maximum);
        return wide;
    }

    private void OnInspectorSplitterDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_config.DownloadsLayoutLocked || !WorkspaceInspectorSplitter.IsEffectivelyVisible) return;
        e.Handled = true;
        WorkspaceContentGrid.ColumnDefinitions[Grid.GetColumn(WorkspaceInspector)].Width = new GridLength(NextInspectorDockWidth(_workspaceInspectorWidth ?? ThreadPreviewRules.DefaultDockWidth(Bounds.Width),
            WorkspaceContentGrid.Bounds.Width));
    }

    private void OpenWorkspaceDetails()
    {
        if (!_workspaceInitialized || GetWorkspaceSelection() == null) return;
        ChooseDownloadsInspector(open: true);
        UpdateWorkspaceLayout();
        RefreshWorkspace();
        FocusFailedCheckOnDetailsOpen();
        RequestInspectorPostFocus();
    }

    private void FocusFailedCheckOnDetailsOpen()
    {
        if (ActiveInspectorTab == InspectorDetailTab.Posts && InspectorProblemsTab.IsVisible
            && SingleSelectedThread() is { Snapshot: { LastCheckFailure: not null } } thread
            && NothingCaptured(thread))
            InspectorPreviewTabs.SelectedItem = InspectorProblemsTab;
    }

    private void OnDetailsToggleClick(object? sender, RoutedEventArgs e)
    {
        bool closingFromInspector = ReferenceEquals(sender, InspectorCloseButton);
        ToggleWorkspaceDetails();
        if (closingFromInspector && !IsDownloadsWatcherTab && DetailsToggleButton.IsEffectivelyVisible) DetailsToggleButton.Focus();
    }

    private void ToggleWorkspaceDetails() => ToggleDownloadsDetails(focusContent: true);

    private void ToggleDownloadsDetails(bool focusContent)
    {
        bool closing = DownloadsDetailsVisible;
        if (IsDownloadsWatcherTab)
        {
            if (!closing) ShowDownloadsWatcherDetails();
            else
            {
                CancelDownloadsWatcherRemoval();
                _downloadsWatcherDetailsMenu?.Close();
                _downloadsWatcherDetailsOpen = false;
                ResetDownloadsWatcherFindingsVisit();
                UpdateWorkspaceLayout();
                FocusDownloadsWatcherList();
            }
            return;
        }
        if (closing && WorkspaceInspector.IsKeyboardFocusWithin)
            DownloadList(DownloadsTabs.SelectedIndex == 1).Focus();
        ChooseDownloadsInspector(open: !closing);
        UpdateWorkspaceLayout();
        RefreshWorkspace();
        if (!closing && focusContent)
        {
            FocusFailedCheckOnDetailsOpen();
            RequestInspectorPostFocus();
        }
    }

    private void OnWorkspaceTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_workspaceInitialized || !ReferenceEquals(e.Source, DownloadsTabs)) return;
        ClearCopyListUrlsStatus();
        _downloadsView.Hide();
        RefreshDownloadSearchPresentation();
        UpdateWorkspaceLayout();
        RefreshWorkspaceInspector();
        RefreshWorkspace();
    }
    private void OnDownloadsNavigationClick(object? sender, RoutedEventArgs e) => GoToDownloads();

    // The footer button and the empty states of Archive and Media share this destination.
    private void GoToDownloads()
    {
        if (!NavigateWorkspace(WorkspacePage.Downloads)) return;
        if (IsDownloadsWatcherTab) FocusDownloadsWatcherList();
        else UrlInput.Focus();
    }
    private void OnSettingsNavigationClick(object? sender, RoutedEventArgs e) => OnSettingsMenuItemClick(sender, e);

}

// Owns the Barebones restore geometry, not inspector/view state. The enabled startup case retains
// the historical default restore size without resizing at startup. Disabled shrinking owns no restore.
internal sealed class BarebonesWindowGeometry
{
    private (double Width, double Height, WindowState State)? _captured;

    internal void DiscardIfDisabled(bool enabled)
    {
        if (!enabled) _captured = null;
    }

    // Width/Height follow the native client, so outside Normal they hold the maximized or fullscreen size.
    // The window's last normal client is then the size to restore underneath that state.
    internal bool Capture(bool enabled, bool hasPreviousMode, double width, double height, WindowState state, Size? lastNormal = null)
    {
        if (!enabled) { _captured = null; return false; }
        if (!hasPreviousMode)
        {
            _captured = (1380, 850, WindowState.Normal);
            return false; // persisted startup geometry is not resized
        }
        if (state != WindowState.Normal && lastNormal is { Width: > 0, Height: > 0 } normal
            && double.IsFinite(normal.Width) && double.IsFinite(normal.Height))
            (width, height) = (normal.Width, normal.Height);
        _captured = (double.IsFinite(width) ? width : 1380, double.IsFinite(height) ? height : 850, state);
        return true;
    }

    internal (double Width, double Height, WindowState State)? TakeRestore(bool enabled)
    {
        var captured = _captured;
        _captured = null;
        return enabled ? captured : null;
    }
}
