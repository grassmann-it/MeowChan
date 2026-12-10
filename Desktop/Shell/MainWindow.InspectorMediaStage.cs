using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Favorites;
using MeowChan.Tags;

namespace MeowChan;

public partial class MainWindow
{
    internal ReaderMediaSidebar? InspectorMediaStage { get; private set; }
    internal ReaderInlineVideoSlot? InspectorMediaStageVideo { get; private set; }
    private ItemStepper? _inspectorMediaPosition;
    private InspectorStageBar? _inspectorStageBar;
    private MediaSelectionTagServices? _inspectorBottomTagServices;
    private PanelCloseButton? _inspectorMediaStageClose;
    private (int Index, int Count)? _lastInspectorMediaPosition;
    private Control? _inspectorMediaStagePictureHost;
    private ContextMenuHost? _inspectorStageMenu;
    private readonly MiddleClickTracker _inspectorStageMiddleClick = new();
    private readonly WheelSteps _inspectorStageWheel = new();
    private DispatcherTimer? _inspectorMediaStageUpdate;
    private GalleryEntry? _inspectorStagedEntry;
    private bool _inspectorStageGalleryOpening;
    private GalleryFitPreferences _inspectorStageFit;
    private (string Key, double Width, double Height)? _inspectorStageAttempt;
    private double _inspectorStageDragSpan;
    private int _inspectorStageDragPercent;
    private bool _inspectorStageDragBottom;
    private bool _inspectorStageDragging;
    private bool _inspectorMediaDockPlacementPending;
    private bool _inspectorStageTransitionQueued;
    private int _inspectorStagePendingVisit;
    private (int Index, double Offset)? _inspectorStagePendingAnchor;
    private bool _inspectorStagePendingReveal;
    private bool _inspectorStagePendingFocus;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "The running picture load owns and disposes its request.")]
    private CancellationTokenSource? _inspectorStageLoad;

    private DispatcherTimer? _inspectorVideoHoverTimer;
    private (Panel Frame, GalleryEntry Entry)? _inspectorVideoHoverTarget;
    private (Panel Frame, Panel Host, ReaderInlineVideoSlot Slot)? _inspectorVideoHover;
    private Task _inspectorVideoHoverRelease = Task.CompletedTask;

    internal static bool InspectorStageFits(bool bottom, double tabWidth, double tabHeight) => bottom
        ? tabHeight >= Config.InspectorStageBottomMinimumHeight
            && tabWidth >= Config.InspectorStageBottomMinimumWidth
        : tabHeight >= Config.InspectorStageRightMinimumHeight
            && tabWidth >= Config.InspectorStageRightMinimumWidth;

    private void InitializeInspectorMediaStage()
    {
        InspectorMediaGrid.PreviewSelectionChanged += () =>
        {
            EndInspectorVideoHover(resumeStage: false);
            if (InspectorMediaStageHost.IsVisible && InspectorMediaGrid.PreviewIndex >= 0)
                _inspectorStagePendingAnchor = null;
            UpdateInspectorMediaLayout();
        };
        InspectorMediaGrid.VideoHovered = RequestInspectorVideoHover;
        InspectorMediaGrid.VideoHoverEnded = frame =>
        {
            if (_inspectorVideoHoverTarget is { } target && ReferenceEquals(frame, target.Frame))
                EndInspectorVideoHover();
        };
        AutomationProperties.SetAutomationId(InspectorMediaStageGrip, InspectorMediaStageGrip.Name);
        InspectorMediaStageGrip.ResizeStarted = () =>
        {
            bool bottom = _downloadsDetailsAtBottom;
            _inspectorStageDragBottom = bottom;
            _inspectorStageDragging = true;
            _inspectorStageDragSpan = bottom
                ? InspectorMediaContent.ColumnDefinitions[0].ActualWidth
                : InspectorMediaContent.RowDefinitions[0].ActualHeight;
            _inspectorStageDragPercent = _config.InspectorStagePercent(bottom);
        };
        InspectorMediaStageGrip.ResizeMoved = delta =>
        {
            if (!_inspectorStageDragging || _downloadsDetailsAtBottom != _inspectorStageDragBottom) return;
            bool bottom = _inspectorStageDragBottom;
            double total = (bottom ? InspectorMediaContent.Bounds.Width : InspectorMediaContent.Bounds.Height) - DetailsDockRules.Grip;
            if (total <= 0) return;
            SetInspectorStagePercent(bottom, (int)Math.Round(100 * (_inspectorStageDragSpan + delta) / total));
            _inspectorStageDragPercent = _config.InspectorStagePercent(bottom);
        };
        InspectorMediaStageGrip.ResizeCompleted = () =>
        {
            bool active = _inspectorStageDragging && _downloadsDetailsAtBottom == _inspectorStageDragBottom;
            bool bottom = _inspectorStageDragBottom;
            _inspectorStageDragging = false;
            if (!active) return;
            SetInspectorStagePercent(bottom, _inspectorStageDragPercent);
            SaveInspectorStagePercent(bottom);
        };
        InspectorMediaStageGrip.ResizeKey = ResizeInspectorStageWithKey;
        InspectorMediaStageGrip.ResetRequested = () => ResizeInspectorStageWithKey(Key.Enter);
    }

    private void LocalizeInspectorMediaStage()
    {
        InspectorMediaStageGrip.SetText(Texts.T("detail.stageResize"), Texts.T("detail.stageResizeHint"));
        _inspectorMediaStageClose?.LocalizeWithEscape(Texts.T("detail.stageClose"));
        if (InspectorMediaStage is { } stage)
        {
            stage.Localize();
            CommandBindings.Apply(stage.Open, "gallery.open", iconOnly: true);
            AutomationProperties.SetHelpText(stage, Texts.T("detail.stageKeys"));
        }
        _lastInspectorMediaPosition = null;
        PresentInspectorStageBar();
        PresentInspectorMediaPosition();
    }

    private void UpdateInspectorMediaLayout()
    {
        bool previewVisible = InspectorPreviewSlot.IsEffectivelyVisible && CanShowInspectorPreviews();
        bool tabVisible = ActiveInspectorTab == InspectorDetailTab.Media
            && InspectorMediaBody.IsEffectivelyVisible && previewVisible;
        bool wasShowing = InspectorMediaStageHost.IsVisible || InspectorMediaStageGrip.IsVisible;
        bool gridInSplitSlot = Grid.GetRow(InspectorMediaGrid) != 0 || Grid.GetColumn(InspectorMediaGrid) != 0;
        if (!tabVisible && !wasShowing && !gridInSplitSlot) return;
        // The current slot still has the size of the old dock until the new placement is arranged.
        if (_inspectorMediaDockPlacementPending && tabVisible && wasShowing && _inspectorStagedEntry is { } current
            && ReferenceEquals(InspectorMediaGrid.PreviewSelection, current) && CanPresentInspectorStage(current)) return;

        bool bottom = _downloadsDetailsAtBottom;
        Size slotSize = InspectorPreviewSlot.Bounds.Size;
        bool fits = tabVisible && InspectorStageFits(bottom, slotSize.Width, slotSize.Height);
        bool hasSelection = InspectorMediaGrid.IsVisible && InspectorMediaGrid.PreviewSelection != null;
        bool showStage = fits && hasSelection;
        bool wasSplit = wasShowing || gridInSplitSlot;
        bool returnFocus = !showStage && (InspectorMediaStageHost.IsKeyboardFocusWithin || InspectorMediaStageGrip.IsFocused);
        (int Index, double Offset)? scrollAnchor = wasSplit != showStage ? InspectorMediaGrid.CaptureScrollAnchor() : null;

        var columns = InspectorMediaContent.ColumnDefinitions;
        var rows = InspectorMediaContent.RowDefinitions;
        bool beside = showStage && bottom;
        bool above = showStage && !bottom;
        columns[0].MinWidth = beside ? Config.InspectorStageMinimumPaneWidth : 0;
        columns[2].MinWidth = beside ? Config.InspectorStageMinimumPaneWidth : 0;
        columns[1].Width = new GridLength(beside ? DetailsDockRules.Grip : 0);
        ApplyInspectorStageShare(bottom: true, split: beside);

        rows[0].MinHeight = above ? Config.InspectorStageMinimumPaneHeight : 0;
        rows[2].MinHeight = above ? Config.InspectorStageMinimumPaneHeight : 0;
        rows[1].Height = new GridLength(above ? DetailsDockRules.Grip : 0);
        ApplyInspectorStageShare(bottom: false, split: above);

        Grid.SetRow(InspectorMediaStageHost, 0);
        Grid.SetColumn(InspectorMediaStageHost, 0);
        Grid.SetRow(InspectorMediaStageGrip, above ? 1 : 0);
        Grid.SetColumn(InspectorMediaStageGrip, beside ? 1 : 0);
        InspectorMediaStageGrip.Orientation = beside ? Orientation.Vertical : Orientation.Horizontal;
        InspectorMediaStageGrip.ResizeDirection = beside ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        InspectorMediaStageGrip.IsVisible = showStage;

        Grid.SetRow(InspectorMediaGrid, above ? 2 : 0);
        Grid.SetColumn(InspectorMediaGrid, beside ? 2 : 0);
        InspectorMediaStageHost.Margin = beside ? new Thickness(0, 0, WorkspaceMetrics.Space4, 0)
            : above ? new Thickness(0, 0, 0, WorkspaceMetrics.Space4) : default;
        InspectorMediaGrid.Margin = beside ? new Thickness(WorkspaceMetrics.Space4, 0, 0, 0)
            : above ? new Thickness(0, WorkspaceMetrics.Space4, 0, 0) : default;
        InspectorMediaGrid.Height = double.NaN;
        InspectorMediaGrid.VerticalAlignment = VerticalAlignment.Stretch;

        if (showStage)
        {
            if (!_config.ReaderHoverVideoAutoplay) EndInspectorVideoHover();
            EnsureInspectorMediaStage();
            InspectorMediaStageHost.IsVisible = true;
            InspectorMediaStage!.SetDockPlacement(bottom, InspectorMediaStageHost.Bounds.Width);
            SizeInspectorMediaStagePicture();
            RefreshInspectorStagedEntry();
        }
        else StopInspectorMediaStage();

        if (wasSplit != showStage)
            QueueInspectorStageTransitionSync(scrollAnchor, revealSelection: showStage, returnFocus);
    }

    private void CancelInspectorStageTransitionSync()
    {
        _inspectorStagePendingAnchor = null;
        _inspectorStagePendingReveal = false;
        _inspectorStagePendingFocus = false;
    }

    private void QueueInspectorStageTransitionSync((int Index, double Offset)? anchor, bool revealSelection, bool returnFocus)
    {
        _inspectorStagePendingVisit = _inspectorMediaVisit;
        if (anchor is not null) _inspectorStagePendingAnchor = anchor;
        _inspectorStagePendingReveal = revealSelection;
        _inspectorStagePendingFocus = returnFocus;
        if (_inspectorStageTransitionQueued) return;
        _inspectorStageTransitionQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _inspectorStageTransitionQueued = false;
            int pendingVisit = _inspectorStagePendingVisit;
            (int Index, double Offset)? pendingAnchor = _inspectorStagePendingAnchor;
            bool reveal = _inspectorStagePendingReveal;
            bool focus = _inspectorStagePendingFocus;
            CancelInspectorStageTransitionSync();
            if (_isClosing || pendingVisit != _inspectorMediaVisit || !InspectorMediaGrid.IsEffectivelyVisible) return;
            // The expanding raster can recycle the old tile during layout.
            if (focus && ActiveInspectorTab == InspectorDetailTab.Media && !InspectorMediaStageHost.IsVisible
                && !InspectorMediaGrid.IsKeyboardFocusWithin && !InspectorMediaGrid.FocusCursorContainer(NavigationMethod.Tab))
                FocusInspectorPreviewTabs();
            if (pendingAnchor is { } saved && (saved.Index > 0 || saved.Offset < -0.5))
                InspectorMediaGrid.RestoreScrollAnchor(saved);
            if (reveal && InspectorMediaStageHost.IsEffectivelyVisible)
                InspectorMediaGrid.RevealPreviewCell();
        }, DispatcherPriority.Loaded);
    }

    private void SetInspectorStagePercent(bool bottom, int percent)
    {
        _config.SetInspectorStagePercent(bottom, percent);
        if (InspectorMediaStageGrip.IsVisible && _downloadsDetailsAtBottom == bottom)
            ApplyInspectorStageShare(bottom, split: true);
    }

    private void ApplyInspectorStageShare(bool bottom, bool split)
    {
        int percent = _config.InspectorStagePercent(bottom);
        GridLength stage = split ? new GridLength(percent, GridUnitType.Star) : GridLength.Star;
        GridLength tiles = split ? new GridLength(100 - percent, GridUnitType.Star) : new GridLength(0);
        if (bottom)
        {
            InspectorMediaContent.ColumnDefinitions[0].Width = stage;
            InspectorMediaContent.ColumnDefinitions[2].Width = tiles;
        }
        else
        {
            InspectorMediaContent.RowDefinitions[0].Height = stage;
            InspectorMediaContent.RowDefinitions[2].Height = tiles;
        }
    }

    private void SaveInspectorStagePercent(bool bottom)
    {
        int percent = _config.InspectorStagePercent(bottom);
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.SetInspectorStagePercent(bottom, percent)),
            "inspector.media-stage-share");
    }

    private bool ResizeInspectorStageWithKey(Key key)
    {
        bool bottom = _downloadsDetailsAtBottom;
        int current = _config.InspectorStagePercent(bottom);
        int percent = key switch
        {
            Key.Left when bottom => current - 2,
            Key.Right when bottom => current + 2,
            Key.Up when !bottom => current - 2,
            Key.Down when !bottom => current + 2,
            Key.Home => Config.InspectorStagePercentMinimum,
            Key.End => Config.InspectorStagePercentMaximum,
            Key.Enter => Config.InspectorStagePercentDefault(bottom),
            _ => -1
        };
        if (percent < 0) return false;
        SetInspectorStagePercent(bottom, percent);
        if (_config.InspectorStagePercent(bottom) != current)
            SaveInspectorStagePercent(bottom);
        return true;
    }

    internal bool TryDismissInspectorMediaStage()
    {
        if (ActiveInspectorTab != InspectorDetailTab.Media || !InspectorMediaBody.IsEffectivelyVisible)
            return false;
        if (!InspectorMediaStageHost.IsVisible
            && !(InspectorMediaGrid.IsKeyboardFocusWithin && InspectorMediaGrid.PreviewIndex >= 0))
            return false;
        CloseInspectorMediaStage();
        return true;
    }

    internal void CloseInspectorMediaStage()
    {
        if (InspectorMediaGrid.SelectedIndex < 0 && !InspectorMediaStageHost.IsVisible && !InspectorMediaStageGrip.IsVisible) return;
        InspectorMediaGrid.SelectPreviewIndex(-1);
        UpdateInspectorMediaLayout();
    }

    private void EnsureInspectorMediaStage()
    {
        if (InspectorMediaStage != null) return;
        DispatcherTimer update = new() { Interval = TimeSpan.FromMilliseconds(InspectorVideoPosters.ResizeDelayMilliseconds) };
        update.Tick += (_, _) =>
        {
            update.Stop();
            LoadInspectorStagePicture();
            PlayInspectorStageVideo();
        };

        ReaderMediaSidebar view = new(keyboardActions: true, fitVideoFrame: true, frameOnly: true, bottomDetails: true, bottomColorLabel: true)
        {
            Name = "InspectorMediaStage", TitleKey = "detail.stage", PixelOwner = PreviewOwner.DownloadsSplit,
            EmptyKey = "detail.previewEmpty", EmptyTitleKey = "detail.stage",
            Focusable = true, SingleClickActs = true, BottomDetailsMinimumWidth = Config.InspectorStageMinimumPaneWidth,
            DecisionKeyContext = "downloads"
        };
        view.AttachedToVisualTree += (_, _) => MotionPolicy.Changed += OnInspectorStageMotionChanged;
        view.DetachedFromVisualTree += (_, _) => MotionPolicy.Changed -= OnInspectorStageMotionChanged;
        AutomationProperties.SetAutomationId(view, view.Name);
        AutomationProperties.SetHelpText(view, Texts.T("detail.stageKeys"));
        view.PictureActivated += (_, _) => OpenInspectorStageGallery(view);
        view.GalleryRequested += (_, _) => OpenInspectorStageGallery(view);
        view.Frame.SizeChanged += (_, _) => QueueInspectorStageUpdate();
        ReaderInlineVideoSlot video = new(view.FrameArea, activatorWhenIdle: false)
        {
            // A native Windows drawable receives pointer input outside the stage's Avalonia route.
            ShortcutContext = "downloads", ContainVideoFrame = true, ForceSoftwareVideo = true,
            PictureActivated = () => OpenInspectorStageGallery(view), PointerPlayFocus = () => view.Focus(NavigationMethod.Pointer)
        };
        view.VideoRow.Children.Add(video.Below);
        view.Open.IsVisible = false;
        view.LocalPictureExposureChanged = () =>
        {
            if (view.IsLocalPictureExposed) PlayInspectorStageVideo();
        };

        PanelCloseButton close = new("InspectorMediaStageClose") { VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(close, close.Name);
        close.LocalizeWithEscape(Texts.T("detail.stageClose"));
        close.Click += (_, e) =>
        {
            e.Handled = true;
            CloseInspectorMediaStage();
        };

        ItemStepper position = new("InspectorMediaPosition", "InspectorMediaPrevious", "InspectorMediaNext")
        {
            ShowGroupIcon = false, IsVisible = false
        };
        position.Step += StepInspectorStage;
        InspectorStageBar navigation = new(position, close, InvokeInspectorStageAction,
            () => BuildInspectorStageMenu(view, overflow: true));
        navigation.Favorite.Configure(
            () => _inspectorStagedEntry is { } entry && InspectorStageIsCurrent(entry) && !_session.FavoritesUnreadable,
            () => _inspectorStagedEntry is { } entry && EffectiveArchiveFavorite(entry),
            () => _inspectorStagedEntry is { } entry ? WriteInspectorStageFavoriteAsync(entry, FavoriteKeyAction.Toggle) : Task.CompletedTask,
            hold: () => !_isClosing && _session.FavoritesUnreadable ? FavoriteStarHold.Unreadable : FavoriteStarHold.None);
        view.BottomDetailsVisibilityChanged += () =>
        {
            PresentInspectorStageBar();
            if (view.UsesHorizontalContentLayout && _inspectorStagedEntry is { } entry)
                ConfigureInspectorStageBottomDetails(view, entry);
        };
        var picture = new Panel { ClipToBounds = true, Children = { view, view.Open } };
        DeferredLayoutUpdate fitPicture = new(() =>
        {
            if (_isClosing || !InspectorMediaStageHost.IsEffectivelyVisible) return;
            view.SetDockPlacement(_downloadsDetailsAtBottom, picture.Bounds.Width);
            SizeInspectorMediaStagePicture();
        });
        picture.SizeChanged += (_, e) => { if (e.WidthChanged || e.HeightChanged) fitPicture.Request(); };
        Grid.SetRow(navigation, 1);
        Grid content = new()
        {
            RowDefinitions = new("*,Auto"), RowSpacing = WorkspaceMetrics.Space4, Children = { picture, navigation }
        };
        bool InStage(object? source) => !view.IsInlineTagSource(source)
            && source is Visual visual && (ReferenceEquals(visual, content) || content.IsVisualAncestorOf(visual));
        _inspectorStageMenu = ContextMenuHost.ForMedia(content, () => BuildInspectorStageMenu(view, overflow: false),
            resolveOrigin: () => view, acceptSource: InStage, allowItemControls: true, openOnPress: InStage, allowNativeContext: true);
        content.AddHandler(KeyDownEvent, OnInspectorStageKey, RoutingStrategies.Tunnel);
        view.Frame.AddHandler(PointerWheelChangedEvent, OnInspectorStageWheel, RoutingStrategies.Tunnel);
        view.Frame.AddHandler(PointerPressedEvent, OnInspectorStageMiddlePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        view.Frame.AddHandler(PointerReleasedEvent, OnInspectorStageMiddleReleased, RoutingStrategies.Tunnel);

        _inspectorMediaStagePictureHost = picture;
        _inspectorMediaPosition = position;
        _inspectorStageBar = navigation;
        _inspectorMediaStageClose = close;
        _inspectorMediaStageUpdate = update;
        InspectorMediaStageVideo = video;
        InspectorMediaStage = view;
        InspectorMediaStageHost.Children.Add(content);
    }

    private void SizeInspectorMediaStagePicture()
    {
        if (InspectorMediaStage is { } view && _inspectorMediaStagePictureHost is { } picture)
            view.SetDockPictureHeight(picture.Bounds.Height, _config.InspectorMediaHeightPercent);
    }

    private bool CanPresentInspectorMedia(GalleryEntry entry) => InspectorMediaBody.IsEffectivelyVisible
        && ActiveInspectorTab == InspectorDetailTab.Media && _inspectorMediaStamp is { } stamp && CanActivateInspectorThread(stamp)
        && InspectorMediaGrid.PreviewAllowed?.Invoke(entry) == true;

    private bool CanPresentInspectorStage(GalleryEntry entry) => InspectorMediaStageHost.IsEffectivelyVisible
        && CanPresentInspectorMedia(entry);

    private bool InspectorStageIsCurrent(GalleryEntry entry) => !_isClosing && ReferenceEquals(entry, _inspectorStagedEntry)
        && CanPresentInspectorStage(entry);

    private void RefreshInspectorStagedEntry()
    {
        if (InspectorMediaStage is not { } view || InspectorMediaStageVideo is not { } video || !InspectorMediaStageHost.IsVisible) return;
        if (InspectorMediaGrid.PreviewSelection is not { } entry || !CanPresentInspectorStage(entry))
        {
            ClearInspectorStagedEntry();
            return;
        }

        GalleryFitPreferences fit = ReaderSettingsPreferences.Gallery(_config);
        if (!ReferenceEquals(entry, _inspectorStagedEntry) || fit != _inspectorStageFit)
        {
            _inspectorStageMenu?.Close();
            _inspectorStageBar?.Actions.More?.ContextMenu?.Close();
            _inspectorStageMiddleClick.Cancel();
            CancelInspectorStagePicture();
            _lastInspectorMediaPosition = null;
            _inspectorStagedEntry = entry;
            _inspectorStageFit = fit;
            view.ShowPlaceholder(Texts.T("reader.sidebar.loading"));
            string key = InspectorSplitKey(entry);
            string dimensions = entry.Attachment is { Width: int width, Height: int height } && width > 0 && height > 0
                ? MediaFactGrid.FormatDimensions(width, height) : string.Empty;
            view.Describe(string.Empty, InspectorSplitFileName(entry), dimensions, canOpen: true, mediumKey: key);
            view.SetImageVerification(entry.Kind == SavedMediaKind.Image ? null : true, entry);
            view.BindLocalPicture(new(LocalPreviewIdentity.FromEntry(entry), BooruPreviewTreatment.Show,
                () => ReferenceEquals(_inspectorStagedEntry, entry) && CanPresentInspectorStage(entry)), video);
            view.SetVideoFrameAspect(entry.Kind == SavedMediaKind.Video
                ? InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height) ?? InspectorPostMediaLayout.DefaultVideoAspect
                : null, reservedTransportHeight: entry.Asset.PreviewOnly ? 0 : ReaderInlineVideoSlot.ReservedTransportHeight);
            if (entry is { Kind: SavedMediaKind.Video, Asset.PreviewOnly: false })
                video.Offer(_inspectorVideoController, key,
                    token => Task.FromResult<GalleryEntry?>(!token.IsCancellationRequested && ReferenceEquals(_inspectorStagedEntry, entry)
                        && CanPresentInspectorStage(entry) ? entry : null), InspectorSplitFileName(entry));
            else video.WithdrawPreview();
            if (view.UsesHorizontalContentLayout) ConfigureInspectorStageBottomDetails(view, entry);
            PresentInspectorStageBar();
            QueueInspectorStageUpdate();
        }
        PresentInspectorMediaPosition();
    }

    private void PresentInspectorStageBar()
    {
        bool details = InspectorMediaStage?.UsesHorizontalContentLayout == true;
        if (_inspectorStagedEntry is { } entry)
        {
            _inspectorStageBar?.Present(entry, InspectorSplitFileName(entry), details);
        }
        else _inspectorStageBar?.Present(null, null);
    }

    private void ConfigureInspectorStageBottomDetails(ReaderMediaSidebar view, GalleryEntry entry)
    {
        bool Current() => InspectorStageIsCurrent(entry);
        view.SetSourceFacts(InspectorMediaLocation(entry.Key.Thread), entry.Post?.Author, TimestampText.Detail(entry.Post?.PostedAt),
            entry.Asset.Length, entry.Attachment?.ExpectedSize, entry.Attachment?.ProviderSizeHint,
            provenance: MediaProvenanceText.Summary(entry.AttachmentResolution?.Binding, entry.Asset.PreviewOnly),
            historical: entry.Historical, hash: entry.Asset.Sha256, previewOnly: entry.Asset.PreviewOnly);
        ConfigureInspectorBottomTags(view, entry, _inspectorMediaEntries, Current);
        ConfigureInspectorBottomDecisions(view, entry, Current);
        Task Invoke(InspectorPreviewAction action) => RunInspectorTileActionAsync(action, entry, view, Current);
        view.SetBottomActions(InspectorBottomActions(entry, Current, Invoke, () =>
        {
            if (Current()) OpenInspectorStageGallery(entry, view);
            return Task.CompletedTask;
        }), entry.Post?.PostId);
    }

    private static string InspectorMediaLocation(ResourceId thread) => $"{thread.Source} /{thread.Board}/ {thread.Thread}";

    private void ConfigureInspectorBottomDecisions(ReaderMediaSidebar view, GalleryEntry entry, Func<bool> current)
    {
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        bool ratingKnown = true, labelKnown = true;
        int? rating = null;
        string? label = null;
        try { rating = _session.GetMediaRating(key); }
        catch (Exception error) when (error is System.IO.InvalidDataException or ObjectDisposedException) { ratingKnown = false; }
        try { label = _session.GetMediaLabel(key); }
        catch (Exception error) when (error is System.IO.InvalidDataException or ObjectDisposedException) { labelKnown = false; }
        view.ConfigureFavorite(() => current() && !_session.FavoritesUnreadable, () => EffectiveArchiveFavorite(entry),
            async () =>
            {
                await _session.WaitForPassiveMetadataAsync(CancellationToken.None);
                if (current() && !_session.FavoritesUnreadable)
                    await SetGalleryFavoriteAsync(entry, !EffectiveArchiveFavorite(entry));
            }, hold: () => _session.FavoritesUnreadable ? FavoriteStarHold.Unreadable : FavoriteStarHold.None);
        view.ConfigureRating(() => current() && ratingKnown && !_ratingChanges.Contains(key),
            () => rating, async value =>
            {
                await SetGalleryRatingAsync(entry, value);
                if (current()) ConfigureInspectorBottomDecisions(view, entry, current);
            }, readFailed: !ratingKnown);
        view.ConfigureColorLabel(current, labelKnown, label, async value =>
        {
            if (!current()) return;
            await SetMediaLabelAsync(entry, value);
            if (current()) ConfigureInspectorBottomDecisions(view, entry, current);
        });
    }

    private BottomMediaActions InspectorBottomActions(GalleryEntry entry, Func<bool> current,
        Func<InspectorPreviewAction, Task> invoke, Func<Task>? gallery = null)
    {
        bool hasSource = Uri.TryCreate(entry.ThreadUrl, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https";
        bool canCopy = entry.Post is { } post && InspectorPostLink(post.PostId) != null;
        return new(
            Location: hasSource ? () => current() ? ExternalLauncher.OpenAsync(uri!.AbsoluteUri) : Task.CompletedTask : null,
            Post: entry.Post != null ? () => invoke(InspectorPreviewAction.Reader) : null,
            Folder: () => invoke(InspectorPreviewAction.ShowFile),
            CopyLink: canCopy ? () => invoke(InspectorPreviewAction.CopyLink)
                : hasSource ? () => current() ? MenuClipboard.CopyAsync(this, uri!.AbsoluteUri) : Task.CompletedTask : null,
            Gallery: gallery);
    }

    private void ConfigureInspectorBottomTags(ReaderMediaSidebar view, GalleryEntry entry, IReadOnlyList<GalleryEntry> contextEntries,
        Func<bool> current)
    {
        MediaTagSubject? subject = MediaTagSubjects.Of(entry, out GalleryMediaTagUnavailable reason);
        var snapshot = _session.GetPublishedPrivateTagSnapshot().Snapshot;
        view.SetTags(subject != null ? snapshot?.TagsOf(subject).Select(tag => tag.Name.Display).ToArray() : null,
            subject == null ? MediaMenuReasons.Tags(reason, BooruMediaIdentity.IsBooruThread(entry.Key.Thread))
                : snapshot == null ? Texts.T("tags.unavailable") : null);
        _inspectorBottomTagServices ??= _session.SelectionTagServices(_session.AllowsLocalMediaSubjects);
        view.SetBottomTagTarget(snapshot == null ? null : subject, _inspectorBottomTagServices,
            () => TagPopoverDefaults(QuickTagPopoverContext.ContextOf(entry, contextEntries, null)) with
            { ReadSourceTags = _session.ReadBooruCatalog }, current);
    }

    private void RefreshInspectorMediaFavorites()
    {
        if (_isClosing) return;
        InspectorMediaGrid?.RefreshFavoriteBadges();
        InspectorMediaStage?.RefreshFavorite();
        RefreshInspectorSplitRateAndTag();
        if (_inspectorStageBar?.Favorite is { } favorite && _inspectorStagedEntry is { } entry && InspectorStageIsCurrent(entry)
            && (favorite.IsChecked != EffectiveArchiveFavorite(entry) || (favorite.IsEnabled && _session.FavoritesUnreadable)))
            favorite.Refresh();
    }

    private void InvokeInspectorStageAction(InspectorPreviewAction action, Control origin)
    {
        if (_inspectorStagedEntry is not { } entry || !InspectorStageIsCurrent(entry)) return;
        if (action == InspectorPreviewAction.Gallery) OpenInspectorStageGallery(entry, origin);
        else OpenActions.Start(() => RunInspectorTileActionAsync(action, entry, origin, () => InspectorStageIsCurrent(entry)),
            "inspector.media-stage-action");
    }

    private ContextMenu? BuildInspectorStageMenu(Control origin, bool overflow)
    {
        if (_inspectorStagedEntry is not { } entry || !InspectorStageIsCurrent(entry) || _inspectorStageBar is not { } bar) return null;
        bool Current() => InspectorStageIsCurrent(entry);
        bool OnToolbar(MediaMenuAction action) => action switch
        {
            MediaMenuAction.Open => InspectorMediaStage?.UsesHorizontalContentLayout == true || bar.OnRow(bar.Gallery),
            MediaMenuAction.Favorite => InspectorMediaStage?.UsesHorizontalContentLayout == true || bar.OnRow(bar.Favorite),
            MediaMenuAction.Queue => bar.OnRow(bar.Queue),
            MediaMenuAction.ShowInThread => entry.Post == null || InspectorMediaStage?.UsesHorizontalContentLayout == true || bar.OnRow(bar.Reader),
            _ => false
        };
        void ShowInThread()
        {
            if (!TryInspectMediaPost(entry))
                OpenActions.Start(() => RunInspectorTileActionAsync(InspectorPreviewAction.Reader, entry, origin, Current), "inspector.media-stage-action");
        }
        return BuildInspectorMediaMenu(entry, origin, Current, () => OpenInspectorStageGallery(entry, origin),
            entry.Post != null ? ShowInThread : null, overflow ? OnToolbar : null);
    }

    private void PresentInspectorMediaPosition()
    {
        if (_inspectorMediaPosition is not { } position || InspectorMediaStage is not { } stage
            || _inspectorStagedEntry == null) return;
        int index = InspectorMediaGrid.PreviewIndex + 1;
        int count = InspectorMediaGrid.ItemCount;
        if (index < 1 || count < 1)
        {
            position.IsVisible = false;
            return;
        }
        position.IsVisible = true;
        if (_lastInspectorMediaPosition == (index, count)) return;
        _lastInspectorMediaPosition = (index, count);
        string description = Texts.T("reader.sidebar.position", index, count);
        position.Reserve(FormattableString.CurrentCulture($"{count} / {count}"));
        position.CenterWidth = position.NaturalCenter();
        position.Present(index, count, description, marked: false, spaced: true);
        NavStepper.PresentArrow(position.Previous, index > 1, "gallery.previous", "downloads");
        NavStepper.PresentArrow(position.Next, index < count, "gallery.next", "downloads");
        stage.Announce(description + " · " + InspectorSplitFileName(_inspectorStagedEntry));
    }

    private void OnInspectorStageKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || InspectorMediaStage?.IsInlineTagSource(e.Source) == true
            || _inspectorStagedEntry is not { } entry || !InspectorStageIsCurrent(entry)) return;
        if (e.KeyModifiers == KeyModifiers.None && (e.Key is Key.Enter or Key.Space)
            && e.Source is Visual visual && _inspectorStageBar?.IsVisualAncestorOf(visual) == true) return;
        if (sender is Control content && InspectorMediaStage is { } stageView && CommandRouter.IsRoutingContextActive(content, e.Source)
            && TryRouteInspectorStageMediaCommand(e, entry, stageView)) return;
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                if (e.Source is GalleryTransportSlider && InspectorMediaStageVideo?.Player is { } player)
                    player.SeekByStep(forward: e.Key == Key.Right);
                else StepInspectorStage(e.Key == Key.Right ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Space when entry.Kind == SavedMediaKind.Video
                && (ReferenceEquals(e.Source, InspectorMediaStage) || e.Source is GalleryTransportSlider):
                if (InspectorMediaStageVideo is { IsOffered: true } video)
                {
                    if (video.Player is { } stagePlayer)
                        OpenActions.Start(stagePlayer.TogglePlaybackAsync, "inspector.stage-video-toggle");
                    else
                    {
                        EndInspectorVideoHover(resumeStage: false);
                        OpenActions.Start(() => video.PlayAsync(muted: true), "inspector.stage-video");
                    }
                }
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Space:
                if (InspectorMediaStage is not { } stage || !ReferenceEquals(e.Source, stage)) return;
                OpenInspectorStageGallery(stage);
                e.Handled = true;
                break;
        }
    }

    private void StepInspectorStage(int delta)
    {
        int index = InspectorMediaGrid.PreviewIndex;
        if (_inspectorMediaPosition is not { } position || index < 0) return;
        int target = (int)Math.Clamp(index + (long)delta, 0, InspectorMediaGrid.ItemCount - 1);
        if (target == index) return;
        Button? focusedArrow = position.Previous.IsFocused ? position.Previous : position.Next.IsFocused ? position.Next : null;
        InspectorMediaGrid.SelectAndReveal(target);
        if (focusedArrow is { IsEnabled: false }) InspectorMediaStage?.Focus(NavigationMethod.Directional);
    }

    private void OpenInspectorStageGallery(Control origin)
    {
        if (_inspectorStagedEntry is { } entry) OpenInspectorStageGallery(entry, origin);
    }

    private void OpenInspectorStageGallery(GalleryEntry entry, Control origin)
    {
        if (_inspectorStageGalleryOpening || !InspectorStageIsCurrent(entry)) return;
        _inspectorStageGalleryOpening = true;
        OpenActions.Start(async () =>
        {
            try { await RunInspectorTileActionAsync(InspectorPreviewAction.Gallery, entry, origin, () => InspectorStageIsCurrent(entry)); }
            finally
            {
                _inspectorStageGalleryOpening = false;
                if (!_playbackGate.GalleryOwnsPlayback) PlayInspectorStageVideo();
            }
        }, "inspector.media-stage-gallery");
    }

    private void QueueInspectorStageUpdate()
    {
        if (_inspectorStagedEntry == null || _inspectorMediaStageUpdate is not { } timer) return;
        timer.Stop();
        timer.Start();
    }

    private void LoadInspectorStagePicture()
    {
        if (InspectorMediaStage is not { } view || _inspectorStagedEntry is not { } entry || !CanPresentInspectorStage(entry)) return;
        Size box = view.Frame.Bounds.Size;
        if (box.Width < 1 || box.Height < 1) return;
        double scale = RenderScaling;
        var target = ReaderMediaSidebarRules.PhysicalTarget(box, scale);
        string key = InspectorSplitKey(entry);
        var attempt = (key, target.Width, target.Height);
        if (_inspectorStageAttempt == attempt) return;
        _inspectorStageAttempt = attempt;

        ReaderMediaLoadTicket ticket = view.Load.Begin(key, target);
        _inspectorStageLoad?.Cancel();
        _inspectorStageLoad = null;
        if (ticket.UpToDate) return;

        _inspectorStageLoad = new CancellationTokenSource();
        CancellationTokenSource request = _inspectorStageLoad;
        bool Current() => ReferenceEquals(_inspectorStageLoad, request) && ReferenceEquals(_inspectorStagedEntry, entry)
            && CanPresentInspectorStage(entry);
        OpenActions.Start(async () =>
        {
            try { await LoadInspectorPictureAsync(view, entry, key, box, scale, ticket, _inspectorStageFit, Current, request.Token); }
            finally
            {
                if (ReferenceEquals(_inspectorStageLoad, request)) _inspectorStageLoad = null;
                request.Dispose();
            }
        }, "inspector.stage-picture");
    }

    private void OnInspectorStageMotionChanged(object? sender, EventArgs e)
    {
        if (MotionPolicy.Reduced || ReaderMotion.Reduced)
        {
            EndInspectorVideoHover(resumeStage: false);
            if (InspectorMediaStageVideo is { } stage)
                OpenActions.Start(stage.RetireForHostAsync, "inspector.stage-motion");
        }
        else QueueInspectorStageUpdate();
    }

    private void PlayInspectorStageVideo()
    {
        if (MotionPolicy.Reduced || ReaderMotion.Reduced || VideoPosterDecoder.NativeReleaseFailed
            || _inspectorVideoHover != null || _inspectorStagedEntry is not { } entry || !CanPresentInspectorStage(entry)
            || ReferenceEquals(entry, _inspectorStageTrashEntry)
            || InspectorMediaStage is not { IsLocalPictureExposed: true, Frame.Bounds: { Width: > 0, Height: > 0 } }
            || InspectorMediaStageVideo is not { IsOffered: true, IsLive: false } video) return;
        OpenActions.Start(() => video.PlayAsync(muted: true), "inspector.stage-video");
    }

    private void CancelInspectorStagePicture()
    {
        _inspectorMediaStageUpdate?.Stop();
        InspectorMediaStage?.Load.Cancel();
        _inspectorStageLoad?.Cancel();
        _inspectorStageLoad = null;
        _inspectorStageAttempt = null;
    }

    private void ClearInspectorStagedEntry()
    {
        if (_inspectorStagedEntry == null) return;
        _inspectorStageMenu?.Close();
        _inspectorStageBar?.Actions.More?.ContextMenu?.Close();
        _inspectorStageMiddleClick.Cancel();
        _inspectorStageWheel.Reset();
        _inspectorStagedEntry = null;
        CancelInspectorStagePicture();
        InspectorMediaStageVideo?.WithdrawPreview();
        InspectorMediaStage?.SetVideoFrameAspect(null);
        InspectorMediaStage?.ShowEmpty();
        InspectorMediaStage?.BindLocalPicture(null);
        PresentInspectorStageBar();
        if (_inspectorMediaPosition is { } position) position.IsVisible = false;
    }

    private void StopInspectorMediaStage()
    {
        _inspectorStageDragging = false;
        InspectorMediaStageHost.IsVisible = false;
        InspectorMediaStageGrip.IsVisible = false;
        EndInspectorVideoHover(resumeStage: false);
        ClearInspectorStagedEntry();
    }

    private void RequestInspectorVideoHover(Panel frame, GalleryEntry entry)
    {
        if (_inspectorVideoHoverTarget is { } target && ReferenceEquals(frame, target.Frame) && ReferenceEquals(entry, target.Entry)) return;
        if (!CanHoverInspectorVideo(entry)) return;
        EndInspectorVideoHover();
        ReaderHoverVideoOptions options = ReaderHoverVideoOptions.From(_config);
        if (entry.Asset.Length > options.MaxFileMiB * 1048576L
            || entry.Attachment is { Width: int width, Height: int height }
                && (long)width * height > options.MaxMegapixels * 1000000L) return;
        _inspectorVideoHoverTarget = (frame, entry);
        if (_inspectorVideoHoverTimer == null)
        {
            _inspectorVideoHoverTimer = new DispatcherTimer();
            _inspectorVideoHoverTimer.Tick += (_, _) => StartInspectorVideoHover();
        }
        _inspectorVideoHoverTimer.Interval = TimeSpan.FromMilliseconds(options.DelayMs);
        _inspectorVideoHoverTimer.Start();
    }

    private void StartInspectorVideoHover()
    {
        _inspectorVideoHoverTimer!.Stop();
        if (_inspectorVideoHoverTarget is not { } target) return;
        bool Current() => _inspectorVideoHoverTarget == target && target.Frame.IsPointerOver && CanHoverInspectorVideo(target.Entry);
        if (!Current()) return;

        Panel host = new() { IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(host, AccessibilityView.Raw);
        target.Frame.Children.Add(host);
        ReaderInlineVideoSlot slot = new(host, activatorWhenIdle: false, silentPreview: true) { ShortcutContext = "downloads" };
        _inspectorVideoHover = (target.Frame, host, slot);
        slot.Offer(_inspectorVideoController, InspectorSplitKey(target.Entry), ResolveAsync, InspectorSplitFileName(target.Entry));
        OpenActions.Start(async () =>
        {
            await slot.PlayAsync(muted: true);
            if (!slot.IsLive && Current())
            {
                EndInspectorVideoHover();
                // Keep this target until the pointer leaves, so an unavailable preview is only attempted once.
                _inspectorVideoHoverTarget = target;
            }
        }, "inspector.strip-video");

        async Task<GalleryEntry?> ResolveAsync(CancellationToken token)
        {
            GalleryEntry entry = target.Entry;
            if (!VideoPosterCache.TryGetInfo(entry.Asset, out ReaderHoverVideoInfo info))
                info = await Task.Run(() => ReaderHoverVideoFrames.ReadInfoAsync(entry, token), token);
            if (token.IsCancellationRequested || !Current()
                || !ReaderHoverVideoOptions.From(_config).AllowsPlayback(entry.Asset.Length, info.Width, info.Height)) return null;
            slot.HoverPreviewInfo = info;
            return entry;
        }
    }

    private bool CanHoverInspectorVideo(GalleryEntry entry) => !_isClosing && _config.ReaderHoverVideoAutoplay && !MotionPolicy.Reduced
        && !ReaderMotion.Reduced && !VideoPosterDecoder.NativeReleaseFailed && !_playbackGate.GalleryOwnsPlayback
        && !ReferenceEquals(entry, _inspectorStagedEntry) && CanPresentInspectorMedia(entry);

    private void EndInspectorVideoHover(bool resumeStage = true)
    {
        _inspectorVideoHoverTimer?.Stop();
        _inspectorVideoHoverTarget = null;
        if (_inspectorVideoHover is not { } hover) return;
        _inspectorVideoHover = null;
        if (LocalPreviewPolicy.Get(InspectorMediaGrid)?.IsActive == true)
            hover.Host.IsVisible = false;
        Task release = ReleaseAsync();
        _inspectorVideoHoverRelease = _inspectorVideoHoverRelease.IsCompletedSuccessfully
            ? release : Task.WhenAll(_inspectorVideoHoverRelease, release);
        OpenActions.Start(() => release, "inspector.strip-video-release");

        async Task ReleaseAsync()
        {
            await hover.Slot.CloseForShutdownAsync();
            // A failed native cleanup keeps the drawable with its hidden owner until shutdown.
            if (hover.Host.Children.Count == 1) hover.Frame.Children.Remove(hover.Host);
            else hover.Host.IsVisible = false;
            if (resumeStage && !_isClosing) PlayInspectorStageVideo();
        }
    }
}
