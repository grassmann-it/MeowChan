using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan;

// The media panel of the Media page: the selected medium large beside or below the grid, the reader's media sidebar (ReaderMediaSidebar) in the Media page.
// The view is the reader's own passive control (header row with the post number, "n / N" position via MediaPositionPill/MediaCompactHeader, name and size,
// the star, info toggle, "open in gallery", settings and the cross; the minimal video control below a video); this file is the page's half
// of what ArchivePage does for it. The panel follows the grid's selection (the first change after a quiet moment at once, a held arrow key at most every
// 120 ms), decodes only the shown medium through the gallery's decode API and cache (GalleryImageCache: no second decoder, no memory outside its budget;
// a video's poster through the thumbnail cache) and preloads nothing. A single click or an arrow key in the grid only selects; in the panel a single click
// on the picture focuses the preview frame and toggles an offered video, double click and Enter open the gallery, and middle click opens externally (R5).
// Space, M, L, ",", ".", X and C are the gallery's video commands from the bindings and act on the panel's video while the grid or the panel has the focus
// (never in a text field). Its place in the body row is MediaPage.Layout.cs; on narrow widths it docks at the bottom when height permits and keeps the choice.
public sealed partial class MediaPage
{
    private ReaderMediaSidebar? _panel, _preparedPanel;
    private ReaderInlineVideoSlot? _panelVideo;
    private readonly ReaderInlineVideoController _panelVideoController = new();
    private bool _panelShown, _panelCollapsed;
    private bool _panelDeferOnColdStart, _panelMountDeferred, _panelMountPosted;
    private bool _panelThumbnailWaitFinished;
    private Action? _onPanelThumbnailAssigned;
    private DispatcherTimer? _panelThumbnailDeadline;
    private bool _panelRestorePending, _panelRestorePosted, _panelResumeBooruPreviews;
    private MediaLibraryTileRow? _panelRow, _panelWanted;
    private (MediaLibraryTileRow Row, MediaLibraryTileRow? PreviousTarget)? _pendingPanelSelection;
    private DeferredLayoutUpdate? _panelSelectionUpdate;
    private DeferredLayoutUpdate? _panelStageUpdate;
    private MediaLibraryEntryState? _panelMetadata;
    internal Func<int>? PanelMetadataDelaySource { get; set; }
    private GalleryEntry? _panelSavedVersion;
    // What the last DescribePanel presented: an unchanged re-sync need not describe the same row again.
    private PanelDescription? _panelDescribed;
    private sealed record PanelDescription(ReaderMediaSidebar Panel, MediaLibraryTileRow Row, MediaLibraryEntry Entry,
        MediaLibraryEntryState? State, GalleryEntry? SavedVersion, string? ThreadTitle, bool Exposed, bool Obscured, long QueryVersion, long StampBoundaryVersion);

    private PanelDescription DescribedState(ReaderMediaSidebar panel, MediaLibraryTileRow row) =>
        new(panel, row, PanelEntry(row), PanelShowsAlternateVersion(row) ? null : row.State, _panelSavedVersion, _panelThreadTitle,
            panel.IsLocalPictureExposed, _panelObscured, _queryVersion, _stampBoundaryVersion);
    private string _panelDimensions = string.Empty;
    private readonly ReaderMediaFollowThrottle _panelThrottle = new();
    private readonly Stopwatch _panelClock = Stopwatch.StartNew();
    private DispatcherTimer? _panelFollowTimer, _panelAnnounceTimer;
    private int _panelArrowDebounceMs = Config.GridArrowDebounceMillisecondsDefault;
    private QueryDebounce? _panelArrowDebounce;
    private MediaLibraryTileRow? _debouncedArrowPanelPick;
    private bool _gridArrowSelectionPending;

    internal TimeProvider? ArrowDebounceClock { get; set; }
    internal Action<Action>? ArrowDebouncePost { get; set; }
    internal int ArrowDebounceMilliseconds => _panelArrowDebounceMs;
    private CancellationTokenSource? _panelLoading;
    // The load tokens, the shown medium and its decoded size live in the view's load state (ReaderMediaSidebarLoadState).
    private string _panelAnnouncement = string.Empty;
    private GalleryFitPreferences _panelFit = new();
    private readonly PressOpenedContextGate _panelPointerContext = new();
    private readonly MiddleClickTracker _panelMiddleClick = new();

    /// <summary>The panel view (smoke and test seam); null until the panel was shown once.</summary>
    internal ReaderMediaSidebar? Panel => _panel;
    /// <summary>Whether the panel is on screen now (chosen in the layout, and the page wide enough).</summary>
    internal bool IsPanelShown => _panelShown;
    /// <summary>Whether the panel is chosen but hidden because the page is narrower than the setting (the choice stays).</summary>
    internal bool IsPanelCollapsedByWidth => _panelCollapsed;
    /// <summary>Whether the panel is chosen but hidden because the available vertical height is too short for the bottom dock.</summary>
    internal bool IsPanelCollapsedByHeight => _panelCollapsedByHeight;
    /// <summary>Whether the panel is currently docked below the grid rather than on the side.</summary>
    private bool _panelAtTop;
    internal bool IsPanelAtBottom => _panelShown && _panelAtBottom && !_panelAtTop;
    internal MediaSidebarPlacement PanelPlacement => _panelPlacement;
    internal int PanelDockHeight => _panelDockHeight;
    internal Func<MediaSidebarPlacement, int, bool, Task>? SavePanelDockAsync { get; set; }
    internal PanelResizeGrip PanelResizeGrip => _panelHandle;
    /// <summary>The tile the panel shows now; null while it shows nothing.</summary>
    internal MediaLibraryTileRow? PanelRow => _panelRow;
    /// <summary>The latest panel load (smoke and test seam).</summary>
    internal Task PanelTask { get; private set; } = Task.CompletedTask;
    /// <summary>The panel's video slot (smoke and test seam); null until the panel was shown once.</summary>
    internal ReaderInlineVideoSlot? PanelVideo => _panelVideo;
    /// <summary>The panel's inline players (smoke and test seam).</summary>
    internal ReaderInlineVideoController PanelVideoController => _panelVideoController;
    internal PlaybackArbitrationGate? PlaybackGate { get => _panelVideoController.PlaybackGate; set => _panelVideoController.PlaybackGate = value; }
    /// <summary>The drag handle on the panel's edge (smokes).</summary>
    internal GridSplitter PanelHandle => _panelHandle;
    /// <summary>The page width below which the panel hides (the setting); the shell binds it. Null: the default.</summary>
    internal Func<int>? PanelMinimumPageWidthSource { get; set; }
    internal Func<int>? PanelThumbnailWaitMsSource { get; set; }

    internal int PanelMinimumPageWidth => Math.Clamp(PanelMinimumPageWidthSource?.Invoke() ?? MeowChan.Config.MediaPanelMinimumPageWidthDefault,
        MeowChan.Config.MediaPanelMinimumPageWidthMinimum, MeowChan.Config.MediaPanelMinimumPageWidthMaximum);

    /// <summary>The profile's timeline hover-preview cache (the gallery's own); the shell sets it. Videos started after it is set show the preview on their timeline.</summary>
    internal void ConfigureScrubPreviewCache(VideoScrubPreviewCache? cache) => _panelVideoController.ScrubCache = cache;

    private ReaderMediaPreferences _panelPreferences = ReaderMediaPreferences.Default;
    internal Action<Action<Config>>? SavePanelSetting { get; set; }
    internal QuickSettingsHost? SidebarVideoSettings { get; set; }

    internal void ConfigurePanelInfo(ReaderMediaPreferences preferences)
    {
        bool heightChanged = _panelPreferences.MediaDockAutoHeightPercent != preferences.MediaDockAutoHeightPercent;
        _panelPreferences = preferences;
        _widePanelLayout?.Request();
        _panel?.ConfigureInfo(preferences);
        if (heightChanged && _panelAtBottom && _plan is { } plan) LayoutBody(plan);
    }

    internal void ConfigureArrowDebounce(int delayMilliseconds)
    {
        int clamped = Math.Clamp(delayMilliseconds, Config.GridArrowDebounceMillisecondsMinimum, Config.GridArrowDebounceMillisecondsMaximum);
        if (_panelArrowDebounceMs == clamped) return;
        _panelArrowDebounceMs = clamped;
        if (clamped == 0 && _debouncedArrowPanelPick != null) FlushArrowPanelSelection();
    }

    private QueryDebounce EnsurePanelArrowDebounce() =>
        _panelArrowDebounce ??= new QueryDebounce(FlushArrowPanelSelection, ArrowDebounceClock, ArrowDebouncePost);

    private void CancelArrowPanelDebounce()
    {
        _debouncedArrowPanelPick = null;
        _panelArrowDebounce?.Cancel();
    }

    internal void FlushArrowPanelSelection()
    {
        MediaLibraryTileRow? pick = _debouncedArrowPanelPick;
        CancelArrowPanelDebounce();
        if (pick == null || !_panelShown || _lifetime.IsCancellationRequested) return;
        if (_panelMountDeferred) MountDeferredPanel();
        if (_panelAtBottom && !_panelAtTop && _panelWanted == null && _plan is { } plan) LayoutBody(plan);
        if (!SamePanelMediumOccurrence(pick.Entry, _panelRow?.Entry)) ClearPanelPostReads();
        if (!ReferenceEquals(pick, _panelRow) || !ReferenceEquals(pick, _panelWanted))
        {
            _panelFollowTimer?.Stop();
            _panelThrottle.Reset();
            RequestPanel(pick);
        }
    }

