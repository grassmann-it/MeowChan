using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Favorites;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Theming;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Desktop.Feedback;

namespace MeowChan;

// The media sidebar of the large reader (R8) and, when chosen ("Always"), of the archive view. In the large reader the detached reader
// pane sits in a frame grid with the sidebar and a splitter beside it (left or right); in the archive view the reader pane itself holds
// them beside the posts and reader header. One sidebar moves between the two hosts, always while hidden. It
// follows the selected post (throttled while ↑/↓ is held), decodes through the gallery's decode API and cache (GalleryImageCache: no
// second decoder, no memory outside its budget; posters through the reader's ThumbnailDecodeGate), preloads the neighbouring posts in
// the background and announces the medium politely. While it is shown, it is the one surface that presents the focused media enlarged
// (FocusedMediaPresentedElsewhere), so the inline enlargement of the card steps back.
public partial class ArchivePage
{
    private Grid? _largeReaderFrame;
    private ReaderMediaSidebar? _mediaSidebar;
    private ScrollViewer? _sidebarPostDetail;
    private PanelResizeGrip? _mediaSidebarSplitter;
    // Where the sidebar sits now: the large reader's frame or the archive view's reader pane (null until it was first needed).
    private Grid? _mediaSidebarHost;
    private bool _mediaSidebarAtTop;
    private bool _mediaSidebarShown, _mediaSidebarRight, _mediaSidebarAtBottom, _mediaSidebarDirty, _movingMediaSidebar;
    private DeferredLayoutUpdate? _mediaSidebarLayoutUpdate;
    // Width and height eligibility are local to each host and survive an explicit visibility toggle.
    private readonly AdaptiveMediaDockState _archiveMediaSidebarDockState = new();
    private readonly AdaptiveMediaDockState _largeMediaSidebarDockState = new();
    private AdaptivePanelDock? _sidebarDock;
    private double _mediaSidebarAppliedWidth = double.NaN;
    private AdaptiveMediaDockState ActiveMediaSidebarDockState => _largeReader ? _largeMediaSidebarDockState : _archiveMediaSidebarDockState;
    private int _paneSplitColumn = 2;
    private IDisposable? _frameTabScope;
    private Grid? _largeReaderTabScope;
    private readonly ReaderMediaFollowThrottle _sidebarThrottle = new();
    private DispatcherTimer? _sidebarFollowTimer, _sidebarAnnounceTimer;
    private CancellationTokenSource? _sidebarLoading;
    private CancellationTokenSource? _sidebarStripLoading;
    // The view owns request identities and decoded sizes; the page keeps the shown picture's detail line for a same-medium refresh.
    private string? _sidebarPostKey;
    private int _sidebarIndex;
    private (ArchivedThreadView Thread, ArchivePostRow Post, ArchiveAttachmentRow Attachment)? _displayedSidebarMedium;
    private string _sidebarShownDetail = string.Empty;
    private string _sidebarAnnouncement = string.Empty;
    private GalleryFitPreferences _sidebarFit = new();

    /// <summary>The gallery's fit limit, which the sidebar's picture follows (it never enlarges more than the gallery's Fit would).</summary>
    internal GalleryFitPreferences ReaderMediaSidebarFit
    {
        get => _sidebarFit;
        set
        {
            if (_sidebarFit == value) return;
            bool limitChanged = _sidebarFit.PreviewMaximumPixels != value.PreviewMaximumPixels;
            _sidebarFit = value;
            if (limitChanged && _mediaSidebar?.Load.ShownSource is { } source && (long)source.Width * source.Height > value.PreviewMaximumPixels)
                _mediaSidebar.ShowUnavailable(Texts.T("archive.tooLarge"));
            if (_mediaSidebarShown) RefreshMediaSidebar();
        }
    }

    /// <summary>The sidebar view (smoke seam); null until the large reader was opened once or the archive view showed it.</summary>
    internal ReaderMediaSidebar? MediaSidebar => _mediaSidebar;
    internal bool IsInlineMediaTagSource(object? source) => _mediaSidebar?.IsInlineTagSource(source) == true;
    /// <summary>Whether the sidebar is on screen now (switched on for this view, the reader wide or tall enough).</summary>
    internal bool IsMediaSidebarShown => _mediaSidebarShown;
    /// <summary>Whether the sidebar is currently docked at the bottom of the reader host rather than on the side.</summary>
    internal bool IsMediaSidebarAtBottom => _mediaSidebarShown && _mediaSidebarAtBottom && !_mediaSidebarAtTop;
    internal PanelResizeGrip? MediaSidebarResizeGrip => _mediaSidebarSplitter;
    /// <summary>Whether the sidebar sits in the archive view's reader pane (smoke seam; false in the large reader).</summary>
    internal bool IsMediaSidebarInArchiveView => _mediaSidebarHost != null && ReferenceEquals(_mediaSidebarHost, ArchiveReaderPane);
    /// <summary>The latest sidebar load (smoke seam).</summary>
    internal Task MediaSidebarTask { get; private set; } = Task.CompletedTask;
    /// <summary>The latest load of the strip's thumbnails (smoke seam).</summary>
    internal Task MediaSidebarStripTask { get; private set; } = Task.CompletedTask;
    /// <summary>The medium of the focused post the sidebar shows (0-based).</summary>
    internal int MediaSidebarIndex => _sidebarIndex;

    private WideSidebarLayout? _archiveWideSidebar, _readerWideSidebar;
    private bool _useWideSidebar;
    private bool MediaSidebarEnabled => WideSidebarRule.IsOpen(_useWideSidebar, ReaderMedia.SidebarClosedWide,
        ReaderMediaSidebarRules.IsOn(ReaderMedia, _largeReader));

    private WideSidebarLayout TrackSidebarWidth(Control page, bool large) => new(page,
        () => (ReaderMedia.WideSidebarAutoOpen, ReaderMedia.WideSidebarThreshold),
        () => { if (!_ended && _largeReader == large) LayoutMediaSidebar(); });

