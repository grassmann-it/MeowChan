using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

/// <summary>The optional Downloads bottom dock and its shared Mini-Reader content.</summary>
public partial class MainWindow
{
    internal const string DockPostsTab = "posts";
    internal const string DockMediaTab = "media";
    internal const string DockRepliesTab = "replies";

    /// <summary>
    /// The least width of the table column at which the half-size dock stays pinned. The details panel sits beside the dock, so the
    /// plan's 1000 DIP (a whole window) would send every 1280 DIP window to the overlay; 700 keeps the 1120 DIP window (a table
    /// column of about 770) pinned and leaves the narrow layout (below 1120 DIP) to the overlay, like the details panel there.
    /// </summary>
    internal const double DownloadsDockMinPinWidth = 700;

    /// <summary>The dock under the thread table. Its main area is <c>DownloadsPanel</c>.</summary>
    internal BottomDockHost DownloadsDock { get; private set; } = null!;

    private Grid? _downloadsDockBody;
    private BottomDockViewState? _pendingDownloadsDockState;
    private BottomDockViewState? _pendingArchiveDockState;
    private BottomDockViewState? _pendingMediaDockState;
    private (bool InDock, string? Tab) _syncedInspectorPreview;
    private bool _downloadsPreviewWindowVisible;

    /// <summary>The optional dock is open and can host the Mini-Reader.</summary>
    internal bool DownloadsDockShowsPreviews =>
        _downloadsPreviewWindowVisible && DownloadsDock is { HasPlan: true, IsEffectivelyVisible: true, Suppressed: false } dock && dock.Plan.IsBodyOpen;

    private void InitializeDownloadsDock()
    {
        BottomDockHost dock = DownloadsDock = new BottomDockHost { MinPinWidth = DownloadsDockMinPinWidth, HandleToggleShortcut = false };
        dock.Name = "DownloadsBottomDock";
        Grid content = WorkspaceContentGrid;
        int at = content.Children.IndexOf(DownloadsPanel);
        content.Children.RemoveAt(at);
        dock.MainContent = DownloadsPanel;
        Grid.SetColumn(dock, 0);
        Grid.SetRowSpan(dock, 2);
        content.Children.Insert(at, dock);

        dock.Limits = _config.GetBottomDockLimits();
        dock.SetTabs(
        [
            new BottomDockTab(DockPostsTab, BuildDownloadsDockBody, titleKey: "bottomDock.tab.posts"),
            new BottomDockTab(DockMediaTab, BuildDownloadsDockBody, titleKey: "bottomDock.tab.media"),
            new BottomDockTab(DockRepliesTab, BuildDownloadsDockBody, titleKey: "bottomDock.tab.replies")
        ]);
        dock.ApplyState(_config.GetBottomDockState(BottomDockViewKind.Downloads));
        // Esc inside the dock: the picture preview, then the open post (the host adds full -> half and the focus back; it never closes).
        dock.TryDismissLightbox = () => InspectorMediaGrid.TryDismissKeyboardPreview(FocusManager?.GetFocusedElement());
        dock.TryDismissOpenPost = () => InspectorRecentList.FoldOpenPost();
        dock.StateChanged += OnDownloadsDockStateChanged;
        dock.ActiveTabChanged += _ => SyncDownloadsDockPreviews();
        dock.OverlayOpening += OnDownloadsDockOverlayOpening;
        dock.PlanChanged += SyncDownloadsDockPreviews;
        ThumbnailViewport.TrackWindow(dock, visible =>
        {
            if (_downloadsPreviewWindowVisible == visible) return;
            _downloadsPreviewWindowVisible = visible;
            if (!visible) PauseInspectorPreviews();
            SyncDownloadsDockPreviews();
            if (visible) _workspaceRefresh?.Request();
        });
    }

    private Grid BuildDownloadsDockBody() => _downloadsDockBody ??= new Grid
    {
        Name = "DownloadsDockBody",
        ColumnDefinitions = new ColumnDefinitions("*,Auto")
    };

    /// <summary>After the settings were saved: the dock takes the new limits, the remembered height stays what the person chose.</summary>
    private void ApplyDownloadsDockPreferences()
    {
        if (DownloadsDock == null) return;
        DownloadsDock.Limits = _config.GetBottomDockLimits();
        _archivePage?.ApplyDockPreferences(_config.GetBottomDockLimits());
        _mediaPage?.ApplyDockPreferences(_config.GetBottomDockLimits());
    }

