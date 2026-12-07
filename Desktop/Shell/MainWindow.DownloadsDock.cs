using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

public partial class MainWindow
{
    private const string DockDetailsId = "details";

    internal BottomDockHost DownloadsDock { get; private set; } = null!;
    private readonly Border _downloadsDockBody = new() { Name = "DownloadsDockBody" };
    private bool _downloadsDockActive;
    private double _appliedDownloadsDockHeight;
    private double? _pendingDownloadsPreviewDockHeight;

    private bool DownloadsDockBodyOpen => _downloadsDockActive && DownloadsDock.Plan.IsBodyOpen;
    private bool DownloadsDetailsVisible => WorkspaceInspector.IsVisible || _downloadsDockActive;
    private bool UseNarrowInspectorVisibility => _workspaceNarrowLayout && _config.ThreadPreviewPlacement == ThreadPreviewPlacement.Right;

    private void InitializeDownloadsDock()
    {
        DownloadsDock = new BottomDockHost
        {
            Name = "DownloadsBottomDock",
            Limits = Config.DownloadsPreviewDockLimits,
            MinPinWidth = 0,
            KeepOverlayOnUnpin = () => true,
            HideOpenTabStrip = true,
            FocusMainFallback = () => DownloadList(DownloadsTabs.SelectedIndex == 1).Focus()
        };
        WorkspaceBody.Children.Remove(WorkspaceContentGrid);
        DownloadsDock.MainContent = WorkspaceContentGrid;
        Grid.SetRow(WorkspaceContentGrid, 0);
        Grid.SetRow(DownloadsDock, 2);
        WorkspaceBody.Children.Add(DownloadsDock);

        DownloadsDock.SetTabs([new BottomDockTab(DockDetailsId, () => _downloadsDockBody, titleKey: "detail.title",
            onActivated: _ => _workspaceRefresh?.Request(), onDeactivated: () => SetInspectorSplitPaused(true))], DockDetailsId);
        _appliedDownloadsDockHeight = _config.DownloadsPreviewDockHeight;
        DownloadsDock.ApplyState(new BottomDockViewState(DockMode.Hidden, _appliedDownloadsDockHeight, DockDetailsId));
        DownloadsDock.StateChanged += OnDownloadsDockStateChanged;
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
        bool hadFocus = InspectorLayout.IsKeyboardFocusWithin || DownloadsDock.IsFocusWithinDock;
        _downloadsDockActive = active;
        SetInspectorSplitPaused(true);
        InspectorMediaSettings.Flyout?.Hide();
        InspectorMoreActions.Flyout?.Hide();
        Border from = active ? DownloadsInspectorSurface : _downloadsDockBody;
        Border to = active ? _downloadsDockBody : DownloadsInspectorSurface;
        from.Child = null;
        to.Child = InspectorLayout;
        if (active) DownloadsDock.Open(DockDetailsId);
        else DownloadsDock.Close();

        RefreshInspectorPreviewTab();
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
        UpdateWorkspaceLayout();
        _workspaceRefresh?.Request();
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

    private bool TryDismissDownloadsDock()
    {
        if (!_downloadsDockActive) return false;
        if (DownloadsDock.Plan.IsFull)
        {
            DownloadsDock.ToggleFull();
            return true;
        }
        ToggleWorkspaceDetails();
        return true;
    }
}