    private void InitializeMediaSidebar()
    {
        _archiveWideSidebar = TrackSidebarWidth(this, large: false);
        RegisterViewOption("reader.sidebar.toggle", () => MediaSidebarEnabled, ToggleMediaSidebar, note: MediaSidebarHint);
        ReaderMediaSidebarToggle.Click += (_, e) => { e.Handled = true; ToggleMediaSidebar(); RefreshMediaSidebarToggle(); };
        ReaderLinkDialog.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) RefreshMediaSidebarToggle();
        };
        ArchiveExportDialog.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) RefreshMediaSidebarToggle();
        };
        RefreshMediaSidebarToggle();
        ArchivePosts.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, ArchivePosts) && !ArchiveMediaTab.IsSelected) OnMediaSidebarSelectionChanged();
        };
        // The archive view: the pane gets posts, splitter and sidebar columns.
        // Reader chrome stays over the posts only; the sidebar owns its full-height
        // column with a stable title line. Hidden, it returns the column to the posts.
        Grid pane = ArchiveReaderPane;
        // The shell's generic native-input guard reserves arrows for ListBox. These two reader-owned
        // commands must run before the post list/strip, in both the embedded and detached hosts.
        pane.AddHandler(KeyDownEvent, OnMediaSidebarStepKey, RoutingStrategies.Tunnel);
        pane.ColumnDefinitions = new ColumnDefinitions("*,0,0");
        pane.SizeChanged += (_, e) => { if (!_largeReader && (e.WidthChanged || e.HeightChanged)) QueueMediaSidebarLayout(); };
        pane.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && !_largeReader) QueueMediaSidebarLayout(); };
        ArchiveSplitter.PropertyChanged += (_, e) =>
        {
            if (_mediaSidebarAtTop && e.Property == IsVisibleProperty) QueueMediaSidebarLayout();
        };
        if (ReaderHeaderRows is { } headerRows)
            headerRows.SizeChanged += (_, e) => { if (e.HeightChanged) QueueMediaSidebarLayout(); };
    }

    // ---- hosts ---------------------------------------------------------------------------------------------------------------

    /// <summary>The large reader's content: the pane in the frame with the (possibly hidden) sidebar.</summary>
    private Control WrapLargeReader(Grid pane)
    {
        Grid frame = _largeReaderFrame ??= CreateLargeReaderFrame();
        ReleaseLargeReaderPreviewRoot();
        if (_largeReader) ReaderHostingStep("wrap.01");
        // From the archive view's pane (hidden first); the pane's columns give the posts card its whole width back.
        MoveMediaSidebarTo(frame);
        if (_largeReader) ReaderHostingStep("wrap.02");
        if (_largeReader) ReaderHostingStep("wrap.03");
        frame.Children.Add(pane);
        if (_largeReader) ReaderHostingStep("wrap.04");
        Grid layout = MountLargeReaderThreadList(frame);
        // The thread list moves beside the frame in the large reader and inherits privacy from their common host.
        _largeReaderPreviewRoot = _readerLocalPreview?.AttachTo(layout);
        _mediaSidebarAppliedWidth = double.NaN;
        if (_largeReader) ReaderHostingStep("wrap.05");
        LayoutMediaSidebar(force: true);
        if (_largeReader) ReaderHostingStep("wrap.06");
        // The move kept the picture for this host; a large reader that does not show the sidebar gives it back.
        if (!_mediaSidebarShown) ReleaseKeptMediaSidebarPicture();
        if (_largeReader) ReaderHostingStep("wrap.07");
        return layout;
    }

    /// <summary>Takes the pane out of the frame again; the sidebar gives its picture back (the archive view lays it out once the pane is back).</summary>
    private Grid UnwrapLargeReader(Control content)
    {
        Grid pane = ArchiveReaderPane;
        if (_largeReaderFrame is { } frame && ReferenceEquals(content, _largeReaderLayout))
        {
            ReturnThreadListToArchive();
            CollapseArchiveViewBottomRows();
            frame.Children.Remove(pane);
            ReleaseLargeReaderPreviewRoot();
            _frameTabScope?.Dispose();
            _frameTabScope = null;
            _largeReaderTabScope = null;
            // The picture stays for the archive view, which shows the same medium at once if it shows the sidebar; otherwise it is given back then.
            if (_mediaSidebarShown) SetMediaSidebarShown(false, keepPicture: true);
            Dispatcher.UIThread.Post(() =>
            {
                if (!_ended && !_largeReader) LayoutMediaSidebar(force: true);
                if (!_mediaSidebarShown) ReleaseKeptMediaSidebarPicture();
            }, DispatcherPriority.Loaded);
        }
        return pane;
    }

    private Grid CreateLargeReaderFrame()
    {
        Grid frame = new() { Name = "ReaderLargeFrame", ColumnDefinitions = new ColumnDefinitions("0,0,*") };
        frame.SizeChanged += (_, e) => { if (_largeReader && (e.WidthChanged || e.HeightChanged)) QueueMediaSidebarLayout(); };
        return frame;
    }

    internal Func<Control, string, MeowChan.Desktop.Controls.ContextMenuBuilder>? BuildPanelTagMenu { get; set; }

    internal Func<int>? SidebarMetadataDelaySource { get; set; }
    private bool? _sectionPreferencesForLargeReader;
    internal MediaSectionPreferences? ArchiveSectionPreferences { get; set; }
    internal MediaSectionPreferences? ReaderSectionPreferences { get; set; }
    internal Func<FavoriteAssetKey, (bool Known, string? Color)>? SidebarSectionLabel { get; set; }
    internal Func<FavoriteAssetKey, string?, Task>? SetSidebarSectionLabel { get; set; }

    private ReaderMediaSidebar EnsureMediaSidebar()
    {
        if (_mediaSidebar is { } existing)
        {
            ConfigureReaderStageSections(existing);
            return existing;
        }
        // Publish only a fully configured sidebar: a failed reader move must
        // not leave an incomplete cached sidebar poisoning the next attempt.
        ReaderMediaSidebar sidebar = new ReaderMediaSidebar()
        {
            IsVisible = false, Focusable = true, IsTabStop = false, DecisionKeyContext = "reader", ShowPanelHeading = true,
            MetadataDelaySource = SidebarMetadataDelaySource,
            BuildTagMenu = (chip, tag) => BuildPanelTagMenu?.Invoke(chip, tag)
        };
        sidebar.UseQuietEmptyState();
        sidebar.InfoVisibilityChanged += RefreshReaderViewFlyout;
        if (_largeReader) ReaderHostingStep("sidebar.created");
        PanelResizeGrip splitter = new PanelResizeGrip
        {
            Name = "ReaderMediaSidebarSplitter", Width = ReaderMediaSidebarRules.SplitterWidth,
            Orientation = Avalonia.Layout.Orientation.Vertical,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            DrawHandleOnly = true, Background = Avalonia.Media.Brushes.Transparent,
            ShowsPreview = false, IsVisible = false
        };
        void RefreshSplitterText(object? sender, EventArgs e)
        {
            if (Dispatcher.UIThread.CheckAccess()) LocalizeMediaSidebarSplitter(splitter);
            else Dispatcher.UIThread.Post(() => LocalizeMediaSidebarSplitter(splitter));
        }
        splitter.AttachedToVisualTree += (_, _) =>
        {
            Texts.Changed += RefreshSplitterText;
            LocalizeMediaSidebarSplitter(splitter);
        };
        splitter.DetachedFromVisualTree += (_, _) => Texts.Changed -= RefreshSplitterText;
        LocalizeMediaSidebarSplitter(splitter);
        splitter.DragCompleted += (_, _) => { if (!_mediaSidebarAtBottom) SaveMediaSidebarWidth(); };
        splitter.KeyUp += (_, _) => { if (!_mediaSidebarAtBottom) SaveMediaSidebarWidth(); };
        splitter.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && !ShortcutService.IsCapturing && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None
                && !IsReaderDialogOpen && !IsExternalLinkDialogOpen && !IsQuotePreviewOpen && !SidebarQuotePreview.IsOpen)
            {
                if (_largeReader)
                {
                    if (TryDismissOverlay(e.Source)) { e.Handled = true; return; }
                    if (CloseReaderRequested != null) { e.Handled = true; CloseReaderRequested.Invoke(); }
                    return;
                }
                e.Handled = true;
                FocusSelectedPostOrList();
            }
        }, RoutingStrategies.Tunnel);
        DeferredLayoutUpdate resizePreview = new(OnMediaSidebarFrameResized);
        sidebar.Frame.SizeChanged += (_, e) =>
        {
            // Opening the video row takes space from the poster. Only frame growth can call for more pixels.
            if (e.NewSize.Width > e.PreviousSize.Width || e.NewSize.Height > e.PreviousSize.Height)
                resizePreview.Request();
        };
        sidebar.OpenTagsAsync = OpenSidebarTagsAsync;
        sidebar.SidebarVideoSettings = QuickSettingsHost;
        AdaptivePanelDock dock = new(sidebar, sidebar.HeaderRow, () => ThreadListHost,
            () => !_ended && !_movingMediaSidebar && !_obscuredByGallery && !IsReaderDialogOpen && sidebar.IsEffectivelyVisible,
            MediaSidebarPlacementRoom,
            () => (ReaderMedia.SidebarPlacement, ReaderMedia.SidebarRight ? MediaPanelSide.Right : MediaPanelSide.Left),
            (placement, side) => ApplyMediaSidebarPlacement(placement, save: true, dockRight: side == MediaPanelSide.Right),
            () => ReaderMedia.SidebarLayoutLocked, SetMediaSidebarLayoutLock,
            () => sidebar.Title.Text ?? Texts.T("media.layout.panel"), includeLeft: true, namePrefix: "ReaderMediaSidebarDrag",
            previewBounds: MediaSidebarDockPreview);
        sidebar.ConfigureAdaptiveDock(dock, OpenReaderQuickSettings);
        sidebar.SaveSidebarSetting = update =>
        {
            var next = sidebar.CopyBarSettingsTo(ReaderMedia);
            bool factsChanged = next.MediaSidebarInfo != ReaderMedia.MediaSidebarInfo || next.MediaSidebarFacts != ReaderMedia.MediaSidebarFacts;
            bool modeChanged = next.UseMediaControlsOverlay != ReaderMedia.UseMediaControlsOverlay;
            bool autoHideChanged = next.MediaSidebarAutoHide != ReaderMedia.MediaSidebarAutoHide;
            ApplyReaderMediaPreferences(next);
            if (SaveReaderMediaSwitches is { } save)
            {
                List<string> fields = [];
                if (modeChanged) fields.Add(SettingsFieldId.MediaControls);
                if (autoHideChanged) fields.Add(SettingsFieldId.MediaSidebarAutoHide);
                if (factsChanged) fields.Add(SettingsFieldId.MediaSidebarInfo);
                OpenActions.Start(() => save(update, fields.ToArray()), "media.sidebar.info");
            }
        };
        sidebar.Open.Click += (_, e) => { e.Handled = true; OpenMediaSidebarMedia(); };
        sidebar.StripTargetIsCurrent = target => CurrentSidebarStripPost(target) != null;
        sidebar.Filmstrip.CanRevealLocalPicture = (index, identity) => !_ended && !_obscuredByGallery
            && ArchivePosts.SelectedItem is ArchivePostRow { ShowsMedia: true } post
            && (uint)index < (uint)post.Attachments.Count && !post.Attachments[index].Shown.IsDeleted
            && LocalPreviewIdentity.FromEntry(post.Attachments[index].DisplayEntry) == identity;
        sidebar.StripSelected += (_, index) => SelectMediaSidebarIndex(index, autoplay: true);
        sidebar.StripActivated += (_, index) => { SelectMediaSidebarIndex(index); OpenMediaSidebarMedia(); };
        sidebar.StripViewportChanged += (_, _) =>
        {
            if (_mediaSidebarShown && !ArchiveMediaTab.IsSelected && ArchivePosts.SelectedItem is ArchivePostRow { ShowsMedia: true } post)
                StartSidebarStripDecode(sidebar, post);
        };
        sidebar.PictureActivated += (_, _) => OnMediaSidebarPictureActivated();
        sidebar.GalleryRequested += (_, _) => OpenMediaSidebarMedia();
        CreateSidebarVideo(sidebar);
        // r93: the shared stage (no compact head in the picture, no frame, no filmstrip) with the shared bar under it.
        MediaStageBar stageBar = sidebar.AttachStageBar("ReaderMediaStageBar", OpenSidebarStageMenu, sections: true);
        sidebar.UseResponsiveMediaPicture();
        ConfigureReaderStageSections(sidebar);
        stageBar.Step = StepMediaSidebarStage;
        stageBar.BindPositionJump(sidebar, JumpMediaSidebarStage);
        sidebar.SingleClickActs = true;
        sidebar.LocalPictureExposureChanged = () =>
        {
            PresentSidebarStagePosition();
            if (sidebar.IsLocalPictureExposed) ScheduleSidebarVideoAutoplay();
            else
            {
                _sidebarVideoAutoplay?.Stop();
                _sidebarVideo?.Player?.DismissScrubPreview();
            }
        };
        ScrollViewer postDetail = CreateSidebarPostDetail();
        sidebar.FrameArea.Children.Add(postDetail);
        sidebar.Close.Click += (_, e) => { e.Handled = true; CloseMediaSidebar(); };
        // The sidebar's keys reach the reader's view shortcuts too (the toggle, the reader's other switches), in either host.
        // M / U / F act on the medium it shows (revision 20), like the stars of its header.
        // R, the rating keys and the media menu's keys act on it too (audit 16.11.2026: in the large reader they reached nothing from here).
        // The strip is a ListBox: its type-ahead can consume a letter before a bubble
        // handler reaches the sidebar. Route the page-owned routes in the tunnel,
        // while every resolver preserves native input and the context guard preserves
        // popups and foreign top-levels. The strip's Space/Enter selection remains
        // local; only the other playback bindings are lifted before type-ahead.
        sidebar.AddHandler(KeyDownEvent, OnMediaSidebarStepKey, RoutingStrategies.Tunnel);
        sidebar.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!ReaderSelectionOwnsActivationKey(e)) RouteSidebarRatingKey(e);
        }, RoutingStrategies.Tunnel);
        sidebar.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!CommandRouter.IsRoutingContextActive(sidebar, e.Source)) return;
            TryRouteSidebarSelectionShortcut(sidebar, e);
        }, RoutingStrategies.Tunnel);
        sidebar.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (sidebar.IsInlineTagSource(e.Source)) return;
            if (!TryRouteSidebarVideoKey(e) && !TryRouteFavoriteKey(sidebar, e) && !RouteSidebarRatingKey(e) && !TryRouteArchiveMediaShortcut(sidebar, e))
            {
                if (!e.Handled && !ShortcutService.IsCapturing && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None
                    && CommandRouter.IsRoutingContextActive(sidebar, e.Source)
                    && !IsReaderDialogOpen && !IsExternalLinkDialogOpen && !IsQuotePreviewOpen && !SidebarQuotePreview.IsOpen
                    && !MediaStageBar.IsPositionEditor(e.Source))
                {
                    if (sidebar.InvalidateTagEditor() || sidebar.TryDismissFlyout())
                    {
                        e.Handled = true;
                        return;
                    }
                    if (_largeReader)
                    {
                        if (CloseReaderRequested != null)
                        {
                            e.Handled = true;
                            CloseReaderRequested.Invoke();
                        }
                        return;
                    }
                    e.Handled = true;
                    FocusSelectedPostOrList();
                    return;
                }
                OnReaderViewKeyDown(sidebar, e);
            }
        }, RoutingStrategies.Bubble);
        sidebar.AddHandler(KeyDownEvent, OnSidebarNavigationKey, RoutingStrategies.Bubble);
        // The large reader's frame is not under the page (the shell hosts it), so the page's and the pane's media menu never see the sidebar: it opens the same
        // menu itself, on a right click anywhere in it (its picture also while a video plays, the header line, the card's edge), the Menu key and Shift+F10.
        sidebar.AddHandler(ContextRequestedEvent, OnArchiveMediaContextRequested, RoutingStrategies.Tunnel);
        sidebar.AddHandler(PointerPressedEvent, OnSidebarPointerPressed, RoutingStrategies.Tunnel);
        sidebar.AddHandler(PointerReleasedEvent, OnSidebarPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        // The middle click on its picture: the medium's folder, as for the posts' thumbnails (the pane's handlers skip the sidebar's own subtree).
        sidebar.AddHandler(PointerPressedEvent, OnSidebarMiddlePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        sidebar.AddHandler(PointerReleasedEvent, OnSidebarMiddleReleased, RoutingStrategies.Tunnel);
        sidebar.AddHandler(KeyDownEvent, OnArchiveMediaContextKey, RoutingStrategies.Tunnel);
        // Its keys run in the reader's context in either host: in the large reader the sidebar sits beside the pane, outside the pane's own host, and its
        // keys (M / U / F, the media keys) asked without a context, so a default yielded elsewhere went dead there. Installed after its tunnel handlers
        // (Avalonia runs one element's tunnel handlers in reverse order), like the pane's (WireReaderSurface).
        _sidebarKeyContext?.Dispose();
        _sidebarKeyContext = MeowChan.Desktop.Controls.KeyContextHost.Install(sidebar, _ => "reader");
        // The sidebar can be materialized after the pane has already attached.
        // Give the reader's rating router an owner on this sibling as well; the
        // large-reader frame is not the pane's visual subtree.
        if (_ratingCommands != null) RegisterRatingCommands(sidebar);
        if (_largeReader) ReaderHostingStep("sidebar.configured");
        _mediaSidebarSplitter = splitter;
        _sidebarPostDetail = postDetail;
        _mediaSidebar = sidebar;
        _sidebarDock = dock;
        return sidebar;
    }

    internal Func<MediaTagDockPreferences>? ReadStageDockPreferences { get; set; }

    private void ConfigureReaderStageSections(ReaderMediaSidebar sidebar)
    {
        sidebar.ReadTagDockPreferences = ReadStageDockPreferences;
        bool large = _largeReader;
        if (_sectionPreferencesForLargeReader == large) return;
        _sectionPreferencesForLargeReader = large;
        sidebar.ConfigureStageSections(large ? ReaderSectionPreferences : ArchiveSectionPreferences, preferences =>
        {
            if (large) ReaderSectionPreferences = preferences;
            else ArchiveSectionPreferences = preferences;
            if (SaveReaderMediaSwitches is { } save)
                OpenActions.Start(() => save(config =>
                {
                    if (large) config.ReaderSections = preferences;
                    else config.ArchiveSections = preferences;
                }, []), "reader.media.sections");
        });
    }

    // A focused thumbnail is a selecting control: lift only the page-owned media/view routes before its type-ahead.
    // Space is deliberately left to ReaderMediaSidebar.OnStripKeyDown, and the actual inline-video surface keeps its own
    // slot handler. The sidebar can be a sibling of the pane, so it must route configured reader view options too.
    private bool TryRouteSidebarSelectionShortcut(ReaderMediaSidebar sidebar, KeyEventArgs e)
    {
        if (e.Handled || sidebar.IsInlineTagSource(e.Source) || ShortcutService.IsCapturing || _ended || _obscuredByGallery || IsReaderDialogOpen) return false;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && sidebar.InvalidateTagEditor())
        {
            e.Handled = true;
            return true;
        }
        if (sidebar.IsStageSectionSource(e.Source) || e.Source is PanelResizeGrip) return false;
        // Enter activates the focused medium; Shift+Enter is the legacy alias.
        // Scope the native gesture to the strip item, not the sidebar's buttons or editors.
        bool mediumKey = IsMediumGalleryKey(e) && e.Source is ListBoxItem focusedItem
            && focusedItem.GetVisualAncestors().Contains(sidebar.Strip);
        bool galleryShortcut = CommandBindings.Matches(e, "gallery.open") && !CommandRouter.IsNativeInput(e.Source, e.Key);
        if ((mediumKey || galleryShortcut) && e.Source is Visual gallerySource
            && gallerySource.GetSelfAndVisualAncestors().Any(node => ReferenceEquals(node, sidebar)))
        {
            e.Handled = true;
            Control[] path = gallerySource.GetSelfAndVisualAncestors().OfType<Control>().ToArray();
            if (!path.Contains(sidebar.Strip)) OpenMediaSidebarMedia();
            else if (SidebarStripItem(path, keyboard: true)?.Tag is ReaderMediaSidebar.StripTarget target)
                ActivateSidebarStripTarget(target);
            return true;
        }
        if (ReaderSelectionOwnsActivationKey(e)) return false;
        OnPostFilterKeyDown(sidebar, e);
        if (e.Handled) return true;
        bool inStrip = e.Source is Visual source
            && source.GetSelfAndVisualAncestors().Any(node => ReferenceEquals(node, sidebar.Strip));
        if (inStrip && TryRouteSidebarVideoKey(e)) return true;
        if (TryRouteFavoriteKey(sidebar, e) || TryRouteArchiveMediaShortcut(sidebar, e)) return true;
        OnReaderViewKeyDown(sidebar, e);
        return e.Handled;
    }

    // Puts the hidden sidebar and splitter into either host. Both fill their host's
    // height; the neighbouring posts and reader chrome cannot cap the media column.
    private void MoveMediaSidebarTo(Grid host)
    {
        ReaderMediaSidebar sidebar = EnsureMediaSidebar();
        if (_largeReader) ReaderHostingStep("sidebar.01");
        GridSplitter splitter = _mediaSidebarSplitter!;
        if (_largeReader) ReaderHostingStep("sidebar.02");
        if (ReferenceEquals(_mediaSidebarHost, host)) return;
        _movingMediaSidebar = true;
        if (_largeReader) ReaderHostingStep("sidebar.03");
        try
        {
            _sidebarDock?.ReleaseOverlay();
            // Hidden for the move, the picture stays: the new host shows the same medium without flashing it away (WrapLargeReader gives it back
            // when that host does not show the sidebar).
            if (_mediaSidebarShown) SetMediaSidebarShown(false, keepPicture: true);
            if (_largeReader) ReaderHostingStep("sidebar.04");
            Grid pane = ArchiveReaderPane;
            if (_largeReader) ReaderHostingStep("sidebar.05");
            if (_mediaSidebarHost is { } previous)
            {
                previous.Children.Remove(splitter);
                if (_largeReader) ReaderHostingStep("sidebar.06");
                previous.Children.Remove(sidebar);
                if (_largeReader) ReaderHostingStep("sidebar.07");
                if (ReferenceEquals(previous, pane))
                {
                    CollapseArchiveViewColumns();
                    CollapseArchiveViewBottomRows();
                }
                else if (previous.RowDefinitions.Count > 0)
                {
                    previous.RowDefinitions.Clear();
                }
                if (_largeReader) ReaderHostingStep("sidebar.08");
            }
            bool archiveView = ReferenceEquals(host, pane);
            if (_largeReader) ReaderHostingStep("sidebar.09");
            sidebar.IsVisible = splitter.IsVisible = false;
            sidebar.SetDockPlacement(atBottom: false);
            if (_largeReader) ReaderHostingStep("sidebar.10");
            int rowSpan = Math.Max(1, host.RowDefinitions.Count);
            Grid.SetColumnSpan(sidebar, 1);
            Grid.SetColumnSpan(splitter, 1);
            Grid.SetRow(sidebar, 0);
            Grid.SetRowSpan(sidebar, rowSpan);
            if (_largeReader) ReaderHostingStep("sidebar.11");
            Grid.SetRow(splitter, 0);
            Grid.SetRowSpan(splitter, rowSpan);
            if (_largeReader) ReaderHostingStep("sidebar.12");
            // Span the whole host independently of the reader header, content and selection strip.
            sidebar.Margin = default;
            if (_largeReader) ReaderHostingStep("sidebar.13");
            if (archiveView) sidebar.BorderThickness = new Thickness(0);
            else sidebar[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.CardEdge");
            if (_largeReader) ReaderHostingStep("sidebar.15");
            host.Children.Add(sidebar);
            if (_largeReader) ReaderHostingStep("sidebar.16");
            host.Children.Add(splitter);
            if (_largeReader) ReaderHostingStep("sidebar.17");
            _mediaSidebarHost = host;
            if (_largeReader) ReaderHostingStep("sidebar.18");
            _mediaSidebarAtBottom = _mediaSidebarAtTop = false;
            _archiveMediaSidebarDockState.ResetAppliedBottom();
            _largeMediaSidebarDockState.ResetAppliedBottom();
            _mediaSidebarAppliedWidth = double.NaN;
            if (_largeReader) ReaderHostingStep("sidebar.19");
        }
        finally { _movingMediaSidebar = false; }
    }

    // The page's first media options apply before InitializeMediaSidebar gave the pane its three columns.
    private bool HasArchiveViewColumns => ArchiveReaderPane.ColumnDefinitions.Count == 3;

    // The archive view without the sidebar: the posts card alone in the pane's first (star) column, no gaps. The large reader's export
    // dialog, which joins the pane while it is detached, lands in that column too.
    private void CollapseArchiveViewColumns()
    {
        if (!HasArchiveViewColumns) return;
        Grid pane = ArchiveReaderPane;
        ColumnDefinitions columns = pane.ColumnDefinitions;
        columns[0].Width = new GridLength(1, GridUnitType.Star);
        columns[1].Width = columns[2].Width = new GridLength(0);
        foreach (ColumnDefinition column in columns) { column.MinWidth = 0; column.MaxWidth = double.PositiveInfinity; }
        Grid.SetColumn(ArchiveReaderContent, 0);
        Grid.SetColumn(ArchiveReaderEmptyStates, 0);
        if (ReaderHeaderRows is { } header) Grid.SetColumn(header, 0);
    }

    private void CollapseArchiveViewBottomRows()
    {
        Grid pane = ArchiveReaderPane;
        if (pane.RowDefinitions.Count <= 2) return;
        HorizontalDockRows.Restore(pane.RowDefinitions, 1);
        Grid.SetRow(ArchiveReaderContent, 1);
        Grid.SetRow(ArchiveReaderEmptyStates, 0);
        Grid.SetRowSpan(ArchiveReaderEmptyStates, 2);
        pane.RowSpacing = WorkspaceMetrics.Space8;
        if (ReaderHeaderRows is { } header)
        {
            header.Margin = default;
            Grid.SetRow(header, 0);
        }
    }

    // The host spans posts and media. Its width remains the input when either column is hidden or resized.
    // The window supplies a provisional width before the detached host's first layout.
    private double MediaSidebarReaderWidth(double hostWidth, bool? previousCollapse)
    {
        if (hostWidth > 0 || !_largeReader || previousCollapse.HasValue) return hostWidth;
        double provisional = ThreadListViewportWidth;
        if (_largeReaderLayout is { } layout && ArchiveSplitter.IsVisible && ReferenceEquals(ArchiveListPane.Parent, layout))
            provisional -= layout.ColumnDefinitions[ThreadListColumn].Width.Value + 3 * ArchiveSplitGap;
        return Math.Max(0, provisional);
    }

    private double MediaSidebarAvailableHeight(double rawHostHeight, bool? previousBottom)
    {
        double hostHeight = rawHostHeight > 0 || !_largeReader || previousBottom.HasValue
            ? rawHostHeight : TopLevel.GetTopLevel(this)?.ClientSize.Height ?? 0;
        double headerHeight = ReaderHeaderRows?.Bounds.Height ?? 0;
        bool headerVisible = ReaderHeaderRows?.IsVisible ?? true;
        return AdaptiveMediaDockRules.AvailableVerticalRoom(hostHeight, headerHeight, headerVisible);
    }

    private double MediaSidebarContentMinimumHeight() => MediaSidebarContentMinimumHeight(ReaderMedia.SidebarPlacement == MediaSidebarPlacement.Top);

    private double MediaSidebarContentMinimumHeight(bool top)
    {
        const double minimum = AdaptiveMediaDockRules.ContentMinimumHeight;
        if (!top || IsThreadListStrip
            || !ArchiveSplitter.IsVisible || !ArchiveListPane.IsVisible) return minimum;

        // Both columns start under the dock. Available height already excludes the reader header.
        double readerHeader = ReaderHeaderRows is { IsVisible: true } header ? header.Bounds.Height : 0;
        double listHeight = ArchiveSearchPanelScroll.Bounds.Height + ArchiveListPane.RowSpacing
            + ThreadResultsHeight(DetailsDockRules.TopListRows) + (_largeReader ? ArchiveRoot.Margin.Bottom : 0);
        return Math.Max(minimum, listHeight - readerHeader);
    }

    private double PreferredSideWidth(double readerWidth, double gaps, double maximum)
    {
        // Leave room for a pinned reference beside the posts when the wide layout
        // supplies a default sidebar. An explicit splitter width still wins.
        double width = ReaderMedia.SidebarWidth;
        if (!_largeReader && width == ReaderDisplayPreferences.MediaSidebarWidthDefault)
        {
            if (_useWideSidebar)
            {
                Thickness border = ArchiveReaderContent.BorderThickness;
                double referenceRoom = ReaderReferenceWideWidth + border.Left + border.Right;
                width = Math.Min(width, ReaderMediaSidebarRules.MaximumWidth(readerWidth, gaps, referenceRoom));
            }
            // With a quarter of the page already taken by the automatic thread list,
            // leave over half for posts and the translated reader navigation.
            if (_archiveSplitWidth == null && _archiveLayout == "List" && ArchiveSplitter.IsVisible && !ThreadStripWanted)
                width = Math.Min(width, Math.Max(ReaderDisplayPreferences.MediaSidebarWidthMinimum,
                    Math.Round(ThreadListViewportWidth / 5)));
        }
        return Math.Min(width, maximum);
    }

    private Rect MediaSidebarDockPreview(PanelDragEdge edge)
    {
        Grid? host = _largeReader ? _largeReaderFrame : ArchiveReaderPane;
        if (host?.TranslatePoint(default, ThreadListHost) is not { } origin) return default;
        Rect area = new(origin, host.Bounds.Size);
        double readerWidth = Math.Max(0, area.Width - (_mediaSidebarAtTop ? _topThreadListRoom : 0));
        if (_mediaSidebarAtTop && !_threadListRight && !IsThreadListStrip)
            origin = new Point(origin.X + _topThreadListRoom, origin.Y);
        if (edge is PanelDragEdge.Left or PanelDragEdge.Right)
        {
            double maximum = ReaderMediaSidebarRules.MaximumWidth(readerWidth, ReaderMediaSidebarRules.Gaps(_largeReader),
                ReaderMedia.ContentMinimumWidth);
            double width = PreferredSideWidth(readerWidth, ReaderMediaSidebarRules.Gaps(_largeReader), maximum);
            double x = edge == PanelDragEdge.Left ? origin.X : origin.X + readerWidth - width;
            return new Rect(x, area.Top, width, area.Height);
        }
        bool top = edge == PanelDragEdge.Top;
        double room = MediaSidebarAvailableHeight(area.Height, ActiveMediaSidebarDockState.WasAtBottom);
        double height = AdaptiveMediaDockRules.EffectiveBottomHeight(AdaptiveMediaDockRules.PreferredHeight(
            ReaderMedia.SidebarDockHeight, ReaderMedia.SidebarDockHeightManual, room, ReaderMedia.MediaDockAutoHeightPercent), room,
            MediaSidebarContentMinimumHeight(top));
        if (top && !IsThreadListStrip && ArchiveListPane.IsVisible)
        {
            Point start = ArchiveListPane.TranslatePoint(default, ThreadListHost) ?? area.TopLeft;
            double left = Math.Min(start.X, area.Left);
            double right = Math.Max(start.X + ArchiveListPane.Bounds.Width, area.Right);
            return new Rect(left, area.Top, right - left, height);
        }
        return new Rect(origin.X, top ? area.Top : area.Bottom - height, readerWidth, height);
    }

    private MediaPanelPlacementRoom MediaSidebarPlacementRoom()
    {
        Grid? host = _largeReader ? _largeReaderFrame : ArchiveReaderPane;
        AdaptiveMediaDockState dockState = ActiveMediaSidebarDockState;
        ReaderMediaPreferences media = ReaderMedia;
        double gaps = ReaderMediaSidebarRules.Gaps(_largeReader);
        return MediaPanelPlacementRoom.Measure(
            MediaSidebarReaderWidth(Math.Max(0, (host?.Bounds.Width ?? 0) - (_mediaSidebarAtTop ? _topThreadListRoom : 0)), !dockState.WasOnSide),
            ReaderMediaSidebarRules.MinimumReaderWidth(media, currentlyCollapsed: null, gaps),
            ReaderMediaSidebarRules.HardMinimumReaderWidth(media, gaps),
            MediaSidebarAvailableHeight(host?.Bounds.Height ?? 0, dockState.WasAtBottom),
            currentlyOnSide: dockState.WasOnSide, currentlyAtBottom: dockState.WasAtBottom);
    }

    internal bool TryCancelMediaSidebarDrag() => _sidebarDock?.TryCancel() == true;

    private void QueueMediaSidebarLayout() => (_mediaSidebarLayoutUpdate ??= new(() =>
    {
        if (!_ended) LayoutMediaSidebar();
    })).Request();

    // Columns/rows, side/bottom, size, visibility and Tab scope from the preferences and the reader's dimensions.
    private void LayoutMediaSidebar(bool force = false)
    {
        if (_movingMediaSidebar) return;
        Grid pane = ArchiveReaderPane;
        bool large = _largeReader;
        if ((large ? _largeReaderFrame : pane) is not { } host || !HasArchiveViewColumns)
        {
            RefreshMediaSidebarToggle();
            return;
        }
        ReaderMediaPreferences media = ReaderMedia;
        // The archive view's pane hosts it only while it sits in the archive split and is on screen (not on its way to or from the large reader).
        bool ready = large ? host.Children.Contains(pane) : ReferenceEquals(pane.Parent, ArchiveSplit) && pane.IsVisible;
        AdaptiveMediaDockState dockState = ActiveMediaSidebarDockState;
        bool? previousCollapse = dockState.WasOnSide.HasValue ? !dockState.WasOnSide.Value : null;
        // A dock at the top spans the thread list's columns as well; the posts keep the width beside the list.
        double hostWidth = Math.Max(0, host.Bounds.Width - (_mediaSidebarAtTop ? _topThreadListRoom : 0));
        double readerWidth = MediaSidebarReaderWidth(hostWidth, previousCollapse);
        double availableHeight = MediaSidebarAvailableHeight(host.Bounds.Height, dockState.WasAtBottom);
        double gaps = ReaderMediaSidebarRules.Gaps(large);
        bool previousWide = _useWideSidebar;
        _useWideSidebar = (large ? _readerWideSidebar : _archiveWideSidebar)?.UsesWideChoice(media.SidebarPlacement,
            PanelDockAvailability.SideAllowed && readerWidth > 0
            && !ReaderMediaSidebarRules.IsCollapsedByWidth(media, readerWidth, previousCollapse, gaps)) == true;
        AdaptiveMediaDockPlan dockPlan = dockState.Resolve(
            panelEnabled: MediaSidebarEnabled,
            placement: media.SidebarPlacement,
            hostWidth: readerWidth,
            nominalSideWidth: ReaderMediaSidebarRules.MinimumReaderWidth(media, currentlyCollapsed: null, gaps),
            hardMinimumSideWidth: ReaderMediaSidebarRules.HardMinimumReaderWidth(media, gaps),
            availableHeight: availableHeight,
            savedBottomHeight: media.SidebarDockHeight,
            heightPercent: media.MediaDockAutoHeightPercent, manualHeight: media.SidebarDockHeightManual,
            recordHistory: ready && hostWidth > 0 && host.Bounds.Height > 0);
        // Keep the compact dock available on short windows, even when three cards cannot fit.
        if (dockPlan.IsTop)
        {
            double maximumHeight = AdaptiveMediaDockRules.MaximumBottomHeight(availableHeight, MediaSidebarContentMinimumHeight());
            dockPlan = dockPlan with { BottomHeight = Math.Min(dockPlan.BottomHeight, maximumHeight) };
        }
        RefreshMediaSidebarToggle();
        bool shown = ready && dockPlan.IsShown;
        bool atBottom = shown && dockPlan.IsHorizontal;
        bool atTop = shown && dockPlan.IsTop;
        bool onSide = shown && dockPlan.IsSide;
        if (!ReferenceEquals(_mediaSidebarHost, host))
        {
            // It moves into this view's host only when this view shows it; until then it waits, hidden, where it is.
            if (!shown) return;
            MoveMediaSidebarTo(host);
            force = true;
        }
        if (_mediaSidebar is not { } sidebar || _mediaSidebarSplitter is not { } splitter) return;
        bool focusLost = !shown && _mediaSidebarShown && (sidebar.IsKeyboardFocusWithin || splitter.IsFocused);
        sidebar.SetPictureSplitLocked(media.SidebarLayoutLocked);
        splitter.IsEnabled = !media.SidebarLayoutLocked;
        splitter.IsVisible = shown && !media.SidebarLayoutLocked;
        sidebar.ConfigureInfo(media);
        bool onRight = PanelDockAvailability.UseRightSide(media.SidebarRight);
        int sidebarColumn = onRight ? 2 : 0, postsColumn = onRight ? 0 : 2;
        ColumnDefinitions columns = host.ColumnDefinitions;
        ColumnDefinition side = columns[sidebarColumn], postsTrack = columns[postsColumn];
        double maximum = ReaderMediaSidebarRules.MaximumWidth(readerWidth, gaps, media.ContentMinimumWidth);
        double width = PreferredSideWidth(readerWidth, gaps, maximum);
        double bottomContentMinimum = Math.Min(AdaptiveMediaDockRules.ContentMinimumHeight,
            Math.Max(0, (large ? host.Bounds.Height : availableHeight) - AdaptiveMediaDockRules.GripHeight - dockPlan.BottomHeight));
        RowDefinitions contentRows = large ? host.RowDefinitions : pane.RowDefinitions;
        int contentRow = atTop ? (large ? 2 : 3) : large ? 0 : 1;
        double dockWidth = atTop ? host.Bounds.Width : readerWidth;
        if (!force && shown == _mediaSidebarShown && atBottom == _mediaSidebarAtBottom && atTop == _mediaSidebarAtTop
            && onRight == _mediaSidebarRight
            && (!shown || (atBottom
                ? dockPlan.BottomHeight == dockState.AppliedBottomHeight
                    && contentRows.Count > contentRow && contentRows[contentRow].MinHeight == bottomContentMinimum
                : (width == _mediaSidebarAppliedWidth && maximum == side.MaxWidth && media.ContentMinimumWidth == postsTrack.MinWidth))))
        {
            sidebar.SetDockPlacement(atBottom, dockWidth);
            return;
        }
        bool dockEdgeChanged = previousWide != _useWideSidebar && shown != _mediaSidebarShown
            || shown && _mediaSidebarShown
            && (atBottom != _mediaSidebarAtBottom || atTop != _mediaSidebarAtTop || onSide && onRight != _mediaSidebarRight);
        Func<Task>? keepReaderScroll = dockEdgeChanged && !ArchiveMediaTab.IsSelected
            ? CaptureReaderCountLayoutCorrection() : null;
        (int Index, double Offset)? keepMediaTileAnchor = dockEdgeChanged && ArchiveMediaTab.IsSelected && _mediaTiles
            ? TilePanel()?.CaptureAnchor() : null;
        var keepMediaGridAnchor = dockEdgeChanged && ArchiveMediaTab.IsSelected && !_mediaTiles
            ? CaptureMediaGridViewport(ArchiveMediaGrid) : null;
        _mediaSidebarRight = onRight;
        if (atBottom)
        {
            dockState.AppliedBottomHeight = dockPlan.BottomHeight;
            _mediaSidebarAppliedWidth = double.NaN;
            ConfigureMediaSidebarSplitterMode(atBottom: true);
            // At the top the dock sits above everything of the page: header rows, posts and (beside it) the thread list.
            sidebar.VerticalAlignment = splitter.VerticalAlignment = VerticalAlignment.Stretch;
            sidebar.Height = double.NaN;
            sidebar.Margin = splitter.Margin = default;

            if (large)
            {
                for (int i = 0; i < 3; i++)
                {
                    columns[i].MinWidth = 0;
                    columns[i].MaxWidth = double.PositiveInfinity;
                    columns[i].Width = i == 0 ? GridLength.Star : new GridLength(0);
                }
                Grid.SetColumn(pane, 0);
                Grid.SetColumnSpan(pane, 1);
                Grid.SetRowSpan(pane, 1);
                CollapseArchiveViewBottomRows();
            }
            else CollapseArchiveViewColumns();

            HorizontalDockRows tracks;
            if (atTop && !large) tracks = HorizontalDockRows.ApplyAbove(pane.RowDefinitions, 1, dockPlan.BottomHeight, bottomContentMinimum);
            else
            {
                if (!large) HorizontalDockRows.Restore(pane.RowDefinitions, 1);
                tracks = HorizontalDockRows.Apply(contentRows, large ? 0 : 1, atTop, dockPlan.BottomHeight, bottomContentMinimum);
            }
            if (large)
            {
                pane.Margin = new Thickness(WorkspaceMetrics.Space16, 0, WorkspaceMetrics.Space16, atTop ? WorkspacePageGrid.TopInset : 0);
                Grid.SetRow(pane, tracks.Content);
            }
            else
            {
                pane.RowSpacing = 0;
                if (ReaderHeaderRows is { } headerRows)
                {
                    headerRows.Margin = new Thickness(0, 0, 0, WorkspaceMetrics.Space8);
                    Grid.SetRow(headerRows, atTop ? HorizontalDockRows.FirstHeaderRowBelowDock : 0);
                }
                Grid.SetRow(ArchiveReaderContent, tracks.Content);
                Grid.SetRow(ArchiveReaderEmptyStates, atTop ? tracks.Content : 0);
                Grid.SetRowSpan(ArchiveReaderEmptyStates, atTop ? 1 : 2);
            }
            Grid.SetRow(splitter, tracks.Grip);
            Grid.SetRowSpan(splitter, 1);
            Grid.SetColumn(splitter, 0);
            Grid.SetColumnSpan(splitter, 3);
            Grid.SetRow(sidebar, tracks.Dock);
            Grid.SetRowSpan(sidebar, 1);
            Grid.SetColumn(sidebar, 0);
            Grid.SetColumnSpan(sidebar, 3);
            sidebar.SetDockPlacement(atBottom: true, width: dockWidth);
            sidebar.BorderThickness = default;
            sidebar.Classes.Set(ToastHost.RightPaneClass, false);
            sidebar.Classes.Set(ToastHost.BottomBarClass, !atTop);
        }
        else
        {
            dockState.ResetAppliedBottom();
            _mediaSidebarAppliedWidth = width;
            ConfigureMediaSidebarSplitterMode(atBottom: false);
            sidebar.Height = double.NaN;
            sidebar.VerticalAlignment = splitter.VerticalAlignment = VerticalAlignment.Stretch;
            sidebar.Margin = splitter.Margin = default;
            CollapseArchiveViewBottomRows();
            if (large)
            {
                if (host.RowDefinitions.Count > 0) host.RowDefinitions.Clear();
                pane.Margin = new Thickness(
                    onSide && !_mediaSidebarRight ? 0 : WorkspaceMetrics.Space16,
                    0,
                    onSide && _mediaSidebarRight ? 0 : WorkspaceMetrics.Space16,
                    WorkspacePageGrid.TopInset);
                Grid.SetRow(pane, 0);
                Grid.SetRowSpan(pane, 1);
            }
            int rowSpan = Math.Max(1, host.RowDefinitions.Count);
            // A top dock spanned every column; on a side both take their own column again.
            Grid.SetColumnSpan(sidebar, 1);
            Grid.SetColumnSpan(splitter, 1);
            Grid.SetRow(sidebar, 0);
            Grid.SetRowSpan(sidebar, rowSpan);
            Grid.SetRow(splitter, 0);
            Grid.SetRowSpan(splitter, rowSpan);
            sidebar.SetDockPlacement(atBottom: false);
            sidebar.Classes.Set(ToastHost.RightPaneClass, onSide && _mediaSidebarRight);
            sidebar.Classes.Set(ToastHost.BottomBarClass, false);
            if (!large && !onSide) CollapseArchiveViewColumns();
            else
            {
                // The posts: the whole pane in the large reader's frame, the posts card in the archive view.
                Control posts = large ? pane : ArchiveReaderContent;
                // The archive view's strip lets the pane span its host; inside the reader frame it keeps its own column.
                Grid.SetColumnSpan(posts, 1);
                Grid.SetColumn(sidebar, sidebarColumn);
                Grid.SetColumn(splitter, 1);
                Grid.SetColumn(posts, postsColumn);
                if (!large)
                {
                    Grid.SetColumn(ArchiveReaderEmptyStates, postsColumn);
                    if (ReaderHeaderRows is { } headerRows) Grid.SetColumn(headerRows, postsColumn);
                }
                side.Width = onSide ? new GridLength(width) : new GridLength(0);
                side.MinWidth = onSide ? ReaderDisplayPreferences.MediaSidebarWidthMinimum : 0;
                side.MaxWidth = onSide ? maximum : double.PositiveInfinity;
                postsTrack.Width = new GridLength(1, GridUnitType.Star);
                postsTrack.MinWidth = onSide ? media.ContentMinimumWidth : 0;
                postsTrack.MaxWidth = double.PositiveInfinity;
                // Put the gaps in the splitter track so GridSplitter reads the actual
                // content widths when it calculates each drag delta.
                columns[1].Width = onSide ? new GridLength(ReaderMediaSidebarRules.SplitterWidth + gaps) : new GridLength(0);
                splitter.Margin = new Thickness(gaps / 2, 0);
            }
            // D33/D56: the DockGap handle separates the reader from the sidebar without a duplicate hairline border.
            sidebar.BorderThickness = default;
        }
        _mediaSidebarAtBottom = atBottom;
        _mediaSidebarAtTop = atTop;
        ArrangeThreadListBelowTopDock();
        sidebar.Classes.Set(ToastHost.TopBarClass, atTop);
        bool wasSidebarVisible = sidebar.IsVisible;
        sidebar.IsVisible = shown;
        if (shown && !wasSidebarVisible)
            MeowChan.Desktop.Motion.CompositionMotion.RevealDock(sidebar,
                atTop ? MeowChan.Desktop.Motion.DockEdge.Top
                : atBottom ? MeowChan.Desktop.Motion.DockEdge.Bottom
                : _mediaSidebarRight ? MeowChan.Desktop.Motion.DockEdge.Right : MeowChan.Desktop.Motion.DockEdge.Left);
        else if (!shown && wasSidebarVisible)
            MeowChan.Desktop.Motion.CompositionMotion.ResetDock(sidebar);
        UpdateLargeReaderTabScope(shown);
        if (shown != _mediaSidebarShown) SetMediaSidebarShown(shown);
        if (keepReaderScroll != null) _ = keepReaderScroll();
        if (keepMediaTileAnchor is { } keptTile)
            Dispatcher.UIThread.Post(() =>
            {
                if (!_ended) TilePanel()?.RestoreAnchor(keptTile.Index, keptTile.Offset);
            }, DispatcherPriority.Loaded);
        if (keepMediaGridAnchor is { } keptRow)
        {
            int mediaPositionRequest = _mediaPositionRequest;
            Dispatcher.UIThread.Post(() =>
            {
                if (_ended || _mediaTiles || mediaPositionRequest != _mediaPositionRequest || !ArchiveMediaTab.IsSelected) return;
                _applyingMediaRestore = true;
                try { RestoreMediaGridInset(ArchiveMediaGrid, keptRow.Asset, keptRow.Inset); }
                finally { _applyingMediaRestore = false; }
            }, DispatcherPriority.Loaded);
        }
        if (focusLost) FocusSelectedPostOrList();
    }

    // One tab cycle across the thread list, posts and media sidebar in the large reader.
    private void UpdateLargeReaderTabScope(bool sidebarShown)
    {
        if (!_largeReader || _largeReaderLayout is not { } host || _largeReaderFrame is not { } frame) return;
        Grid pane = ArchiveReaderPane;
        Grid scope = ArchiveListPane.IsVisible ? host : sidebarShown ? frame : pane;
        if (ReferenceEquals(scope, _largeReaderTabScope)) return;
        _readerTabScope?.Dispose();
        _frameTabScope?.Dispose();
        _readerTabScope = pane.SetValue(KeyboardNavigation.TabNavigationProperty,
            scope == pane ? KeyboardNavigationMode.Cycle : KeyboardNavigationMode.Continue, BindingPriority.Animation);
        _frameTabScope = scope == pane ? null : scope.SetValue(KeyboardNavigation.TabNavigationProperty,
            KeyboardNavigationMode.Cycle, BindingPriority.Animation);
        _largeReaderTabScope = scope;
    }

    private void SetMediaSidebarShown(bool shown, bool keepPicture = false)
    {
        _mediaSidebarShown = shown;
        RefreshArchiveLoadingStatus();
        if (shown)
        {
            _sidebarThrottle.Reset();
            // The first selection can precede the sidebar mount. Its immediate preview
            // also starts the follow interval, just like a selection in an open sidebar.
            if (!ArchiveMediaTab.IsSelected && ArchivePosts.SelectedItem is ArchivePostRow { ShowsMedia: true })
                _sidebarThrottle.Request(ReaderMonotonicMilliseconds());
            _sidebarPostKey = null;
            RefreshMediaSidebar();
        }
        else HideMediaSidebarContent(keepPicture);
        // Last: the setter re-applies the live media options, which lays the sidebar out again (now a no-op).
        FocusedMediaPresentedElsewhere = shown;
    }

    // Hidden: every load and timer stops. The picture is given back, unless the sidebar only moves to the other host (keepPicture): then it stays,
    // without its strip, until the new host shows the sidebar (the same medium then needs no placeholder) or ReleaseKeptMediaSidebarPicture.
    private void HideMediaSidebarContent(bool keepPicture = false)
    {
        _mediaSidebar?.InvalidateTagEditor();
        ClearSidebarPostDetail();
        CancelMediaSidebarLoad();
        _sidebarFollowTimer?.Stop();
        _sidebarAnnounceTimer?.Stop();
        _sidebarThrottle.Reset();
        _sidebarPostKey = null;
        _sidebarPendingAttachment = null;
        SetDisplayedSidebarMedium(null);
        _mediaSidebarDirty = false;
        CancelSidebarStripLoad();
        OfferSidebarVideo(null, null);
        if (_sidebarVideo is { } video) OpenActions.Start(() => _inlineVideo.ReleaseAsync(video), "reader.video.release");
        if (keepPicture) _mediaSidebar?.ClearStrip();
        else ReleaseKeptMediaSidebarPicture();
    }

    // The hidden sidebar keeps nothing (the picture goes back to its cache).
    private void ReleaseKeptMediaSidebarPicture()
    {
        if (_mediaSidebarShown) return;
        _sidebarShownDetail = string.Empty;
        _savedMediaSidebarRow = null;
        _savedSidebarTags = null;
        _mediaSidebar?.ShowEmpty();
    }

    private void SaveMediaSidebarWidth()
    {
        if (_ended || ReaderMedia.SidebarLayoutLocked || !_mediaSidebarShown || _mediaSidebarAtBottom
            || _mediaSidebarHost is not { } host || _mediaSidebar is not { } sidebar) return;
        ColumnDefinition side = host.ColumnDefinitions[Grid.GetColumn(sidebar)];
        if (!side.Width.IsAbsolute || side.Width.Value <= 0) return;
        int width = ReaderMediaSidebarRules.ClampWidth(Math.Min(side.Width.Value, side.MaxWidth));
        if (width == ReaderMedia.SidebarWidth) return;
        // Kept without a re-layout (the column already has this width) and written alone, like the View menu's switches.
        _readerDisplayPreferences.Media = ReaderMedia with { SidebarWidth = width };
        double gaps = ReaderMediaSidebarRules.Gaps(largeReader: !ReferenceEquals(host, ArchiveReaderPane));
        _mediaSidebarAppliedWidth = ReaderMediaSidebarRules.EffectiveWidth(width, host.Bounds.Width, gaps, ReaderMedia.ContentMinimumWidth);
        if (SaveReaderMediaSwitches is { } save)
            _ = SaveMediaSwitchAsync(save(config => config.ReaderMediaSidebarWidth = width, [SettingsFieldId.ReaderMediaSidebarWidth]));
    }

    internal void ApplyMediaSidebarPlacement(MediaSidebarPlacement placement, bool save = true, bool? dockRight = null)
    {
        if (_ended) return;
        MediaSidebarPlacement normalized = Config.NormalizeMediaSidebarPlacement(placement);
        bool right = dockRight ?? ReaderMedia.SidebarRight;
        bool sideChanged = right != ReaderMedia.SidebarRight;
        if (normalized == ReaderMedia.SidebarPlacement && !sideChanged) return;
        ActiveMediaSidebarDockState.ClearDrag();
        _readerDisplayPreferences.Media = ReaderMedia with { SidebarPlacement = normalized, SidebarRight = right };
        LayoutMediaSidebar();
        if (save && SaveReaderMediaSwitches is { } saveSwitches)
            OpenActions.Start(() => SaveMediaSwitchAsync(saveSwitches(config =>
            {
                config.ReaderMediaSidebarPlacement = normalized;
                if (sideChanged) config.ReaderMediaSidebarSide = right ? Config.ReaderMediaSidebarSideRight : Config.ReaderMediaSidebarSideLeft;
            }, sideChanged ? [SettingsFieldId.ReaderMediaSidebarPlacement, SettingsFieldId.ReaderMediaSidebarSide]
                : [SettingsFieldId.ReaderMediaSidebarPlacement])), "reader.media-sidebar.placement");
    }

    private void SetMediaSidebarLayoutLock(bool locked)
    {
        ActiveMediaSidebarDockState.ClearDrag();
        _readerDisplayPreferences.Media = ReaderMedia with { SidebarLayoutLocked = locked };
        _sidebarDock?.RefreshHeader();
        DescribeThreadListHeader();
        LayoutMediaSidebar();
        if (SaveReaderMediaSwitches is { } save)
            OpenActions.Start(() => SaveMediaSwitchAsync(save(
                config => config.ReaderMediaSidebarLayoutLocked = locked, [])), "reader.media-sidebar.lock");
    }

    internal void ApplyMediaSidebarDockHeight(int dockHeight, bool save = true, bool manual = true)
    {
        if (_ended) return;
        int clamped = AdaptiveMediaDockRules.ClampBottomHeight(dockHeight);
        ActiveMediaSidebarDockState.ClearDrag();
        bool changed = clamped != ReaderMedia.SidebarDockHeight || manual != ReaderMedia.SidebarDockHeightManual;
        ApplyReaderMediaPreferences(ReaderMedia with { SidebarDockHeight = clamped, SidebarDockHeightManual = manual });
        if (save && changed && SaveReaderMediaSwitches is { } saveSwitches)
            OpenActions.Start(() => SaveMediaSwitchAsync(saveSwitches(
                config =>
                {
                    config.ReaderMediaSidebarDockHeight = clamped;
                    config.ReaderMediaSidebarDockHeightManual = manual;
                }, [SettingsFieldId.ReaderMediaSidebarDockHeight])),
                "reader.media-sidebar.dock-height");
    }

    private void ConfigureMediaSidebarSplitterMode(bool atBottom)
    {
        if (_mediaSidebarSplitter is not { } splitter) return;
        AdaptiveMediaDockGrip.Configure(
            splitter,
            () => ActiveMediaSidebarDockState,
            atBottom,
            ReaderMediaSidebarRules.SplitterWidth,
            () =>
            {
                Grid? host = _largeReader ? _largeReaderFrame : ArchiveReaderPane;
                return MediaSidebarAvailableHeight(host?.Bounds.Height ?? 0, ActiveMediaSidebarDockState.WasAtBottom);
            },
            () => ReaderMedia.SidebarDockHeight,
            () => LayoutMediaSidebar(),
            (height, manual) => ApplyMediaSidebarDockHeight(height, manual: manual),
            () => !_ended && _mediaSidebarShown && _mediaSidebarAtBottom,
            "reader.sidebar.splitter",
            sideToolTip: false,
            readContentMinimumHeight: MediaSidebarContentMinimumHeight,
            canResize: () => !ReaderMedia.SidebarLayoutLocked,
            atTop: () => _mediaSidebarAtTop);
    }

    private static void LocalizeMediaSidebarSplitter(PanelResizeGrip splitter) =>
        AdaptiveMediaDockGrip.Localize(splitter, "reader.sidebar.splitter", sideToolTip: false);

    // ---- switch and commands -------------------------------------------------------------------------------------------------

    private (bool Enabled, string Content, string Name, string Tip)? _mediaSidebarTogglePresentation;

    private void RefreshMediaSidebarToggle()
    {
        if (ReaderMediaSidebarToggle is not { } button) return;
        bool enabled = CanToggleMediaSidebar;
        bool on = MediaSidebarEnabled;
        string content = Texts.T("reader.sidebar.compact");
        string name = CommandCatalog.Label("reader.sidebar.toggle");
        string tip = CommandBindings.Tooltip("reader.sidebar.toggle", MediaSidebarHint());
        var presentation = (enabled, content, name, tip);
        if (button.IsChecked != on) button.IsChecked = on;
        if (_mediaSidebarTogglePresentation == presentation) return;
        // The paired toolbar glyphs identify Threads and Media even when both panels are set to open on the left.
        CommandBindings.EnsureIconBeforeText(button, CommandCatalog.IconForState("reader.sidebar.toggle", "right"));
        _mediaSidebarTogglePresentation = presentation;
        button.IsEnabled = enabled;
        button.Content = content;
        ReaderSidebarToggles.Describe(button, name, tip);
    }

    private string? MediaSidebarHint()
    {
        ReaderMediaPreferences media = ReaderMedia;
        AdaptiveMediaDockState dockState = ActiveMediaSidebarDockState;
        bool? previousCollapse = dockState.WasOnSide.HasValue ? !dockState.WasOnSide.Value : null;
        bool? previousBottom = dockState.WasAtBottom;
        Grid? host = _largeReader ? _largeReaderFrame : ArchiveReaderPane;
        double width = MediaSidebarReaderWidth(host?.Bounds.Width ?? 0, previousCollapse);
        double availableHeight = MediaSidebarAvailableHeight(host?.Bounds.Height ?? 0, previousBottom);
        bool on = MediaSidebarEnabled;
        double gaps = ReaderMediaSidebarRules.Gaps(_largeReader);
        AdaptiveMediaDockPlan dockPlan = ReaderMediaSidebarRules.ResolveDock(
            media with { Sidebar = true, SidebarAlways = true }, _largeReader, width, availableHeight,
            currentlyCollapsedByWidth: previousCollapse, currentlyAtBottom: previousBottom);
        if (!dockPlan.IsShown && AdaptiveMediaDockGrip.CollapseHint(dockPlan.CollapsedByWidth, dockPlan.CollapsedByHeight,
                "reader.sidebar.collapsed", "reader.sidebar.collapsedHeight",
                ReaderMediaSidebarRules.MinimumReaderWidth(media, currentlyCollapsed: true, gaps: gaps)) is { } collapseHint)
            return collapseHint;
        // The archive view while the sidebar shows only in the large reader: it says where it is (the switch shows it here too).
        if (!_largeReader && !_useWideSidebar && media.Sidebar && !on) return Texts.T("reader.sidebar.largeOnly");
        if (on) return null;
        string? shortcut = CommandCatalog.ShortcutDisplay("reader.sidebar.toggle");
        return string.IsNullOrWhiteSpace(shortcut) ? Texts.T("reader.sidebar.discoverNoKey") : Texts.T("reader.sidebar.discover", shortcut);
    }

    internal string? ToggleSidebarFacts()
    {
        bool shown = _mediaSidebarShown;
        if (!shown && !MediaSidebarEnabled)
            ToggleMediaSidebar();
        ReaderMediaSidebar sidebar = EnsureMediaSidebar();
        if (!shown) sidebar.ConfigureInfo(ReaderMedia);
        sidebar.ToggleFactsFromShortcut(shown);
        return _mediaSidebarShown ? null : MediaSidebarHint();
    }

    internal bool CanToggleMediaSidebar => !_ended && !IsFilenameSearchOpen && !IsReaderDialogOpen;

    /// <summary>
    /// The View option and Primary+Shift+M: switches the sidebar of the view it is used in and stores the choice (large reader: on or off;
    /// archive view: Always or Large reader only, see <see cref="ReaderMediaSidebarRules.Toggled"/>).
    /// </summary>
    internal void ToggleMediaSidebar()
    {
        if (!CanToggleMediaSidebar || _ended) return;
        // A native resize still waiting for its quiet timer must be applied first, or the toggle decides on the old wide/narrow state.
        (_largeReader ? _readerWideSidebar : _archiveWideSidebar)?.FinishWindowResize();
        if (_ended) return;
        ReaderMediaPreferences media = ReaderMedia;
        if ((_mediaSidebar?.IsKeyboardFocusWithin == true || _mediaSidebarSplitter?.IsFocused == true)
            && MediaSidebarEnabled)
        {
            FocusSelectedPostOrList();
        }
        bool wide = _useWideSidebar;
        bool closed = WideSidebarRule.ClosedAfterToggle(wide, media.SidebarClosedWide, opening: !MediaSidebarEnabled);
        ReaderMediaPreferences next = (wide ? media : ReaderMediaSidebarRules.Toggled(media, _largeReader))
            with { SidebarClosedWide = closed };
        ApplyReaderMediaPreferences(next);
        // Only what the switch decides is written: another setting changed meanwhile (a width in Settings) is not overwritten.
        if (SaveReaderMediaSwitches is { } save)
            _ = SaveMediaSwitchAsync(save(config =>
            {
                config.ReaderMediaSidebarClosedWide = closed;
                if (wide) return;
                config.ReaderMediaSidebar = next.Sidebar;
                config.ReaderMediaSidebarScope = next.SidebarAlways ? Config.ReaderMediaSidebarScopeAlways : Config.ReaderMediaSidebarScopeLargeReader;
            }, wide ? [] : [SettingsFieldId.ReaderMediaSidebar, SettingsFieldId.ReaderMediaSidebarScope]));
    }

    /// <summary>The × of the sidebar: turns it off for this view (and stores the choice), the focus goes back to the selected post. Escape only moves the focus (RD-01).</summary>
    internal void CloseMediaSidebar()
    {
        if (!MediaSidebarEnabled) return;
        FocusSelectedPostOrList();
        ToggleMediaSidebar();
    }

    private bool IsMediaSidebarSource(object? source) =>
        _mediaSidebarShown && source is Visual visual && ((_mediaSidebar is { } sidebar && visual.GetSelfAndVisualAncestors().Contains(sidebar))
            || (_mediaSidebarSplitter is { } splitter && visual.GetSelfAndVisualAncestors().Contains(splitter)));

    private void FocusSelectedPostOrList(NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (ArchiveMediaTab.IsSelected)
        {
            FocusSelectedMedia(method);
            return;
        }
        ListBox posts = ArchivePosts;
        if (posts.SelectedItem is { } item && posts.ContainerFromItem(item) is Control container && container.Focus(method)) return;
        posts.Focus(method);
    }

    internal bool CanStepMediaSidebar(int delta) => !_ended && _mediaSidebarShown && !IsReaderDialogOpen && !ArchiveMediaTab.IsSelected
        && ArchivePosts.SelectedItem is ArchivePostRow { ShowsMedia: true } post
        && ReaderMediaSidebarRules.CanStep(SidebarIndexOf(post), post.Attachments.Count, delta);

    private void OnMediaSidebarStepKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || IsInlineMediaTagSource(e.Source) || ShortcutService.IsCapturing || _ended || _busy || _obscuredByGallery || IsReaderDialogOpen
            || !_mediaSidebarShown || sender is not Control owner || e.Source is not Visual source
            || !source.GetSelfAndVisualAncestors().Contains(owner)
            || !CommandRouter.IsRoutingContextActive(owner, source)) return;
        if (IsMediaSidebarSource(source) && !CommandRouter.IsNativeInput(source, e.Key)
            && ShortcutService.Current.Matches(e, "thread.show-in-media", "reader")
            && _mediaSidebar?.TryRunStageHeaderCommand(onlyThread: true) == true)
        {
            e.Handled = true;
            return;
        }
        if (SidebarStageBar?.RouteRatingKey(e) == true) { e.Handled = true; return; }
        if (CanToggleMediaSidebar && _mediaSidebar?.RouteInfoKey(e) == true) return;
        if (ArchiveMediaTab.IsSelected) return;
        int direction = ReaderSidebarStepKeys.Direction(e, ArchivePosts, _mediaSidebar?.Strip,
            id => ShortcutService.Current.Matches(e, id));
        if (direction == 0 && IsStageStepKey(e, source) is int stage and not 0)
        {
            // r93: ← → on the stage and its bar step like ‹ › (on to the neighbouring post with media), as on every stage.
            e.Handled = true;
            StepMediaSidebarStage(stage);
            return;
        }
        if (direction == 0) return;
        // At an edge the matching command is still ours; it must not fall through into list navigation.
        e.Handled = true;
        StepMediaSidebar(direction);
    }

    /// <summary>Alt+Shift+←/→: the previous or next medium of the focused post.</summary>
    internal void StepMediaSidebar(int delta)
    {
        if (!CanStepMediaSidebar(delta) || ArchivePosts.SelectedItem is not ArchivePostRow post) return;
        SelectMediaSidebarIndex(ReaderMediaSidebarRules.Step(SidebarIndexOf(post), post.Attachments.Count, delta));
    }

    /// <summary>A click, Enter or an arrow key on a thumbnail of the strip: that file of the focused post is shown.</summary>
    internal void SelectMediaSidebarIndex(int index, bool autoplay = false)
    {
        if (_ended || !_mediaSidebarShown || IsReaderDialogOpen || ArchivePosts.SelectedItem is not ArchivePostRow { ShowsMedia: true } post) return;
        int target = ReaderMediaSidebarRules.ClampIndex(index, post.Attachments.Count);
        if (target == _sidebarIndex && _displayedSidebarMedium is { } shown && ReferenceEquals(shown.Post, post)) return;
        if (autoplay && ReaderInlineVideoRules.CanOffer(_inlineVideo.Options, post.Attachments[target]))
            _sidebarPlayRequested = true;
        _sidebarPendingAttachment = (post, target);
        RefreshMediaSidebar();
    }

    // A click on a tile of the focused post (or of another post, which it then focuses) shows that medium here; a video plays here.
    private (ArchivePostRow Post, int Index)? _sidebarPendingAttachment;
    private bool _sidebarPlayRequested;

    private bool ShowTileInMediaSidebar(ArchiveAttachmentRow row)
    {
        if (!_mediaSidebarShown || _ended || IsReaderDialogOpen || _mediaSidebar == null) return false;
        ArchivePostRow? post = (ArchivePosts.ItemsSource as ReaderPostRows)?.Materialized
            .FirstOrDefault(candidate => candidate.Attachments.Any(attachment => ReferenceEquals(attachment, row)));
        if (post == null || !post.ShowsMedia) return false;
        int index = -1;
        for (int i = 0; i < post.Attachments.Count; i++) if (ReferenceEquals(post.Attachments[i], row)) { index = i; break; }
        _sidebarPlayRequested = ReaderInlineVideoRules.CanOffer(_inlineVideo.Options, row);
        _sidebarPendingAttachment = (post, index);
        if (ReferenceEquals(ArchivePosts.SelectedItem, post)) RefreshMediaSidebar();
        else ArchivePosts.SelectedItem = post;
        return true;
    }

    /// <summary>"Open in gallery" (and a click on the picture): the gallery at this medium, the same path as Enter on a post.</summary>
    internal void OpenMediaSidebarMedia()
    {
        if (_ended || !_mediaSidebarShown || IsReaderDialogOpen) return;
        if (ArchiveMediaTab.IsSelected)
        {
            if (SavedMediaSidebarRow is { } saved)
                OpenActions.Start(() => OpenAssetGalleryAsync(saved, _mediaSidebar?.FrameArea), "archive.media.open");
        }
        else if (_displayedSidebarMedium is { } shown && ReferenceEquals(_thread, shown.Thread))
            shown.Attachment.OpenPreview?.Invoke();
    }

    private int SidebarIndexOf(ArchivePostRow post) => _sidebarPendingAttachment is { } pending && ReferenceEquals(pending.Post, post)
        ? pending.Index : _sidebarPostKey == SidebarPostKey(post) ? _sidebarIndex : 0;

    private string SidebarPostKey(ArchivePostRow post) => _thread?.Summary.Id + "\n" + post.Id;

    private ArchiveAttachmentRow? CurrentSidebarAttachment() =>
        !ArchiveMediaTab.IsSelected && ArchivePosts.SelectedItem is ArchivePostRow { ShowsMedia: true } post
            ? post.Attachments[ReaderMediaSidebarRules.ClampIndex(SidebarIndexOf(post), post.Attachments.Count)] : null;

    // ---- following the selection -----------------------------------------------------------------------------------------------

    private void OnMediaSidebarSelectionChanged(bool selectionChanged = true)
    {
        if (!_mediaSidebarShown || _ended) return;
        if (selectionChanged)
        {
            // Withdraw the stale target while the next selection is throttled. Keep any
            // explicit tile activation for the new selection's offer.
            _sidebarVideoAutoplay?.Stop();
            _sidebarVideo?.Offer(null, null, null, string.Empty);
            _mediaSidebar?.BeginMetadataLoad();
            if (ArchiveMediaTab.IsSelected && _displayedSidebarMedium != null) SetDisplayedSidebarMedium(null);
            else _mediaSidebar?.InvalidateDecisionTarget();
            // Throttle starting the next decode, not retiring the previous selection. Otherwise an old completion can still publish
            // a picture/error (or a strip thumbnail) in the interval before the follow timer runs.
            CancelMediaSidebarLoad();
            CancelSidebarStripLoad();
            _sidebarAnnounceTimer?.Stop();
            if (!ArchiveMediaTab.IsSelected && ArchivePosts.SelectedItem is ArchivePostRow selected
                && (selected.IsStub || !selected.ShowsMedia))
            {
                // Text and hidden posts have no decode to throttle. Keep the sidebar in step with selection.
                _sidebarFollowTimer?.Stop();
                _sidebarThrottle.Reset();
                RefreshMediaSidebar();
                return;
            }
            ClearSidebarPostDetail();
        }
        long now = ReaderMonotonicMilliseconds();
        // A selection that is only cleared (a page or thread being rebuilt) waits for the tick: the picture does not flash away.
        bool hasSelection = ArchiveMediaTab.IsSelected ? SelectedMediaRow() != null : ArchivePosts.SelectedItem != null;
        if (!hasSelection) _sidebarThrottle.MarkPending();
        else if (_sidebarThrottle.Request(now)) { RefreshMediaSidebar(); return; }
        if (_manualReaderClock != null) return;
        DispatcherTimer timer = _sidebarFollowTimer ??= CreateSidebarTimer(TickMediaSidebarFollow);
        if (!timer.IsEnabled)
        {
            timer.Interval = TimeSpan.FromMilliseconds(!hasSelection
                ? ReaderMediaSidebarRules.FollowIntervalMs : _sidebarThrottle.Remaining(now));
            timer.Start();
        }
    }

    internal void TickMediaSidebarFollow()
    {
        if (_sidebarThrottle.Tick(ReaderMonotonicMilliseconds())) RefreshMediaSidebar();
    }

    private static DispatcherTimer CreateSidebarTimer(Action tick)
    {
        DispatcherTimer timer = new();
        timer.Tick += (_, _) => { timer.Stop(); tick(); };
        return timer;
    }

    // A wider or taller picture frame than the shown decode covers asks for one larger decode (through the same throttle).
    // Within NeedsLargerDecode's margin (the alignment's inset corrections, sub-dip layout jitter) nothing is decoded; the larger decode swaps in place.
    private void OnMediaSidebarFrameResized()
    {
        if (_ended || !_mediaSidebarShown || _mediaSidebar is not { Shown: { } shown } sidebar) return;
        (double Width, double Height) needed = ReaderMediaSidebarRules.PhysicalTarget(sidebar.Frame.Bounds.Size,
            TopLevel.GetTopLevel(sidebar)?.RenderScaling ?? 1);
        if (!ReaderMediaSidebarRules.NeedsLargerDecode(shown.PixelSize, needed, sidebar.Load.ShownSource)) return;
        OnMediaSidebarSelectionChanged(selectionChanged: false);
    }

    /// <summary>The gallery uncovered the reader: show a changed selection or retry an unanswered preview.</summary>
    internal void ResumeMediaSidebar()
    {
        if (_mediaSidebarShown && (_mediaSidebarDirty || _mediaSidebar is { Load.HasPicture: false, Load.Awaiting: false }))
            RefreshMediaSidebar();
    }

    /// <summary>
    /// Releases decoded sidebar and preview bitmaps and inline players while the Archive page
    /// (or the entire window) is hidden, keeping the open thread, selection and sidebar choice intact.
    /// </summary>
    internal void ReleaseHiddenMedia()
    {
        if (_ended) return;
        CancelMediaSidebarLoad();
        CancelSidebarStripLoad();
        _sidebarFollowTimer?.Stop();
        _sidebarAnnounceTimer?.Stop();
        _mediaSidebar?.InvalidateTagEditor();
        bool hadSidebarMedia = _mediaSidebar is { Load.HasPicture: true } || _mediaSidebar is { StripVisible: true }
            || _displayedSidebarMedium != null || _savedMediaSidebarRow != null;
        _mediaSidebar?.ReleasePicture();
        _mediaSidebar?.ClearStrip();
        if (_mediaSidebarShown && hadSidebarMedia) _mediaSidebarDirty = true;
        ClosePreview();
        _ = ReleaseInlineVideos();
        ParkReaderProjections();
    }

    /// <summary>
    /// Releases decoded media bitmaps and derived reference caches while the main window is hidden in the tray
    /// or minimized, keeping cached row media counts so restoring the window requires no extra disk scans.
    /// </summary>
    internal void ReleaseHiddenState()
    {
        if (_ended) return;
        ReleaseHiddenMedia();
        CancelArchiveMediaCounts();
        _archiveMediaCountCache.ReleaseWorkSnapshotReferences();
        InvalidateSuggestions();
    }

    /// <summary>Restores the Archive sidebar picture after the main window returns from the tray or minimize.</summary>
    internal void ResumeAfterHidden()
    {
        if (_ended) return;
        ResumeReaderProjections();
        ResumeMediaSidebar();
    }

    private void CancelMediaSidebarLoad()
    {
        _mediaSidebar?.Load.Cancel();
        _mediaSidebar?.CancelMetadataLoad();
        CancellationTokenSource? loading = _sidebarLoading;
        _sidebarLoading = null;
        try { loading?.Cancel(); } catch (ObjectDisposedException) { }
        // The running task owns disposal, including non-cooperative decodes after cancellation.
    }

    private bool IsSelectedSidebarMedium((ArchivedThreadView Thread, ArchivePostRow Post, ArchiveAttachmentRow Attachment) shown) =>
        _displayedSidebarMedium == shown && ReferenceEquals(_thread, shown.Thread)
        && ReferenceEquals(ArchivePosts.SelectedItem, shown.Post) && ReferenceEquals(CurrentSidebarAttachment(), shown.Attachment);

    private sealed record PostSidebarMetadata(ResolvedMediaAttachment? Resolved, ArchiveAssetRow? Saved, bool RatingKnown,
        string[]? Tags, string? TagsBlocked, MediaTagSubject? Subject);

    private void RefreshPostMediaSidebarDecisions()
    {
        if (_ended || !_mediaSidebarShown || _mediaSidebar is not { } sidebar || _displayedSidebarMedium is not { } shown
            || !ReferenceEquals(_thread, shown.Thread)) return;
        (ArchivedThreadView thread, ArchivePostRow post, ArchiveAttachmentRow row) = shown;
        ResourceId resource = thread.Summary.Id;
        IReadOnlyList<ArchiveAssetRow> assets = _assets;
        PrivateTagStoreSnapshot? tags = _privateTags;
        bool ratingsReadable = _mediaRatingError == null && GetMediaRating != null;
        bool Current() => !_ended && _available && _mediaSidebarShown && !_obscuredByGallery && IsSelectedSidebarMedium(shown);
        sidebar.LoadMetadata(Read, result => result.Tags != null && (result.Saved == null || result.RatingKnown), Current, Present, _lifetime.Token);

        Task<PostSidebarMetadata> Read(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ResolvedMediaAttachment? resolved = row.DisplayEntry?.AttachmentResolution
                ?? MediaAttachmentResolver.ResolveOrPreview(assets.Select(asset => asset.Manifest).Distinct(), resource, post.Id, row.Attachment);
            ArchiveAssetRow? saved = resolved == null ? null
                : assets.FirstOrDefault(asset => ReferenceEquals(asset.Manifest, resolved.Snapshot) && asset.Asset == resolved.Asset);
            string? blocked = tags == null ? MediaMenuReasons.TagsUnknown : null;
            MediaTagSubject? subject = null;
            if (tags != null && resolved != null && saved != null)
            {
                if (resolved.IsLegacy)
                {
                    GalleryAssetKey key = new(resource, saved.Manifest.Directory, saved.Asset.AssetId);
                    GalleryEntry[] candidates = GallerySelection.Build(thread, assets.Select(asset => asset.Manifest).DistinctBy(manifest => manifest.Directory),
                        allSavedVersions: true, includeOtherMedia: true).Entries.Where(entry => entry.Key == key
                        && entry.Post?.PostId == post.Id && entry.Attachment?.Position == row.Attachment.Position).ToArray();
                    (subject, blocked) = SidebarTagSubject(candidates);
                }
                else
                {
                    GalleryEntry entry = new(new(resource, saved.Manifest.Directory, saved.Asset.AssetId),
                        saved.Manifest, saved.Asset, null, row.Attachment, !saved.Asset.IsCurrent, false) { AttachmentResolution = resolved };
                    subject = MediaTagSubjects.Of(entry, out GalleryMediaTagUnavailable reason);
                    if (subject == null) blocked = MediaMenuReasons.Tags(reason);
                }
            }
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new PostSidebarMetadata(resolved, saved, saved != null && !saved.RatingUnavailable && ratingsReadable,
                subject != null ? tags?.TagsOf(subject).Select(tag => tag.Name.Display).ToArray() : null,
                blocked ?? (subject == null ? MediaMenuReasons.NotSaved : null), subject));
        }

        void Present(PostSidebarMetadata? result)
        {
            sidebar.ConfigureFavorite(row);
            ArchiveAssetRow? saved = result?.Saved;
            if (saved != null)
            {
                FavoriteAssetKey key = FavoriteAssetKey.From(resource, saved.Asset);
                bool known = result!.RatingKnown;
                sidebar.ConfigureRating(() => Current() && known && SetMediaRatingAsync != null && CanChangeMediaRating?.Invoke(key) == true,
                    () => known ? saved.Rating : null, value => SetMediaRatingAsync?.Invoke(key, value) ?? Task.CompletedTask, readFailed: !known);
            }
            else sidebar.ConfigureRating(null, null, null, readFailed: result == null);
            sidebar.SetTags(result?.Tags, result == null ? MediaMenuReasons.TagsUnknown : result.TagsBlocked);
            PresentSidebarSectionTags(sidebar, saved, resource, Current);
            ConfigureArchiveBottomMedia(sidebar, thread, post.Id, saved?.Asset, Current);
            sidebar.SetSourceFacts(resource.Source + " /" + resource.Board + "/ · " + resource.Thread, post.Author, post.Posted,
                saved?.Asset.Length, row.Attachment.ExpectedSize, row.Attachment.ProviderSizeHint,
                MediaProvenanceText.Summary(result?.Resolved?.Binding, saved?.Asset), saved?.Asset.IsCurrent == false, hash: saved?.Asset.Sha256,
                previewOnly: saved?.Asset.PreviewOnly == true);
        }
        if (row.DisplayEntry is { } display)
            sidebar.SetSavedVersion(display, selected =>
            {
                if (!IsSelectedSidebarMedium(shown) || _obscuredByGallery || !_mediaSidebarShown || _ended) return;
                row.ChooseSavedVersion(selected);
                if (LocalPreviewPolicy.Get(sidebar)?.IsActive == true)
                {
                    CancelSidebarStripLoad();
                    sidebar.ClearStrip();
                }
                InvalidateSidebarMediaMenu();
                RefreshMediaSidebar();
            });
    }

    private void PresentSidebarSectionTags(ReaderMediaSidebar sidebar, ArchiveAssetRow? saved, ResourceId thread, Func<bool> current)
    {
        sidebar.StageBar?.UseDirectColorEditor();
        var key = saved != null ? FavoriteAssetKey.From(thread, saved.Asset) : default;
        var (known, color) = saved != null && SidebarSectionLabel != null ? SidebarSectionLabel(key) : (false, (string?)null);
        bool Writable() => current() && sidebar.CanUseMediaActions && sidebar.IsLocalPictureExposed && !sidebar.IsShowingStalePicture;
        sidebar.StageBar?.DirectColorEditor?.Configure(saved == null ? null : Writable, known, color,
            SetSidebarSectionLabel == null || saved?.Asset.PreviewOnly != false ? null : value => SetSidebarSectionLabel(key, value),
            () => sidebar.VerifyImageActionAsync());
        sidebar.SetSectionTagTarget(current, color);
    }

    private void ConfigureArchiveBottomMedia(ReaderMediaSidebar sidebar, ArchivedThreadView thread, string? postId,
        MediaAssetReference? asset, Func<bool> current)
    {
        string url = thread.Summary.Url;
        bool hasSource = Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https";
        string? link = postId == null ? null : PostMenuText.Link(thread.Summary.Id, url, postId);
        sidebar.SetBottomActions(new(
            Location: hasSource ? () => current() ? ExternalLauncher.OpenAsync(url) : Task.CompletedTask : null,
            Post: postId != null ? async () =>
            {
                if (!current()) return;
                ArchiveContentTabs.SelectedIndex = 0;
                await FocusPostAsync(postId);
            } : null,
            Folder: asset != null && _openFolder != null ? () =>
            {
                if (current()) TryShowMediaInFolder(asset);
                return Task.CompletedTask;
            } : null,
            CopyLink: hasSource ? () => current() ? MenuClipboard.CopyAsync(sidebar, link ?? url) : Task.CompletedTask : null), postId);
    }

    private void RefreshMediaSidebar()
    {
        RefreshMediaSidebarContent();
        PresentSidebarStagePosition();
    }

    private void RefreshMediaSidebarContent()
    {
        if (_ended || _readerProjectionParked || !_mediaSidebarShown || _mediaSidebar is not { } sidebar) return;
        // Under the gallery nothing new is decoded; the reader catches up when it is uncovered.
        if (_obscuredByGallery) { _mediaSidebarDirty = true; return; }
        _mediaSidebarDirty = false;
        CancelMediaSidebarLoad();
        if (ArchiveMediaTab.IsSelected)
        {
            ClearSidebarPostDetail();
            sidebar.SetPostWithoutMedia(false);
            RefreshSavedMediaSidebar(sidebar);
            return;
        }
        _savedMediaSidebarRow = null;
        ArchivePostRow? post = ArchivePosts.SelectedItem as ArchivePostRow;
        string? key = post == null ? null : SidebarPostKey(post);
        bool samePost = string.Equals(key, _sidebarPostKey, StringComparison.Ordinal);
        _sidebarIndex = post == null ? 0 : SidebarIndexOf(post);
        _sidebarPendingAttachment = null;
        _sidebarPostKey = key;
        if (post == null)
        {
            ClearSidebarPostDetail();
            sidebar.SetPostWithoutMedia(false);
            SetDisplayedSidebarMedium(null);
            CancelSidebarStripLoad();
            OfferSidebarVideo(null, null);
            // Say what is true (RD-03, RD-04): a thread being read, a view being prepared or a view without posts is no "select a post".
            bool threadLoading = (_thread == null && _selectedThread != null && _busy) || (_thread != null && Projection == null);
            bool noPosts = _thread != null && Projection is { Count: 0 };
            string keyForState = ReaderMediaSidebarRules.EmptyTextKey(threadLoading, noPosts);
            if (threadLoading && LocalPreviewPolicy.Get(sidebar)?.IsActive != true)
                sidebar.ShowThreadLoading(Texts.T(keyForState)); // the previous picture stays until the new post is known
            else
            {
                sidebar.ShowEmpty(keyForState, noPosts ? "reader.sidebar.title" : null);
                sidebar.BindLocalPicture(null);
                ScheduleSidebarAnnouncement(Texts.T(noPosts ? keyForState : "reader.sidebar.regionEmpty"));
            }
            return;
        }
        if (post.IsStub || !post.ShowsMedia)
        {
            SetDisplayedSidebarMedium(null);
            CancelSidebarStripLoad();
            sidebar.ClearStrip();
            OfferSidebarVideo(null, null);
            sidebar.BindLocalPicture(null);
            sidebar.Describe(post.NumberLabel, string.Empty, string.Empty, false);
            sidebar.ConfigureFavorite(null);
            sidebar.SetPostWithoutMedia(true);
            if (ShowsSidebarPostDetail(post))
            {
                sidebar.ShowNoMedia(string.Empty);
                ShowSidebarPostDetail(post, samePost);
            }
            else
            {
                ClearSidebarPostDetail();
                string reason = Texts.T("reader.sidebar.hidden", post.Id);
                sidebar.ShowNoMedia(reason);
                ScheduleSidebarAnnouncement(reason);
            }
            return;
        }
        ClearSidebarPostDetail();
        sidebar.SetPostWithoutMedia(false);
        int count = post.Attachments.Count;
        _sidebarIndex = ReaderMediaSidebarRules.ClampIndex(_sidebarIndex, count);
        ArchiveAttachmentRow row = post.Attachments[_sidebarIndex];
        CapturedAttachmentText file = CapturedAttachmentText.Of(row);
        string postLine = post.NumberLabel;
        // Tom (16.11.2026): the medium already shown (a rebuilt page, a refreshed thread, a larger frame, the sidebar back from the other host) keeps
        // its picture: no load at all while it covers the frame, otherwise a larger decode that swaps in place (ReaderMediaSidebarLoadState).
        ArchiveAssetRow? selected = _thread is { } thread ? FindMatchingAsset(thread.Summary.Id, post.Id, row.Attachment, _assets) : null;
        string mediumKey = selected == null ? SidebarMediumKey(post, row)
            : string.Join("\n", SidebarMediumKey(post, row), selected.Manifest.Directory, selected.Asset.AssetId, selected.Asset.Sha256);
        if (LocalPreviewPolicy.Get(sidebar)?.IsActive == true && sidebar.Load.HasPicture && sidebar.Load.ShownKey != mediumKey)
            sidebar.ShowPlaceholder(Texts.T("reader.sidebar.loading"));
        (double Width, double Height) target = MediaSidebarTarget(sidebar);
        ReaderMediaLoadTicket ticket = sidebar.Load.Begin(mediumKey, target);
        sidebar.BeginMetadataLoad();
        if (!ticket.UpToDate && !ticket.SameMedium)
            sidebar.SetImageVerification(null);
        ThreadMediaPositions? media = _thread?.MediaPositions;
        int? number = media?.NumberOf(post.Id, row.Attachment.Position);
        GalleryTagPanelPosition? position = media != null && number is int at ? new(at, media.Count, false) : null;
        SetDisplayedSidebarMedium(_thread, post, row);
        sidebar.Describe(postLine, file.Name, string.Empty, row.OpenPreview != null, position, mediumKey: mediumKey);
        if (!ticket.SameMedium)
            sidebar.BindLocalPicture(new(default, BooruPreviewTreatment.Show, () => false), _sidebarVideo);
        if (ticket.SameMedium && _sidebarShownDetail.Length > 0) sidebar.SetDetail(_sidebarShownDetail);
        RefreshMediaSidebarDecisions();
        UpdateSidebarStrip(sidebar, post, samePost);
        OfferSidebarVideo(post, row);
        string announcement = ReaderMediaSidebarRules.RegionText(post.Id, _sidebarIndex, count, file);
        if (media != null && number is int current)
            announcement += " · " + Texts.T("tags.quick.gallery.position", current, media.Count);
        ScheduleSidebarAnnouncement(announcement);
        CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _sidebarLoading = loading;
        if (ticket.UpToDate)
        {
            // Nothing to decode: only the gallery's fit limit may have changed (the picture's largest size); a video's autoplay is offered as after
            // a load (it starts nothing that already plays) and the neighbours are warmed again.
            if (sidebar.Load.ShownSource is { } source)
                sidebar.LimitPicture(ReaderMediaSidebarRules.MaximumDisplay(source.Width, _sidebarFit), ReaderMediaSidebarRules.MaximumDisplay(source.Height, _sidebarFit));
            ScheduleSidebarVideoAutoplay();
            MediaSidebarTask = Task.WhenAll(sidebar.MetadataTask, RunMediaSidebarLoadAsync(loading, token => RewarmMediaSidebarNeighboursAsync(post, target, token)));
            return;
        }
        MediaSidebarTask = Task.WhenAll(sidebar.MetadataTask, RunMediaSidebarLoadAsync(loading,
            token => LoadMediaSidebarAsync(sidebar, post, row, mediumKey, ticket, target, token)));
    }

    private Task RunMediaSidebarLoadAsync(CancellationTokenSource loading, Func<CancellationToken, Task> work) =>
        CancellationWork.RunAsync(loading, work, () =>
        {
            if (ReferenceEquals(_sidebarLoading, loading)) _sidebarLoading = null;
        });

    private static bool ShowsSidebarPostDetail(ArchivePostRow post) => !post.IsStub && !post.HasAttachments;

    private ScrollViewer CreateSidebarPostDetail()
    {
        ContentControl content = new()
        {
            ContentTemplate = (IDataTemplate)Resources["ReaderSidebarPostDetail"]!,
            Padding = new Thickness(8),
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            [!TemplatedControl.FontSizeProperty] = ArchivePosts[!TemplatedControl.FontSizeProperty],
            [!ReaderBodyTextBlock.LineHeightFactorProperty] = ArchivePosts[!ReaderBodyTextBlock.LineHeightFactorProperty],
            [!ReaderBodyTextBlock.LineHeightPercentProperty] = ArchivePosts[!ReaderBodyTextBlock.LineHeightPercentProperty],
            [!ReaderBodyTextBlock.SpoilerModeProperty] = ArchivePosts[!ReaderBodyTextBlock.SpoilerModeProperty]
        };
        ScrollViewer detail = new()
        {
            Name = "ReaderSidebarPostDetail",
            Content = content,
            IsVisible = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetAutomationId(detail, "ReaderSidebarPostDetail");
        DeferredLayoutUpdate loadReplies = new(() => LoadSidebarPostReplies(detail, content));
        detail.AttachedToVisualTree += (_, _) => loadReplies.Request();
        // The frame can attach while the shell's reader host is still hidden.
        detail.LayoutUpdated += (_, _) => loadReplies.Request();
        return detail;
    }

    private void ShowSidebarPostDetail(ArchivePostRow post, bool samePost)
    {
        if (_sidebarPostDetail is not { Content: ContentControl content } detail) return;
        if (!ReferenceEquals(content.Content, post))
        {
            SidebarQuotePreview.Hide();
            content.Content = post;
            if (!samePost) detail.Offset = default;
        }
        detail.IsVisible = true;
        string label = Texts.T("reader.sidebar.postDetail", post.Id);
        AutomationProperties.SetName(detail, label);
        ScheduleSidebarAnnouncement(label);
        LoadSidebarPostReplies(detail, content);
    }

    private void LoadSidebarPostReplies(ScrollViewer detail, ContentControl content)
    {
        // The large reader can prepare its sidebar before its host attaches or becomes visible.
        if (!_ended && _mediaSidebarShown && !_obscuredByGallery && detail.IsAttachedToVisualTree() && detail.IsEffectivelyVisible
            && content.Content is ArchivePostRow { BacklinkCount: not 0, RepliesLoaded: false, RepliesLoading: false, HasRepliesError: false } post
            && ReferenceEquals(ArchivePosts.SelectedItem, post))
            OpenActions.Start(() => LoadInlineRepliesAsync(post), "archive.sidebar.replies");
    }

    private void ClearSidebarPostDetail()
    {
        if (_sidebarPostDetail is not { IsVisible: true, Content: ContentControl content } detail) return;
        SidebarQuotePreview.Hide();
        detail.IsVisible = false;
        content.Content = null;
    }

    private void SetDisplayedSidebarMedium(ArchivedThreadView? thread, ArchivePostRow? post = null, ArchiveAttachmentRow? attachment = null)
    {
        (ArchivedThreadView, ArchivePostRow, ArchiveAttachmentRow)? next = thread != null && post != null && attachment != null
            ? (thread, post, attachment) : null;
        if (_displayedSidebarMedium == next) return;
        _displayedSidebarMedium = next;
        InvalidateSidebarMediaMenu();
        _mediaSidebar?.InvalidateDecisionTarget();
    }

    // The identity of a medium in the sidebar: the thread, the post and the attachment (as the inline video's slot keys it), stable across rebuilt rows.
    private string SidebarMediumKey(ArchivePostRow post, ArchiveAttachmentRow row) =>
        _thread?.Summary.Id + "\n" + post.Id + "\n" + row.PlaybackKey;

    // ---- the thumbnail strip of a post with several files (R11) ----------------------------------------------------------------------

    private ArchivePostRow? CurrentSidebarStripPost(ReaderMediaSidebar.StripTarget target)
    {
        if (ArchiveMediaTab.IsSelected || !_mediaSidebarShown || _thread?.Summary.Id != target.Thread || _selectedThread != target.Thread
            || ArchivePosts.SelectedItem is not ArchivePostRow { ShowsMedia: true } post || post.Id != target.PostId
            || (uint)target.Index >= (uint)post.Attachments.Count) return null;
        return ReaderInlineVideoSlot.KeyOf(post.Attachments[target.Index].Attachment) == target.AttachmentKey ? post : null;
    }

    private void ActivateSidebarStripTarget(ReaderMediaSidebar.StripTarget target)
    {
        if (CurrentSidebarStripPost(target) == null) return;
        SelectMediaSidebarIndex(target.Index);
        OpenMediaSidebarMedia();
    }

    private void CancelSidebarStripLoad()
    {
        CancellationTokenSource? loading = _sidebarStripLoading;
        _sidebarStripLoading = null;
        try { loading?.Cancel(); } catch (ObjectDisposedException) { }
        // The running task owns disposal, including non-cooperative decodes after cancellation.
    }

    // The strip shows all files of the focused post in a horizontal virtualized filmstrip; only thumbnails inside the visible viewport
    // window are decoded through the reader's thumbnail gate and cache, and scrolled-out thumbnails release their leases automatically.
    private void UpdateSidebarStrip(ReaderMediaSidebar sidebar, ArchivePostRow post, bool samePost)
    {
        Func<int, ReaderMediaSidebar.StripTarget>? targetOf = _thread is { } thread
            ? index => new(thread.Summary.Id, post.Id, index, ReaderInlineVideoSlot.KeyOf(post.Attachments[index].Attachment))
            : null;
        int count = post.Attachments.Count;
        bool rebuilt = sidebar.ShowStrip(count, _sidebarIndex, ReaderMedia.Clamped().StripLimit,
            index => CapturedAttachmentText.Of(post.Attachments[index]).Name, samePost, targetOf,
            isVideoOf: index => ReaderInlineVideoRules.IsVideo(post.Attachments[index].Attachment.OriginalFileName ?? post.Attachments[index].Attachment.MediaId));
        if (!sidebar.StripVisible) { CancelSidebarStripLoad(); return; }
        // A selection rebuild can retire the previous load without changing this post's strip geometry. Resume its missing thumbnails.
        if (!rebuilt && _sidebarStripLoading != null) return;
        StartSidebarStripDecode(sidebar, post);
    }

    private void StartSidebarStripDecode(ReaderMediaSidebar sidebar, ArchivePostRow post)
    {
        if (!sidebar.StripVisible) { CancelSidebarStripLoad(); return; }
        List<int> missing = sidebar.VisibleStripIndexes
            .Where(index => index >= 0 && index < post.Attachments.Count && !sidebar.HasStripPicture(index))
            .ToList();
        if (missing.Count == 0) return;
        CancelSidebarStripLoad();
        CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _sidebarStripLoading = loading;
        MediaSidebarStripTask = CancellationWork.RunAsync(loading,
            token => LoadSidebarStripAsync(sidebar, post, missing, token), () =>
            {
                if (ReferenceEquals(_sidebarStripLoading, loading)) _sidebarStripLoading = null;
            });
    }

    private async Task LoadSidebarStripAsync(ReaderMediaSidebar sidebar, ArchivePostRow post, IReadOnlyList<int> indexes, CancellationToken token)
    {
        async Task LoadOne(int index)
        {
            if (post.Attachments[index].LoadStripThumbnail is not { } load) return;
            try
            {
                Bitmap? bitmap = await load(ReaderMediaMultiRules.ThumbnailDecodeWidth, ReaderMediaMultiRules.ThumbnailDecodeHeight, token);
                if (bitmap == null) return;
                if (token.IsCancellationRequested || _ended || !_mediaSidebarShown) { MediaTileThumbnails.Release(bitmap); return; }
                sidebar.SetStripPicture(index, bitmap, MediaTileThumbnails.Release,
                    LocalPreviewIdentity.FromEntry(post.Attachments[index].DisplayEntry));
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                // A thumbnail that cannot be made stays a quiet placeholder; the shown medium reports its own failure.
                Serilog.Log.Debug(error, "A media sidebar strip thumbnail could not be shown");
            }
        }
        await Task.WhenAll(indexes.Select(LoadOne));
    }

    private void ScheduleSidebarAnnouncement(string text)
    {
        _sidebarAnnouncement = text;
        DispatcherTimer timer = _sidebarAnnounceTimer ??= CreateSidebarTimer(() =>
        {
            if (!_ended && _mediaSidebarShown)
                _mediaSidebar?.Announce(_sidebarAnnouncement, includeTitleInName: ArchiveMediaTab.IsSelected);
        });
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(ReaderMediaSidebarRules.AnnounceDelayMs);
        timer.Start();
    }

    private bool IsCurrentSidebarRequest(int request) => !_ended && _mediaSidebarShown && _mediaSidebar is { } sidebar && sidebar.Load.IsCurrent(request);

    // The frame's size in physical pixels; before the first layout an estimate from the configured width and the window height.
    private (double Width, double Height) MediaSidebarTarget(ReaderMediaSidebar sidebar)
    {
        Size frame = sidebar.Frame.Bounds.Size;
        if (frame.Width < 1 || frame.Height < 1)
        {
            double height = TopLevel.GetTopLevel(this)?.ClientSize.Height ?? 720;
            frame = new Size(Math.Max(1, ReaderMedia.Clamped().SidebarWidth - 32), Math.Max(1, height - 200));
        }
        return ReaderMediaSidebarRules.PhysicalTarget(frame, TopLevel.GetTopLevel(sidebar)?.RenderScaling ?? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    private Task LoadMediaSidebarAsync(ReaderMediaSidebar sidebar, ArchivePostRow post, ArchiveAttachmentRow row, string key,
        ReaderMediaLoadTicket ticket, (double Width, double Height) target, CancellationToken token)
    {
        ReaderMediaSidebarImageLoad load = new(sidebar, key, ticket, _sidebarFit, () => IsCurrentSidebarRequest(ticket.Request), token);
        return load.RunAsync(async ct =>
        {
            GalleryEntry? entry;
            try { entry = row.ResolveEntry == null ? null : await row.ResolveEntry(ct); }
            catch (ArchiveAttachmentNotSavedException error)
            {
                if (IsCurrentSidebarRequest(ticket.Request)) sidebar.SetImageVerification(false);
                return new ReaderMediaSidebarContent.Unavailable(error.Key);
            }
            ct.ThrowIfCancellationRequested();
            if (entry == null)
            {
                if (IsCurrentSidebarRequest(ticket.Request)) sidebar.SetImageVerification(false);
                return new ReaderMediaSidebarContent.Unavailable("archive.notSaved");
            }
            if (IsCurrentSidebarRequest(ticket.Request))
            {
                sidebar.BindLocalPicture(new(LocalPreviewIdentity.FromEntry(entry), BooruPreviewTreatment.Show,
                    () => !_ended && _mediaSidebarShown && !_obscuredByGallery && sidebar.DescribedMediumKey == key
                    && !sidebar.IsShowingStalePicture && !row.Shown.IsDeleted
                    && ArchivePosts.SelectedItem is ArchivePostRow { ShowsMedia: true } current && current.Id == post.Id
                    && (uint)_sidebarIndex < (uint)current.Attachments.Count
                    && current.Attachments[_sidebarIndex].Attachment.Position == row.Attachment.Position
                    && (current.Attachments[_sidebarIndex].DisplayEntry ?? row.DisplayEntry) is { } shown
                    && shown.Key == entry.Key && shown.Asset == entry.Asset), _sidebarVideo);
                RefreshPostMediaSidebarDecisions();
                OfferSidebarVideo(post, row);
            }
            if (entry.Kind == SavedMediaKind.Image)
            {
                if (sidebar.BeforePreviewDecodeForTests is { } beforeDecode) await beforeDecode(entry.Asset.Path, ct);
                return await load.ReadImageAsync(entry, new(target.Width, target.Height), ct);
            }
            if (IsCurrentSidebarRequest(ticket.Request)) sidebar.SetImageVerification(true, entry);
            if (entry.Kind == SavedMediaKind.Video && row.LoadSized is { } poster)
            {
                Bitmap? bitmap = await poster((int)target.Width, (int)target.Height, ct);
                // A missing poster must not disable playback of the resolved video; only the current request may offer autoplay.
                if (IsCurrentSidebarRequest(ticket.Request) && !ct.IsCancellationRequested) ScheduleSidebarVideoAutoplay();
                if (bitmap != null) return new ReaderMediaSidebarContent.Picture(bitmap, MediaTileThumbnails.Release, Playable: true);
            }
            return entry.Kind == SavedMediaKind.Video && entry.IsDifferentSavedVersion && _sidebarVideo?.IsOffered == true
                ? new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable", string.Empty)
                : new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable");
        }, picture =>
        {
            _sidebarShownDetail = picture.Source is { } source
                ? MediaFactGrid.FormatDimensions(source.Width, source.Height) : string.Empty;
            sidebar.SetDetail(_sidebarShownDetail);
        }, () => PreloadMediaSidebarNeighboursAsync(post, target, token));
    }

    // A refresh that found the shown picture up to date warms the neighbours again (the load it replaced may have been cancelled before it did).
    private async Task RewarmMediaSidebarNeighboursAsync(ArchivePostRow post, (double Width, double Height) target, CancellationToken token)
    {
        try { await PreloadMediaSidebarNeighboursAsync(post, target, token); }
        catch (OperationCanceledException) { }
        catch (Exception error) { Serilog.Log.Debug(error, "The media sidebar's neighbours could not be warmed again"); }
    }

    // The next medium of this post and the first of the posts before and after it, decoded in the background into the gallery cache
    // (they wait while a shown image is decoded) and given back at once: one step later they show from memory.
    private async Task PreloadMediaSidebarNeighboursAsync(ArchivePostRow post, (double Width, double Height) target, CancellationToken token)
    {
        using var reads = MeasurePreviewReads?.Invoke();
        List<ArchiveAttachmentRow> neighbours = new();
        if (_sidebarIndex + 1 < post.Attachments.Count) neighbours.Add(post.Attachments[_sidebarIndex + 1]);
        if (ArchivePosts.ItemsSource is ReaderPostRows rows && rows.IndexOf(post) is >= 0 and var at)
        {
            foreach (int index in new[] { at + 1, at - 1 })
                if (rows.MaterializedAt(index) is { ShowsMedia: true } near)
                    neighbours.Add(near.Attachments[0]);
        }
        GalleryDecodeRequest.Fit fit = new(target.Width, target.Height);
        int maximumPixels = _sidebarFit.PreviewMaximumPixels;
        await ReaderMediaSidebarRules.PreloadNeighboursAsync(neighbours.Select(neighbour => neighbour.ResolveEntry), async (entry, ct) =>
        {
            if (entry.Kind != SavedMediaKind.Image) return;
            (Bitmap bitmap, _) = await GalleryImageCache.DecodeThrough(GalleryImageCache.Shared,
                (saved, request, cancel) => GalleryImageDecoder.DecodeBackgroundPreviewAsync(saved, request, maximumPixels, cancel), entry, fit, ct);
            GalleryImageCache.Shared.Release(bitmap);
        }, token);
    }
}
