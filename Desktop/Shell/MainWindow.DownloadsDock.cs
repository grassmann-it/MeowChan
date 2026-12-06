using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

public partial class MainWindow
{
    internal const string DockDetailsTab = "details";
    internal const string DockPostsTab = "posts";
    internal const string DockMediaTab = "media";
    internal const string DockRepliesTab = "replies";

    internal BottomDockHost DownloadsDock { get; private set; } = null!;
    private readonly Grid _downloadsDockBody = new() { Name = "DownloadsDockBody" };
    private bool _downloadsDockActive;
    private bool _inspectorInDownloadsDock;
    private bool _summaryInDownloadsDock;
    private string? _syncedDownloadsDockTab;
    private double _appliedDownloadsDockHeight;
    private double? _pendingDownloadsPreviewDockHeight;

    private bool DownloadsDockBodyOpen => _downloadsDockActive && DownloadsDock.Plan.IsBodyOpen;
    private bool DownloadsDetailsVisible => WorkspaceInspector.IsVisible || _downloadsDockActive;
    private bool UseNarrowInspectorVisibility => _workspaceNarrowLayout && _config.ThreadPreviewPlacement == ThreadPreviewPlacement.Right;

    private int ActiveInspectorPreviewTab => _inspectorInDownloadsDock
        ? DownloadsDock.ActiveTabId switch { DockPostsTab => 0, DockMediaTab => 1, DockRepliesTab => 2, _ => -1 }
        : InspectorPreviewTabs.SelectedIndex;

    private static string DockPreviewTab(int index) => index switch
    {
        1 => DockMediaTab,
        2 => DockRepliesTab,
        _ => DockPostsTab
    };

    private void InitializeDownloadsDock()
    {
        InspectorLayout.Children.Remove(DownloadsDockHeader);
        DownloadsDockHeader.IsVisible = true;
        DownloadsDock = new BottomDockHost
        {
            Name = "DownloadsBottomDock",
            Limits = Config.DownloadsPreviewDockLimits,
            MinPinWidth = 0,
            KeepOverlayOnUnpin = () => true,
            FocusMainFallback = () => DownloadList(DownloadsTabs.SelectedIndex == 1).Focus(),
            OpenHeader = DownloadsDockHeader
        };
        WorkspaceBody.Children.Remove(WorkspaceContentGrid);
        DownloadsDock.MainContent = WorkspaceContentGrid;
        Grid.SetRow(WorkspaceContentGrid, 0);
        Grid.SetRow(DownloadsDock, 2);
        WorkspaceBody.Children.Add(DownloadsDock);

        DownloadsDock.SetTabs(
        [
            new BottomDockTab(DockDetailsTab, () => _downloadsDockBody, titleKey: "detail.title"),
            new BottomDockTab(DockPostsTab, () => _downloadsDockBody, titleKey: "bottomDock.tab.posts"),
            new BottomDockTab(DockMediaTab, () => _downloadsDockBody, titleKey: "bottomDock.tab.media"),
            new BottomDockTab(DockRepliesTab, () => _downloadsDockBody, titleKey: "bottomDock.tab.replies")
        ], DockPostsTab);
        _appliedDownloadsDockHeight = _config.DownloadsPreviewDockHeight;
        DownloadsDock.ApplyState(new BottomDockViewState(DockMode.Hidden, _appliedDownloadsDockHeight, DockPostsTab));
        DownloadsDock.StateChanged += OnDownloadsDockStateChanged;
        DownloadsDock.ActiveTabChanged += OnDownloadsDockTabChanged;
        DownloadsDock.PlanChanged += OnDownloadsDockPlanChanged;
    }