    private void InstallPanelArrowTracking()
    {
        AddHandler(KeyDownEvent, OnGridArrowKeyTunnel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnGridArrowKeyBubble, RoutingStrategies.Bubble, handledEventsToo: true);
        _grid.AddHandler(PointerPressedEvent, OnGridArrowPointerPressedTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void OnGridArrowKeyTunnel(object? sender, KeyEventArgs e)
    {
        _gridArrowSelectionPending = !e.Handled && !ShortcutService.IsCapturing
            && e.Source is Visual source && (ReferenceEquals(source, _grid) || _grid.IsVisualAncestorOf(source))
            && !CommandRouter.IsNativeInputWithin(source, e.Key, _grid)
            && e.Key is Key.Left or Key.Right or Key.Up or Key.Down
            && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift;
    }

    private void OnGridArrowKeyBubble(object? sender, KeyEventArgs e) => _gridArrowSelectionPending = false;

    private void OnGridArrowPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        _gridArrowSelectionPending = false;
        if (_debouncedArrowPanelPick is { } pending
            && !e.Handled
            && e.GetCurrentPoint(_grid).Properties.IsLeftButtonPressed
            && ItemActivation.ContainerAt(e.Source, _grid) is ListBoxItem { DataContext: MediaLibraryTileRow clicked }
            && ReferenceEquals(clicked, pending))
        {
            FlushArrowPanelSelection();
        }
    }

    /// <summary>
    /// The video options of the panel (the shell: the gallery's volume, start-muted choice and seek step, the reader's player and file limits; the panel
    /// always plays inline) and the gallery's fit limit, which the panel's picture follows. A change applies to what the panel shows now; the shell
    /// calls it after the settings were saved and after a preference changed in the gallery (the volume) was written, so only a new fit limit decodes the
    /// picture again (a volume or seek step is read when the next player is made).
    /// </summary>
    internal void ConfigurePanel(ReaderInlineVideoOptions video, GalleryFitPreferences fit)
    {
        bool fitChanged = _panelFit != fit;
        bool limitChanged = _panelFit.PreviewMaximumPixels != fit.PreviewMaximumPixels;
        _panelFit = fit;
        OpenActions.Start(() => _panelVideoController.ConfigureAsync((video with { Enabled = true }).Clamped()), "media.sidebar.video-settings");
        if (!_panelShown) return;
        if (limitChanged && _panel?.Load.ShownSource is { } source && (long)source.Width * source.Height > fit.PreviewMaximumPixels)
            _panel.ShowUnavailable(Texts.T("archive.tooLarge"));
        OfferPanelVideo(_panelRow);
        if (fitChanged) RefreshPanel();
    }

    // ---- the view -------------------------------------------------------------------------------------------------------------

    internal Func<Control, string, ContextMenuBuilder>? BuildPanelTagMenu { get; set; }

    internal string? ToggleSidebarFacts()
    {
        FlushArrowPanelSelection();
        bool shown = _panelShown;
        if (!shown && !PanelEnabled) TogglePanelByShortcut();
        if (_panelMountDeferred) MountDeferredPanel();
        EnsurePanel().ToggleFactsFromShortcut(shown);
        return _panelShown ? null : PanelHint();
    }

    private void ScheduleDeferredPanelMount()
    {
        if (_panelMountPosted || _lifetime.IsCancellationRequested) return;
        int waitMs = Math.Clamp(PanelThumbnailWaitMsSource?.Invoke() ?? Config.MediaPanelThumbnailWaitMsDefault,
            Config.MediaPanelThumbnailWaitMsMinimum, Config.MediaPanelThumbnailWaitMsMaximum);
        if (!_panelThumbnailWaitFinished && waitMs > 0)
        {
            if (_panelThumbnailDeadline == null)
            {
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(waitMs) };
                timer.Tick += (_, _) => OnPanelThumbnailDeadline();
                _panelThumbnailDeadline = timer;
                timer.Start();
            }
            return;
        }
        _panelMountPosted = true;
        Dispatcher.UIThread.Post(FlushDeferredPanelMount, DispatcherPriority.Background);
    }

    private void OnFirstPanelThumbnailAssigned()
    {
        if (_onPanelThumbnailAssigned == null || _lifetime.IsCancellationRequested) return;
        _onPanelThumbnailAssigned = null;
        using var phase = PerformanceDiagnostics.Measure("media.panel.firstThumbnailAssigned");
        StopPanelThumbnailWait();
        if (_panelMountDeferred) ScheduleDeferredPanelMount();
    }

    private void OnPanelThumbnailDeadline()
    {
        StopPanelThumbnailWait();
        FlushDeferredPanelMount();
    }

    private void FlushDeferredPanelMount()
    {
        _panelMountPosted = false;
        if (!_panelMountDeferred || !_panelShown || _lifetime.IsCancellationRequested) return;
        if (_panel == null)
        {
            // Construct the view, wire its sections and attach the empty shell on separate input turns.
            if (_preparedPanel == null) _preparedPanel = CreatePanelView();
            else EnsurePanel();
            ScheduleDeferredPanelMount();
            return;
        }
        // Applying the shell's styles and laying out its visible header are separate first-use costs.
        if (_contentGrid is { } content && _panel.Parent == null)
        {
            AttachPanel(content, _panel);
            ScheduleDeferredPanelMount();
            return;
        }
        if (_panel.MountPendingEmptyState())
        {
            ScheduleDeferredPanelMount();
            return;
        }
        MountDeferredPanel();
    }

    private static void AttachPanel(Grid content, ReaderMediaSidebar panel)
    {
        if (content.Children.Contains(panel)) return;
        using var phase = PerformanceDiagnostics.Measure("media.panel.attach");
        content.Children.Add(panel);
    }

    private void StopPanelThumbnailWait()
    {
        if (_panelThumbnailWaitFinished) return;
        _panelThumbnailWaitFinished = true;
        _panelThumbnailDeadline?.Stop();
        _panelThumbnailDeadline = null;
    }

    private void MountDeferredPanel()
    {
        if (!_panelMountDeferred || !_panelShown || _lifetime.IsCancellationRequested) return;
        using var phase = PerformanceDiagnostics.Measure("media.panel.mountDeferred");
        StopPanelThumbnailWait();
        _panelMountDeferred = false;
        _panelDeferOnColdStart = false;
        if (_plan is { } plan)
        {
            _panelShown = false;
            // A prefix can remain current while the full index is loading. Mount once when
            // the deferred work runs, even if the prefix still supplies the visible tiles.
            LayoutBody(plan, mountDeferredPanel: true);
        }
        else
        {
            EnsurePanel();
            OnPanelShownChanged(true);
        }
    }

    internal Func<MediaTagDockPreferences>? ReadTagDockPreferences { get; set; }
    internal void RefreshTagDockLayout() => _panel?.RefreshTagDockLayout();

    private ReaderMediaSidebar CreatePanelView()
    {
        using var phase = PerformanceDiagnostics.Measure("media.panel.create");
        return new ReaderMediaSidebar(fitVideoFrame: true)
        {
            Name = "MediaPanel", IsVisible = false, Focusable = true, IsTabStop = false,
            // The initially hidden shell can render empty text before its first measure.
            // Give the live region and deferred controls the workspace family from attachment.
            [!Avalonia.Controls.Documents.TextElement.FontFamilyProperty] =
                new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(ReaderFonts.UiFamilyResource),
            UseGalleryCursor = true, TitleKey = "media.layout.panel", EmptyKey = "emptyState.media.description",
            CloseKey = "media.panel.close", ToggleCommandId = "media.panel.toggle",
            ShowPanelHeading = true, EmptyTitleKey = "emptyState.media.noPicture", DecisionKeyContext = "media", BuildTagMenu = BuildPanelTagMenu,
            MetadataDelaySource = PanelMetadataDelaySource, PixelOwner = PreviewOwner.MediaSidebar
        };
    }

