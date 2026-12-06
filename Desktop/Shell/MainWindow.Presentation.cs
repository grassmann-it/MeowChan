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
using MeowChan.Desktop.Localization;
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
    private bool _normalWorkspaceInspectorVisible;
    private bool _workspaceNarrowInspectorVisible;
    private bool _normalWorkspaceNarrowInspectorVisible;
    private bool _workspaceNarrowLayout;
    private bool _workspaceInspectorOverlayStyle;
    private CoalescedUiUpdate? _workspaceRefresh;
    private string? _appliedWorkspaceMode;
    private double _workspaceInspectorWidth;
    private readonly BarebonesWindowGeometry _barebonesGeometry = new();

    private void InitializeWorkspace()
    {
        if (_workspaceInitialized) return;
        _workspaceInspectorWidth = _config.DownloadsInspectorDockWidth;
        _workspaceInitialized = true;
        _workspaceRefresh = new CoalescedUiUpdate(RefreshWorkspace);
        InitializeDownloadsDock();
        UrlList.CollectionChanged += OnWorkspaceCollectionChanged;
        BoardsList.CollectionChanged += OnWorkspaceCollectionChanged;
        Texts.Changed += OnWorkspaceLanguageChanged;
        SizeChanged += OnWorkspaceSizeChanged;
        WorkspaceBody.SizeChanged += OnWorkspaceBodySizeChanged;
        WorkspaceContentGrid.SizeChanged += OnWorkspaceContentSizeChanged;
        ThemeRuntime.FollowApplied(this, UpdateWorkspaceLayout);
        ActualThemeVariantChanged += OnWorkspaceThemeVariantChanged;
        DownloadsListHeader.SizeChanged += OnDownloadsWatcherHeaderSizeChanged;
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
        WorkspaceInspector.SizeChanged += OnInspectorSizeChanged;
        ApplyWorkspacePreferences();
        InitializeWindowPreferences();
        InstallMacMenu();
        StartSpeedSampling();
    }

    private void DisposeWorkspace()
    {
        // Pages install this before InitializeWorkspace: also release it on partial construction and before fallible cleanup.
        StopAdmissionStatusTimeout();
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
        _downloadsWatcherUpdate?.Dispose();
        _workspaceInitialized = false;
        ClearInspectorPreviews();
        WorkspaceHeader.SizeChanged -= OnWorkspaceHeaderSizeChanged;
        WorkspaceInspector.SizeChanged -= OnInspectorSizeChanged;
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
        DownloadsListHeader.SizeChanged -= OnDownloadsWatcherHeaderSizeChanged;
        ShellActionErrorBanner.PropertyChanged -= OnShellFeedbackVisibilityChanged;
        PropertyChanged -= OnWindowChromePropertyChanged;
        DisposeShellPresentation();
        DisposeWindowPreferences();
    }

    private T WorkspaceControl<T>(string name) where T : Control => this.FindControl<T>(name)
        ?? throw new InvalidOperationException("The workspace control is missing: " + name);

    private void OnWorkspaceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => _workspaceRefresh?.Request();
    // Visibility selects compact feedback immediately, including while Downloads is hidden.
    private void OnShellFeedbackVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) UpdateWorkspaceLayout();
    }
    // A persistent shell error or an expanded result report changes the page allocation without resizing the window.
    private void OnWorkspaceBodySizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateWorkspaceLayout();
        KeepSelectedDownloadVisible();
    }

    private void OnWorkspaceContentSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) UpdateWorkspaceLayout();
    }

    private void OnDownloadsWatcherHeaderSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_workspaceNarrowLayout && IsDownloadsWatcherTab)
            WorkspaceInspector.Margin = new Thickness(0, e.NewSize.Height, 0, 0);
    }

    private void KeepSelectedDownloadVisible()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _selectedPage != WorkspacePage.Downloads || DownloadsTabs.SelectedIndex != 0) return;
            if (ThreadsDataGrid.SelectedItem is { } selected) ThreadsDataGrid.ScrollIntoView(selected, null);
        }, DispatcherPriority.Background);
    }
    private void OnWorkspaceSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        RefreshWorkspaceMinimumAfterResize();
        ApplyHeaderGraphMode(); // below 1000 DIPs every graph goes and the labelled values stay; two blocks need 1280
        ApplyHeaderMonitorVisibility(); // gone below 760 DIPs (more with "Continue reading" shown) and with the setting "Off"
        if (ShellHelpOverlay.IsVisible)
            ShellHelpCard.MaxHeight = Math.Min(560, Math.Max(180, ClientSize.Height - 32));
        RememberNormalGeometry();
        QueueWindowPreferences();
        UpdateWorkspaceLayout();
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
        foreach (BoardRow row in BoardsList) row.UpdateSnapshot(new DesktopBoardEntry(row.WatchId, row.Snapshot, row.HostName, row.NiceName));
        RefreshWorkspace();
    }

    private void ApplyWorkspacePreferences()
    {
        if (!_workspaceInitialized) return;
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
                    _normalWorkspaceNarrowInspectorVisible = _workspaceNarrowInspectorVisible;
                    // Initial mode selects presentation only. Persisted geometry is
                    // already installed before the first native window is opened.
                    if (_barebonesGeometry.Capture(_config.ShrinkWindowForBarebones, _appliedWorkspaceMode != null,
                            Width, Height, WindowState, _lastNormalClient))
                    {
                        WindowState = WindowState.Normal;
                        SetWorkspaceWindowSize(850, 530);
                    }
                    _workspaceInspectorVisible = false;
                    _workspaceNarrowInspectorVisible = false;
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
                    _workspaceNarrowInspectorVisible = _normalWorkspaceNarrowInspectorVisible;
                }
                _appliedWorkspaceMode = mode;
                InspectorPreviewTabs.SelectedIndex = _config.GetLayoutProfile(mode).InspectorShowsMedia ? 1 : 0;
                if (_downloadsDockActive) DownloadsDock.SelectTab(DockPreviewTab(InspectorPreviewTabs.SelectedIndex));
                _workViews.Set(view);
                ApplyArchiveModePreferences();
            }

            WorkspaceHeading.IsVisible = WorkViewGate.Visible(WorkspaceHeading, view);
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
                            column.Width = new DataGridLength(width);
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
            threads.Classes.Set("workspace-compact-table", barebones);
            BoardsDataGrid.Classes.Set("workspace-compact-table", barebones);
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
                foreach (MenuItem item in menu.Items.OfType<MenuItem>().Where(item => item.Tag is "watch.check" or "watch.retry-media"))
                    CommandBindings.Refresh(item);
            }
            foreach (DataGridColumn column in grid.Columns)
            {
                string? key = column.SortMemberPath switch
                {
                    nameof(ThreadRow.SourceBoard) => "column.sourceBoard",
                    nameof(ThreadRow.HostName) => "column.source",
                    nameof(ThreadRow.BoardName) or nameof(BoardRow.NiceName) => "column.board",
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
            }
        }
        LocalizeDownloadsIntake();
        LocalizeDownloadsWatchers();
        RefreshWorkspaceModeDescriptions();
        RefreshWorkViewNotice();
        AutomationProperties.SetName(WorkspaceModeComboBox, Texts.T("shell.mode"));
        ToolTip.SetTip(WorkspaceModeComboBox, Texts.T("shell.mode"));
        LocalizeInspectorActions();
        RefreshArchiveBridgeHint();
        RefreshThemeAction();
        RefreshBrandNavigation();
        LocalizeDownloadsColumnsButton();
        CommandBindings.Apply(ThreadsEmptyImportButton, "watch.import-clipboard", iconWithLabel: true);
        CommandBindings.Apply(BoardsEmptyImportButton, "watch.import-clipboard", iconWithLabel: true);
        CommandBindings.Apply(DownloadSearchButton, "input.focus-download-search", iconOnly: true);
        RefreshCopyListUrlsButton();
        CommandBindings.ApplyLabeled(InspectorMediaRetryButton, "watch.retry-media", Texts.T("work.retry"));
        // Offers and notices of the shell that carried a word only: the same catalog icons as the rest of the page.
        CommandBindings.EnsureIconBeforeText(ClipboardSuggestionAccept, "plus");
        CommandBindings.EnsureIconBeforeText(ClipboardSuggestionDismiss, "x");
        CommandBindings.EnsureIconBeforeText(DownloadSearchClear, "x");
        CommandBindings.EnsureIconBeforeText(WorkViewNoticeAdvanced, "eye");
        CommandBindings.EnsureIconBeforeText(WorkViewNoticeDismiss, "check");
        LocalizeShellFeedbackAction();
        RefreshShellCommands();
        RefreshSpeedLabel();
        ShowStoreLimitWarning();
        LocalizeHeaderTagline();
        string closeDetails = Texts.T("action.hideDetails");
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

    private void RefreshWorkspace()
    {
        if (!_workspaceInitialized) return;
        RefreshWatcherVisits();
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
        RefreshMediaRetryControls();
        RefreshStorageConfirmation();
        DesktopSessionProjection priorityFrame = _appliedSessionProjection ?? _session.Projection;
        foreach (ThreadRow row in UrlList) row.ApplyUserPriority(priorityFrame.HighPriorityWatches.Contains(row.WatchId));
        string summary, fullSummary;
        if (DownloadResultsCurrent)
        {
            summary = Texts.T("downloads.statusSummary", UrlList.Count, BoardsList.Count,
                UrlList.Sum(row => (long)row.Queued), UrlList.Sum(row => (long)row.Active));
            var concurrency = priorityFrame.MediaConcurrency;
            fullSummary = summary + " · " + Texts.T("downloads.protectionDetails", concurrency.Configured, concurrency.Effective);
            if (concurrency.DeferredSlots > 0)
                summary += " · " + Texts.T("downloads.protectionShort", concurrency.Effective);
        }
        else summary = fullSummary = DownloadResultsPendingText;
        WorkspaceCounts.Text = summary;
        ToolTip.SetTip(WorkspaceCounts, fullSummary);
        AutomationProperties.SetName(WorkspaceCounts, fullSummary);
        SettingsNavigationButton.IsEnabled = SettingsMenuItem.IsEnabled;
        DownloadsNavigationButton.IsEnabled = SettingsMenuItem.IsEnabled;
        RefreshCopyListUrlsButton();
        RefreshDetailsToggleIcon();
        RefreshWorkspaceStatusText();
        RefreshWorkspaceInspector();
        UpdateDownloadsHeaderLayout();
    }

    private void RefreshWorkspaceStatusText()
    {
        ApplyFooterDisplayPreferences(); // a retried view-preference write also publishes a confirmed configuration
        string stateKey = _isClosing ? "shell.stopping" : _session.Projection.IsPauseTransitioning ? "shell.pausing" : _importing ? "shell.importing" : _session.Projection.View.State switch
        {
            DesktopSessionState.Ready => _session.Projection.IsPaused ? "shell.paused" : "shell.ready",
            DesktopSessionState.RecoveryFailed => "shell.recoveryFailed",
            DesktopSessionState.Stopping or DesktopSessionState.Stopped => "shell.stopping",
            _ => "shell.starting"
        };
        // A running storage check is background work of a ready session: it takes the state text until it ends.
        string statusText = (stateKey is "shell.ready" or "shell.paused") && StorageCheckStatus is { } checking
            ? checking : Texts.T(stateKey);
        WorkspaceStatus.Text = statusText;
        string? startupError = _session.StartupError;
        string statusTip = string.IsNullOrWhiteSpace(startupError)
            ? statusText
            : string.Equals(statusText, startupError, StringComparison.Ordinal)
                ? startupError
                : statusText + Environment.NewLine + startupError;
        ToolTip.SetTip(WorkspaceStatus, statusTip);
        AutomationProperties.SetName(WorkspaceStatus, statusTip);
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
        DetailsToggleButton.Classes.Set("compact-details", _intakeCompact && !IsDownloadsWatcherTab);
        if (_workspaceInitialized) RefreshDownloadsToolbarEmptiness(HasActiveDownloadFilter);
    }

    private bool _statusColumnVisible;

    // With the Status column shown, the compact status in the transfer column only appears when it adds something.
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
            InspectorSummaryScroll.IsVisible = InspectorFooter.IsVisible = false;
            InspectorMediaBody.IsVisible = InspectorPostBody.IsVisible = InspectorPreviewHeader.IsVisible = _inspectorPostsWanted = false;
            ApplyInspectorSplit();
            SetInspectorRepliesVisible(false);
            SizeInspectorSummary();
            ClearInspectorPreviews();
            BindInspectorCopyValues(null, null, null);
            RefreshInspectorOptions([], false);
            RenderDownloadsWatcherInspector();
            return;
        }
        InspectorHeading.IsVisible = true;
        DownloadsWatcherHeading.IsVisible = false;
        DownloadsWatcherInspector.IsVisible = false;
        if (_sessionRowsApplying) return;
        RefreshInspectorRemoveLabel();
        if (_selectedPage != WorkspacePage.Downloads)
        {
            ClearInspectorPreviews();
            return;
        }

        object? selected = GetWorkspaceSelection();
        ThreadRow[] threads = selected is ThreadRow ? SelectedThreads() : [];
        BoardRow[] boards = selected is BoardRow ? SelectedBoards() : [];
        int count = threads.Length + boards.Length;
        bool single = count == 1;
        if (!DownloadsDetailsVisible)
        {
            RefreshInspectorPreviews(selected, single);
            return;
        }

        InspectorEmptyState.IsVisible = selected == null;
        InspectorSummaryScroll.IsVisible = selected != null;
        InspectorFooter.IsVisible = selected != null;
        InspectorMoreActions.IsVisible = selected is ThreadRow;
        if (!InspectorMoreActions.IsVisible) InspectorMoreActions.Flyout?.Hide();
        RefreshInspectorPreviews(selected, single);
        if (selected == null)
        {
            RefreshDownloadsDockHeading(Texts.T("detail.title"), string.Empty);
            InspectorActionRow.IsVisible = false;
            BindInspectorCopyValues(null, null, null);
            RefreshInspectorOptions([], false);
            return;
        }

        InspectorActionRow.IsVisible = true;
        bool isThread = selected is ThreadRow;
        RefreshInspectorLocalActions(single ? selected as ThreadRow : null);
        InspectorSourceDetails.IsVisible = single && (_inspectorSourceDetailsOpen || !isThread);
        InspectorStatusChip.IsVisible = single;
        InspectorOpenFolderButton.IsVisible = single;
        InspectorOpenBrowserButton.IsVisible = single;
        InspectorOpenBrowserButton.IsEnabled = !WorkspaceCommandBusy;

        string title, source, status, error, context, url, directory;
        if (selected is ThreadRow thread)
        {
            title = string.IsNullOrWhiteSpace(thread.Title) ? "#" + thread.ThreadId : thread.Title;
            source = thread.HostName + " · " + thread.BoardName + " · #" + thread.ThreadId;
            (status, error, context, url, directory) = (thread.Status, thread.IssueDetails, thread.ContextDetails, thread.Url, thread.DownloadDirectory);
            RefreshInspectorProgress(threads);
        }
        else
        {
            BoardRow board = (BoardRow)selected;
            (title, source, status, error, context, url, directory) =
                (board.NiceName, board.HostName, board.Status, board.ErrorDetails, string.Empty, board.Url, board.DownloadDirectory);
        }
        InspectorOpenFolderButton.IsEnabled = !WorkspaceCommandBusy && !string.IsNullOrWhiteSpace(directory);
        ApplyInspectorOpenFolder(single, directory);

        if (!single)
        {
            title = Texts.Count(isThread ? "detail.threadSelection" : "detail.boardSelection", count);
            source = status = error = context = string.Empty;
        }
        if (single && _session.Projection.IsPaused) status = Texts.T("work.paused");
        string dockTitle = single && selected is ThreadRow lead && !string.IsNullOrWhiteSpace(lead.Title)
            ? title + " · #" + lead.ThreadId : title;
        RefreshDownloadsDockHeading(dockTitle, status);
        InspectorTitle.Text = title;
        ToolTip.SetTip(InspectorTitle, title);
        InspectorSource.Text = source;
        InspectorSource.IsVisible = single;
        ToolTip.SetTip(InspectorSource, source);
        InspectorStatus.Text = status;
        ToolTip.SetTip(InspectorStatusChip, string.IsNullOrWhiteSpace(context) ? status : status + Environment.NewLine + context);
        SetInspectorStatusTone(error.Length > 0, single ? selected as ThreadRow : null);
        BindInspectorCopyValues(single ? selected : null, single ? url : null, single ? directory : null);

        InspectorContext.Text = context;
        InspectorContext.IsVisible = !string.IsNullOrWhiteSpace(context);
        InspectorError.Text = error;
        InspectorError.IsVisible = !string.IsNullOrWhiteSpace(error);
        bool showRetry = single && selected is ThreadRow { CanRetryMedia: true } retryThread
            && (retryThread.NeedsIntervention || retryThread.HasExceptionHint);
        string guidance = single && selected is ThreadRow guidanceThread ? guidanceThread.ActionGuidance : string.Empty;
        bool hasGuidance = !string.IsNullOrWhiteSpace(guidance);
        bool waitingOnly = single && selected is ThreadRow { IsWaitingOnly: true };
        InspectorErrorSection.Classes.Set("workspace-status-active", waitingOnly);
        InspectorErrorSection.Classes.Set("workspace-status-warning", !waitingOnly);
        InspectorErrorSection.IsVisible = InspectorError.IsVisible || showRetry || hasGuidance;
        InspectorMediaRetryButton.IsVisible = showRetry;
        RefreshInspectorOptions(threads, showRetry);
        InspectorNextStep.IsVisible = showRetry || hasGuidance;
        bool confirmLocation = selected is ThreadRow { Snapshot.Work.UnconfirmedTargets: > 0 };
        string retryLabel = Texts.T(confirmLocation ? "work.confirmLocation" : "work.retry");
        if (showRetry && AutomationProperties.GetName(InspectorMediaRetryButton) != retryLabel)
            CommandBindings.ApplyLabeled(InspectorMediaRetryButton, "watch.retry-media", retryLabel);
        InspectorNextStep.Text = FormatInspectorNextStep(guidance, showRetry, confirmLocation, retryLabel);

        InspectorRemoveHint.Text = Texts.T(isThread ? "detail.removeHint" : "detail.boardRemoveHint");
        ToolTip.SetTip(InspectorRemoveHint, InspectorRemoveHint.Text);
        InspectorRemoveButton.IsEnabled = _restoreCompleted && !_isClosing;
        bool canCheck = isThread
            ? threads.Any(row => _session.CanRequestCheck(new(DiagnosticTargetKind.Thread, row.WatchId)))
            : boards.Any(row => _session.CanRequestCheck(new(DiagnosticTargetKind.Board, row.WatchId)));
        InspectorCheckButton.IsEnabled = _restoreCompleted && !WorkspaceCommandBusy && canCheck;
        _inspectorCheckIsThread = isThread;
        ApplyInspectorCheck(canCheck);
    }

    private void RefreshInspectorProgress(ThreadRow[] threads)
    {
        long saved = threads.Sum(row => (long)row.CompletedMedia);
        long selected = threads.Sum(row => (long)row.SelectedMedia);
        long queued = threads.Sum(row => (long)row.Queued);
        long active = threads.Sum(row => (long)row.Active);
        long excluded = threads.Sum(row => (long)row.ExcludedMedia);
        long known = threads.Sum(row => (long)row.KnownMedia);
        string stats = Texts.T("detail.statistics", saved, selected, Math.Max(0, selected - saved), queued, active);
        string availability = excluded > 0 ? Texts.T("detail.knownMedia", known, excluded) : Texts.T("detail.knownOnly", known);
        InspectorProgress.Text = stats;
        InspectorProgressBar.Value = selected == 0 ? 0 : Math.Min(100, 100d * saved / selected);
        AutomationProperties.SetName(InspectorProgressBar, stats);
        ToolTip.SetTip(InspectorProgressBar, availability + Environment.NewLine + Texts.T("detail.knownHint"));
        ToolTip.SetTip(InspectorProgress, stats + Environment.NewLine + availability);
    }

    internal enum InspectorStatusTone { Neutral, Accent, Success, Warning, Error }

    internal static InspectorStatusTone ResolveInspectorStatusTone(bool paused, bool hasError, ThreadRow? thread)
    {
        if (paused) return InspectorStatusTone.Neutral;
        if (thread == null) return hasError ? InspectorStatusTone.Error : InspectorStatusTone.Neutral;
        if (thread.HasBlockingError) return InspectorStatusTone.Error;
        if (thread.WorkSeverity is WorkStatusSeverity.Error or WorkStatusSeverity.Attention
            || thread.NeedsIntervention || thread.Activity == ThreadActivity.SourceUnavailable)
            return InspectorStatusTone.Warning;
        if (thread.IsWaitingOnly) return InspectorStatusTone.Accent;
        if (thread.Snapshot.Work?.Intent == MeowChan.Persistence.WorkIntent.Completed
            || thread.Activity == ThreadActivity.Finished)
            return InspectorStatusTone.Success;
        if (thread.Activity != ThreadActivity.Stopped
            && thread.Snapshot.Work?.Intent != MeowChan.Persistence.WorkIntent.Suppressed)
            return InspectorStatusTone.Accent;
        return InspectorStatusTone.Neutral;
    }

    internal static string FormatInspectorNextStep(string guidance, bool showRetry, bool confirmLocation, string retryLabel)
    {
        string retryCommand = showRetry
            ? WorkNextStep.Text(confirmLocation ? retryLabel : CommandCatalog.Label("watch.retry-media"),
                CommandCatalog.ShortcutDisplay("watch.retry-media"))
            : string.Empty;
        if (!string.IsNullOrWhiteSpace(guidance) && !string.IsNullOrEmpty(retryCommand))
            return guidance + Environment.NewLine + retryCommand;
        return !string.IsNullOrWhiteSpace(guidance) ? guidance : retryCommand;
    }

    private void SetInspectorStatusTone(bool error, ThreadRow? thread)
    {
        InspectorStatusTone tone = ResolveInspectorStatusTone(_session.Projection.IsPaused || _isClosing, error, thread);
        foreach (Border chip in new[] { InspectorStatusChip, DownloadsDockStatusChip })
        {
            chip.Classes.Set("workspace-status-error", tone == InspectorStatusTone.Error);
            chip.Classes.Set("workspace-status-warning", tone == InspectorStatusTone.Warning);
            chip.Classes.Set("workspace-status-success", tone == InspectorStatusTone.Success);
            chip.Classes.Set("workspace-status-accent", tone == InspectorStatusTone.Accent);
        }
    }

    private void OnWorkspaceThemeVariantChanged(object? sender, EventArgs e) => UpdateWorkspaceLayout();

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
            Button diagnostics = ShellFeedbackDiagnosticsButton;
            // The action sits beside the message at every height (UX round 3); only a very narrow window stacks it below.
            bool feedbackBeside = ShellFeedbackPlacement.ActionBeside(Bounds.Width);
            Grid.SetColumnSpan(shellError, feedbackBeside ? 1 : 2);
            Grid.SetColumn(diagnostics, feedbackBeside ? 1 : 0);
            Grid.SetRow(diagnostics, feedbackBeside ? 0 : 1);
            diagnostics.VerticalAlignment = feedbackBeside ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Stretch;
            feedbackLayout.RowSpacing = feedbackBeside ? 0 : 4;
            feedbackLayout.ColumnSpacing = feedbackBeside ? 8 : 0;
            shellError.MaxHeight = retainedErrorLayout ? 32 : 64;
            ShellActionErrorBanner.Padding = retainedErrorLayout ? new Thickness(8, 4) : new Thickness(12);
            WorkspaceHeading.IsVisible = !shortWindow && WorkViewGate.Visible(WorkspaceHeading, view);
            UpdatePageNavigation();
            // All pages and the mode selector remain reachable in compact windows.
            WorkspaceNavigationButtons.IsVisible = true;
            // Keep the shared footer's height and padding from XAML in every view.
            Grid body = WorkspaceBody;
            body.RowSpacing = retainedErrorLayout ? density.Inset(4) : density.SpaceControlGap;
            body.Margin = retainedErrorLayout
                ? new Thickness(barebones ? density.SpaceControlGap : density.SpacePageInset, density.SpaceControlGap)
                : density.PageInset;
            UpdateDownloadsIntakeLayout();
            ArrangeDownloadsTabsHeader();
            double headerHeight = density.TableHeaderHeight(tokens.Typography);
            content.MinHeight = retainedErrorLayout ? Math.Max(40, DownloadsListHeader.Bounds.Height) + headerHeight + ThreadsDataGrid.RowHeight + 2 : 0;
            ColumnDefinition inspectorColumn = content.ColumnDefinitions[2];
            _workspaceNarrowLayout = narrow;
            ThreadPreviewSlot slot = ThreadPreviewRules.Resolve(_config.ThreadPreviewPlacement, Bounds.Width,
                UseNarrowInspectorVisibility ? _workspaceNarrowInspectorVisible : _workspaceInspectorVisible, IsDownloadsWatcherTab);
            if (IsDownloadsWatcherTab)
            {
                ApplyDownloadsDockLayout(active: false);
                DownloadsDock.Suppressed = true;
            }
            else
            {
                DownloadsDock.Suppressed = false;
                ApplyDownloadsDockLayout(slot == ThreadPreviewSlot.Bottom);
            }
            bool visible = IsDownloadsWatcherTab ? _downloadsWatcherDetailsOpen : slot == ThreadPreviewSlot.Right
                || (_downloadsDockActive && !narrow && !_summaryInDownloadsDock && !DownloadsDock.Plan.IsFull && !DownloadsDock.Plan.IsOverlay);
            if (inspector.IsVisible != visible)
            {
                inspector.IsVisible = visible;
                if (visible)
                {
                    UpdateInspectorPreviewVisibility();
                    MeowChan.Desktop.Motion.CompositionMotion.RevealDock(inspector, MeowChan.Desktop.Motion.DockEdge.Right);
                }
                else
                {
                    MeowChan.Desktop.Motion.CompositionMotion.ResetDock(inspector);
                }
            }
            bool docked = visible && !narrow;
            bool overlay = visible && narrow;
            if (_workspaceInspectorOverlayStyle != overlay)
            {
                _workspaceInspectorOverlayStyle = overlay;
                if (overlay)
                {
                    inspector[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Overlay");
                    inspector[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.CardEdge");
                    inspector[!Border.BoxShadowProperty] = new DynamicResourceExtension("Workspace.Shadow.Overlay");
                    inspector.BorderThickness = new Thickness(1);
                }
                else
                {
                    inspector.ClearValue(Border.BackgroundProperty);
                    inspector.ClearValue(Border.BorderBrushProperty);
                    inspector.ClearValue(Border.BoxShadowProperty);
                    inspector.ClearValue(Border.BorderThicknessProperty);
                }
            }
            splitter.IsVisible = docked;
            // A narrow window opens details over the right side of the table. Reserving a
            // fixed lower row would consume the entire list at small window heights.
            Grid.SetColumn(inspector, narrow ? 0 : 2);
            Grid.SetColumnSpan(inspector, narrow ? 3 : 1);
            inspector.HorizontalAlignment = narrow ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            inspector.Width = narrow ? Math.Clamp(Bounds.Width - body.Margin.Left - body.Margin.Right, 0, Config.DownloadsInspectorDockWidthDefault) : double.NaN;
            // Watcher Details stays clickable in the tabs row when its inspector is open.
            inspector.Margin = narrow && IsDownloadsWatcherTab ? new Thickness(0, DownloadsListHeader.Bounds.Height, 0, 0) : default;
            content.ColumnDefinitions[1].Width = new GridLength(docked ? splitter.Width : 0);
            inspectorColumn.MinWidth = docked ? Config.DownloadsInspectorDockWidthMinimum : 0;
            inspectorColumn.MaxWidth = docked ? ThreadPreviewRules.MaximumDockWidth(content.Bounds.Width) : double.PositiveInfinity;
            inspectorColumn.Width = new GridLength(docked ? _workspaceInspectorWidth : 0);
            content.RowDefinitions[1].Height = new GridLength(0);
            RefreshDetailsToggleIcon();
        }
        finally { _updatingWorkspaceLayout = false; }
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
        if (!WorkspaceInspectorSplitter.IsEffectivelyVisible) return;
        e.Handled = true;
        WorkspaceContentGrid.ColumnDefinitions[2].Width = new GridLength(NextInspectorDockWidth(_workspaceInspectorWidth, WorkspaceContentGrid.Bounds.Width));
    }

    private void OpenWorkspaceDetails()
    {
        if (!_workspaceInitialized || GetWorkspaceSelection() == null) return;
        if (UseNarrowInspectorVisibility) _workspaceNarrowInspectorVisible = true;
        else _workspaceInspectorVisible = true;
        UpdateWorkspaceLayout();
        RefreshWorkspace();
        RequestInspectorPostFocus();
    }

    private void OnDetailsToggleClick(object? sender, RoutedEventArgs e)
    {
        bool closingFromInspector = ReferenceEquals(sender, InspectorCloseButton);
        ToggleWorkspaceDetails();
        if (closingFromInspector && !IsDownloadsWatcherTab && DetailsToggleButton.IsEffectivelyVisible) DetailsToggleButton.Focus();
    }

    private void ToggleWorkspaceDetails()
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
        if (closing && (WorkspaceInspector.IsKeyboardFocusWithin || DownloadsDock.IsFocusWithinDock))
            DownloadList(DownloadsTabs.SelectedIndex == 1).Focus();
        if (UseNarrowInspectorVisibility) _workspaceNarrowInspectorVisible = !closing;
        else _workspaceInspectorVisible = !closing;
        UpdateWorkspaceLayout();
        RefreshWorkspace();
        if (!closing) RequestInspectorPostFocus();
    }

    private void OnWorkspaceTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_workspaceInitialized || !ReferenceEquals(e.Source, DownloadsTabs)) return;
        DownloadsColumnsButton.ContextMenu?.Close();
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

    private void OnInspectorOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (GetWorkspaceSelection() is ThreadRow) OnOpenThreadDirectoryClick(sender, e);
        else if (GetWorkspaceSelection() is BoardRow) OnOpenBoardDirectoryClick(sender, e);
    }

    private void OnInspectorOpenBrowserClick(object? sender, RoutedEventArgs e)
    {
        if (GetWorkspaceSelection() is ThreadRow) OnOpenThreadInBrowserClick(sender, e);
        else if (GetWorkspaceSelection() is BoardRow) OnOpenBoardInBrowserClick(sender, e);
    }

    private void OnInspectorRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (GetWorkspaceSelection() is ThreadRow) OnRemoveThreadMenuItemClick(sender, e);
        else if (GetWorkspaceSelection() is BoardRow) OnRemoveBoardMenuItemClick(sender, e);
    }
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