    private void ApplyDownloadsDockLayout(bool active)
    {
        double height = _config.DownloadsPreviewDockHeight;
        if (_pendingDownloadsPreviewDockHeight == null && _windowPreferenceSave.IsCompleted && height != _appliedDownloadsDockHeight)
        {
            _appliedDownloadsDockHeight = height;
            DownloadsDock.SetWish(DownloadsDock.Wish with { Extent = height });
        }
        if (active == _downloadsDockActive) return;
        bool hadFocus = WorkspaceInspector.IsKeyboardFocusWithin || DownloadsDock.IsFocusWithinDock;
        _downloadsDockActive = active;
        if (active)
            DownloadsDock.Open(DockPreviewTab(InspectorPreviewTabs.SelectedIndex));
        else
            DownloadsDock.Close();

        SyncDownloadsDockPreviews();
        if (hadFocus)
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosing || FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true } focused
                    && !ReferenceEquals(focused, this)) return;
                if (!FocusInspectorPreviewTabs()) DownloadList(DownloadsTabs.SelectedIndex == 1).Focus();
            }, DispatcherPriority.Loaded);
    }

    private void OnDownloadsDockPlanChanged()
    {
        SyncDownloadsDockPreviews();
        UpdateWorkspaceLayout();
    }

    private void OnDownloadsDockStateChanged(BottomDockViewState state)
    {
        if (_isClosing) return;
        if (state.Height != (_pendingDownloadsPreviewDockHeight ?? _config.DownloadsPreviewDockHeight))
        {
            _pendingDownloadsPreviewDockHeight = state.Height;
            QueueWindowPreferences();
        }

        if (_downloadsDockActive && state.Mode == DockMode.Hidden)
        {
            _workspaceInspectorVisible = false;
            UpdateWorkspaceLayout();
            RefreshWorkspaceInspector();
        }
    }

    private void OnDownloadsDockTabChanged(string tab)
    {
        if (!_downloadsDockActive) return;
        if (tab is DockPostsTab or DockMediaTab or DockRepliesTab)
        {
            int index = tab == DockPostsTab ? 0 : tab == DockMediaTab ? 1 : 2;
            if (InspectorPreviewTabs.SelectedIndex != index) InspectorPreviewTabs.SelectedIndex = index;
        }
        OnDownloadsDockPlanChanged();
    }

    private void SyncDownloadsDockPreviews()
    {
        if (!_workspaceInitialized || _isClosing) return;
        bool inDock = DownloadsDockBodyOpen;
        string? dockTab = inDock ? DownloadsDock.ActiveTabId : null;
        bool summaryInDock = dockTab == DockDetailsTab;
        if (inDock == _inspectorInDownloadsDock && dockTab == _syncedDownloadsDockTab) return;

        if (inDock != _inspectorInDownloadsDock)
        {
            SetInspectorSplitPaused(true);
            InspectorMediaSettings.Flyout?.Hide();
            InspectorMoreActions.Flyout?.Hide();
            MoveDockChild(InspectorPreviewContent, InspectorPreviewSlot, _downloadsDockBody, inDock);
            MoveDockChild(InspectorSplitToggle, InspectorPreviewHeaderGrid, DownloadsDockPreviewActions, inDock);
            MoveDockChild(InspectorMediaSettings, InspectorPreviewHeaderGrid, DownloadsDockPreviewActions, inDock);
            MoveDockChild(InspectorActionRow, InspectorActionSlot, DownloadsDockActions, inDock);
        }
        if (summaryInDock != _summaryInDownloadsDock)
        {
            MoveDockChild(InspectorSummaryScroll, InspectorLayout, _downloadsDockBody, summaryInDock);
            MoveDockChild(InspectorEmptyState, InspectorLayout, _downloadsDockBody, summaryInDock);
        }
        _inspectorInDownloadsDock = inDock;
        _summaryInDownloadsDock = summaryInDock;
        _syncedDownloadsDockTab = dockTab;
        // The large surface can be briefly detached during the move. Cancel its stale loads immediately,
        // then let the new host's layout and focus settle before requesting fresh ones.
        RefreshInspectorPreviewTab();
        _workspaceRefresh?.Request();
    }

    private static void MoveDockChild(Control child, Panel home, Panel dock, bool inDock)
    {
        (Panel from, Panel to) = inDock ? (home, dock) : (dock, home);
        from.Children.Remove(child);
        to.Children.Add(child);
    }

    private void RefreshDownloadsDockHeading(string title, string status)
    {
        DownloadsDockTitle.Text = title;
        DownloadsDockStatus.Text = status;
        DownloadsDockStatusChip.IsVisible = status.Length != 0;
        ToolTip.SetTip(DownloadsDockTitle, title);
        AutomationProperties.SetName(DownloadsDockHeader, title);
    }

    private bool TryDismissDownloadsDock(KeyEventArgs e)
    {
        if (!_downloadsDockActive) return false;
        if (DownloadsDock.IsFocusWithinDock && (InspectorMediaGrid.TryDismissKeyboardPreview(e.Source)
            || InspectorRecentList.FoldOpenPost())) return true;
        if (DownloadsDock.Plan.IsFull)
        {
            DownloadsDock.ToggleFull();
            return true;
        }
        ToggleWorkspaceDetails();
        return true;
    }
}