    /// <summary>
    /// BD-05: the Archive's dock gets the limits and the state remembered for the view (rail unless the person chose otherwise), and
    /// its changes are remembered with the window preferences like the Downloads dock's.
    /// </summary>
    private void InitializeArchiveDock(ArchivePage page)
    {
        page.ApplyDockPreferences(_config.GetBottomDockLimits(), _config.GetBottomDockState(BottomDockViewKind.Archive));
        page.DockStateChanged += state =>
        {
            _pendingArchiveDockState = state;
            QueueWindowPreferences();
        };
    }

    /// <summary>
    /// BD-06: the Media library's dock gets the limits and the state remembered for the view (rail unless the person chose otherwise),
    /// and its changes are remembered with the window preferences like the other docks'.
    /// </summary>
    private void InitializeMediaDock(MediaPage page)
    {
        page.ApplyDockPreferences(_config.GetBottomDockLimits(), _config.GetBottomDockState(BottomDockViewKind.Media));
        page.DockStateChanged += state =>
        {
            _pendingMediaDockState = state;
            QueueWindowPreferences();
        };
    }

    /// <summary>
    /// The window width and the page decide how the dock lays out: a narrow window opens it as an overlay (the details panel does the
    /// same there, and the two never open together), the watcher list has no posts or media and gets the full height.
    /// </summary>
    private void ApplyDownloadsDockLayout(bool narrow)
    {
        if (DownloadsDock == null) return;
        DownloadsDock.ForceOverlay = narrow;
        DownloadsDock.Suppressed = IsDownloadsWatcherTab;
        SyncDownloadsDockPreviews();
    }

    private void OnDownloadsDockStateChanged(BottomDockViewState state)
    {
        // A drag reports every step: the window's preference timer saves the last one.
        _pendingDownloadsDockState = state;
        QueueWindowPreferences();
        SyncDownloadsDockPreviews();
    }

    private void SyncDownloadsDockPreviews()
    {
        if (!_workspaceInitialized || _isClosing) return;
        bool inDock = DownloadsDockShowsPreviews;
        string? dockTab = inDock ? DownloadsDock.ActiveTabId : null;
        if ((inDock, dockTab) == _syncedInspectorPreview) return;

        if (inDock != _syncedInspectorPreview.InDock)
        {
            InspectorMediaSettings.Flyout?.Hide();
            Grid fromContent = inDock ? InspectorPreviewSlot : _downloadsDockBody!;
            Grid fromSettings = inDock ? InspectorPreviewHeaderGrid : _downloadsDockBody!;
            fromContent.Children.Remove(InspectorPreviewContent);
            fromSettings.Children.Remove(InspectorMediaSettings);
            Grid toContent = inDock ? BuildDownloadsDockBody() : InspectorPreviewSlot;
            Grid toSettings = inDock ? toContent : InspectorPreviewHeaderGrid;
            toContent.Children.Add(InspectorPreviewContent);
            toSettings.Children.Add(InspectorMediaSettings);
        }

        _syncedInspectorPreview = (inDock, dockTab);
        RefreshInspectorPreviewTab();
    }

    private void ToggleDownloadsBottomDock()
    {
        if (DownloadsDock.CaptureState().Mode == DockMode.Hidden) DownloadsDock.Open();
        else DownloadsDock.Close(restoreFocus: true);
    }

    // A narrow window's overlay dock closes that window's details overlay (never two overlays at once).
    private void OnDownloadsDockOverlayOpening()
    {
        if (!_workspaceNarrowLayout || !WorkspaceInspector.IsVisible || IsDownloadsWatcherTab) return;
        _workspaceNarrowInspectorVisible = false;
        UpdateWorkspaceLayout();
    }

    private BottomDockHost? ActiveBottomDock()
    {
        if (_gallery != null || _largeReaderOpen || HasVisibleShellDialog()) return null;
        BottomDockHost? dock = _selectedPage switch
        {
            WorkspacePage.Downloads => DownloadsDock,
            WorkspacePage.Archive => _archivePage?.Dock,
            WorkspacePage.Media => _mediaPage?.Dock,
            _ => null
        };
        return dock is { HasPlan: true, Suppressed: false, IsEffectivelyVisible: true } ? dock : null;
    }

    private bool TryToggleDownloadsDockFromOutside(KeyEventArgs e)
    {
        if (e.Handled || ActiveBottomDock() is not { } dock) return false;
        using EffectiveShortcutBindings.KeyContextScope? scope = ShellKeyContext(e) is { } context ? EffectiveShortcutBindings.EnterKeyContext(context) : null;
        if (CommandBindings.Matches(e, "dock.bottom.toggle"))
            dock.ToggleFocusOrCollapse();
        else if (dock.Plan.IsBodyOpen && CommandBindings.Matches(e, "dock.bottom.toggle-full"))
            dock.ToggleFull();
        else return false;
        e.Handled = true;
        return true;
    }
}
