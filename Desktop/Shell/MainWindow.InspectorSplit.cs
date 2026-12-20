using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Favorites;
using MeowChan.Archive;
using MeowChan.Tags;

namespace MeowChan;

public partial class MainWindow
{
    private readonly ReaderMediaFollowThrottle _inspectorSplitFollow = new();
    private DispatcherTimer _inspectorSplitFollowTimer = null!;
    private DispatcherTimer _inspectorSplitAnnouncementTimer = null!;
    private IReadOnlyList<GalleryEntry> _inspectorSplitEntries = Array.Empty<GalleryEntry>();
    private string? _inspectorSplitPostId;
    private bool _inspectorSplitPaused = true;
    internal ReaderMediaSidebar InspectorSplitMedia { get; private set; } = null!;
    internal ReaderInlineVideoSlot InspectorSplitVideo { get; private set; } = null!;
    internal ThumbnailDecodeGate InspectorSplitPreviewGate => InspectorRecentList.PreviewGate;
    private readonly ReaderInlineVideoController _inspectorVideoController = new() { WaitForPlayerDisposal = true };
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "The field tracks the active picture request; its async operation disposes the source in finally.")]
    private CancellationTokenSource? _inspectorSplitLoad;
    private (string Key, double Width, double Height)? _inspectorSplitAttempt;
    private IReadOnlyList<GalleryEntry> _shownInspectorSplitEntries = Array.Empty<GalleryEntry>();
    private GalleryFitPreferences _inspectorSplitFit;
    private DispatcherTimer _inspectorSplitResizeTimer = null!;
    private int _inspectorSplitIndex;
    private readonly record struct InspectorMediaPostOrigin(
        InspectorThreadStamp Stamp,
        GalleryEntryKey Entry,
        bool Staged,
        bool FocusStage,
        (int Index, double Offset)? ScrollAnchor);

    private GalleryEntryKey? _inspectorMediaJump;
    private string? _inspectorPinnedPostId;
    private InspectorMediaPostOrigin? _inspectorMediaPostOrigin;
    private InspectorMediaPostOrigin? _pendingInspectorMediaReturn;
    private bool _inspectingMediaPost;
    private int _inspectorSplitDragStartPercent;
    private (int Share, bool Manual, int Posts) _splitBeforeDrag;
    private int _inspectorSplitDragPercent;
    private double _inspectorSplitDragStartStageWidth;
    private ThreadPreviewSlot _inspectorSplitDragSlot;
    private bool _inspectorSplitDragStacked;
    private bool _inspectorSplitDragging;
    private bool _inspectorSplitDragChanged;
    private readonly Button _inspectorSplitRateAndTag = new()
    {
        Name = "InspectorSplitRateAndTag", IsVisible = false,
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, MinWidth = 0,
        Padding = default, Classes = { "media-header-action", WorkspaceIcons.SquareClass }
    };

    private InspectorSplitMode InspectorReadingLayout =>
        _config.GetLayoutProfile(_config.WorkspaceMode).InspectorSplitModeOverride ?? _config.InspectorSplitMode;

    private void InitializeInspectorSplit()
    {
        InspectorSplitShare.Minimum = Config.InspectorSplitPostsPercentMinimum;
        InspectorSplitShare.Maximum = Config.InspectorSplitPostsPercentMaximum;
        InspectorExcerptLinesInput.Minimum = Config.InspectorExcerptLinesMinimum;
        InspectorExcerptLinesInput.Maximum = Config.InspectorExcerptLinesMaximum;

        _inspectorSplitFollowTimer = new DispatcherTimer(DispatcherPriority.Background);
        _inspectorSplitFollowTimer.Tick += (_, _) => FlushInspectorSplitFollow();
        _inspectorSplitAnnouncementTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ReaderMediaSidebarRules.AnnounceDelayMs) };
        _inspectorSplitAnnouncementTimer.Tick += (_, _) =>
        {
            _inspectorSplitAnnouncementTimer.Stop();
            if (InspectorSplitCurrent is { } entry)
                InspectorSplitMedia.Announce(Texts.T("reader.sidebar.position", InspectorSplitPosition, InspectorSplitMediaCount)
                    + " · " + InspectorSplitFileName(entry), includeTitleInName: true);
        };

        _inspectorSplitRateAndTag.Content = CommandBindings.Icon("media.rating.edit");
        AutomationProperties.SetAutomationId(_inspectorSplitRateAndTag, _inspectorSplitRateAndTag.Name);
        _inspectorSplitRateAndTag.Click += (_, _) =>
        {
            if (InspectorSplitCurrent is { } entry)
                OpenActions.Start(() => OpenInspectorSplitRateAndTagAsync(entry, _inspectorSplitRateAndTag,
                    () => InspectorSplitIsCurrent(entry)), "media.rating.edit");
        };
        // r87: Downloads › Posts shows the same stage as Downloads › Media (borderless, ⓘ at the picture corner, the bar below).
        InspectorSplitMedia = InspectorStagePicture.Create("InspectorSplitMedia", docked: true, emptyTitleKey: "emptyState.media.title");
        InspectorSplitMedia.CloseKey = "detail.stageClose";
        InspectorSplitMedia.Close.Click += (_, _) => CloseInspectorPostStage();
        InspectorSplitMedia.RemovePosterPlayMark();
        InspectorSplitMedia.TitleKey = "detail.mediaPane";
        InspectorSplitMedia.EmptyKey = "detail.mediaPaneEmpty";
        InspectorSplitMedia.UseQuietEmptyState();
        InspectorSplitMedia.LocalPictureExposureChanged = () =>
        {
            RefreshInspectorSplitRateAndTag();
            _inspectorSplitFavorite?.Refresh();
        };
        InspectorSplitMedia.UseGalleryCursor = true;
        InspectorSplitMedia.DecisionKeyContext = "downloads";
        InspectorSplitMedia.SingleClickActs = true;
        InspectorSplitMedia.Open.IsVisible = false;
        InitializeInspectorSplitActions();
        _inspectorVideoController.PlaybackGate = _playbackGate;
        InspectorRecentList.VideoController = _inspectorVideoController;
        InspectorSplitVideo = new ReaderInlineVideoSlot(InspectorSplitMedia.FrameArea, activatorWhenIdle: true, trackViewport: true,
            centeredPlay: true)
        {
            ShortcutContext = "downloads", ContainVideoFrame = true, ForceSoftwareVideo = true, StageTransportOverlay = true,
            DeferViewportRetirement = () => _inspectorMediaDockPlacementPending,
            PictureActivated = OpenCurrentInspectorSplitGallery,
            PointerPlayFocus = () => InspectorSplitMedia.Focus(NavigationMethod.Pointer)
        };
        InspectorSplitMedia.VideoRow.Children.Add(InspectorSplitVideo.Below);
        InspectorSplitMedia.Open.Click += (_, _) => OpenCurrentInspectorSplitGallery();
        InspectorSplitMedia.GalleryRequested += (_, _) => OpenCurrentInspectorSplitGallery();
        // Click and Enter = one step larger (the gallery); the play button and Space play on the stage.
        InspectorSplitMedia.PictureActivated += (_, _) => OpenCurrentInspectorSplitGallery();
        InstallInspectorSplitMediaMenus();
        InspectorRecentPosts.AddHandler(KeyDownEvent, OnInspectorSplitDecisionKey, RoutingStrategies.Tunnel);
        InspectorSplitMedia.AddHandler(KeyDownEvent, OnInspectorSplitMediaKey, RoutingStrategies.Tunnel);
        _inspectorSplitResizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(InspectorVideoPosters.ResizeDelayMilliseconds) };
        _inspectorSplitResizeTimer.Tick += (_, _) =>
        {
            _inspectorSplitResizeTimer.Stop();
            LoadInspectorSplitPicture();
        };
        InspectorSplitMedia.Frame.SizeChanged += (_, _) =>
        {
            if (_inspectorSplitPaused || InspectorSplitCurrent == null) return;
            _inspectorSplitResizeTimer.Stop();
            _inspectorSplitResizeTimer.Start();
        };
        ConfigureInspectorSplitMedia();
        InspectorRecentList.CurrentPostChanged += FollowInspectorSplitPost;
        InspectorRecentList.SplitMediaViewport = () => InspectorSplitMedia.Frame.Bounds.Size;
        InspectorRecentList.SplitMediaToggleVideo = ToggleInspectorSplitVideo;
        InspectorRecentList.SplitMediaStep = StepInspectorSplitStage;
        InspectorRecentList.SplitMediaCurrent = () =>
        {
            FlushInspectorSplitFollow();
            return InspectorSplitCurrent;
        };

        InspectorSplitGrip.ResizeStarted = () =>
        {
            _inspectorSplitDragging = true;
            _inspectorSplitDragSlot = DownloadsDetailsSlot;
            _inspectorSplitDragStacked = InspectorSplitStacked;
            _splitBeforeDrag = (_config.InspectorStageBottomPercent, _config.InspectorStageBottomPercentManual, _config.InspectorSplitPostsPercent);
            _inspectorSplitDragStartPercent = _inspectorSplitDragPercent = InspectorPostsPercent();
            _inspectorSplitDragChanged = false;
            if (!_inspectorSplitDragStacked)
                _inspectorSplitDragStartStageWidth = ThreadPreviewRules.EffectiveBesideStageWidth(
                    InspectorSplitSpan, 100 - _inspectorSplitDragStartPercent,
                    ThreadPreviewRules.SplitMediaMinimum, ThreadPreviewRules.SplitPostsMinimum);
        };
        InspectorSplitGrip.ResizeMoved = delta =>
        {
            if (!_inspectorSplitDragging || DownloadsDetailsSlot != _inspectorSplitDragSlot
                || InspectorSplitStacked != _inspectorSplitDragStacked)
            {
                CancelInspectorSplitDrag();
                return;
            }
            double span = InspectorSplitSpan;
            if (span <= 0) return;
            int? nextPostsPercent;
            if (!_inspectorSplitDragStacked)
            {
                int currentStage = 100 - InspectorPostsPercent();
                int startStage = 100 - _inspectorSplitDragStartPercent;
                int? nextStage = ThreadPreviewRules.DragBesideStagePercent(span, _inspectorSplitDragStartStageWidth, -delta,
                    startStage, currentStage, ThreadPreviewRules.SplitMediaMinimum, ThreadPreviewRules.SplitPostsMinimum,
                    100 - Config.InspectorSplitPostsPercentMaximum, 100 - Config.InspectorSplitPostsPercentMinimum);
                nextPostsPercent = nextStage is int stage ? 100 - stage : null;
            }
            else nextPostsPercent = InspectorDividerPercent(_inspectorSplitDragStartPercent, -delta, span);
            if (nextPostsPercent is not int percent) return;
            if (_downloadsDetailsAtBottom && !_inspectorSplitDragStacked && percent == _inspectorSplitDragStartPercent)
            {
                RestoreHorizontalSplit();
                _inspectorSplitDragChanged = false;
                ApplyInspectorSplit();
                return;
            }
            _inspectorSplitDragPercent = SetInspectorSplitPercent(percent);
            _inspectorSplitDragChanged = _inspectorSplitDragPercent != _inspectorSplitDragStartPercent;
        };
        InspectorSplitGrip.ResizeCompleted = () =>
        {
            bool active = _inspectorSplitDragging && DownloadsDetailsSlot == _inspectorSplitDragSlot
                && InspectorSplitStacked == _inspectorSplitDragStacked;
            bool changed = _inspectorSplitDragChanged;
            _inspectorSplitDragging = false;
            _inspectorSplitDragChanged = false;
            if (!active || !changed) return;
            SetInspectorSplitPercent(_inspectorSplitDragPercent);
            SaveInspectorSplitPercent(_inspectorSplitDragPercent);
        };
        InspectorSplitGrip.ResizeKey = ResizeInspectorSplitWithKey;
        InspectorSplitGrip.ResetRequested = () => ResizeInspectorSplitWithKey(Key.Enter);
        InspectorPostBody.SizeChanged += (_, _) => QueueInspectorContentLayout();
        InspectorRecentPosts.SizeChanged += (_, _) => QueueInspectorContentLayout();
        InspectorHeader.SizeChanged += (_, e) => { if (e.HeightChanged && InspectorHeadBesideStage) QueueInspectorContentLayout(); };
        InspectorPreviewHeader.SizeChanged += (_, e) => { if (e.HeightChanged && InspectorHeadBesideStage) QueueInspectorContentLayout(); };
        InspectorPreviewSlot.SizeChanged += (_, _) => QueueInspectorContentLayout();
        WorkspaceContentGrid.LayoutUpdated += (_, _) =>
        {
            if (_inspectorMediaDockPlacementPending) QueueInspectorContentLayout();
        };
    }

    private DeferredLayoutUpdate? _inspectorContentLayoutUpdate;

    private void QueueInspectorContentLayout() => (_inspectorContentLayoutUpdate ??= new(() =>
    {
        if (_isClosing) return;
        bool redocked = _inspectorMediaDockPlacementPending;
        // The size for the old edge can be below the new edge's minimum. Keep the
        // current preview mounted until both the dock and its slot are arranged again.
        if (redocked && InspectorPreviewSlot.IsEffectivelyVisible
            && (!WorkspaceContentGrid.IsArrangeValid || !InspectorPreviewSlot.IsArrangeValid)) return;
        _inspectorMediaDockPlacementPending = false;
        ApplyInspectorContentDensity();
        ApplyInspectorSplit();
        if (redocked)
        {
            RestoreDownloadsDockViewport();
            InspectorSplitVideo.RecheckViewport();
        }
    })).Request();

    private void LocalizeInspectorSplit()
    {
        InspectorSplitGrip.SetText(Texts.T("detail.splitResize"), Texts.T("detail.splitResizeHint"));
        string name = Texts.T("detail.mediaPane");
        AutomationProperties.SetName(InspectorSplitPane, name);
        InspectorSplitMedia.Localize();
        if (InspectorSplitCurrent == null)
        {
            InspectorSplitMedia.ShowEmpty();
            DescribeInspectorSplitActions(null);
        }
        else DescribeInspectorSplitMedia(InspectorSplitCurrent);
    }

    private void OpenInspectorSplitSettings()
    {
        InspectorSplitModeLabel.Text = Texts.T("detail.splitMode");
        InspectorSplitModeChoice.ItemsSource = new[] { Texts.T("detail.splitAuto"), Texts.T("detail.splitOn"), Texts.T("detail.splitOff") };
        InspectorSplitModeChoice.SelectedIndex = (int)InspectorReadingLayout;
        InspectorSplitShareLabel.Text = Texts.T("detail.splitShare");
        InspectorSplitShare.Value = 100 - _config.InspectorStagePercent(_downloadsDetailsAtBottom, InspectorSplitStacked, posts: true);
        InspectorExcerptLinesLabel.Text = Texts.T("detail.excerptLines");
        InspectorExcerptLinesInput.Value = _config.InspectorExcerptLines;
    }

    private ThreadPreviewSlot DownloadsDetailsSlot => _downloadsDetailsAtBottom
        ? (_downloadsDetailsAtTop ? ThreadPreviewSlot.Top : ThreadPreviewSlot.Bottom)
        : _downloadsDetailsOnLeft ? ThreadPreviewSlot.Left : ThreadPreviewSlot.Right;

    // At the default share let a known portrait give spare width back to the
    // text and replies. Use capture dimensions on both tabs, never a late decode.
    private int HorizontalStagePercent(GalleryEntry? entry)
    {
        double? aspect = InspectorPostMediaLayout.Aspect(entry?.Attachment?.Width, entry?.Attachment?.Height);
        return FitHorizontalStagePercent(_config.InspectorStageBottomPercent, InspectorPreviewSlot.Bounds.Width,
            InspectorLayout.Bounds.Height, aspect, _config.DownloadsPostsLayout, _config.InspectorStageBottomPercentManual);
    }

    internal static int FitHorizontalStagePercent(int share, double width, double height, double? aspect,
        DownloadsPostsLayoutSettings posts, bool manual = false)
    {
        if (manual || share != Config.InspectorStageBottomPercentDefault || aspect is not > 0
            || height <= 0 || !ThreadPreviewRules.FitsBeside(width)) return share;
        double span = width - DetailsDockRules.Grip;
        double reading = posts.SidePostTextMinWidth + posts.SideReplyMaxWidth;
        double stage = Math.Max(ThreadPreviewRules.SplitMediaMinimum, Math.Max(span - reading, height * aspect.Value));
        return (int)Math.Clamp(Math.Ceiling(100 * stage / span), 100 - Config.InspectorSplitPostsPercentMaximum, share);
    }

    private void ApplyInspectorSplit()
    {
        if (_inspectorSplitFollowTimer == null) return;
        double width = InspectorPreviewSlot.Bounds.Width > 0 ? InspectorPreviewSlot.Bounds.Width : InspectorRecentPosts.Bounds.Width;
        bool available = InspectorPostBody.IsVisible && !InspectorHidesMedia;
        if (_inspectorMediaDockPlacementPending && available && InspectorSplitPane.IsVisible) return;
        bool splitLayout = available && InspectorPostsExpectsSplit();
        bool split = splitLayout && InspectorRecentList.SelectedPostHasPreview;
        CapturedAttachment? pending = splitLayout && !split ? PendingInspectorPostPreview() : null;
        bool reserveStage = split || pending != null;
        double height = InspectorPostBody.IsArrangeValid && InspectorRecentPosts.IsArrangeValid && InspectorRecentPosts.Bounds.Height > 0
            ? InspectorRecentPosts.Bounds.Height
            : InspectorPreviewSlot.Bounds.Height > 0 ? InspectorPreviewSlot.Bounds.Height : InspectorRecentPosts.Bounds.Height;
        PostsStagePlacement placement = ThreadPreviewRules.ResolvePostsStage(
            DownloadsDetailsSlot, splitLayout, reserveStage, width, height);
        bool beside = placement == PostsStagePlacement.Beside;
        bool stacked = placement == PostsStagePlacement.Stacked;
        if (_inspectorSplitDragging && (!split || DownloadsDetailsSlot != _inspectorSplitDragSlot || stacked != _inspectorSplitDragStacked))
            CancelInspectorSplitDrag();
        bool wasBeside = InspectorRecentPosts.ColumnDefinitions[2].Width.Value > 0;
        bool wasStacked = InspectorRecentPosts.RowDefinitions[0].Height.Value > 0;
        if (beside != wasBeside || stacked != wasStacked)
            InspectorRecentList.KeepSelectedViewportPosition();
        double span = width - DetailsDockRules.Grip;
        int stagePercent = beside && _downloadsDetailsAtBottom ? HorizontalStagePercent(InspectorSplitCurrent)
            : _config.InspectorStagePercent(_downloadsDetailsAtBottom, stacked, posts: true);
        double mediaWidth = beside ? Math.Clamp(span * stagePercent / 100, ThreadPreviewRules.SplitMediaMinimum,
            span - ThreadPreviewRules.SplitPostsMinimum) : width;
        var source = InspectorSplitMedia.Load.ShownKey == InspectorSplitMedia.DescribedMediumKey
            ? InspectorSplitMedia.Load.ShownSource : null;
        double? aspect = InspectorPostMediaLayout.Aspect(InspectorSplitCurrent?.Attachment?.Width, InspectorSplitCurrent?.Attachment?.Height)
            ?? InspectorPostMediaLayout.Aspect(source?.Width, source?.Height)
            ?? InspectorPostMediaLayout.Aspect(pending?.Width, pending?.Height);
        RowDefinitions rows = InspectorRecentPosts.RowDefinitions;
        rows[0].Height = stacked ? new GridLength(DockStageMetrics.PostsStageHeight(width, height, stagePercent, aspect)) : new GridLength(0);
        rows[1].Height = new GridLength(stacked ? DetailsDockRules.Grip : 0);
        ColumnDefinitions columns = InspectorRecentPosts.ColumnDefinitions;
        columns[1].Width = new GridLength(beside ? DetailsDockRules.Grip : 0);
        columns[2].Width = new GridLength(beside ? mediaWidth : 0);
        Grid.SetRow(InspectorSplitPane, beside ? 2 : 0);
        Grid.SetColumn(InspectorSplitPane, beside ? 2 : 0);
        Grid.SetRow(InspectorSplitGrip, beside ? 2 : 1);
        Grid.SetColumn(InspectorSplitGrip, beside ? 1 : 0);
        InspectorSplitGrip.Orientation = beside ? Orientation.Vertical : Orientation.Horizontal;
        InspectorSplitGrip.ResizeDirection = beside ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        bool focusedMedia = available && InspectorSplitMedia.IsKeyboardFocusWithin;
        InspectorSplitPane.IsVisible = split;
        InspectorSplitGrip.IsVisible = split;
        if (!InspectorMediaBody.IsVisible)
            FitInspectorHeadBesideStage(_downloadsDetailsAtBottom && !_downloadsDetailsFullHeight && beside && split
                && !InspectorPostNotice.IsVisible ? mediaWidth : 0);
        if (split) InspectorSplitMedia.SetDockPlacement(_downloadsDetailsAtBottom, mediaWidth);
        if (!split) SetInspectorSplitPaused(true);
        InspectorRecentList.SplitMode = splitLayout;
        InspectorRecentList.SetExcerptLines(InspectorExcerptLineCount);
        if (split && !InspectorRecentList.DecodePaused && CanShowInspectorPreviews()) SetInspectorSplitPaused(false);
        if (!split && focusedMedia) InspectorRecentList.FocusPosts();
    }

    private void RestoreHorizontalSplit()
    {
        _config.InspectorSplitPostsPercent = _splitBeforeDrag.Posts;
        _config.SetInspectorStagePercent(true, _splitBeforeDrag.Share, manual: _splitBeforeDrag.Manual);
    }

    private void CancelInspectorSplitDrag()
    {
        bool revert = _inspectorSplitDragging && _inspectorSplitDragChanged;
        int startPosts = _inspectorSplitDragStartPercent;
        bool startBottom = _inspectorSplitDragSlot is ThreadPreviewSlot.Bottom or ThreadPreviewSlot.Top;
        bool startStacked = _inspectorSplitDragStacked;
        _inspectorSplitDragging = false;
        _inspectorSplitDragChanged = false;
        InspectorSplitGrip.CancelDrag();
        if (revert && startBottom && !startStacked) RestoreHorizontalSplit();
        else if (revert)
        {
            _config.InspectorSplitPostsPercent = startPosts;
            _config.SetInspectorStagePercent(startBottom, 100 - startPosts, startStacked, posts: true);
        }
    }

    private void CloseInspectorPostStage()
    {
        string profile = _config.WorkspaceMode;
        _config.GetLayoutProfile(profile).InspectorSplitModeOverride = InspectorSplitMode.Off;
        ApplyInspectorSplit();
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config =>
            config.GetLayoutProfile(profile).InspectorSplitModeOverride = InspectorSplitMode.Off), "downloads.posts.close-stage");
    }

    private int InspectorPostsPercent() => 100 - (_downloadsDetailsAtBottom && !InspectorSplitStacked
        ? HorizontalStagePercent(InspectorSplitCurrent)
        : _config.InspectorStagePercent(_downloadsDetailsAtBottom, InspectorSplitStacked, posts: true));

    internal bool InspectorSplitStacked => InspectorSplitGrip.Orientation == Orientation.Horizontal;

    private double InspectorSplitSpan => (InspectorSplitStacked
        ? InspectorRecentPosts.Bounds.Height
        : (InspectorPreviewSlot.Bounds.Width > 0 ? InspectorPreviewSlot.Bounds.Width : InspectorRecentPosts.Bounds.Width))
        - DetailsDockRules.Grip;

    private int SetInspectorSplitPercent(int percent, bool manual = true)
    {
        percent = Math.Clamp(percent, Config.InspectorSplitPostsPercentMinimum, Config.InspectorSplitPostsPercentMaximum);
        _config.InspectorSplitPostsPercent = percent;
        _config.SetInspectorStagePercent(_downloadsDetailsAtBottom, 100 - percent, InspectorSplitStacked, posts: true, manual: manual);
        ApplyInspectorSplit();
        return percent;
    }

    // A fitted stage can be smaller than its cap. Resize from the saved percentage.
    private static int InspectorDividerPercent(int startPercent, double delta, double available) =>
        (int)Math.Round(startPercent + 100 * delta / available);

    // An earlier preference write may republish Config during layout. Save the input we just applied.
    private void SaveInspectorSplitPercent(int percent, bool manual = true)
    {
        bool bottom = _downloadsDetailsAtBottom;
        bool stacked = InspectorSplitStacked;
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config =>
        {
            config.InspectorSplitPostsPercent = percent;
            config.SetInspectorStagePercent(bottom, 100 - percent, stacked, posts: true, manual: manual);
        }), stacked ? "inspector.split-height" : "inspector.split-width");
    }

    private bool ResizeInspectorSplitWithKey(Key key)
    {
        bool stacked = InspectorSplitStacked;
        int currentPosts = InspectorPostsPercent();
        int? percent;
        if (!stacked)
        {
            double span = InspectorSplitSpan;
            int currentStage = 100 - currentPosts;
            int minStagePercent = 100 - Config.InspectorSplitPostsPercentMaximum;
            int maxStagePercent = 100 - Config.InspectorSplitPostsPercentMinimum;
            int? stagePercent;
            switch (key)
            {
                case Key.Left:
                    stagePercent = ThreadPreviewRules.StepBesideStagePercent(span, currentStage, direction: 1, DetailsDockRules.KeyStep,
                        ThreadPreviewRules.SplitMediaMinimum, ThreadPreviewRules.SplitPostsMinimum, minStagePercent, maxStagePercent);
                    break;
                case Key.Right:
                    stagePercent = ThreadPreviewRules.StepBesideStagePercent(span, currentStage, direction: -1, DetailsDockRules.KeyStep,
                        ThreadPreviewRules.SplitMediaMinimum, ThreadPreviewRules.SplitPostsMinimum, minStagePercent, maxStagePercent);
                    break;
                case Key.Home:
                    stagePercent = ThreadPreviewRules.ExtremeBesideStagePercent(span, currentStage, toMaximum: true,
                        ThreadPreviewRules.SplitMediaMinimum, ThreadPreviewRules.SplitPostsMinimum, minStagePercent, maxStagePercent);
                    break;
                case Key.End:
                    stagePercent = ThreadPreviewRules.ExtremeBesideStagePercent(span, currentStage, toMaximum: false,
                        ThreadPreviewRules.SplitMediaMinimum, ThreadPreviewRules.SplitPostsMinimum, minStagePercent, maxStagePercent);
                    break;
                case Key.Enter:
                    stagePercent = Config.InspectorStagePercentDefault(_downloadsDetailsAtBottom, stacked: false, posts: true);
                    break;
                default:
                    return false;
            }
            percent = stagePercent is int nextStage ? 100 - nextStage : null;
        }
        else
        {
            int step = Math.Max(1, InspectorDividerPercent(0, DetailsDockRules.KeyStep, Math.Max(1, InspectorSplitSpan)));
            percent = key switch
            {
                Key.Up => currentPosts + step,
                Key.Down => currentPosts - step,
                Key.Home => Config.InspectorSplitPostsPercentMinimum,
                Key.End => Config.InspectorSplitPostsPercentMaximum,
                Key.Enter => 100 - Config.InspectorStagePercentDefault(_downloadsDetailsAtBottom, stacked: true, posts: true),
                _ => null
            };
            if (percent == null) return false;
        }
        if (percent is int next)
        {
            bool reset = key == Key.Enter;
            int applied = SetInspectorSplitPercent(next, manual: !reset);
            if (applied != currentPosts || reset && _downloadsDetailsAtBottom && !stacked)
                SaveInspectorSplitPercent(applied, manual: !reset);
        }
        return true;
    }

    private void FollowInspectorSplitPost(InspectorRecentPost? post, IReadOnlyList<GalleryEntry> entries)
    {
        if (ReferenceEquals(entries, _inspectorSplitEntries) && post?.Id == _inspectorSplitPostId) return;
        bool changedPost = post?.Id != _inspectorSplitPostId;
        if (changedPost || InspectorSplitPane.IsVisible != InspectorRecentList.SelectedPostHasPreview)
            QueueInspectorContentLayout();
        // A newly presented list can select its opening row before a pending media jump
        // reveals the target. Keep the jump through that intermediate selection.
        bool cleared = entries.Count == 0 && !changedPost;
        _inspectorSplitPostId = post?.Id;
        _inspectorSplitEntries = entries;
        if (changedPost) DescribeInspectorSplitActions(null);
        if (!_inspectorSplitPaused && (changedPost || entries.Count == 0))
        {
            InspectorSplitMedia.FrameArea.ContextMenu?.Close();
            InspectorSplitMedia.Strip.ContextMenu?.Close();
            InspectorSplitVideo.Offer(null, null, null, string.Empty);
        }
        if (_inspectorSplitPaused) return;
        if (post == null || cleared || entries.Count == 0)
        {
            _inspectorSplitFollow.Reset();
            _inspectorSplitFollowTimer.Stop();
            RenderInspectorSplitMedia();
            return;
        }
        long now = Environment.TickCount64;
        _inspectorSplitFollowTimer.Stop();
        if (_inspectorSplitFollow.Request(now)) RenderInspectorSplitMedia();
        else
        {
            _inspectorSplitFollowTimer.Interval = TimeSpan.FromMilliseconds(_inspectorSplitFollow.Remaining(now));
            _inspectorSplitFollowTimer.Start();
        }
    }

    private void FlushInspectorSplitFollow()
    {
        _inspectorSplitFollowTimer.Stop();
        if (!_inspectorSplitPaused && _inspectorSplitFollow.Tick(Environment.TickCount64)) RenderInspectorSplitMedia();
    }

    internal int InspectorSplitMediaCount => _shownInspectorSplitEntries.Count;
    internal int InspectorSplitPosition => InspectorSplitMediaCount == 0 ? 0 : _inspectorSplitIndex + 1;
    internal GalleryEntry? InspectorSplitCurrent => InspectorSplitMediaCount == 0 ? null : _shownInspectorSplitEntries[_inspectorSplitIndex];

    private void ConfigureInspectorSplitMedia()
    {
        if (InspectorSplitMedia == null) return;
        OpenActions.Start(() => _inspectorVideoController.ConfigureAsync(ReaderInlineVideoOptions.From(_config) with
        {
            Enabled = true, InPost = false, AutoplayMuted = false, SidebarAutoplay = false, MaxPlayers = 1
        }),
            "downloads.inspector.split.video.configure");
        ConfigureInspectorMediaFacts(InspectorSplitMedia);
        if (InspectorMediaStage is { } stage) ConfigureInspectorMediaFacts(stage);
        UpdateInspectorStagePost();
        GalleryFitPreferences fit = ReaderSettingsPreferences.Gallery(_config);
        if (_inspectorSplitFit != fit)
        {
            _inspectorSplitFit = fit;
            CancelInspectorSplitLoad();
            InspectorSplitMedia.ReleasePicture();
        }
        if (!_inspectorSplitPaused && InspectorSplitCurrent is { } entry)
        {
            if (!AllowsInspectorSplitMedia(entry))
            {
                ClearInspectorSplitPresentation();
                return;
            }
            RefreshInspectorSplitRateAndTag();
            UpdateInspectorSplitStrip(samePost: true);
            LoadInspectorSplitPicture();
        }
    }

    private void RenderInspectorSplitMedia(bool autoplay = false)
    {
        InspectorSplitMedia.FrameArea.ContextMenu?.Close();
        InspectorSplitMedia.Strip.ContextMenu?.Close();
        GalleryEntryKey? previous = InspectorSplitCurrent?.EntryKey;
        _shownInspectorSplitEntries = _inspectorSplitEntries;
        int index = -1;
        for (int i = 0; i < _shownInspectorSplitEntries.Count; i++)
        {
            GalleryEntryKey key = _shownInspectorSplitEntries[i].EntryKey;
            if (key == previous) index = i;
            if (key != _inspectorMediaJump) continue;
            index = i;
            _inspectorMediaJump = null;
            break;
        }
        _inspectorSplitIndex = Math.Max(0, index);
        if (InspectorSplitCurrent is { } entry && AllowsInspectorSplitMedia(entry))
        {
            DescribeInspectorSplitMedia(entry);
            UpdateInspectorSplitStrip(previous?.PostId == entry.Post?.PostId);
            LoadInspectorSplitPicture();
            if (autoplay && InspectorSplitVideo.IsOffered)
                OpenActions.Start(() => InspectorSplitVideo.PlayAsync(), "downloads.inspector.split.video.play");
            _inspectorSplitAnnouncementTimer.Stop();
            _inspectorSplitAnnouncementTimer.Start();
        }
        else ClearInspectorSplitPresentation();
        InspectorRecentList.PreloadAfterSplitFollow();
    }

    private bool AllowsInspectorSplitMedia(GalleryEntry entry) => !_inspectorSplitPaused
        && CanShowInspectorPreviews() && InspectorRecentList.PreviewAllowed?.Invoke(entry) != false;

    private static string InspectorSplitFileName(GalleryEntry entry) => entry.Asset.OriginalFileName ?? entry.Asset.RequestedFileName;

    private static string InspectorSplitKey(GalleryEntry entry) =>
        string.Join("\n", entry.Key, entry.Asset.Sha256, entry.Post?.PostId, entry.Attachment?.Position);

    private void DescribeInspectorSplitMedia(GalleryEntry entry)
    {
        string key = InspectorSplitKey(entry);
        bool newMedium = InspectorSplitMedia.DescribedMediumKey != key;
        if (LocalPreviewPolicy.Get(InspectorSplitMedia)?.IsActive == true
            && InspectorSplitMedia.Load.HasPicture && InspectorSplitMedia.Load.ShownKey != key)
            InspectorSplitMedia.ShowPlaceholder(Texts.T("reader.sidebar.loading"));
        InspectorSplitMedia.SetVideoFrameAspect(entry.Kind == SavedMediaKind.Video
            ? InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height) ?? InspectorPostMediaLayout.DefaultVideoAspect
            : null, reservedTransportHeight: entry.Asset.PreviewOnly ? 0 : ReaderInlineVideoSlot.ReservedTransportHeight);
        string file = InspectorSplitFileName(entry);
        string post = entry.Post == null ? string.Empty : Texts.T("reader.postNumber", entry.Post.PostId);
        string dimensions = InspectorSplitMedia.Load.ShownKey == key && InspectorSplitMedia.Load.ShownSource is { } source
            ? MediaFactGrid.FormatDimensions(source.Width, source.Height) : string.Empty;
        InspectorSplitMedia.Describe(post, file, dimensions, canOpen: true,
            threadPosition: new GalleryTagPanelPosition(InspectorSplitPosition, InspectorSplitMediaCount, false),
            savedBytes: entry.Asset.Length, mediumKey: key);
        InspectorSplitMedia.DescribeMediaHeader(post);
        if (newMedium)
        {
            InspectorSplitMedia.SetImageVerification(entry.Kind == SavedMediaKind.Image ? null : true, entry);
            InspectorSplitMedia.BindLocalPicture(new(LocalPreviewIdentity.FromEntry(entry), BooruPreviewTreatment.Show,
                () => InspectorSplitCurrent is { } current && current.EntryKey == entry.EntryKey
                    && current.Asset.Sha256 == entry.Asset.Sha256 && current.Asset.Length == entry.Asset.Length
                    && AllowsInspectorSplitMedia(current) && !InspectorSplitMedia.IsShowingStalePicture), InspectorSplitVideo);
        }
        InspectorSplitMedia.SetSourceFacts(InspectorMediaLocation(entry.Key.Thread), entry.Post?.Author, TimestampText.Detail(entry.Post?.PostedAt),
            entry.Asset.Length, entry.Attachment?.ExpectedSize, entry.Attachment?.ProviderSizeHint,
            provenance: MediaProvenanceText.Summary(entry.AttachmentResolution?.Binding, entry.Asset.PreviewOnly),
            historical: entry.Historical, hash: entry.Asset.Sha256, previewOnly: entry.Asset.PreviewOnly);
        InspectorSplitMedia.SetSavedVersion(entry, version =>
        {
            if (!ReferenceEquals(InspectorSplitCurrent, entry) || !AllowsInspectorSplitMedia(version)
                || !ReferenceEquals(_shownInspectorSplitEntries, _inspectorSplitEntries)) return;
            GalleryEntry[] updated = _shownInspectorSplitEntries.ToArray();
            updated[_inspectorSplitIndex] = version;
            _inspectorSplitEntries = _shownInspectorSplitEntries = updated;
            RenderInspectorSplitMedia();
        });
        RefreshInspectorSplitRateAndTag();
        PresentInspectorSections(InspectorSplitMedia, null, entry, () => InspectorSplitIsCurrent(entry));
        if (entry.Kind == SavedMediaKind.Video && !entry.Asset.PreviewOnly)
            InspectorSplitVideo.Offer(_inspectorVideoController, key,
                token => Task.FromResult(!token.IsCancellationRequested && ReferenceEquals(InspectorSplitCurrent, entry)
                    && AllowsInspectorSplitMedia(entry) ? entry : null), file, OpenCurrentInspectorSplitGallery);
        else InspectorSplitVideo.Offer(null, null, null, string.Empty);
        AutomationProperties.SetHelpText(InspectorSplitMedia,
            Texts.T(InspectorSplitVideo.IsOffered ? "detail.stageVideoHint" : "detail.stageKeys"));
        DescribeInspectorSplitActions(entry);
        QueueInspectorContentLayout();
    }

    internal static bool SameInspectorEntry(GalleryEntry? left, GalleryEntry? right) =>
        ReferenceEquals(left, right) || left != null && right != null
        && left.EntryKey == right.EntryKey && left.Asset.Sha256 == right.Asset.Sha256 && left.Asset.Length == right.Asset.Length;

    private bool InspectorSplitIsCurrent(GalleryEntry entry) => !_isClosing
        && SameInspectorEntry(InspectorSplitCurrent, entry)
        && (ReferenceEquals(_shownInspectorSplitEntries, _inspectorSplitEntries)
            || _inspectorSplitEntries.Any(candidate => SameInspectorEntry(candidate, entry)))
        && AllowsInspectorSplitMedia(entry);

    private void ConfigureInspectorMediaFacts(ReaderMediaSidebar sidebar)
    {
        sidebar.ConfigureInfo(ReaderMediaPreferences.From(_config));
        sidebar.SaveSidebarSetting ??= update => OpenActions.Start(async () =>
        {
            string previousControls = _config.MediaControls;
            bool previousAutoHide = _config.MediaSidebarAutoHide;
            await SaveQuickSettingsAsync(update);
            if (previousControls != _config.MediaControls)
                _settingsEditor?.RefreshConfirmedSettings([SettingsFieldId.MediaControls]);
            if (previousAutoHide != _config.MediaSidebarAutoHide)
                _settingsEditor?.RefreshConfirmedSettings([SettingsFieldId.MediaSidebarAutoHide]);
        }, "downloads.media.controls");
    }

    private void RefreshInspectorSplitRateAndTag()
    {
        if (InspectorSplitMedia == null) return;
        _inspectorSplitBar.SetPositionExposed(InspectorSplitMedia.IsLocalPictureExposed && !InspectorSplitMedia.IsShowingStalePicture);
        GalleryEntry? entry = InspectorSplitCurrent;
        PresentInspectorRateAndTag(_inspectorSplitBar, _inspectorSplitRateAndTag, entry,
            () => entry != null && InspectorSplitIsCurrent(entry) && InspectorSplitMedia.IsEffectivelyVisible, InspectorSplitMedia);
    }

    private void PresentInspectorRateAndTag(MediaStageBar bar, Button button, GalleryEntry? entry, Func<bool> current, ReaderMediaSidebar picture)
    {
        bool present = entry != null && current() && MediaFileActions.IsPresent(entry);
        button.IsVisible = present;
        bool exposed = present && !picture.IsShowingStalePicture && picture.IsLocalPictureExposed;
        if (!exposed || entry == null)
        {
            ToolTip.SetTip(button, null);
            AutomationProperties.SetName(button, null);
            AutomationProperties.SetHelpText(button, null);
            bar.PresentRating(null, null, visible: present);
            bar.PresentTags(null, null);
            bar.DirectColorEditor?.Configure(null, false, null, null);
            return;
        }

        bar.EnableRating();
        bar.UseDirectColorEditor();
        MediaStageBar.LabelTags(button, "media");
        List<string> summary = [Texts.T("media.stage.tagsAndLabel")];
        if (!_session.FavoritesUnreadable && EffectiveArchiveFavorite(entry))
            summary.Add(Texts.T("gallery.decision.favorite"));

        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        int? rating = null;
        bool known = false;
        try
        {
            rating = _session.GetMediaRating(key);
            known = true;
        }
        catch (Exception error) when (error is System.IO.InvalidDataException or ObjectDisposedException or ArgumentException) { }
        if (rating is int stars)
            summary.Add(Texts.T("media.rating.label") + " " + Texts.T("media.rating.value", stars));

        int revision = picture.DecisionTargetRevision;
        bool CanWrite() => current() && picture.DecisionTargetRevision == revision
            && picture.CanUseMediaActions && picture.IsLocalPictureExposed && !picture.IsShowingStalePicture
            && !_ratingChanges.Contains(key);
        bar.PresentRating(rating, known && !entry.Asset.PreviewOnly && CanWrite()
            ? async value =>
            {
                if (!CanWrite() || !await picture.VerifyImageActionAsync() || !CanWrite()) return;
                await RateMediaPageEntryAsync(entry, value);
            }
            : null, (entry.EntryKey, revision));

        int? count = MediaTagSubjects.Of(entry) is { } subject
            ? _session.GetPublishedPrivateTagSnapshot().Snapshot?.TagsOf(subject).Count : null;
        if (count is > 0) summary.Add(Texts.T("tags.media.buttonCount", count.Value));
        var (labelKnown, color) = PublishedSectionLabel(key);
        bar.PresentTags(count, color);
        bar.DirectColorEditor?.Configure(CanWrite, labelKnown, color, entry.Asset.PreviewOnly ? null : value => SetMediaLabelAsync(key, value),
            () => picture.VerifyImageActionAsync());
        string name = string.Join(" · ", summary);
        string tip = ShortcutHelp.Append(name, CommandCatalog.ShortcutTooltipDisplay("media.rating.edit", "media") ?? string.Empty);
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, tip);
        ToolTip.SetTip(button, tip);
    }

    private Task OpenInspectorSplitRateAndTagAsync(GalleryEntry entry, Control anchor, Func<bool> current,
        QuickTagInitialFocus initialFocus = QuickTagInitialFocus.TagInput, bool fromShortcut = false)
    {
        bool Current() => current() && InspectorSplitMedia is
            { IsEffectivelyVisible: true, IsLocalPictureExposed: true, IsShowingStalePicture: false }
            && MediaFileActions.IsPresent(entry) && _session.AllowsLocalMediaThread(entry.Key.Thread);
        Control target = ReferenceEquals(anchor, InspectorSplitMedia) || ReferenceEquals(anchor, InspectorSplitMedia.FrameArea)
            || ReferenceEquals(anchor, _inspectorSplitRateAndTag)
            ? _inspectorSplitBar.ActionAnchor(MediaStageSlot.Rate, _inspectorSplitRateAndTag) : anchor;
        return OpenArchiveMediaTagPopoverAsync(entry, target, QuickTagPopoverContext.ContextOf(entry, _shownInspectorSplitEntries, null),
            Current, new RateAndTagRequest(initialFocus, FocusFallback: method => InspectorSplitMedia.Focus(method), ColorLabelCurrent: Current,
                DockHeader: InspectorHeader, DockArea: InspectorSplitPane,
                FocusAfterAnchorShortcut: fromShortcut ? InspectorRecentList.FocusPosts : null));
    }

    private void LoadInspectorSplitPicture()
    {
        if (InspectorSplitCurrent is not { } entry || !AllowsInspectorSplitMedia(entry)) return;
        Size box = InspectorSplitMedia.Frame.Bounds.Size;
        if (box.Width < 1 || box.Height < 1) return;
        double scale = RenderScaling;
        var target = ReaderMediaSidebarRules.PhysicalTarget(box, scale);
        string key = InspectorSplitKey(entry);
        var attempt = (key, target.Width, target.Height);
        if (_inspectorSplitAttempt == attempt) return;
        _inspectorSplitAttempt = attempt;
        ReaderMediaLoadTicket ticket = InspectorSplitMedia.Load.Begin(key, target);
        if (ticket.UpToDate)
        {
            _inspectorSplitLoad?.Cancel();
            _inspectorSplitLoad = null;
            return;
        }
        _inspectorSplitLoad?.Cancel();
        _inspectorSplitLoad = new CancellationTokenSource();
        CancellationTokenSource request = _inspectorSplitLoad;
        CancellationToken token = request.Token;
        bool Current() => ReferenceEquals(_inspectorSplitLoad, request) && InspectorSplitCurrent?.EntryKey == entry.EntryKey
            && AllowsInspectorSplitMedia(entry);
        OpenActions.Start(LoadAsync, "inspector.split-picture");

        async Task LoadAsync()
        {
            try
            {
                await LoadInspectorPictureAsync(InspectorSplitMedia, entry, key, box, scale, ticket, _inspectorSplitFit,
                    Current, token, usePostPreload: true);
                if (Current() && !token.IsCancellationRequested)
                {
                    RefreshInspectorSplitRateAndTag();
                    QueueInspectorContentLayout();
                    InspectorSplitVideo.RetryPlaybackHandoff();
                }
            }
            finally
            {
                if (ReferenceEquals(_inspectorSplitLoad, request)) _inspectorSplitLoad = null;
                request.Dispose();
            }
        }
    }

    private Task LoadInspectorPictureAsync(ReaderMediaSidebar view, GalleryEntry entry, string key, Size box, double scale,
        ReaderMediaLoadTicket ticket, GalleryFitPreferences fit, Func<bool> current, CancellationToken token, bool usePostPreload = false) =>
        InspectorStagePicture.LoadAsync(view, entry, key, box, scale, ticket, fit, current, token,
            InspectorSplitPreviewGate, InspectorRecentList.VideoPosters,
            usePostPreload ? () => InspectorRecentList.TakePreloaded(entry, box, scale) : null);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "The field tracks the active thumbnail request; its async operation disposes the source after joining the thumbnail tasks.")]

    private void UpdateInspectorSplitStrip(bool samePost)
    {
        // r87: the shared stage has no filmstrip; ‹ › in the stage bar step through the post's files and on to the next post.
        _ = samePost;
        InspectorSplitMedia.ClearStrip();
        PresentInspectorSplitPosition();
    }

    private void CancelInspectorSplitLoad()
    {
        _inspectorSplitResizeTimer.Stop();
        InspectorSplitMedia.Load.Cancel();
        _inspectorSplitLoad?.Cancel();
        _inspectorSplitLoad = null;
        _inspectorSplitAttempt = null;
    }

    private void SetInspectorSplitPaused(bool paused)
    {
        if (_inspectorSplitPaused == paused) return;
        _inspectorSplitPaused = paused;
        _inspectorSplitFollowTimer.Stop();
        _inspectorSplitFollow.Reset();
        if (paused)
        {
            _inspectorSplitAnnouncementTimer.Stop();
            InspectorSplitMedia.InvalidateTagEditor();
            // The entries and selected key remain available for RenderInspectorSplitMedia on return.
            ClearInspectorSplitPresentation();
        }
        else RenderInspectorSplitMedia();
    }

    private void ClearInspectorSplitPresentation()
    {
        CancelInspectorSplitLoad();
        InspectorSplitVideo.Offer(null, null, null, string.Empty);
        InspectorSplitMedia.SetVideoFrameAspect(null);
        InspectorSplitMedia.ShowEmpty();
        AutomationProperties.SetHelpText(InspectorSplitMedia, null);
        InspectorSplitMedia.BindLocalPicture(null);
        _inspectorSplitRateAndTag.IsVisible = false;
        DescribeInspectorSplitActions(null);
    }

    private void ClearInspectorSplitMedia()
    {
        if (_inspectorSplitFollowTimer == null) return;
        _inspectorSplitFollowTimer.Stop();
        _inspectorSplitFollow.Reset();
        _inspectorSplitEntries = _shownInspectorSplitEntries = Array.Empty<GalleryEntry>();
        _inspectorSplitPostId = null;
        _inspectorSplitIndex = 0;
        ClearInspectorSplitPresentation();
    }

    private bool SelectInspectorSplitMedia(int index, bool autoplay = false)
    {
        if (index < 0 || index >= InspectorSplitMediaCount || index == _inspectorSplitIndex) return false;
        _inspectorSplitIndex = index;
        RenderInspectorSplitMedia(autoplay);
        // Paging within one post does not change the selection. The list may
        // have been scrolled independently since that post was selected.
        if (InspectorSplitCurrent is { Post: { } post } entry && post.PostId == _inspectorSplitPostId)
            InspectorRecentList.TryRevealPost(post.PostId, entry.EntryKey);
        return true;
    }

    private void ClearInspectorMediaPostOrigin()
    {
        _inspectorMediaPostOrigin = null;
        _pendingInspectorMediaReturn = null;
    }

    private bool InspectorPostsCanShareStage => InspectorReadingLayout != InspectorSplitMode.Off
        && InspectorStageFits(_downloadsDetailsAtBottom, InspectorPreviewSlot.Bounds.Width, InspectorListHeight);

    private bool InspectorPostsExpectsSplit() => InspectorPostsCanShareStage
        || (InspectorListHeight >= DetailsDockRules.SplitMinimumContentHeight
            && ThreadPreviewRules.Split(InspectorReadingLayout,
                InspectorPostBody.Bounds.Width > 0 ? InspectorPostBody.Bounds.Width : InspectorPreviewSlot.Bounds.Width));

    private bool TryInspectMediaPost(GalleryEntry entry) => TryInspectMediaPost(entry, fromStage: false);

    private bool TryInspectMediaPost(GalleryEntry entry, bool fromStage)
    {
        if (entry.Post is not { } post || InspectorHidesMedia || entry.Attachment == null
            || _inspectorMediaStamp is not { } stamp || !CanActivateInspectorThread(stamp)
            || !AllowsInspectorPixels(stamp.Thread)) return false;

        bool fromMediaTab = ActiveInspectorTab == InspectorDetailTab.Media;
        bool staged = fromStage || (fromMediaTab && InspectorMediaStageHost.IsVisible && _inspectorStagedEntry?.EntryKey == entry.EntryKey);
        _inspectorMediaPostOrigin = fromMediaTab
            ? new(stamp, entry.EntryKey, staged, FocusStage: fromStage,
                InspectorMediaGrid.IsEffectivelyVisible ? InspectorMediaGrid.CaptureScrollAnchor() : null)
            : null;
        _pendingInspectorMediaReturn = null;
        _inspectorMediaJump = entry.EntryKey;
        _inspectorPinnedPostId = post.PostId;
        _inspectingMediaPost = true;
        try { InspectorPreviewTabs.SelectedItem = InspectorPostTab; }
        finally { _inspectingMediaPost = false; }
        if (InspectorRecentList.TryRevealPost(post.PostId, entry.EntryKey)
            && !InspectorRecentList.SplitMode && !InspectorPostsExpectsSplit() && _inspectorPostRead == null)
            _inspectorMediaJump = null;
        FocusInspectorPreviewTabs();
        RequestInspectorPostFocus(force: true);
        return true;
    }

    private bool TryReturnToInspectorMedia()
    {
        if (_inspectorMediaPostOrigin is not { } origin
            || ActiveInspectorTab != InspectorDetailTab.Posts
            || !InspectorPostBody.IsEffectivelyVisible
            || !(InspectorLayout.IsKeyboardFocusWithin || FocusManager?.GetFocusedElement() is null or TopLevel))
            return false;
        _inspectorMediaPostOrigin = null;
        if (InspectorHidesMedia || !CanActivateInspectorThread(origin.Stamp) || !AllowsInspectorPixels(origin.Stamp.Thread))
            return false;

        InspectorPreviewTabs.SelectedItem = InspectorMediaTab;
        RestoreInspectorMediaPostOrigin(origin);
        return true;
    }

    private void RestoreInspectorMediaPostOrigin(InspectorMediaPostOrigin origin)
    {
        if (_inspectorMediaRead != null)
        {
            _pendingInspectorMediaReturn = origin;
            return;
        }
        _pendingInspectorMediaReturn = null;
        int index = Array.FindIndex(_inspectorMediaEntries, item => item.EntryKey == origin.Entry);
        if (index < 0) return;

        if (origin.Staged)
        {
            InspectorMediaGrid.SelectAndReveal(index);
            UpdateInspectorMediaLayout();
            if (origin.ScrollAnchor is { } anchor)
                QueueInspectorStageTransitionSync(anchor, revealSelection: true, returnFocus: false);
        }
        else if (origin.ScrollAnchor is { } anchor)
        {
            InspectorMediaGrid.RestoreScrollAnchor(anchor);
        }

        FocusInspectorMediaReturn(origin);
    }

    private void FocusInspectorMediaReturn(InspectorMediaPostOrigin origin)
    {
        bool FocusTarget()
        {
            if (origin.Staged && origin.FocusStage && InspectorMediaStageHost.IsEffectivelyVisible
                && InspectorMediaStage is { IsEffectivelyVisible: true } stage)
                return stage.Focus(NavigationMethod.Tab);
            return InspectorMediaGrid.IsEffectivelyVisible && InspectorMediaGrid.FocusCursorContainer(NavigationMethod.Tab);
        }

        if (FocusTarget()) return;
        int visit = _inspectorMediaVisit;
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || visit != _inspectorMediaVisit || ActiveInspectorTab != InspectorDetailTab.Media) return;
            if (!FocusTarget()) FocusInspectorPreviewTabs();
        }, DispatcherPriority.Loaded);
    }

    private Task ReleaseInspectorVideosAsync()
    {
        EndInspectorVideoHover(resumeStage: false);
        return Task.WhenAll(InspectorSplitVideo?.RetireForHostAsync() ?? Task.CompletedTask,
            InspectorSplitVideo?.ActivationTask ?? Task.CompletedTask,
            InspectorMediaStageVideo?.RetireForHostAsync() ?? Task.CompletedTask,
            InspectorMediaStageVideo?.ActivationTask ?? Task.CompletedTask, _inspectorVideoController.ReleaseAllAsync());
    }

    private void InstallInspectorSplitMediaMenus()
    {
        ReaderMediaSidebar sidebar = InspectorSplitMedia;
        bool CurrentPostMedia(GalleryEntry entry) => ReferenceEquals(_shownInspectorSplitEntries, _inspectorSplitEntries)
            && AllowsInspectorSplitMedia(entry);
        ContextMenuHost.InstallForMedia(sidebar, () =>
        {
            if (InspectorSplitCurrent is not { } entry || !CurrentPostMedia(entry) || sidebar.IsShowingStalePicture) return null;
            bool Current() => CurrentPostMedia(entry) && ReferenceEquals(InspectorSplitCurrent, entry) && !sidebar.IsShowingStalePicture;
            return InspectorSplitMediaMenu(entry, sidebar.FrameArea, Current);
        }, resolveOrigin: () => sidebar.FrameArea,
            acceptSource: source => ReferenceEquals(source, sidebar) || ReferenceEquals(source, sidebar.Frame)
                || sidebar.IsMediaSurfaceSource(source, InspectorSplitVideo));
    }

    private ContextMenu InspectorSplitMediaMenu(GalleryEntry entry, Control origin, Func<bool> current)
    {
        return BuildInspectorMediaMenu(entry, origin, current,
            () => OpenActions.Start(() => OpenInspectorGalleryAsync(entry, origin), "inspector.post-gallery"),
            entry.Post is { } post
                ? () => OpenActions.Start(() => RunInspectorPostActionAsync(InspectorPreviewAction.Reader, post.PostId, entry, origin), "inspector.split-action")
                : null, rateAndTag: () => OpenInspectorSplitRateAndTagAsync(entry, origin, current),
            leadingItems: InspectorStageLeadingItems(_inspectorSplitBar, InspectorSplitVideo, current));
    }

    private void OpenCurrentInspectorSplitGallery()
    {
        FlushInspectorSplitFollow();
        if (InspectorSplitCurrent is { } entry && AllowsInspectorSplitMedia(entry))
            OpenActions.Start(() => OpenInspectorGalleryAsync(entry, InspectorSplitMedia), "inspector.post-gallery");
    }

    private bool ToggleInspectorSplitVideo()
    {
        FlushInspectorSplitFollow();
        if (!InspectorSplitVideo.IsOffered) return false;
        OpenActions.Start(InspectorSplitVideo.ToggleAsync, "reader.video.toggle");
        return true;
    }

    private void OnInspectorSplitMediaKey(object? sender, KeyEventArgs e)
    {
        if (!ReferenceEquals(e.Source, InspectorSplitMedia)) return;
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift)
        {
            e.Handled = InspectorRecentList.FocusPosts();
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                StepInspectorSplitStage(e.Key == Key.Right ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Space:
                ToggleInspectorSplitVideo();
                e.Handled = true;
                break;
            case Key.Enter:
                OpenCurrentInspectorSplitGallery();
                e.Handled = true;
                break;
            case Key.Tab:
                e.Handled = InspectorSplitMedia.InfoToggle.IsEffectivelyVisible && InspectorSplitMedia.InfoToggle.Focus(NavigationMethod.Tab)
                    || InspectorSplitVideo.IsOffered && InspectorSplitVideo.Activator.Focus(NavigationMethod.Tab)
                    || _inspectorSplitBar.VisibleControls().FirstOrDefault(control => control.IsEffectivelyVisible && control.IsEnabled)
                        is { } first && first.Focus(NavigationMethod.Tab)
                    || FocusInspectorPreviewTabs();
                break;
        }
    }

    private void OnInspectorSplitDecisionKey(object? sender, KeyEventArgs e)
    {
        if (!InspectorRecentList.SplitMode || e.Source is not Control source
            || !(InspectorSplitPane.IsVisualAncestorOf(source) || source == InspectorRecentList || InspectorRecentList.IsVisualAncestorOf(source))
            || InspectorSplitCurrent is not { } entry || !InspectorSplitIsCurrent(entry)) return;
        bool Current() => InspectorSplitIsCurrent(entry);
        if (_inspectorSplitBar.RouteRatingKey(e)) { e.Handled = true; return; }
        TryRouteInspectorMediaCommand(e, entry, source, Current,
            rateAndTag: focus => OpenInspectorSplitRateAndTagAsync(entry, InspectorSplitMedia.FrameArea, Current, focus, fromShortcut: true));
    }
}
