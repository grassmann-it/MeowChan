using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// BD-04: the Downloads view's bottom dock. Posts and Media moved out of the narrow details panel into a dock under the thread
/// table: the table stays the main area, the panel on the right keeps what the selected thread is (facts, actions, the opening post's
/// short form) and the dock shows what lies around it. A closed dock (rail or zu) starts no read at all.
/// </summary>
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
    private (bool Previews, string? Tab) _syncedDockPreviews;
    private bool _applyingDockState;
    private bool _downloadsDockVisible;

    /// <summary>The dock is open and laid out, so Posts or Media (whichever tab is active) may read; closed, they read nothing.</summary>
    internal bool DownloadsDockShowsPreviews =>
        _downloadsDockVisible && DownloadsDock is { HasPlan: true, IsEffectivelyVisible: true, Suppressed: false } dock && dock.Plan.IsBodyOpen;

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
        ApplyRememberedDownloadsDock();
        // Esc inside the dock: the picture preview, then the open post (the host adds full -> half and the focus back; it never closes).
        dock.TryDismissLightbox = () => FocusManager?.GetFocusedElement() is { } focused
            && (InspectorMediaGrid.TryDismissKeyboardPreview(focused) || InspectorOpeningMedia.TryDismissKeyboardPreview(focused));
        dock.TryDismissOpenPost = () => InspectorRecentList.FoldOpenPost();
        dock.StateChanged += OnDownloadsDockStateChanged;
        dock.ActiveTabChanged += _ => SyncDownloadsDockPreviews();
        dock.OverlayOpening += OnDownloadsDockOverlayOpening;
        dock.SizeChanged += (_, _) => SyncDownloadsDockPreviews();
        ThumbnailViewport.TrackWindow(dock, visible =>
        {
            _downloadsDockVisible = visible;
            SyncDownloadsDockPreviews();
        });
    }

    /// <summary>Both tabs show one body: the post list and the media grid are two faces of it, selected by the active tab.</summary>
    private Grid BuildDownloadsDockBody()
    {
        if (_downloadsDockBody != null) return _downloadsDockBody;
        Panel store = DownloadsDockStore;
        store.Children.Remove(InspectorPostBody);
        store.Children.Remove(InspectorMediaBody);
        store.Children.Remove(InspectorMediaSettings);
        Grid lists = new();
        lists.Children.Add(InspectorPostBody);
        lists.Children.Add(InspectorMediaBody);
        lists.Children.Add(BuildInspectorReplies());
        Grid body = new() { Name = "DownloadsDockBody", ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(InspectorMediaSettings, 1);
        body.Children.Add(lists);
        body.Children.Add(InspectorMediaSettings);
        return _downloadsDockBody = body;
    }

    /// <summary>
    /// The remembered state of the view (half, rail, zu or full, the chosen height, the active tab). A profile that never used the dock
    /// but chose the Media tab of the old details panel keeps that choice as its first dock tab.
    /// </summary>
    private void ApplyRememberedDownloadsDock()
    {
        BottomDockViewState state = _config.GetBottomDockState(BottomDockViewKind.Downloads);
        if (state.ActiveTabId == null && !_config.BottomDockViews.ContainsKey(BottomDockViewPreference.Key(BottomDockViewKind.Downloads))
            && _config.GetLayoutProfile(_config.WorkspaceMode).InspectorShowsMedia)
            state = state with { ActiveTabId = DockMediaTab };
        _applyingDockState = true;
        try { DownloadsDock.ApplyState(state); }
        finally { _applyingDockState = false; }
    }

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
        UpdateInspectorOpSummary();
        SyncDownloadsDockPreviews();
    }

    private void OnDownloadsDockStateChanged(BottomDockViewState state)
    {
        if (_applyingDockState) return;
        // A drag reports every step: the window's preference timer saves the last one.
        _pendingDownloadsDockState = state;
        QueueWindowPreferences();
        SyncDownloadsDockPreviews();
    }

    /// <summary>
    /// Posts and Media follow the dock: they refresh when the dock opens, closes or changes its tab, and only then (a height drag
    /// does not re-read anything).
    /// </summary>
    private void SyncDownloadsDockPreviews()
    {
        if (!_workspaceInitialized || _isClosing) return;
        (bool Previews, string? Tab) now = (DownloadsDockShowsPreviews, DownloadsDock.ActiveTabId);
        if (now == _syncedDockPreviews) return;
        bool tabChanged = !string.Equals(now.Tab, _syncedDockPreviews.Tab, StringComparison.Ordinal);
        _syncedDockPreviews = now;
        if (tabChanged)
        {
            ++_inspectorMediaVisit;
            CancelInspectorPostVisit();
        }
        RefreshWorkspaceInspector();
    }

    /// <summary>The count of the thread's pictures is the Media tab's badge; null while it is not known.</summary>
    private void SetDownloadsDockMediaBadge(int? count) =>
        DownloadsDock?.SetTabBadge(DockMediaTab, count is int media && media > 0 ? media.ToString(Texts.Culture) : null);

    /// <summary>What the dock shows depends on the selection: no selected thread, nothing to list.</summary>
    private void RefreshDownloadsDockSelection(bool hasSelection)
    {
        if (DownloadsDock == null) return;
        if (!hasSelection) SetDownloadsDockMediaBadge(null);
        UpdateInspectorOpSummary();
    }

    /// <summary>
    /// The details panel keeps the opening post's short form (its own tile, filled by the same read as the post list) and the way to the
    /// dock, which carries the rest of the thread. Both belong to a selected thread and an open panel.
    /// </summary>
    private void UpdateInspectorOpSummary()
    {
        InspectorDockSummary.IsVisible = WorkspaceInspector.IsVisible && GetWorkspaceSelection() is ThreadRow;
        InspectorOpeningPost.IsVisible = InspectorDockSummary.IsVisible && _inspectorPostResult is { Projection.Opening: not null } result
            && result.Stamp.Capture.Watch == _inspectorSelectionWatch && result.Stamp.Capture.Thread == _inspectorSelectionThread
            && InspectorPostSettingsCurrent(result.Stamp) && AllowsInspectorThread(result.Stamp.Capture.Thread);
    }

    private void OnInspectorDockLinkClick(object? sender, RoutedEventArgs e) => DownloadsDock.Open(focusDock: true);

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