    private ReaderMediaSidebar EnsurePanel()
    {
        if (_panel is { } existing) return existing;
        ReaderMediaSidebar panel = _panel = _preparedPanel ?? CreatePanelView();
        _preparedPanel = null;
        using var phase = PerformanceDiagnostics.Measure("media.panel.configure");
        panel.EmptyActionKey = "emptyState.media.selectFirst";
        panel.EmptyActionRequested += (_, _) => SelectFirstShownMedium();
        panel.InfoVisibilityChanged += () => _mediaView?.Refresh();
        panel.ReadTagDockPreferences = ReadTagDockPreferences;
        panel.EnableSideTagDock();
        panel.AttachSectionPostDock(CreatePanelPostDock, deferStage: _deferSetup);
        panel.ConfigureStageSections(CurrentPanelSections, preferences =>
        {
            _mediaSections = preferences;
            SavePanelSetting?.Invoke(config =>
            {
                config.MediaSections = preferences;
            });
        });
        // Media sidebar placement lives solely in MediaLayoutMenu (unified Left / Right / Bottom / Automatic group).
        panel.ConfigureInfo(_panelPreferences);
        panel.SidebarVideoSettings = SidebarVideoSettings;
        panel.SaveSidebarSetting = update =>
        {
            _panelPreferences = panel.CopyBarSettingsTo(_panelPreferences);
            SavePanelSetting?.Invoke(update);
        };
        panel.Localize();
        panel.ShowEmpty();
        panel.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!_lifetime.IsCancellationRequested && _panelAtBottom && _grid.Selection.Count == 0)
                ApplyLayoutPlan();
        }, DispatcherPriority.Loaded);
        LocalizePanelHandle();
        DeferredLayoutUpdate resizePreview = new(OnPanelFrameResized);
        panel.Frame.SizeChanged += (_, _) => resizePreview.Request();
        panel.OpenTagsAsync = (anchor, token) => _panelRow is { } row
            ? OpenPanelTagsAsync(row, anchor, token) : Task.CompletedTask;
        panel.Open.Click += (_, e) => { e.Handled = true; StartOpenPanelMedia(); };
        panel.GalleryRequested += (_, _) => StartOpenPanelMedia();
        panel.PictureActivated += (_, _) => OnPanelPictureActivated();
        panel.Close.Click += (_, e) => { e.Handled = true; ClosePanel(); };
        InitializePanelDrag(panel);
        panel.LocalPictureExposureChanged = OnLocalPanelExposureChanged;
        panel.AddHandler(KeyDownEvent, OnPanelKeyDown, RoutingStrategies.Tunnel);
        panel.AddHandler(PointerPressedEvent, OnPanelPointerPressed, RoutingStrategies.Tunnel);
        panel.AddHandler(PointerReleasedEvent, OnPanelPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        panel.AddHandler(ContextRequestedEvent, OnPanelContextRequested, RoutingStrategies.Bubble);
        _grid.AddHandler(KeyDownEvent, OnPanelGridKeyDown, RoutingStrategies.Tunnel);
        // Standalone hosts also suspend the panel when their window is hidden or minimized.
        AttachedToVisualTree += (_, _) => WatchPanelWindow(TopLevel.GetTopLevel(this) as Window);
        DetachedFromVisualTree += (_, _) =>
        {
            WatchPanelWindow(null);
            OpenActions.Start(ReleasePanelVideos, "media.sidebar.release-video");
        };
        if (TopLevel.GetTopLevel(this) is Window attached) WatchPanelWindow(attached);
        return panel;
    }

    internal ReaderInlineVideoSlot EnsurePanelVideo(ReaderMediaSidebar panel)
    {
        if (_panelVideo is { } existing) return existing;
        // The play button covers a video poster while idle. Playback keys stay with the working grid.
        ReaderInlineVideoSlot slot = _panelVideo = new(panel.FrameArea, activatorWhenIdle: true)
        {
            ShortcutContext = "media", OwnerClaims = MediaPanelKeys.PageClaims, PointerPlayFocus = FocusGridAfterPointerPlay,
            ContainVideoFrame = true, ForceSoftwareVideo = true, StageTransportOverlay = true, PictureActivated = StartOpenPanelMedia,
            HostHidden = () => _panelAutoplay?.Stop()
        };
        _panelVideoController.NavigationKeys = TryNavigateGridFromPanel;
        panel.VideoRow.Children.Add(slot.Below);
        return slot;
    }

    internal void SelectFirstShownMedium()
    {
        if (_lifetime.IsCancellationRequested || _shown.Count == 0) return;
        _grid.SelectedIndex = 0;
        _grid.ScrollIntoView(0);
        FocusGridNow();
    }

    // Up, Down and the page keys pressed in the panel's video controls move the grid's selection (the panel follows it), as they do with the focus on the grid:
    // the key goes on to the grid, which has the focus from now on. The timeline keeps Left and Right (they seek).
    private bool TryNavigateGridFromPanel(KeyEventArgs e)
    {
        if (e.Handled || _lifetime.IsCancellationRequested || !_panelShown || !ReaderVideoKeys.IsPostNavigationKey(e.Key)) return false;
        _grid.Focus(NavigationMethod.Pointer);
        _grid.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Source = _grid,
            Key = e.Key, KeyModifiers = e.KeyModifiers, PhysicalKey = e.PhysicalKey, KeyDeviceType = e.KeyDeviceType,
            KeySymbol = e.KeySymbol, KeyText = e.KeyText, AlternateKeyText = e.AlternateKeyText,
            ConsumedModifiers = e.ConsumedModifiers, PlatformKeyInfo = e.PlatformKeyInfo
        });
        return true;
    }

    // After a click on the panel's play button (which hides itself) the focus goes to the grid, unless a menu, dialog or field took it meanwhile.
    private void FocusGridAfterPointerPlay()
    {
        if (_lifetime.IsCancellationRequested || !_panelShown) return;
        object? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is Visual visual && (_panel == null || !visual.GetSelfAndVisualAncestors().Any(node => ReferenceEquals(node, _panel)))) return;
        FocusGridNow();
    }

    private Window? _panelWindow;

    private void WatchPanelWindow(Window? window)
    {
        if (ReferenceEquals(window, _panelWindow)) return;
        if (_panelWindow != null) _panelWindow.PropertyChanged -= OnPanelWindowPropertyChanged;
        _panelWindow = window;
        if (window != null)
        {
            window.PropertyChanged += OnPanelWindowPropertyChanged;
            RefreshSuspendedPanel();
        }
    }

    private void OnPanelWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty && e.Property != IsVisibleProperty) return;
        if (!PanelWindowVisible)
        {
            if (!_panelHidden && !_lifetime.IsCancellationRequested) StopHiddenPanel();
        }
        else SchedulePanelRestore();
    }

    private bool _panelObscured, _panelDirty, _panelHidden, _panelVideoStopping;
    private bool PanelWindowVisible => _panelWindow is null or { IsVisible: true, WindowState: not WindowState.Minimized };
    private bool CanRunPanel => !_lifetime.IsCancellationRequested && _panelShown && !_panelMountDeferred && !_panelHidden
        && IsEffectivelyVisible && PanelWindowVisible;

    /// <summary>The gallery covers the page (or uncovers it): the panel's video pauses and nothing new is decoded under it; a change made meanwhile shows when it is uncovered.</summary>
    internal void SetObscuredByGallery(bool covers)
    {
        if (_panelObscured == covers) return;
        _panelObscured = covers;
        _panel?.SetSectionsObscured(covers);
        if (covers)
        {
            ResetPanelThreadTitle();
            ClearPanelPostReads();
            _panel?.DescribeMediaHeader(null);
            _postDock?.Clear();
            _postDock?.StageBar.SetPositionExposed(false);
            _postDock?.StageBar.PresentRating(null, null);
            _panel?.SetStageHeaderCommands();
            _panelDirty |= _panelShown;
            CancelPanelDrag();
            _tileHoverPreview.Clear();
            if (_localPreviewPolicy?.IsActive == true)
            {
                _panel?.ReleasePicture();
                ResetPanelLocalPreview();
                _panelDirty = true;
            }
            _panel?.InvalidateTagEditor();
            _panel?.ColorLabelEditor?.InvalidateTarget();
        }
        else _panel?.ColorLabelEditor?.Refresh();
        if (covers) { _ = PausePanelVideo(); return; }
        RefreshSuspendedPanel();
    }

    /// <summary>
    /// Leaving the Media page keeps its layout and selection but hands the sidebar's decoded picture lease back
    /// so the gallery cache can release unused pixel buffers while other workspace pages are active.
    /// </summary>
    internal void SuspendHiddenPanel()
    {
        if (_lifetime.IsCancellationRequested) return;
        _panelHidden = true;
        ReleaseHandover();
        StopHiddenPanel();
    }

    private void StopHiddenPanel()
    {
        if (_debouncedArrowPanelPick is { } arrowPick) _panelWanted = arrowPick;
        CancelArrowPanelDebounce();
        ResetPanelThreadTitle();
        ClearPanelPostReads();
        _panel?.DescribeMediaHeader(null);
        _postDock?.Clear();
        _postDock?.StageBar.SetPositionExposed(false);
        CancelPanelDrag();
        _tileHoverPreview.Clear();
        ResetPanelLocalPreview();
        CancelPanelLoad();
        _panelFollowTimer?.Stop();
        _panelAnnounceTimer?.Stop();
        _panelThrottle.Reset();
        _panel?.InvalidateTagEditor();
        _panel?.ColorLabelEditor?.InvalidateTarget();
        // Withdrawing the offer cancels a resolving activation and disarms autoplay.
        OfferPanelVideo(null);
        _panelDirty |= _panelShown && (_panelWanted != null || _panelRow != null);
        _panelRestorePending = true;
        _panel?.ReleasePicture();
    }

    /// <summary>Returning to the Media page re-acquires the sidebar's picture if it was released while hidden.</summary>
    internal void ResumeVisiblePanel()
    {
        if (_lifetime.IsCancellationRequested) return;
        bool returning = _panelHidden;
        _panelHidden = false;
        if (returning)
        {
            _panelRestorePending = true;
            _panelResumeBooruPreviews = true;
        }
        SchedulePanelRestore();
    }

    private void SchedulePanelRestore()
    {
        if (_panelRestorePosted || _lifetime.IsCancellationRequested) return;
        _panelRestorePosted = true;
        Dispatcher.UIThread.Post(FlushPanelRestore, DispatcherPriority.Background);
    }

    private void FlushPanelRestore()
    {
        _panelRestorePosted = false;
        if (_lifetime.IsCancellationRequested || _panelHidden || !PanelWindowVisible) return;
        using var phase = PerformanceDiagnostics.Measure("media.panel.restore");
        _panelRestorePending = false;
        if (_panelResumeBooruPreviews)
        {
            _panelResumeBooruPreviews = false;
            PrepareBooruPreviews();
        }
        RefreshSuspendedPanel();
    }

    private void RefreshSuspendedPanel()
    {
        if (CanRunPanel && !_panelObscured && _panelDirty) RefreshPanel();
    }

    // The body row (MediaPage.Layout.cs) calls this when the panel appears or disappears (the view was made and placed by then).
    private void OnPanelShownChanged(bool shown)
    {
        if (shown)
        {
            EnsurePanel();
            _panelThrottle.Reset();
            if (PendingPanelSelection != null)
            {
                RequestPanelSelectionApply();
                return;
            }
            _panelWanted = _panelRow ?? SelectedRow;
            RefreshPanel();
        }
        else HidePanelContent();
    }

    private void HidePanelContent()
    {
        CancelArrowPanelDebounce();
        ResetPanelLocalPreview();
        _panelRestorePending = false;
        _panelResumeBooruPreviews = false;
        CancelPanelLoad();
        _panelFollowTimer?.Stop();
        _panelAnnounceTimer?.Stop();
        _panelThrottle.Reset();
        _panel?.InvalidateTagEditor();
        _pendingPanelSelection = null;
        _panelWanted = null;
        SetPanelRow(null);
        _panelDimensions = string.Empty;
        OfferPanelVideo(null);
        _panel?.ShowEmpty();
        OpenActions.Start(ReleasePanelVideos, "media.sidebar.release-video");
    }

    private void LocalizePanel()
    {
        LocalizePanelHandle();
        if (_panel is not { } panel) return;
        panel.Localize();
        LocalizePanelDrag();
        ClearPanelPostReads();
        LocalizePanelPost();
        if (_panelShown) RefreshPanel();
    }

    private void LocalizePanelHandle() =>
        AdaptiveMediaDockGrip.Localize(_panelHandle, "media.panel.resize");

    /// <summary>Minimum grid height kept above a bottom-docked panel while in focus mode (one full tile row).</summary>
    internal const double FocusBottomContentMinimumHeight = 200;

    private double MediaPanelContentMinimumHeight() => _focusMode
        ? FocusBottomContentMinimumHeight : AdaptiveMediaDockRules.ContentMinimumHeight;

    private double MediaPanelAvailableVertical(bool includeTagStrip = true)
    {
        double hostHeight = _bodyRow?.Bounds.Height ?? 0;
        double headerHeight = _pageHeader.Bounds.Height > 0
            ? _pageHeader.Bounds.Height + _pageHeader.Margin.Top + _pageHeader.Margin.Bottom
            : 0;
        double room = AdaptiveMediaDockRules.AvailableVerticalRoom(hostHeight, headerHeight, _pageHeader.IsVisible);
        return includeTagStrip && _tagStripShown && hostHeight > 0
            ? Math.Max(1, room - _appliedTagStripHeight - AdaptiveMediaDockRules.GripHeight) : room;
    }

    internal void RestorePanelDock(MediaSidebarPlacement placement, int dockHeight, bool manual = false)
    {
        if (_lifetime.IsCancellationRequested) return;
        _panelPlacement = Config.NormalizeMediaSidebarPlacement(placement);
        _panelDockHeight = AdaptiveMediaDockRules.ClampBottomHeight(dockHeight);
        _panelDockHeightManual = manual;
        if (_plan is { } plan) LayoutBody(plan);
    }

    // An explicitly side-docked panel can share the window with the existing two-row toolbar.
    private bool AllowStackedToolbarForSideDock => _panelPlacement == MediaSidebarPlacement.Right && !_layout.HasSideTagList;

    internal MediaPanelPlacementRoom PanelPlacementRoom()
    {
        bool toolbarShown = _plan?.Toolbar ?? !_focusMode;
        double bodyWidth = _bodyRow?.Bounds.Width ?? 0;
        double nominalSideWidth = MediaPanelColumns.MinimumBodyWidth(_layout, PanelMinimumPageWidth, toolbarShown, stackedToolbar: !_layout.HasSideTagList);
        double hardMinSideWidth = MediaPanelColumns.HardMinimumBodyWidth(_layout, toolbarShown, stackedToolbar: !_layout.HasSideTagList);
        double verticalRoom = MediaPanelAvailableVertical();
        if (_tagStripShown && verticalRoom > 0)
            verticalRoom += Math.Max(0, _appliedTagStripHeight - Config.MediaTagListHeightMinimum);
        return MediaPanelPlacementRoom.Measure(
            bodyWidth,
            nominalSideWidth,
            hardMinSideWidth,
            verticalRoom,
            MediaPanelContentMinimumHeight(),
            currentlyOnSide: _panelDockState.WasOnSide == true ? true : null,
            currentlyAtBottom: _panelDockState.WasAtBottom == true ? true : null);
    }

    internal string? PanelPlacementDisabledReason(string commandOrRowId) =>
        MediaLayoutMenu.PlacementDisabledReason(commandOrRowId, EffectivePanelLayout, PanelPlacementRoom(), _layoutLocked);

    internal bool CanRunPanelPlacementCommand(string commandId) =>
        !_lifetime.IsCancellationRequested
        && MediaLayoutMenu.RowIdForCommand(commandId) != null
        && PanelPlacementDisabledReason(commandId) == null;

    internal bool TryRunPanelPlacementCommand(string commandId, bool save = true)
    {
        if (!CanRunPanelPlacementCommand(commandId) || MediaLayoutMenu.RowIdForCommand(commandId) is not { } rowId)
            return false;
        return ApplyLayoutChoice(rowId, save);
    }

    internal void ApplyPanelPlacement(MediaSidebarPlacement placement, bool save = true)
    {
        if (_lifetime.IsCancellationRequested || _layoutLocked) return;
        MediaSidebarPlacement normalized = Config.NormalizeMediaSidebarPlacement(placement);
        if (normalized == _panelPlacement) return;
        _panelPlacement = normalized;
        _panelDockState.ClearDrag();
        if (_panelDockState.WasOnSide == false) _panelDockState.WasOnSide = null;
        if (_panelDockState.WasAtBottom == false) _panelDockState.WasAtBottom = null;
        if (_panelMountDeferred && PanelEnabled) MountDeferredPanel();
        else if (_plan is { } plan) LayoutBody(plan);
        if (save) SavePanelDock();
    }

    internal void ApplyPanelDockHeight(int dockHeight, bool save = true, bool manual = true)
    {
        if (_lifetime.IsCancellationRequested || _layoutLocked) return;
        int clamped = AdaptiveMediaDockRules.ClampBottomHeight(dockHeight);
        _panelDockState.ClearDrag();
        _emptyPanelHeightAdjusted = manual || clamped != AdaptiveMediaDockRules.BottomHeightDefault;
        bool changed = clamped != _panelDockHeight || manual != _panelDockHeightManual;
        _panelDockHeight = clamped;
        _panelDockHeightManual = manual;
        if (_plan is { } plan) LayoutBody(plan);
        if (save && changed) SavePanelDock();
    }

    private void SavePanelDock()
    {
        if (SavePanelDockAsync is not { } saveDock || _lifetime.IsCancellationRequested) return;
        OpenActions.Start(() => SaveQuietlyAsync(saveDock(_panelPlacement, _panelDockHeight, _panelDockHeightManual)), "media.sidebar.dock");
    }

    private void ConfigurePanelHandleMode(bool atBottom) =>
        AdaptiveMediaDockGrip.Configure(
            _panelHandle,
            () => _panelDockState,
            atBottom,
            HandleWidth,
            () => MediaPanelAvailableVertical(),
            () => _panelDockHeight,
            () => { if (!_layoutLocked && _plan is { } plan) LayoutBody(plan); },
            (height, manual) => { if (!_layoutLocked) ApplyPanelDockHeight(height, manual: manual); },
            () => !_layoutLocked && _panelShown && _panelAtBottom,
            "media.panel.resize",
            readContentMinimumHeight: MediaPanelContentMinimumHeight,
            canResize: () => !_layoutLocked,
            atTop: () => _panelAtTop);

    // ---- following the selection ----------------------------------------------------------------------------------------------------

    private MediaLibraryTileRow? PendingPanelSelection => _pendingPanelSelection is { } pending
        && ReferenceEquals(pending.PreviousTarget, _panelWanted) ? pending.Row : null;

    // The grid's selection changed (a click, an arrow key, Ctrl or Shift): the panel shows the tile the change picked (MediaPanelFollow).
    private void OnPanelSelectionChanged(SelectionChangedEventArgs e)
    {
        if (!_panelShown || _lifetime.IsCancellationRequested)
        {
            CancelArrowPanelDebounce();
            return;
        }
        using var phase = PerformanceDiagnostics.Measure("media.panel.selection");
        MediaLibraryTileRow? lastAdded = e.AddedItems.Count > 0 ? e.AddedItems[e.AddedItems.Count - 1] as MediaLibraryTileRow : null;
        MediaLibraryTileRow? currentTarget = _debouncedArrowPanelPick ?? PendingPanelSelection ?? _panelWanted ?? _panelRow;
        MediaLibraryTileRow? pick = MediaPanelFollow.Pick(e.AddedItems.Count, lastAdded, currentTarget,
            row => _grid.Selection.IsSelected(row.Index), () => SelectedRow);
        if (pick == null) return;
        if (_gridArrowSelectionPending)
        {
            _pendingPanelSelection = null;
            if (_panelArrowDebounceMs <= 0)
            {
                CancelArrowPanelDebounce();
                if (_panelMountDeferred) MountDeferredPanel();
                if (_panelAtBottom && !_panelAtTop && _panelWanted == null && _plan is { } plan) LayoutBody(plan);
                if (!SamePanelMediumOccurrence(pick.Entry, _panelRow?.Entry)) ClearPanelPostReads();
                if (!ReferenceEquals(pick, _panelRow) || !ReferenceEquals(pick, _panelWanted))
                {
                    _panelFollowTimer?.Stop();
                    _panelThrottle.Reset();
                    RequestPanel(pick);
                }
                return;
            }
            if (ReferenceEquals(pick, _panelWanted) && ReferenceEquals(pick, _panelRow))
            {
                CancelArrowPanelDebounce();
                return;
            }
            _debouncedArrowPanelPick = pick;
            EnsurePanelArrowDebounce().Request(TimeSpan.FromMilliseconds(_panelArrowDebounceMs));
            return;
        }
        CancelArrowPanelDebounce();
        // The layout can mount the panel and adopt this selection before the selection handler gets here.
        _pendingPanelSelection = ReferenceEquals(pick, _panelWanted) ? null : (pick, _panelWanted);
        if (_pendingPanelSelection != null && !SamePanelMediumOccurrence(pick.Entry, _panelWanted?.Entry))
            _panel?.HoldMediaSideGeometry();
        if (!SamePanelMediumOccurrence(pick.Entry, _panelRow?.Entry)) ClearPanelPostReads();
        if (_pendingPanelSelection == null) return;
        RequestPanelSelectionApply();
    }

    // Applying a selection waits for the stage: each preparation step takes an input turn of its own (media.panel.prepareStage),
    // so ApplyPanelSelection runs once per selection, after the last step.
    private bool PanelStageIsPreparing => _panelShown && !_panelMountDeferred && !_lifetime.IsCancellationRequested
        && _panel is { StagePreparationPending: true } && PendingPanelSelection != null;

    private void RequestPanelSelectionApply()
    {
        if (PanelStageIsPreparing) (_panelStageUpdate ??= new(PreparePanelStage)).Request();
        else (_panelSelectionUpdate ??= new(ApplyPanelSelection)).Request();
    }

    private void PreparePanelStage()
    {
        if (!PanelStageIsPreparing)
        {
            // The stage is ready, or the choice is gone (a reload, a hidden panel, a return to the shown row): the apply step below
            // runs only for a choice that still stands, so no empty turn is left behind.
            if (PendingPanelSelection != null) RequestPanelSelectionApply();
            else _pendingPanelSelection = null;
            return;
        }
        if (_panel is { } panel)
        {
            // Attach the frame, then the bar, then the hidden actions in slices, before describing the medium makes them visible.
            using var phase = PerformanceDiagnostics.Measure("media.panel.prepareStage");
            if (!panel.MountPendingStage()) panel.PrepareStageActions();
        }
        // The latest choice is rechecked after each input turn.
        RequestPanelSelectionApply();
    }

    private void ApplyPanelSelection()
    {
        if (PanelStageIsPreparing)
        {
            RequestPanelSelectionApply();
            return;
        }
        if (PendingPanelSelection == null)
        {
            // An earlier request outlived its choice (a reload or the hidden panel took it over).
            _pendingPanelSelection = null;
            return;
        }
        using var phase = PerformanceDiagnostics.Measure("media.panel.applySelection");
        MediaLibraryTileRow? pick = PendingPanelSelection;
        if (pick != null && _panelShown && !_lifetime.IsCancellationRequested)
        {
            if (_panelMountDeferred)
            {
                // A selection ends the thumbnail wait, but must not build the whole panel in one input turn.
                StopPanelThumbnailWait();
                ScheduleDeferredPanelMount();
                return;
            }
        }
        _pendingPanelSelection = null;
        if (pick == null || !_panelShown || _lifetime.IsCancellationRequested) return;
        if (_panelAtBottom && !_panelAtTop && _panelWanted == null && _plan is { } plan) LayoutBody(plan);
        if (!ReferenceEquals(pick, _panelRow) || !ReferenceEquals(pick, _panelWanted)) RequestPanel(pick);
    }

    // The rows were replaced (a new presentation: filter, order, new own state) or the selection restored (coming back from the gallery): the panel keeps
    // its medium when its tile is still among the results (found by its key), else follows the selection; its star and header are made anew.
    private void SyncPanelToRows(bool keepReply = false)
    {
        MediaLibraryTileRow? pending = _debouncedArrowPanelPick ?? PendingPanelSelection;
        CancelArrowPanelDebounce();
        _pendingPanelSelection = null;
        if (_lifetime.IsCancellationRequested) return;
        if (!_panelShown || _panel == null) { _panelRow = _panelWanted = null; return; }
        bool canRun = CanRunPanel && !_panelObscured;
        MediaLibraryTileRow? previous = pending ?? (_panelWanted is { Index: < 0 } ? _panelWanted
            : canRun ? _panelRow ?? _panelWanted : _panelWanted);
        MediaLibraryTileRow? rebound = previous is { Index: >= 0 } ? RowOfTile(MediaLibraryTileKey.Of(previous.Tile), previous.Index) : null;
        // A data refresh can update the reply's decisions without replacing it with the selection in the raster.
        MediaLibraryTileRow? pick = keepReply && previous is { Index: < 0 } && AllowsPanelPostThread(previous.Entry.Thread)
            ? ReplyStageRow(previous.Entry)
            : rebound != null && _grid.Selection.IsSelected(rebound.Index) ? rebound : SelectedRow ?? rebound;
        if (!canRun)
        {
            // Rebind against the new rows even while hidden or obscured. A null target (e.g. filtered out)
            // must stay null on resume rather than falling back to the old displayed row.
            _panelWanted = pick;
            _panelDirty = true;
            return;
        }
        bool sameMedium = pick != null && _panelRow != null
            && MediaLibraryTileKey.Of(pick.Tile) == MediaLibraryTileKey.Of(_panelRow.Tile)
            && PanelVideoKey(pick.Entry) == PanelVideoKey(_panelRow.Entry);
        if (sameMedium && SamePanelMediumOccurrence(pick!.Entry, _panelRow!.Entry))
        {
            // The same occurrence in a new list keeps its decoded picture and open sections without a loading flicker.
            SetPanelRow(pick);
            _panelWanted = pick;
            if (!_panel.IsReadingMetadata && _panelDescribed is { } described
                && ReferenceEquals(described.Row, pick) && Equals(described, DescribedState(_panel, pick!)))
            {
                // Same row, entry, state, title and saved version: the description stands. Only the position can have moved.
                _panel.SetThreadPosition(PanelPositionOf(pick!));
                PanelTask = _panel.MetadataTask;
                return;
            }
            DescribePanel(_panel, pick!, inPlace: true, deferFacts: keepReply && ArchiveIndex != null);
            PanelTask = _panel.MetadataTask;
            return;
        }
        _panelThrottle.Reset();
        _panelWanted = pick;
        RefreshPanel();
    }

    // The tile's row by its key. A presentation that kept the order (the own state changed) finds it at its old place at once (<paramref name="hint"/>);
    // only a reordered or filtered one walks the tiles.
    private MediaLibraryTileRow? RowOfTile(MediaLibraryTileKey key, int hint = -1)
    {
        if (_grid.ItemsSource is not IReadOnlyList<MediaLibraryTileRow> rows) return null;
        if (hint >= 0 && hint < _tiles.Count && hint < rows.Count && MediaLibraryTileKey.Of(_tiles[hint]) == key) return rows[hint];
        for (int i = 0; i < _tiles.Count && i < rows.Count; i++)
            if (MediaLibraryTileKey.Of(_tiles[i]) == key) return rows[i];
        return null;
    }

    private void RequestPanel(MediaLibraryTileRow? row)
    {
        if (!ReferenceEquals(_panelWanted, row)) CancelPanelLoad(keepGeometry: row != null);
        if (!SamePanelMediumOccurrence(_panelWanted?.Entry, row?.Entry))
        {
            if (row != null) _panel?.HoldMediaSideGeometry();
            _panelMetadata = null;
            _panel?.BeginMetadataLoad();
            _panel?.InvalidateDecisionTarget();
            OfferPanelVideo(null);
        }
        _panelWanted = row;
        if (!CanRunPanel || _panelObscured) { _panelDirty = true; return; }
        if (_panelRestorePending) { _panelDirty = true; SchedulePanelRestore(); return; }
        long now = _panelClock.ElapsedMilliseconds;
        if (_panelThrottle.Request(now)) { RefreshPanel(); return; }
        DispatcherTimer timer = _panelFollowTimer ??= CreatePanelTimer(() =>
        {
            if (_panelThrottle.Tick(_panelClock.ElapsedMilliseconds)) RefreshPanel();
        });
        if (!timer.IsEnabled)
        {
            timer.Interval = TimeSpan.FromMilliseconds(_panelThrottle.Remaining(now));
            timer.Start();
        }
    }

    private static DispatcherTimer CreatePanelTimer(Action tick)
    {
        DispatcherTimer timer = new();
        timer.Tick += (_, _) => { timer.Stop(); tick(); };
        return timer;
    }

    // A wider or taller picture frame than the shown decode covers asks for one larger decode (through the same throttle).
    private void OnPanelFrameResized()
    {
        if (!CanRunPanel || _debouncedArrowPanelPick != null || PendingPanelSelection != null || _panel is not { Shown: { } shown } panel) return;
        (double Width, double Height) needed = ReaderMediaSidebarRules.PhysicalTarget(panel.Frame.Bounds.Size, TopLevel.GetTopLevel(panel)?.RenderScaling ?? 1);
        if (!ReaderMediaSidebarRules.NeedsLargerDecode(shown.PixelSize, needed, panel.Load.ShownSource)) return;
        RequestPanel(_panelWanted ?? _panelRow); // a resize must not replace a pending selection with the old row
    }

    private void CancelPanelLoad(bool keepGeometry = false)
    {
        _panel?.Load.Cancel();
        _panel?.CancelMetadataLoad();
        if (!keepGeometry) _panel?.ReleaseMediaSideGeometry();
        CancellationTokenSource? loading = _panelLoading;
        _panelLoading = null;
        try { loading?.Cancel(); } catch (ObjectDisposedException) { }
        loading?.Dispose();
    }

    private bool IsCurrentPanelRequest(int request) => CanRunPanel && _panel is { } panel && panel.Load.IsCurrent(request);

    // ---- showing the medium -------------------------------------------------------------------------------------------------------

    private void RefreshPanel()
    {
        if (_lifetime.IsCancellationRequested || !_panelShown || _panel is not { } panel) return;
        // Nothing new is decoded offscreen; the panel catches up when it becomes visible.
        if (!CanRunPanel || _panelObscured) { _panelDirty = true; return; }
        _panelDirty = false;
        CancelPanelLoad(keepGeometry: true);
        MediaLibraryTileRow? row = _panelWanted;
        bool same = row != null && _panelRow != null && MediaLibraryTileKey.Of(row.Tile) == MediaLibraryTileKey.Of(_panelRow.Tile);
        SetPanelRow(row);
        if (!same) { _panelDimensions = string.Empty; }
        if (row == null)
        {
            panel.ReleaseMediaSideGeometry();
            ResetPanelLocalPreview();
            OfferPanelVideo(null);
            panel.SetBooruPictureTreatment(BooruPreviewTreatment.Show, resetReveal: true);
            panel.ShowEmpty();
            ScheduleAnnouncement(Texts.T("media.panel.regionEmpty"));
            return;
        }
        // Restores, arrow navigation and explicit commands can bypass the selection notification.
        panel.MountPendingStage();
        MediaLibraryEntry entry = PanelEntry(row);
        string mediumKey = PanelVideoKey(entry);
        if (panel.Load.ShownKey != mediumKey)
        {
            panel.HoldMediaSideGeometry();
            panel.PlanMediaSideAspect(mediumKey, entry.DisplayAspect);
        }
        panel.BeginMetadataLoad();
        if (SetPanelBooruPictureTreatment(panel, row, resetReveal: !same) == BooruPreviewTreatment.Hide)
        {
            panel.ReleasePicture();
            panel.SetDetail(string.Empty);
            DescribePanel(panel, row);
            PanelTask = panel.MetadataTask;
            OfferPanelVideo(row);
            panel.ReleaseMediaSideGeometry();
            return;
        }
        // Tom (16.11.2026): the medium already shown (a larger frame, a changed fit limit, a rebuilt grid) keeps its picture: no load while it covers the
        // frame, otherwise a larger decode that swaps in place (ReaderMediaSidebarLoadState).
        (double Width, double Height) target = PanelTarget(panel, entry.DisplayAspect);
        ReaderMediaLoadTicket ticket = panel.Load.Begin(mediumKey, target);
        if (!ticket.UpToDate && !ticket.SameMedium)
            panel.SetImageVerification(entry is { Kind: SavedMediaKind.Image, Presence: MediaLibraryPresence.Present } ? null : true);
        DescribePanel(panel, row);
        OfferPanelVideo(row);
        // A refresh of the same medium (a larger frame, a changed setting) is no news for a screen reader: only another medium is announced.
        if (!same)
        {
            GalleryTagPanelPosition position = PanelPositionOf(row);
            ScheduleAnnouncement(Texts.T("media.panel.region", position.Number, position.Count,
                ReaderMediaSidebarRules.FileText(new CapturedAttachmentText(row.Name, entry.Length))));
        }
        if (ticket.UpToDate)
        {
            PanelTask = panel.MetadataTask;
            // Nothing to decode: only the gallery's fit limit may have changed (the picture's largest size); the pixel line comes from the shown picture.
            if (panel.Load.ShownSource is { } source)
            {
                panel.LimitPicture(ReaderMediaSidebarRules.MaximumDisplay(source.Width, _panelFit), ReaderMediaSidebarRules.MaximumDisplay(source.Height, _panelFit));
                _panelDimensions = MediaFactGrid.FormatDimensions(source.Width, source.Height);
                panel.SetDetail(_panelDimensions);
            }
            panel.ResumeMediaSideGeometry();
            return;
        }
        CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _panelLoading = loading;
        Task metadata = panel.MetadataTask;
        CancellationToken token = loading.Token;
        PanelTask = OpenActions.StartObserved(async () =>
        {
            try
            {
                await Task.WhenAll(metadata, LoadPanelAsync(panel, row, entry, mediumKey, ticket, target, metadata, token));
            }
            finally
            {
                if (ReferenceEquals(_panelLoading, loading) && !ticket.SameMedium) panel.CommitMediaSideGeometry();
            }
        }, "media.sidebar.load");
    }

    private void SetPanelRow(MediaLibraryTileRow? row)
    {
        bool changed = !SamePanelMediumOccurrence(_panelRow?.Entry, row?.Entry);
        bool revisionChanged = !changed && !SamePanelTagTarget(_panelRow?.Entry, row?.Entry);
        if (row == null) ResetPanelThreadTitle();
        _panelRow = row;
        if (changed)
        {
            _panelDescribed = null;
            _panelMetadata = null;
            if (row != null) _panel?.BeginMetadataLoad();
            _panelSavedVersion = null;
            if (_mediaMenuPresenter.Origin is { } anchor && (anchor == _panel?.Frame || anchor == _postDock?.StageBar.More))
                _mediaMenuPresenter.Invalidate();
            _panel?.InvalidateDecisionTarget();
        }
        else if (revisionChanged && _mediaMenuPresenter.Origin is { } anchor && (anchor == _panel?.Frame || anchor == _postDock?.StageBar.More))
        {
            _mediaMenuPresenter.Invalidate();
        }
        RefreshPanelPost();
    }

    private void DescribePanel(ReaderMediaSidebar panel, MediaLibraryTileRow row, bool inPlace = false, bool deferFacts = false)
    {
        MediaLibraryEntry entry = PanelEntry(row);
        bool alternate = PanelShowsAlternateVersion(row);
        _panelDescribed = DescribedState(panel, row);
        DescribePanelThread(panel, entry);
        string postLine = entry.PostId != null ? Texts.T("reader.postNumber", entry.PostId)
            : row.IsProviderMedium ? Texts.T("reader.postNumber", entry.BooruPostId!) : string.Empty;
        panel.Describe(postLine, entry.Name ?? row.Name, _panelDimensions, OpenGallery != null && entry.Presence == MediaLibraryPresence.Present,
            threadPosition: PanelPositionOf(row), savedBytes: entry.Length, mediumKey: PanelVideoKey(entry));
        bool Current() => !_lifetime.IsCancellationRequested && _panelShown && !_panelObscured
            && ReferenceEquals(_panelRow, row) && ReferenceEquals(_panelWanted, row) && entry == PanelEntry(row);
        panel.SetSavedVersion(_panelSavedVersion, version => SelectPanelSavedVersion(row, version), entry.IsDifferentSavedVersion);
        long query = _queryVersion, boundary = _stampBoundaryVersion;
        PresentPanelHeaderCommands(panel, row, entry);
        MediaLibraryEntryState? rowState = alternate ? null : row.State;
        bool labelKnown = rowState?.LabelKnown == true;
        bool LabelCurrent() => Current() && PanelOccurrenceIsCurrent(row) && SingleTagScopeIsCurrent(query, boundary)
            && !_selectionBusy && !panel.IsShowingStalePicture && panel.CanUseMediaActions && labelKnown && ExecuteMediaMenuActionAsync != null;
        // The projected row already carries the saved label. Publish it with the row, before deferred metadata.
        panel.ColorLabelEditor?.Configure(entry.Presence == MediaLibraryPresence.Present ? LabelCurrent : null, labelKnown,
            rowState?.Label, color => ExecuteMediaActionAsync(color == null ? "media.label.clear" : MediaLabelText.CommandId(color), entry, LabelCurrent),
            () => panel.VerifyImageActionAsync());
        bool MetadataAvailable(PanelMetadata result) => alternate
            || result.State is { Favorite: not MediaLibraryFlag.Unknown }
            || result.State is { RatingKnown: true } || result.State?.CanEditMediaTags == true;

        void PresentMetadata(PanelMetadata? result)
        {
            MediaLibraryEntryState? state = _panelMetadata = result?.State;
            panel.ConfigureFavorite(() => Current() && PanelFavoriteAvailable(),
                () => PendingFavorite?.Invoke(LatestPanelCommandEntry(entry)) ?? state?.Favorite == MediaLibraryFlag.Yes,
                () => ExecuteMediaActionAsync("favorites.toggle", LatestPanelCommandEntry(entry), Current));
            bool ratingKnown = state?.RatingKnown == true;
            panel.ConfigureRating(() => Current() && !IndexActionsBlocked && !_selectionBusy && ExecuteMediaMenuActionAsync != null && ratingKnown,
                () => state?.UserRating,
                value => ExecuteMediaActionAsync(value is int rating ? "media.rating.set-" + rating : "media.rating.clear", LatestPanelCommandEntry(entry), Current),
                readFailed: !alternate && entry.Presence == MediaLibraryPresence.Present && !ratingKnown);
            panel.SetTags(state?.CanEditMediaTags == true ? state.MediaTags : null, alternate ? MediaMenuReasons.Unavailable : TagsBlockedReason(entry, state));
            Func<bool> captured = CapturePanelCommandTarget(panel, row);
            panel.SetSectionTagTarget(captured, labelKnown ? rowState?.Label : null);
            panel.SetBottomTagTarget(!alternate && TagsBlockedReason(entry, state) == null
                ? MediaTagSubjects.Of(entry) : null, TagServices, () =>
            {
                TagContext context = QuickTagPopoverContext.ContextOf(entry, _shown, row.Index);
                return (TagPopoverOptions?.Invoke(context) ?? QuickTagPopoverOptions.Defaults(context)) with
                { ReadSourceTags = ReadBooruCatalog };
            }, captured, RefreshUserData);

            Func<bool> actionsCurrent = CapturePanelCommandTarget(panel, row);
            Func<Task>? post = entry.PostId != null && ShowInThread is { } show
                ? () => actionsCurrent() ? show(LatestPanelCommandEntry(entry)) : Task.CompletedTask : null;
            bool fromThread = entry.SourceKind == MediaSourceKind.Imageboard;
            Uri? providerUrl = entry.BooruPostId == null ? null : ProviderPostUrl(entry);
            panel.SetBottomActions(new(
                Location: fromThread || providerUrl != null ? () => UsePanelSourceLinkAsync(copy: false) : null,
                Post: post,
                Folder: entry.Presence == MediaLibraryPresence.Present && ExecuteMediaMenuActionAsync != null
                    ? () => RunMediaCommandOnPanelAsync("media.show-in-folder", panel, row) : null,
                CopyLink: fromThread || providerUrl != null ? () => UsePanelSourceLinkAsync(copy: true) : null),
                entry.PostId ?? entry.BooruPostId);

            async Task UsePanelSourceLinkAsync(bool copy)
            {
                if (!actionsCurrent()) return;
                string? address = providerUrl?.AbsoluteUri;
                if (fromThread)
                {
                    address = (await ReadArchiveLinkSummaryAsync(entry.Thread, _lifetime))?.Url;
                    if (copy && entry.PostId is { } postId)
                        address = PostMenuText.Link(entry.Thread, address, postId) ?? address;
                }
                if (!actionsCurrent() || !Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")) return;
                if (copy) await MenuClipboard.CopyAsync(panel, uri.AbsoluteUri);
                else await ExternalLauncher.OpenAsync(uri.AbsoluteUri);
            }
            panel.PresentStageFileLocation(entry is { Presence: MediaLibraryPresence.Present, Directory: { } directory, Name: { } name }
                ? System.IO.Path.Combine(directory, name) : null, TimestampText.Detail(entry.LastCapturedAt));
            panel.SetSourceFacts(row.ThreadLabel, null, SourcePostedFact(entry.PostedAt), entry.Length, null, null,
                provenance: MediaProvenanceText.Summary(null, entry.IsPreviewOnly), hash: entry.Sha256, previewOnly: entry.IsPreviewOnly);
        }

        // The row already carries its projected state: publish it as final, without a read, a worker hop or the notice delay for an unavailable result.
        // A new medium still presents on a later turn (as the read did), so the picture and the header settle first.
        PanelMetadata immediate = new(rowState);
        // A different medium keeps the previous layout until its metadata arrives (as the read did).
        if (!inPlace && !panel.IsReadingMetadata) panel.BeginMetadataLoad();
        panel.ApplyProjectedMetadata(MetadataAvailable(immediate) ? immediate : null, Current, PresentMetadata,
            deferFacts || !inPlace, _lifetime);
    }

    private void PresentPanelHeaderCommands(ReaderMediaSidebar panel, MediaLibraryTileRow row, MediaLibraryEntry entry)
    {
        if (!panel.IsLocalPictureExposed || _panelObscured)
        {
            panel.DescribeMediaHeader(null);
            panel.SetStageHeaderCommands();
            return;
        }
        long query = _queryVersion, boundary = _stampBoundaryVersion;
        bool Current() => CanRunPanel && !_panelObscured && ReferenceEquals(_panelRow, row)
            && ReferenceEquals(_panelWanted, row) && entry == PanelEntry(row) && SingleTagScopeIsCurrent(query, boundary)
            && !panel.IsShowingStalePicture && panel.IsLocalPictureExposed;
        Action? read = entry.SourceKind == MediaSourceKind.Imageboard && entry.Thread.Thread != null && ShowInThread is { } showThread
            ? OriginLinkMenus.Guard(Current, () => OpenActions.Start(() => showThread(entry), "gallery.show-in-thread")) : null;
        Action? filter = entry.SourceKind == MediaSourceKind.Imageboard && entry.Thread.Thread != null
            ? OriginLinkMenus.Guard(Current, () => ShowOnlyThread(entry.Thread, ThreadTitlePresentation.ForEntry(entry, _panelThreadTitle))) : null;
        panel.SetStageHeaderCommands(read, filter);
        string title = ThreadTitlePresentation.ForEntry(entry, _panelThreadTitle);
        if (entry.SourceKind != MediaSourceKind.Imageboard)
        {
            panel.DescribeMediaHeader(title);
            return;
        }
        panel.DescribeMediaHeader(null, PanelBoardLink(entry.Thread, Current), PanelThreadLink(entry, title, Current, read, filter), title,
            postLabel: entry.PostId is { } postId ? "#" + postId : null);
    }

    private sealed record PanelMetadata(MediaLibraryEntryState? State);
    private MediaLibraryEntry PanelEntry(MediaLibraryTileRow row) =>
        PanelShowsAlternateVersion(row) && _panelSavedVersion is { } version
            ? row.Entry with
            {
                Directory = version.Key.Directory, AssetId = version.Key.AssetId, Sha256 = version.Asset.Sha256,
                Length = version.Asset.Length, Name = version.Asset.OriginalFileName ?? version.Asset.RequestedFileName,
                Kind = version.Kind, Historical = version.Historical,
                AttachmentRevisionKey = version.AttachmentResolution?.Binding?.Reference.RevisionKey,
                LocalSlot = version.LocalTagEligible ? version.Asset.RequestedFileName : null,
                IsDifferentSavedVersion = version.IsDifferentSavedVersion,
                DisplayAspect = null
            }
            : row.Entry;

    private bool PanelShowsAlternateVersion(MediaLibraryTileRow row) =>
        ReferenceEquals(row, _panelRow) && _panelSavedVersion is { } version
        && (row.Entry.Directory != version.Key.Directory || row.Entry.AssetId != version.Key.AssetId);

    private void SelectPanelSavedVersion(MediaLibraryTileRow row, GalleryEntry version)
    {
        if (!ReferenceEquals(_panelRow, row) || !ReferenceEquals(_panelWanted, row)
            || !CanRunPanel || _panelObscured || _panelSavedVersion?.Key == version.Key
            || AllowsThumbnail(row.Tile, waitForProfile: false) != true) return;
        _panelSavedVersion = version;
        _panelDimensions = string.Empty;
        _mediaMenuPresenter.Invalidate();
        _panel?.InvalidateDecisionTarget();
        RefreshPanel();
    }

    internal static string? SourcePostedFact(DateTimeOffset? postedAt) => TimestampText.Detail(postedAt);

    private bool PanelFavoriteAvailable() => !_lifetime.IsCancellationRequested && ExecuteMediaMenuActionAsync != null
        && _panelRow is { Entry.Presence: MediaLibraryPresence.Present } row && _panelMetadata is { Favorite: not MediaLibraryFlag.Unknown }
        && !PanelShowsAlternateVersion(row);

    // The frame's size in physical pixels; before the first layout an estimate from the configured width and the window height.
    private (double Width, double Height) PanelTarget(ReaderMediaSidebar panel, double? aspect = null)
    {
        Size frame = panel.Frame.Bounds.Size;
        if (frame.Width < 1 || frame.Height < 1)
        {
            double height = TopLevel.GetTopLevel(this)?.ClientSize.Height ?? 720;
            frame = new Size(Math.Max(1, _layout.PanelWidth - 32), Math.Max(1, height - 200));
        }
        if (!panel.IsBottomDock && aspect is > 0 && panel.Bounds.Height > DockStageMetrics.BandHeight)
        {
            double width = Math.Max(frame.Width, panel.Bounds.Width);
            frame = new Size(width, Math.Min(width / aspect.Value, panel.Bounds.Height - DockStageMetrics.BandHeight));
        }
        return ReaderMediaSidebarRules.PhysicalTarget(frame, TopLevel.GetTopLevel(panel)?.RenderScaling ?? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    // The light entry of a tile for the decoder and the video player: the manifest of its directory and the asset the index describes (the same check as
    // the tile's preview: bytes that no longer match the index are not shown). The decode and the player verify the file themselves; the thread is not read.
    private async Task<GalleryEntry?> ResolvePanelEntryAsync(MediaLibraryEntry entry, CancellationToken token)
    {
        if (entry.Presence != MediaLibraryPresence.Present || entry.Directory == null || entry.AssetId == null) return null;
        if (entry.HasSavedVersionChoices)
        {
            IReadOnlyList<GalleryEntry> resolved = await MediaLibraryGallery.ResolveAsync([entry], _openReader, OpenManifestAsync, token);
            return resolved.FirstOrDefault(item => MediaTileThumbnails.Matching(item.Manifest, entry) != null);
        }
        MediaAssetSnapshot manifest = await OpenManifestAsync(entry.Directory, token);
        MediaAssetReference? asset = MediaTileThumbnails.Matching(manifest, entry);
        return asset == null ? null : new GalleryEntry(new GalleryAssetKey(entry.Thread, manifest.Directory, asset.AssetId), manifest, asset, null, null,
            !asset.IsCurrent, entry.Unassigned);
    }

    private Task LoadPanelAsync(ReaderMediaSidebar panel, MediaLibraryTileRow row, MediaLibraryEntry targetEntry, string key, ReaderMediaLoadTicket ticket,
        (double Width, double Height) target, Task metadata, CancellationToken token)
    {
        bool protectedPreview = row.Tile.Occurrences.Any(IsProviderThumbnail);
        bool Current() => IsCurrentPanelRequest(ticket.Request) && _panelRow is { } shown
            && SamePanelTagTarget(targetEntry, PanelEntry(shown));
        ReaderMediaSidebarImageLoad load = new(panel, key, ticket, _panelFit, Current, token);
        return load.RunAsync(async ct =>
        {
            if (protectedPreview && !await AuthorizePictureAsync(ct))
                return new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable");
            GalleryEntry? entry = await ResolvePanelEntryAsync(targetEntry, ct);
            ct.ThrowIfCancellationRequested();
            if (!Current()) return new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable");
            if (entry == null)
            {
                if (targetEntry.Presence == MediaLibraryPresence.Present) panel.SetImageVerification(false);
                return new ReaderMediaSidebarContent.Unavailable("archive.notSaved");
            }
            BindPanelLocalPreview(panel, row, BooruPreviewTreatmentForTile(row.Tile), entry);
            if (entry.AttachmentResolution?.SavedVersions is { Count: > 1 })
            {
                _panelSavedVersion = entry;
                panel.SetSavedVersion(entry, version => SelectPanelSavedVersion(row, version));
            }
            if (!ticket.SameMedium && !panel.IsBottomDock)
            {
                await PreparePanelPostLayoutAsync(ct);
                await metadata;
                ct.ThrowIfCancellationRequested();
                if (!Current()) return new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable");
            }
            if (entry.Kind == SavedMediaKind.Image)
            {
                if (!ticket.SameMedium && !panel.IsBottomDock && targetEntry.DisplayAspect == null
                    && await ReadPanelImageAspectAsync(entry, ct) is { } aspect && Current())
                {
                    panel.PlanMediaSideAspect(key, aspect);
                    target = PanelTarget(panel, aspect);
                }
                if (panel.BeforePreviewDecodeForTests is { } beforeDecode) await beforeDecode(entry.Asset.Path, ct);
                if (protectedPreview && !await AuthorizePictureAsync(ct))
                    return new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable");
                return await load.ReadImageAsync(entry, new(target.Width, target.Height), ct);
            }
            if (entry.Kind == SavedMediaKind.Video)
            {
                if (!panel.IsBottomDock && VideoPosterCache.TryGetInfo(entry.Asset, out var videoInfo)
                    && MediaLibraryEntry.AspectOf((int)videoInfo.Width, (int)videoInfo.Height) is { } aspect)
                {
                    panel.PlanMediaSideAspect(key, aspect);
                    target = PanelTarget(panel, aspect);
                }
                if (protectedPreview && !await AuthorizePictureAsync(ct))
                    return new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable");
                int width = (int)target.Width, height = (int)target.Height;
                Bitmap? bitmap = await MediaTileThumbnails.LoadPosterAsync(entry.Manifest, entry.Asset, PosterCacheDirectory, width, height,
                    MediaTileThumbnails.PosterKey(entry.Asset, width, height), ct, prioritizeInput: true);
                if (Current() && !ct.IsCancellationRequested) panel.SetBottomVideoEntry(key, entry);
                if (bitmap != null) return new ReaderMediaSidebarContent.Picture(bitmap, MediaTileThumbnails.Release, Playable: true);
            }
            return entry.Kind == SavedMediaKind.Video && targetEntry.IsDifferentSavedVersion && _panelVideo?.IsOffered == true
                ? new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable", string.Empty)
                : new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable");
        }, picture =>
        {
            if (!panel.IsBottomDock && picture.Source is { Width: > 0, Height: > 0 } size)
                panel.PlanMediaSideAspect(key, (double)size.Width / size.Height);
            _panelDimensions = picture.Source is { } source ? MediaFactGrid.FormatDimensions(source.Width, source.Height) : string.Empty;
            panel.SetDetail(_panelDimensions);
        }, authorizePicture: protectedPreview ? AuthorizePictureAsync : null);

        async Task<bool> AuthorizePictureAsync(CancellationToken ct)
        {
            while (Current() && !ct.IsCancellationRequested)
            {
                bool? allowed = AllowsThumbnail(row.Tile, waitForProfile: false);
                if (allowed == false) return false;
                if (allowed == true)
                {
                    SetPanelBooruPictureTreatment(panel, row, resetReveal: false);
                    return true;
                }

                // A profile write can overlap the decode. Keep its pixels offscreen and recheck on return.
                if (!await Task.Run(() => AllowsThumbnail(row.Tile, waitForProfile: true) == true, ct)) return false;
            }
            return false;
        }
    }

    private void ScheduleAnnouncement(string text)
    {
        _panelAnnouncement = text;
        DispatcherTimer timer = _panelAnnounceTimer ??= CreatePanelTimer(() =>
        {
            if (CanRunPanel && !_panelObscured) _panel?.Announce(_panelAnnouncement, includeTitleInName: _panelRow != null);
        });
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(ReaderMediaSidebarRules.AnnounceDelayMs);
        timer.Start();
    }

    // ---- the video -------------------------------------------------------------------------------------------------------------------

    internal static string PanelVideoKey(MediaLibraryEntry entry) => string.Join("\n", entry.Thread, entry.Directory, entry.AssetId,
        entry.MediaId, entry.Variant, entry.Sha256, entry.Length);

    /// <summary>The panel shows this tile (or none): a saved video offers inline playback in the panel; any other medium gives a player back.</summary>
    private void OfferPanelVideo(MediaLibraryTileRow? row)
    {
        if (_panelVideoStopping || _panel is not { } panel || (row != null && !CanRunPanel)) return;
        MediaLibraryEntry? entry = row == null ? null : PanelEntry(row);
        bool showPreview = row is not null && BooruPreviewTreatmentForTile(row.Tile) == BooruPreviewTreatment.Show;
        bool offered = _panelShown && entry != null && showPreview
            && MediaPanelKeys.CanOfferVideo(_panelVideoController.Options.Enabled,
            entry.Presence == MediaLibraryPresence.Present && entry.Directory != null && entry.AssetId != null, entry.Kind == SavedMediaKind.Video);
        ReaderInlineVideoSlot? slot = offered ? EnsurePanelVideo(panel) : _panelVideo;
        if (!showPreview && slot?.Player is { } protectedPlayer)
            protectedPlayer.IsVisible = false;
        slot?.Offer(offered ? _panelVideoController : null, offered ? PanelVideoKey(entry!) : null,
            offered ? token => ResolvePanelBooruVideoAsync(row!, token) : null, row?.Name ?? string.Empty, offered ? StartOpenPanelMedia : null);
        panel.SingleClickActs = row != null;
        panel.SetVideoFrameAspect(entry?.Kind == SavedMediaKind.Video
            ? panel.DockPosterAspect
                ?? entry.DisplayAspect
                ?? InspectorPostMediaLayout.Aspect(_panelLocalPreviewAsset?.Attachment?.Width, _panelLocalPreviewAsset?.Attachment?.Height)
                ?? InspectorPostMediaLayout.DefaultVideoAspect
            : null);
        SchedulePanelVideoAutoplay(offered ? PanelVideoKey(entry!) : null);
    }

    private async Task<GalleryEntry?> ResolvePanelBooruVideoAsync(MediaLibraryTileRow row, CancellationToken token)
    {
        bool Current() => CanRunPanel && !_panelObscured && ReferenceEquals(_panelRow, row) && _panel?.IsLocalPictureExposed != false
            && BooruPreviewTreatmentForTile(row.Tile) == BooruPreviewTreatment.Show
            && AllowsThumbnail(row.Tile, waitForProfile: false) == true;
        if (!Current()) return null;
        GalleryEntry? entry = await ResolvePanelEntryAsync(PanelEntry(row), token);
        return Current() ? entry : null;
    }

    private void RefreshPanelBooruTreatment()
    {
        if (_panel is not { } panel || _panelRow is not { } row || !row.Tile.Occurrences.Any(IsProviderThumbnail))
            return;
        if (SetPanelBooruPictureTreatment(panel, row, resetReveal: true) == BooruPreviewTreatment.Hide)
        {
            CancelPanelLoad();
            panel.ReleasePicture();
            _panelDimensions = string.Empty;
            panel.SetDetail(string.Empty);
        }
        else if (ReferenceEquals(_panelWanted, row) && panel.Shown is null) RequestPanel(row);
        OfferPanelVideo(row);
    }

    private BooruPreviewTreatment SetPanelBooruPictureTreatment(ReaderMediaSidebar panel, MediaLibraryTileRow row, bool resetReveal)
    {
        BooruPreviewTreatment treatment = BooruPreviewTreatmentForTile(row.Tile);
        panel.SetBooruPictureTreatment(treatment, resetReveal,
            () => !_lifetime.IsCancellationRequested && ReferenceEquals(_panelRow, row)
                && BooruPreviewTreatmentForTile(row.Tile) == BooruPreviewTreatment.Blur
                && AllowsThumbnail(row.Tile, waitForProfile: false) == true);
        BindPanelLocalPreview(panel, row, treatment);
        return treatment;
    }

    private (string Target, LocalPreviewIdentity Identity, BooruPreviewTreatment Treatment)? _panelLocalPreviewBinding;
    private GalleryEntry? _panelLocalPreviewAsset;

    private void ResetPanelLocalPreview()
    {
        if (_panelLocalPreviewBinding is null) return;
        _panelLocalPreviewBinding = null;
        _panelLocalPreviewAsset = null;
        _panel?.BindLocalPicture(null);
    }

    private void BindPanelLocalPreview(ReaderMediaSidebar panel, MediaLibraryTileRow row, BooruPreviewTreatment treatment,
        GalleryEntry? resolved = null)
    {
        if (_localPreviewPolicy is null || treatment != BooruPreviewTreatment.Show)
        {
            ResetPanelLocalPreview();
            return;
        }
        MediaLibraryEntry entry = PanelEntry(row);
        string target = PanelVideoKey(entry);
        if (_panelLocalPreviewBinding?.Target != target)
        {
            if (_localPreviewPolicy.IsActive && panel.Load.ShownKey is { } shown && shown != target) panel.ReleasePicture();
            _panelLocalPreviewAsset = null;
        }
        _panelLocalPreviewAsset = resolved ?? _panelLocalPreviewAsset;
        LocalPreviewIdentity identity = _panelLocalPreviewAsset is { } asset
            ? LocalPreviewIdentity.FromEntry(asset)
            : new(entry.Directory is { } directory && entry.AssetId is { } id ? new GalleryAssetKey(entry.Thread, directory, id) : null,
                entry is { Sha256: { } sha, Length: { } length } ? new LocalPreviewVersion(sha, length) : null);
        var binding = (target, identity, treatment);
        if (_panelLocalPreviewBinding == binding) return;
        _panelLocalPreviewBinding = binding;
        panel.BindLocalPicture(new LocalPreviewBinding(identity, treatment, () => CanRunPanel && !_panelObscured
            && _panelRow is { } current && _panelLocalPreviewBinding?.Target == target
            && BooruPreviewTreatmentForTile(current.Tile) == BooruPreviewTreatment.Show
            && AllowsThumbnail(current.Tile, waitForProfile: false) == true), _panelVideo);
    }

    private void OnLocalPanelExposureChanged()
    {
        if (_panel is { IsLocalPictureExposed: false } masked)
        {
            masked.DescribeMediaHeader(null);
            masked.SetStageHeaderCommands();
            masked.StageBar?.SetPosition(0, 0, null);
            _panelVideo?.Player?.DismissScrubPreview();
            _panelAutoplay?.Stop();
        }
        else if (_panel is { } panel && _panelRow is { } row && !_panelObscured)
        {
            MediaLibraryEntry entry = PanelEntry(row);
            PresentPanelHeaderCommands(panel, row, entry);
            PresentPanelStagePosition(row);
            OfferPanelVideo(row);
        }
    }

    // The panel is a viewer like the reader's sidebar: its video starts by itself (the shared "Autoplay videos in the media sidebar", default on)
    // once the selection rested, and only for a medium that was not started this way before (a refresh of the same tile starts nothing).
    private DispatcherTimer? _panelAutoplay;
    private string? _panelAutoplayKey, _panelAutoplayDone;

    private void SchedulePanelVideoAutoplay(string? key)
    {
        _panelAutoplay?.Stop();
        _panelAutoplayKey = key;
        if (key == null) { _panelAutoplayDone = null; return; }
        if (_panelVideoStopping || !CanRunPanel
            || key == _panelAutoplayDone || _panelVideo is not { CanAutoplay: true, IsLive: false }
            || !ReaderInlineVideoRules.ShouldAutoplayViewer(_panelVideoController.Options, _panelShown && !_panelObscured)) return;
        DispatcherTimer timer = _panelAutoplay ??= new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ReaderInlineVideoRules.AutoplayDelayMs);
        timer.Tick -= OnPanelAutoplayTick;
        timer.Tick += OnPanelAutoplayTick;
        timer.Start();
    }

    private void OnPanelAutoplayTick(object? sender, EventArgs e)
    {
        _panelAutoplay?.Stop();
        if (_panelVideoStopping || !CanRunPanel || _panelObscured || _panelAutoplayKey == null
            || _panelVideo is not { CanAutoplay: true, IsLive: false } video
            || !ReaderInlineVideoRules.ShouldAutoplayViewer(_panelVideoController.Options, shown: true)) return;
        _panelAutoplayDone = _panelAutoplayKey;
        OpenActions.Start(() => video.AutoplayAsync(), "media.sidebar.autoplay");
    }

    /// <summary>Every panel player pauses (e.g. the gallery opens over the page); pending starts are cancelled.</summary>
    internal Task PausePanelVideo()
    {
        _panelAutoplay?.Stop();
        return _panelVideo is { ActivationTask.IsCompleted: false } starting
            ? Task.WhenAll(starting.ReleaseAsync(), _panelVideoController.PauseAllAsync())
            : _panelVideoController.PauseAllAsync();
    }

    /// <summary>Every panel player is given back (the panel hides, the page ends).</summary>
    internal Task ReleasePanelVideos()
    {
        _panelAutoplay?.Stop();
        _panelVideo?.SuppressAutoplay();
        Task slot = _panelVideo?.ReleaseAsync() ?? Task.CompletedTask;
        return Task.WhenAll(slot, _panelVideoController.ReleaseAllAsync());
    }

    internal Task ReleasePanelVideosForTrashAsync()
    {
        CancelPanelLoad();
        Task activation = _panelVideo?.ActivationTask ?? Task.CompletedTask;
        return Task.WhenAll(ReleasePanelVideos(), activation, PanelTask);
    }

    internal Func<Task>? CapturePanelVideoResumeAfterTrash()
    {
        if (_panelVideo?.Player?.IsPlaybackRequested != true || _panelRow is not { } row) return null;
        return () => CanRunPanel && !_panelObscured && ReferenceEquals(row, _panelRow)
            ? _panelVideo?.PlayAsync() ?? Task.CompletedTask
            : Task.CompletedTask;
    }

    /// <summary>Application shutdown: seals the panel against new starts, joins any in-flight activation and waits for every release.</summary>
    internal Task ReleasePanelVideosForShutdown()
    {
        ClearPanelPostReads();
        _panelVideoStopping = true;
        _panelAutoplay?.Stop();
        Task slot = _panelVideo?.CloseForShutdownAsync() ?? Task.CompletedTask;
        return Task.WhenAll(slot, _panelVideoController.CloseForShutdownAsync());
    }

    private void OnPanelPictureActivated() => StartOpenPanelMedia();

    // ---- opening, closing ------------------------------------------------------------------------------------------------------

    /// <summary>"Open in gallery" (or a double-click in the panel): the gallery at the panel's medium, the same path as Enter on the tile.</summary>
    internal Task OpenPanelMediaAsync()
    {
        if (_panelRow is not { } row) return Task.CompletedTask;
        MediaLibraryEntry entry = PanelEntry(row);
        if (row.Index >= 0) return OpenRowAsync(row, entry);
        if (OpenGallery is not { } open || !CanRunPanel || _panelObscured || !AllowsPanelPostThread(entry.Thread))
            return Task.CompletedTask;
        _ = PausePanelVideo();
        return open([entry], 0);
    }

    // Every click, key and menu entry starts the open through the shared safe path: a failure is shown in the error banner, never lost in a discarded task.
    private void StartOpenPanelMedia() => OpenActions.Start(OpenPanelMediaAsync, "media.panel.open");

    /// <summary>The cross: the panel is turned off in the layout (saved); the focus goes back to the grid.</summary>
    internal void ClosePanel()
    {
        if (!PanelEnabled) return;
        if (_panel?.IsKeyboardFocusWithin == true || _panelHandle.IsFocused) FocusGrid();
        ApplyLayout(WithPanelEnabled(false));
    }

    // ---- keys and the menu -----------------------------------------------------------------------------------------------------------

    private void OnPanelGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (!TryDismissPanelTagEditor(e) && !TryRoutePanelPostKey(e)) TryRoutePanelKey(e, fromPanel: false);
    }

    internal bool TryDismissPanelTagEditor(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None
            || e.Source is not Visual source || !source.GetSelfAndVisualAncestors().Contains(this)
            || _panel?.InvalidateTagEditor() != true) return false;
        e.Handled = true;
        return true;
    }

    internal bool TryDismissPanelOverlay(KeyEventArgs e)
    {
        if (TryDismissPanelTagEditor(e)) return true;
        if (!_panelShown || _panel is not { UsesCompactStage: true } panel
            || e.Source is not Visual source || !panel.IsVisualAncestorOf(source) && !ReferenceEquals(panel, source)
            || MediaStageBar.IsPositionEditor(source)) return false;
        return panel.TryDismissFlyout();
    }

    private void OnPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (InlineLinkText.Owns(e.Source) && (e.Key == Key.Enter || ContextClick.IsKey(e))) return;
        if (_postDock?.OwnsPostSource(e.Source) != true && _panel?.StageBar?.RoutePositionKey(e) == true) return;
        if (_panel?.IsInlineTagSource(e.Source) == true) return;
        _panelPointerContext.Reset(); // a key ends a pointer gesture whose release never came
        if (TryDismissPanelTagEditor(e) || TryRoutePanelPostKey(e)) return;
        if (_panel?.IsStageSectionSource(e.Source) == true || e.Source is PanelResizeGrip) return;
        if (_panelShown && _panel is { } panel && _panelRow is { } row && ContextClick.IsKey(e) && OwnsPanelMenu(e.Source, panel))
        {
            if (panel.IsShowingStalePicture) { ContextClick.RejectKeyPress(panel, e); return; }
            e.Handled = true;
            OpenSharedMediaMenu(row, panel.Frame, _panelVideo, keyboard: true);
            ContextClick.ConsumeOpeningKeyRelease(_mediaMenuPresenter.Menu, e.Key);
            return;
        }
        if (!e.Handled && _panel?.StageBar?.RouteRatingKey(e) == true) { e.Handled = true; return; }
        if (!TryRoutePanelKey(e, fromPanel: true) && !TryStepPanelStage(e)) TryRoutePanelPageKey(e);
    }

    private bool TryStepPanelStage(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || !_panelShown || _panel is not { } panel
            || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)) return false;
        if (!ReferenceEquals(e.Source, panel) && !ReferenceEquals(e.Source, panel.Frame)
            && !(panel.StageBar is { } bar && (ReferenceEquals(e.Source, bar.Position)
                || e.Source is Button button && ReferenceEquals(button.Parent, bar)))) return false;
        e.Handled = true;
        StepMediaStage(e.Key == Key.Right ? 1 : -1);
        return true;
    }

    private bool OwnsPanelMenu(object? source, ReaderMediaSidebar panel) =>
        (_panelRow == null || !PanelShowsAlternateVersion(_panelRow)) && !InlineLinkText.Owns(source)
        && !IsNativeContextSource(source) && !panel.IsInfoMenuSource(source)
        && _postDock?.OwnsPostSource(source) != true
        && (!ItemActivation.IsOwnedByInteractivePart(source, panel) || panel.IsMediaSurfaceSource(source, _panelVideo));

    private bool TryRoutePanelKey(KeyEventArgs e, bool fromPanel)
    {
        if (e.Handled || ShortcutService.IsCapturing || !_panelShown || _lifetime.IsCancellationRequested) return false;
        // With the focus in the panel, M / U / F act on the medium it shows (in the grid they act on the selection: OnGridKeyDown).
        if (fromPanel && TryRoutePanelFavoriteKey(e)) return true;
        MediaPanelKeyRoute route = MediaPanelKeys.Route(e.Key, e.KeyModifiers, id => CommandBindings.Matches(e, id), _panelShown,
            _panelVideo is { IsOffered: true }, CommandRouter.IsNativeInput(e.Source, e.Key), fromPanel);
        switch (route.Kind)
        {
            case MediaPanelKeyKind.Video:
                e.Handled = true;
                _ = _panelVideo!.ExecuteAsync(route.Action);
                return true;
            default:
                return false;
        }
    }

    // The panel's own right click, anywhere in it (picture, video row, header line with its buttons, the edge around the card), and the Menu key: the same
    // media menu as the tile's, with the playback group on top for a video. The press itself opens the menu; the ContextRequested that Avalonia 12 sends while
    // it processes the release of that click is consumed once. The flag lives from the press until that release is through (a click lasts far longer than a
    // Background tick: a flag dropped right after the press let the release open a second menu over the first).
    private void OnPanelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _panelPointerContext.BeginPress(); // each press starts its own gesture
        _panelMiddleClick.Cancel();
        if (e.Handled || _lifetime.IsCancellationRequested || _panel is not { } panel || _panelRow is not { } row) return;
        Point position = e.GetPosition(panel);
        if (!ContextClick.IsPress(e, panel)
            && e.GetCurrentPoint(panel).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
            && _panelVideo?.Player is { } livePlayer
            && e.Source is Visual source && (ReferenceEquals(source, livePlayer) || livePlayer.IsVisualAncestorOf(source))
            && panel.IsCurrentMediaSurface(source, position, _panelVideo))
        {
            panel.Frame.Focusable = true;
            panel.Frame.Focus();
        }
        if (!PanelShowsAlternateVersion(row) && MiddleClickTracker.IsPress(e, panel) && panel.IsCurrentMediaSurface(e.Source, position, _panelVideo))
            _panelMiddleClick.Pressed(row);
        if (!ContextClick.IsPress(e, panel) || !OwnsPanelMenu(e.Source, panel)) return;
        if (!panel.IsShowingStalePicture)
        {
            panel.Frame.Focusable = true;
            panel.Frame.Focus();
            OpenSharedMediaMenu(row, panel.Frame, _panelVideo);
        }
        _panelPointerContext.MenuOpenedByPress(ContextClick.Button(e, panel));
        e.Handled = true;
    }

    // The release of that right click: the request Avalonia sends with it comes through the handlers after this one, so the flag ends on the next tick.
    private void OnPanelPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _panelPointerContext.Released(e.InitialPressMouseButton);
        // The stale poster receives the click itself. Its release cannot activate the new
        // medium, so the slot's play button never gets a chance to return focus.
        if (!e.Handled && e.InitialPressMouseButton == MouseButton.Left && e.KeyModifiers == KeyModifiers.None
            && _panel is { IsShowingStalePicture: true } pending && ReferenceEquals(e.Source, pending.Picture)
            && _panelVideo?.IsOffered == true)
            FocusGridAfterPointerPlay();
        if (!MiddleClickTracker.IsRelease(e)) return;
        MediaLibraryTileRow? row = !e.Handled && _panelShown && !_panelObscured && _panel is { } panel
            && panel.IsCurrentMediaSurface(MiddleClickTracker.HitAt(e, panel), e.GetPosition(panel), _panelVideo) ? _panelRow : null;
        if (!_panelMiddleClick.Released(row) || row == null) return;
        e.Handled = true;
        OpenActions.Start(() => RunMediaCommandOnTileAsync("media.open-external", row), "media.panel.middleClick");
    }

    private void OnPanelContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || _panel is not { } panel || !OwnsPanelMenu(e.Source, panel)) return;
        if (_panelPointerContext.TryConsume() || panel.IsShowingStalePicture) { e.Handled = true; return; }
        if (_panelRow is not { } row) return;
        bool keyboard = !e.TryGetPosition(panel, out _);
        if (!keyboard)
        {
            panel.Frame.Focusable = true;
            panel.Frame.Focus();
        }
        OpenSharedMediaMenu(row, panel.Frame, _panelVideo, keyboard);
        e.Handled = true;
    }
}
