using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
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
    private int _inspectorSplitDragPercent;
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
                OpenActions.Start(() => OpenInspectorSplitRateAndTagAsync(entry, InspectorSplitMedia.FrameArea,
                    () => InspectorSplitIsCurrent(entry)), "media.rating.edit");
        };
        InspectorSplitMedia = new ReaderMediaSidebar(keyboardActions: true, fitVideoFrame: true, rateAndTag: _inspectorSplitRateAndTag)
        {
            Name = "InspectorSplitMedia", TitleKey = "detail.mediaPane", EmptyKey = "detail.mediaPaneEmpty",
            Focusable = true, UseGalleryCursor = true, FitDockFrame = true, EmptyTitleKey = "emptyState.media.title",
            DecisionKeyContext = "downloads", PixelOwner = PreviewOwner.DownloadsSplit,
            SaveFactsSetting = SaveInspectorMediaFacts
        };
        InspectorSplitMedia.Close.IsVisible = false;
        InspectorSplitPane.Children.Add(InspectorSplitMedia);
        InitializeInspectorSplitActions();
        _inspectorVideoController.PlaybackGate = _playbackGate;
        InspectorRecentList.VideoController = _inspectorVideoController;
        InspectorSplitVideo = new ReaderInlineVideoSlot(InspectorSplitMedia.FrameArea, activatorWhenIdle: true, trackViewport: true)
        {
            ShortcutContext = "downloads",
            DeferViewportRetirement = () => _inspectorMediaDockPlacementPending,
            PointerPlayFocus = () => InspectorRecentList.FocusPosts()
        };
        InspectorSplitMedia.VideoRow.Children.Add(InspectorSplitVideo.Below);
        InspectorSplitMedia.LocalPictureExposureChanged = () => InspectorSplitMedia.SingleClickActs = InspectorSplitVideo.IsOffered;
        InspectorSplitMedia.Open.Click += (_, _) => OpenCurrentInspectorSplitGallery();
        InspectorSplitMedia.GalleryRequested += (_, _) => OpenCurrentInspectorSplitGallery();
        InspectorSplitMedia.PictureActivated += (_, _) =>
        {
            if (InspectorSplitVideo.IsOffered)
                OpenActions.Start(() => InspectorSplitVideo.PlayAsync(), "downloads.inspector.split.video.play");
            else OpenCurrentInspectorSplitGallery();
        };
        InspectorSplitMedia.StripSelected += (_, index) => SelectInspectorSplitMedia(index, autoplay: true);
        InspectorSplitMedia.StripActivated += (_, index) =>
        {
            SelectInspectorSplitMedia(index);
            OpenCurrentInspectorSplitGallery();
        };
        InspectorSplitMedia.StripViewportChanged += (_, _) => LoadInspectorSplitStripThumbnails();
        InspectorSplitMedia.StripTargetIsCurrent = target => InspectorSplitEntryFor(target) != null;
        InspectorSplitMedia.Filmstrip.CanRevealLocalPicture = (index, identity) =>
            (uint)index < (uint)_shownInspectorSplitEntries.Count
            && LocalPreviewIdentity.FromEntry(_shownInspectorSplitEntries[index]) == identity
            && AllowsInspectorSplitMedia(_shownInspectorSplitEntries[index]);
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
        InspectorRecentList.SplitMediaToggleVideo = () =>
        {
            if (!InspectorSplitVideo.IsOffered) return false;
            OpenActions.Start(InspectorSplitVideo.ToggleAsync, "reader.video.toggle");
            return true;
        };
        InspectorRecentList.SplitMediaStep = StepInspectorSplitMedia;
        InspectorRecentList.SplitMediaCurrent = () =>
        {
            FlushInspectorSplitFollow();
            return InspectorSplitCurrent;
        };

        InspectorSplitGrip.ResizeStarted = () =>
            _inspectorSplitDragStartPercent = _inspectorSplitDragPercent = _config.InspectorSplitPostsPercent;
        InspectorSplitGrip.ResizeMoved = delta =>
        {
            double width = InspectorRecentPosts.Bounds.Width - DetailsDockRules.Grip;
            if (width <= 0) return;
            SetInspectorSplitPercent(InspectorDividerPercent(_inspectorSplitDragStartPercent, delta, width));
            _inspectorSplitDragPercent = _config.InspectorSplitPostsPercent;
        };
        InspectorSplitGrip.ResizeCompleted = () =>
        {
            SetInspectorSplitPercent(_inspectorSplitDragPercent);
            SaveInspectorSplitPercent();
        };
        InspectorSplitGrip.ResizeKey = ResizeInspectorSplitWithKey;
        InspectorSplitGrip.ResetRequested = () => ResizeInspectorSplitWithKey(Key.Enter);
        InspectorPostBody.SizeChanged += (_, _) => QueueInspectorContentLayout();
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
        if (InspectorSplitCurrent == null) InspectorSplitMedia.ShowEmpty();
        else DescribeInspectorSplitMedia(InspectorSplitCurrent);
    }

    private void OpenInspectorSplitSettings()
    {
        InspectorSplitModeLabel.Text = Texts.T("detail.splitMode");
        InspectorSplitModeChoice.ItemsSource = new[] { Texts.T("detail.splitAuto"), Texts.T("detail.splitOn"), Texts.T("detail.splitOff") };
        InspectorSplitModeChoice.SelectedIndex = (int)InspectorReadingLayout;
        InspectorSplitShareLabel.Text = Texts.T("detail.splitShare");
        InspectorSplitShare.Value = _config.InspectorSplitPostsPercent;
        InspectorExcerptLinesLabel.Text = Texts.T("detail.excerptLines");
        InspectorExcerptLinesInput.Value = _config.InspectorExcerptLines;
    }

    private void ApplyInspectorSplit()
    {
        if (_inspectorSplitFollowTimer == null) return;
        double width = InspectorPostBody.Bounds.Width;
        InspectorSplitMode mode = InspectorReadingLayout;
        bool available = InspectorPostBody.IsVisible && !InspectorHidesMedia;
        if (_inspectorMediaDockPlacementPending && available && InspectorSplitPane.IsVisible) return;
        bool split = available && InspectorPreviewSlot.Bounds.Height >= DetailsDockRules.SplitMinimumContentHeight
            && ThreadPreviewRules.Split(mode, width);

        ColumnDefinitions columns = InspectorRecentPosts.ColumnDefinitions;
        columns[0].MinWidth = split ? ThreadPreviewRules.SplitPostsMinimum : 0;
        columns[2].MinWidth = split ? ThreadPreviewRules.SplitMediaMinimum : 0;
        columns[0].Width = split ? new GridLength(_config.InspectorSplitPostsPercent, GridUnitType.Star) : GridLength.Star;
        columns[1].Width = new GridLength(split ? DetailsDockRules.Grip : 0);
        columns[2].Width = split ? new GridLength(100 - _config.InspectorSplitPostsPercent, GridUnitType.Star) : new GridLength(0);
        bool focusedMedia = available && InspectorSplitMedia.IsKeyboardFocusWithin;
        InspectorSplitGrip.IsVisible = InspectorSplitPane.IsVisible = split;
        if (split)
        {
            double mediaWidth = Math.Max(ThreadPreviewRules.SplitMediaMinimum,
                (width - DetailsDockRules.Grip) * (100 - _config.InspectorSplitPostsPercent) / 100);
            InspectorSplitMedia.SetDockPlacement(_downloadsDetailsAtBottom, mediaWidth);
            InspectorSplitMedia.SetDockPictureHeight(InspectorPostBody.Bounds.Height, _config.InspectorMediaHeightPercent);
        }
        if (!split)
        {
            SetInspectorSplitPaused(true);
            if (available && InspectorRecentList.SplitMode) ClearInspectorSplitMedia();
        }
        InspectorRecentList.SplitMode = split;
        InspectorRecentList.SetExcerptLines(InspectorExcerptLineCount);
        if (split && !InspectorRecentList.DecodePaused && CanShowInspectorPreviews()) SetInspectorSplitPaused(false);
        UpdateInspectorSplitPostActions();
        if (!split && focusedMedia) InspectorRecentList.FocusPosts();
    }

    private void SetInspectorSplitPercent(int percent)
    {
        _config.InspectorSplitPostsPercent = percent;
        ApplyInspectorSplit();
    }

    // Both splits use star tracks with minimum sizes. A measured track can already be
    // clamped, so its current width is not necessarily the percentage set by the user.
    private static int InspectorDividerPercent(int startPercent, double delta, double available) =>
        (int)Math.Round(startPercent + 100 * delta / available);

    private void SaveInspectorSplitPercent()
    {
        int percent = _config.InspectorSplitPostsPercent;
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.InspectorSplitPostsPercent = percent), "inspector.split-width");
    }

    private bool ResizeInspectorSplitWithKey(Key key)
    {
        double width = Math.Max(1, InspectorRecentPosts.Bounds.Width - DetailsDockRules.Grip);
        // The saved share uses whole percentages. Use the closest step that changes the share.
        int step = Math.Max(1, (int)Math.Round(100 * WorkspaceMetrics.Space8 / width));
        int percent = key switch
        {
            Key.Left => _config.InspectorSplitPostsPercent - step,
            Key.Right => _config.InspectorSplitPostsPercent + step,
            Key.Home => Config.InspectorSplitPostsPercentMinimum,
            Key.End => Config.InspectorSplitPostsPercentMaximum,
            Key.Enter => Config.InspectorSplitPostsPercentDefault,
            _ => -1
        };
        if (percent < 0) return false;
        SetInspectorSplitPercent(percent);
        SaveInspectorSplitPercent();
        return true;
    }

    private void FollowInspectorSplitPost(InspectorRecentPost? post, IReadOnlyList<GalleryEntry> entries)
    {
        if (ReferenceEquals(entries, _inspectorSplitEntries) && post?.Id == _inspectorSplitPostId) return;
        bool changedPost = post?.Id != _inspectorSplitPostId;
        if (changedPost && _inspectorMediaJump is { } jump && post?.Id != jump.PostId) _inspectorMediaJump = null;
        bool cleared = entries.Count == 0 && !changedPost;
        _inspectorSplitPostId = post?.Id;
        _inspectorSplitEntries = entries;
        UpdateInspectorSplitPostActions();
        if (!_inspectorSplitPaused && (changedPost || entries.Count == 0))
        {
            InspectorSplitMedia.FrameArea.ContextMenu?.Close();
            InspectorSplitMedia.Strip.ContextMenu?.Close();
            InspectorSplitVideo.Offer(null, null, null, string.Empty);
            InspectorSplitMedia.SingleClickActs = false;
        }
        if (_inspectorSplitPaused) return;
        if (post == null || cleared)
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
        if (entry.Kind == SavedMediaKind.Video && !entry.Asset.PreviewOnly)
            InspectorSplitVideo.Offer(_inspectorVideoController, key,
                token => Task.FromResult(!token.IsCancellationRequested && ReferenceEquals(InspectorSplitCurrent, entry)
                    && AllowsInspectorSplitMedia(entry) ? entry : null), file, OpenCurrentInspectorSplitGallery);
        else InspectorSplitVideo.Offer(null, null, null, string.Empty);
        InspectorSplitMedia.SingleClickActs = InspectorSplitVideo.IsOffered;
        DescribeInspectorSplitActions(entry);
    }

    private bool InspectorSplitIsCurrent(GalleryEntry entry) => !_isClosing
        && ReferenceEquals(InspectorSplitCurrent, entry) && ReferenceEquals(_shownInspectorSplitEntries, _inspectorSplitEntries)
        && AllowsInspectorSplitMedia(entry);

    private void ConfigureInspectorMediaFacts(ReaderMediaSidebar sidebar) => sidebar.ConfigureInfo(ReaderMediaPreferences.From(_config) with
    {
        MediaSidebarInfo = "Auto",
        MediaSidebarFacts = _config.InspectorSplitFacts
    });

    private void SaveInspectorMediaFacts(bool visible)
    {
        _config.InspectorSplitFacts = visible;
        ConfigureInspectorMediaFacts(InspectorSplitMedia);
        if (InspectorMediaStage is { } stage) ConfigureInspectorMediaFacts(stage);
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.InspectorSplitFacts = visible), "inspector.split-facts");
    }

    private void RefreshInspectorSplitRateAndTag()
    {
        if (InspectorSplitMedia == null) return;
        PresentInspectorRateAndTag(_inspectorSplitRateAndTag,
            InspectorSplitCurrent is { } entry && InspectorSplitIsCurrent(entry) ? entry : null);
    }

    private void PresentInspectorRateAndTag(Button button, GalleryEntry? entry)
    {
        button.IsVisible = entry != null && MediaFileActions.IsPresent(entry);
        if (!button.IsVisible || entry == null) return;
        button.Content ??= CommandBindings.Icon("media.rating.edit");
        List<string> summary = [CommandCatalog.Label("media.rating.edit")];
        if (!_session.FavoritesUnreadable && EffectiveArchiveFavorite(entry))
            summary.Add(Texts.T("gallery.decision.favorite"));
        try
        {
            if (_session.GetMediaRating(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset)) is int rating)
                summary.Add(Texts.T("media.rating.label") + " " + Texts.T("media.rating.value", rating));
        }
        catch (Exception error) when (error is System.IO.InvalidDataException or ObjectDisposedException or ArgumentException) { }
        if (MediaTagSubjects.Of(entry) is { } subject
            && _session.GetPublishedPrivateTagSnapshot().Snapshot?.TagsOf(subject).Count is int count && count > 0)
            summary.Add(Texts.T("tags.media.buttonCount", count));

        string name = string.Join(" · ", summary);
        string tip = string.Join(" · ", new[] { name, CommandCatalog.ShortcutTooltipDisplay("media.rating.edit", "media"),
            CommandCatalog.ShortcutTooltipDisplay("media.tags.edit", "media") }.OfType<string>());
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, tip);
        ToolTip.SetTip(button, tip);
    }

    private Task OpenInspectorSplitRateAndTagAsync(GalleryEntry entry, Control anchor, Func<bool> current,
        QuickTagInitialFocus initialFocus = QuickTagInitialFocus.TagInput)
    {
        bool Current() => current() && InspectorSplitMedia.IsEffectivelyVisible && MediaFileActions.IsPresent(entry)
            && _session.AllowsLocalMediaThread(entry.Key.Thread);
        return OpenArchiveMediaTagPopoverAsync(entry, anchor, QuickTagPopoverContext.ContextOf(entry, _shownInspectorSplitEntries, null),
            Current, new RateAndTagRequest(initialFocus, FocusFallback: method => InspectorSplitMedia.Focus(method), ColorLabelCurrent: Current,
                Placement: InspectorSplitMedia.IsBottomDock ? null : PlacementMode.LeftEdgeAlignedTop, DockHeader: InspectorHeader));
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
    private CancellationTokenSource? _inspectorSplitStripLoad;

    private void UpdateInspectorSplitStrip(bool samePost)
    {
        IReadOnlyList<GalleryEntry> entries = _shownInspectorSplitEntries;
        bool rebuilt = InspectorSplitMedia.ShowStrip(entries.Count, _inspectorSplitIndex, _config.InspectorMediaStrip,
            index => InspectorSplitFileName(entries[index]), samePost,
            index => new(entries[index].Key.Thread, entries[index].Post?.PostId ?? string.Empty, index, InspectorSplitKey(entries[index])),
            isVideoOf: index => entries[index].Kind == SavedMediaKind.Video);
        if (rebuilt) LoadInspectorSplitStripThumbnails();
    }

    private void LoadInspectorSplitStripThumbnails()
    {
        IReadOnlyList<GalleryEntry> entries = _shownInspectorSplitEntries;
        if (!InspectorSplitMedia.StripVisible || entries.Count < 2)
        {
            _inspectorSplitStripLoad?.Cancel();
            _inspectorSplitStripLoad = null;
            return;
        }
        int[] missing = InspectorSplitMedia.VisibleStripIndexes
            .Where(index => index >= 0 && index < entries.Count && !InspectorSplitMedia.HasStripPicture(index))
            .ToArray();
        if (missing.Length == 0) return;
        _inspectorSplitStripLoad?.Cancel();
        _inspectorSplitStripLoad = null;
        CancellationTokenSource request = _inspectorSplitStripLoad = new();
        OpenActions.Start(async () =>
        {
            try { await Task.WhenAll(missing.Select(LoadThumbnailAsync)); }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_inspectorSplitStripLoad, request)) _inspectorSplitStripLoad = null;
                request.Dispose();
            }
        }, "inspector.split-strip");

        async Task LoadThumbnailAsync(int index)
        {
            GalleryEntry entry = entries[index];
            if (!AllowsInspectorSplitMedia(entry)) return;
            CancellationToken token = request.Token;
            bool video = entry.Kind == SavedMediaKind.Video;
            Action<Bitmap> release = video ? InspectorVideoPosters.Release : MediaTileThumbnails.Release;
            PixelSize size = InspectorVideoPosters.Target(new Size(InspectorSplitMedia.Filmstrip.TileWidth, InspectorSplitMedia.Filmstrip.TileHeight), RenderScaling);
            Bitmap? bitmap = video
                ? (await InspectorRecentList.VideoPosters.LoadAsync(entry, size, ThumbnailDecodePriority.Poster, token)).Bitmap
                : await Task.Run(() => ArchiveListThumbnails.LoadAsync(new(entry.Manifest, entry.Asset),
                    MediaAccentPosterCacheDirectory, token, InspectorSplitPreviewGate), token);
            if (bitmap == null) return;
            if (token.IsCancellationRequested || !AllowsInspectorSplitMedia(entry) || index >= _shownInspectorSplitEntries.Count
                || !ReferenceEquals(_shownInspectorSplitEntries[index], entry)) release(bitmap);
            else InspectorSplitMedia.SetStripPicture(index, bitmap, release, LocalPreviewIdentity.FromEntry(entry));
        }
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
        _inspectorSplitStripLoad?.Cancel();
        _inspectorSplitStripLoad = null;
        InspectorSplitVideo.Offer(null, null, null, string.Empty);
        InspectorSplitMedia.SetVideoFrameAspect(null);
        InspectorSplitMedia.ShowEmpty();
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
        _inspectorSplitIndex = 0;
        ClearInspectorSplitPresentation();
    }

    private bool SelectInspectorSplitMedia(int index, bool autoplay = false)
    {
        if (index < 0 || index >= InspectorSplitMediaCount || index == _inspectorSplitIndex) return false;
        _inspectorSplitIndex = index;
        RenderInspectorSplitMedia(autoplay);
        return true;
    }

    private bool StepInspectorSplitMedia(int delta)
    {
        FlushInspectorSplitFollow();
        int count = InspectorSplitMediaCount;
        return count > 1 && delta != 0 && SelectInspectorSplitMedia((_inspectorSplitIndex + Math.Sign(delta) + count) % count);
    }

    private void ClearInspectorMediaPostOrigin()
    {
        _inspectorMediaPostOrigin = null;
        _pendingInspectorMediaReturn = null;
    }

    private bool InspectorPostsExpectsSplit() =>
        InspectorPreviewSlot.Bounds.Height >= DetailsDockRules.SplitMinimumContentHeight
        && ThreadPreviewRules.Split(InspectorReadingLayout,
            InspectorPostBody.Bounds.Width > 0 ? InspectorPostBody.Bounds.Width : InspectorPreviewSlot.Bounds.Width);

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

    private GalleryEntry? InspectorSplitEntryFor(ReaderMediaSidebar.StripTarget target) =>
        (uint)target.Index < (uint)_shownInspectorSplitEntries.Count
        && _shownInspectorSplitEntries[target.Index] is { } entry && InspectorSplitKey(entry) == target.AttachmentKey
            ? entry : null;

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
        ContextMenuTarget stripTarget = new(sidebar.Strip);
        ContextMenuHost.InstallForMedia(sidebar.Strip, () =>
        {
            if (stripTarget.Find<ListBoxItem>() is not { Tag: ReaderMediaSidebar.StripTarget target } item
                || InspectorSplitEntryFor(target) is not { } entry || !CurrentPostMedia(entry)) return null;
            bool Current() => CurrentPostMedia(entry) && ReferenceEquals(item.Tag, target)
                && ReferenceEquals(InspectorSplitEntryFor(target), entry) && item.IsAttachedToVisualTree();
            return InspectorSplitMediaMenu(entry, item, Current);
        });
    }

    private ContextMenu InspectorSplitMediaMenu(GalleryEntry entry, Control origin, Func<bool> current) =>
        BuildInspectorMediaMenu(entry, origin, current,
            () => OpenActions.Start(() => OpenInspectorGalleryAsync(entry, origin), "inspector.post-gallery"),
            entry.Post is { } post
                ? () => OpenActions.Start(() => RunInspectorPostActionAsync(InspectorPreviewAction.Reader, post.PostId, entry, origin), "inspector.split-action")
                : null, rateAndTag: () => OpenInspectorSplitRateAndTagAsync(entry, origin, current));

    private void OpenCurrentInspectorSplitGallery()
    {
        FlushInspectorSplitFollow();
        if (InspectorSplitCurrent is { } entry && AllowsInspectorSplitMedia(entry))
            OpenActions.Start(() => OpenInspectorGalleryAsync(entry, InspectorSplitMedia), "inspector.post-gallery");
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
                StepInspectorSplitMedia(e.Key == Key.Right ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Space:
            case Key.Enter:
                OpenCurrentInspectorSplitGallery();
                e.Handled = true;
                break;
            case Key.Tab:
                e.Handled = _inspectorSplitRateAndTag.IsEffectivelyVisible && _inspectorSplitRateAndTag.Focus(NavigationMethod.Tab)
                    || InspectorSplitMedia.InfoToggle.IsEffectivelyVisible && InspectorSplitMedia.InfoToggle.Focus(NavigationMethod.Tab)
                    || InspectorSplitVideo.IsOffered && InspectorSplitVideo.Activator.Focus(NavigationMethod.Tab)
                    || InspectorSplitMedia.StripVisible && InspectorSplitMedia.Strip.Focus(NavigationMethod.Tab)
                    || _inspectorSplitRead.IsEffectivelyVisible && _inspectorSplitRead.Focus(NavigationMethod.Tab)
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
        TryRouteInspectorMediaCommand(e, entry, source, Current,
            rateAndTag: focus => OpenInspectorSplitRateAndTagAsync(entry, InspectorSplitMedia.FrameArea, Current, focus));
    }
}
