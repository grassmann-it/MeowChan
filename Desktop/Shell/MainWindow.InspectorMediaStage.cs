using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    internal ReaderMediaSidebar? InspectorMediaStage { get; private set; }
    internal ReaderInlineVideoSlot? InspectorMediaStageVideo { get; private set; }
    private ItemStepper? _inspectorMediaPosition;
    private (int Index, int Count)? _lastInspectorMediaPosition;
    private Control? _inspectorMediaStagePictureHost;
    private DispatcherTimer? _inspectorMediaStageUpdate;
    private GalleryEntry? _inspectorStagedEntry;
    private bool _inspectorStageGalleryOpening;
    private GalleryFitPreferences _inspectorStageFit;
    private (string Key, double Width, double Height)? _inspectorStageAttempt;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "The running picture load owns and disposes its request.")]
    private CancellationTokenSource? _inspectorStageLoad;

    private DispatcherTimer? _inspectorVideoHoverTimer;
    private (Panel Frame, GalleryEntry Entry)? _inspectorVideoHoverTarget;
    private (Panel Frame, Panel Host, ReaderInlineVideoSlot Slot)? _inspectorVideoHover;

    internal static bool InspectorStageFits(Config config, bool bottom, double tabHeight) =>
        tabHeight >= config.InspectorStageMinimumHeight(bottom);

    internal static bool InspectorUsesStage(Config config, bool bottom, double tabHeight) =>
        InspectorStageFits(config, bottom, tabHeight) && !config.InspectorPrefersGrid(bottom);

    private void InitializeInspectorMediaStage()
    {
        InspectorMediaGrid.SelectionChanged += (_, _) =>
        {
            EndInspectorVideoHover(resumeStage: false);
            RefreshInspectorStagedEntry();
        };
        InspectorMediaGrid.VideoHovered = RequestInspectorVideoHover;
        InspectorMediaGrid.VideoHoverEnded = frame =>
        {
            if (_inspectorVideoHoverTarget is { } target && ReferenceEquals(frame, target.Frame))
                EndInspectorVideoHover();
        };
        InspectorMediaLayoutToggle.SizeChanged += (_, e) => { if (e.WidthChanged) ArrangeInspectorTabs(); };
        InspectorStageRightHeight.Minimum = Config.InspectorStageRightHeightMinimum;
        InspectorStageRightHeight.Maximum = Config.InspectorStageRightHeightMaximum;
        InspectorStageBottomHeight.Minimum = Config.InspectorStageBottomHeightMinimum;
        InspectorStageBottomHeight.Maximum = Config.InspectorStageBottomHeightMaximum;
    }

    private void OnInspectorMediaLayoutClick(object? sender, RoutedEventArgs e)
    {
        if (!InspectorMediaLayoutToggle.IsEffectivelyVisible || !InspectorMediaLayoutToggle.IsEnabled) return;
        bool bottom = _downloadsDetailsAtBottom;
        bool grid = InspectorUsesStage(_config, bottom, InspectorPreviewSlot.Bounds.Height);
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.SetInspectorGridPreference(bottom, grid)),
            "inspector.media-layout");
        _config.SetInspectorGridPreference(bottom, grid);
        UpdateInspectorMediaLayout();
    }

    private void LocalizeInspectorMediaStage()
    {
        PresentInspectorMediaLayoutToggle(InspectorMediaLayoutToggle.IsChecked == true,
            InspectorMediaLayoutToggle.IsEnabled);
        if (InspectorMediaStage is { } stage)
        {
            CommandBindings.Apply(stage.Open, "gallery.open", iconOnly: true);
            AutomationProperties.SetHelpText(stage, Texts.T("detail.stageKeys"));
        }
        _lastInspectorMediaPosition = null;
        PresentInspectorMediaPosition();
    }

    private void PresentInspectorMediaLayoutToggle(bool stage, bool fits)
    {
        InspectorMediaLayoutToggle.IsChecked = stage;
        InspectorMediaLayoutToggle.IsEnabled = fits;
        InspectorMediaLayoutIcon.Role = stage ? "image" : "grid";
        InspectorMediaLayoutLabel.Text = Texts.T(stage ? "detail.stage" : "detail.grid");
        string help = fits ? Texts.T(stage ? "detail.switchToGrid" : "detail.switchToStage")
            : Texts.T("detail.stageNeedsHeight", _config.InspectorStageMinimumHeight(_downloadsDetailsAtBottom));
        ToolTip.SetShowOnDisabled(InspectorMediaLayoutToggle, true);
        ToolTip.SetTip(InspectorMediaLayoutToggle, help);
        AutomationProperties.SetName(InspectorMediaLayoutToggle, Texts.T("detail.stage"));
        AutomationProperties.SetHelpText(InspectorMediaLayoutToggle, help);
        AutomationProperties.SetHelpText(InspectorMediaTab, !fits && InspectorMediaLayoutToggle.IsVisible ? help : null);
    }

    private void UpdateInspectorMediaLayout()
    {
        bool tabVisible = ActiveInspectorTab == InspectorDetailTab.Media
            && InspectorMediaBody.IsEffectivelyVisible && CanShowInspectorPreviews();
        if (!tabVisible && !InspectorMediaLayoutToggle.IsVisible) return;
        bool bottom = _downloadsDetailsAtBottom;
        double height = InspectorPreviewSlot.Bounds.Height;
        bool fits = tabVisible && InspectorStageFits(_config, bottom, height);
        bool stage = tabVisible && InspectorUsesStage(_config, bottom, height);
        bool showStage = stage && InspectorMediaGrid.IsVisible && InspectorMediaGrid.ItemCount > 0;
        bool returnFocus = !showStage && InspectorMediaStageHost.IsKeyboardFocusWithin;
        if (InspectorMediaLayoutToggle.IsFocused && !fits) FocusInspectorPreviewTabs();
        if (InspectorMediaLayoutToggle.IsVisible != tabVisible)
        {
            InspectorMediaLayoutToggle.IsVisible = tabVisible;
            InspectorMediaTab.Padding = tabVisible ? new Thickness(4, 3, 4, 1) : new Thickness(8, 3, 8, 1);
            RefreshInspectorPreviewHeading();
            ArrangeInspectorTabs();
        }
        PresentInspectorMediaLayoutToggle(stage, fits);

        double stripHeight = _config.InspectorTileSize + 24;
        var columns = InspectorMediaContent.ColumnDefinitions;
        var rows = InspectorMediaContent.RowDefinitions;
        bool beside = showStage && bottom;
        columns[0].Width = beside ? new GridLength(1, GridUnitType.Star) : GridLength.Star;
        columns[1].Width = beside ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        rows[1].Height = showStage && !bottom ? new GridLength(stripHeight) : new GridLength(0);
        Grid.SetRow(InspectorMediaGrid, showStage && !bottom ? 1 : 0);
        Grid.SetColumn(InspectorMediaGrid, beside ? 1 : 0);
        InspectorMediaGrid.Margin = beside ? new Thickness(WorkspaceMetrics.Space8, 0, 0, 0)
            : showStage ? new Thickness(0, WorkspaceMetrics.Space4, 0, 0) : default;
        InspectorMediaGrid.Height = beside ? stripHeight : double.NaN;
        InspectorMediaGrid.VerticalAlignment = beside ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        InspectorMediaGrid.SelectOnTap = showStage;
        InspectorMediaGrid.SetFilmstrip(showStage, stripHeight - WorkspaceMetrics.Space8);

        if (showStage)
        {
            if (!_config.ReaderHoverVideoAutoplay) EndInspectorVideoHover();
            EnsureInspectorMediaStage();
            InspectorMediaStageHost.IsVisible = true;
            SizeInspectorMediaStagePicture();
            if (InspectorMediaGrid.SelectedIndex < 0) InspectorMediaGrid.SelectedIndex = 0;
            RefreshInspectorStagedEntry();
        }
        else StopInspectorMediaStage();
        if (returnFocus && !InspectorMediaGrid.Focus(NavigationMethod.Tab)) FocusInspectorPreviewTabs();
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

        ReaderMediaSidebar view = new(fitVideoFrame: true, frameOnly: true)
        {
            Name = "InspectorMediaStage", TitleKey = "detail.stage", PixelOwner = PreviewOwner.DownloadsSplit,
            EmptyKey = "detail.previewEmpty", EmptyTitleKey = "detail.stage",
            Focusable = true, SingleClickActs = true
        };
        view.AttachedToVisualTree += (_, _) => MotionPolicy.Changed += OnInspectorStageMotionChanged;
        view.DetachedFromVisualTree += (_, _) => MotionPolicy.Changed -= OnInspectorStageMotionChanged;
        AutomationProperties.SetAutomationId(view, view.Name);
        AutomationProperties.SetHelpText(view, Texts.T("detail.stageKeys"));
        view.PictureActivated += (_, _) => OpenInspectorStageGallery(view);
        view.Open.Click += (_, _) => OpenInspectorStageGallery(view.Open);
        view.Frame.SizeChanged += (_, _) => QueueInspectorStageUpdate();
        ReaderInlineVideoSlot video = new(view.FrameArea, activatorWhenIdle: false, silentPreview: true)
        {
            ShortcutContext = "downloads", PreviewActivated = () => OpenInspectorStageGallery(view)
        };
        view.Open.Classes.Add(WorkspaceIcons.SquareClass);
        CommandBindings.Apply(view.Open, "gallery.open", iconOnly: true);

        ItemStepper position = new("InspectorMediaPosition", "InspectorMediaPrevious", "InspectorMediaNext")
        {
            ShowGroupIcon = false, HorizontalAlignment = HorizontalAlignment.Right, IsVisible = false
        };
        position.Step += StepInspectorStage;
        var navigation = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = WorkspaceMetrics.Space4, Children = { position, view.Open }
        };
        var picture = new Panel { Children = { view } };
        picture.SizeChanged += (_, _) => SizeInspectorMediaStagePicture();
        Grid.SetRow(navigation, 1);
        Grid content = new()
        {
            RowDefinitions = new("*,Auto"), RowSpacing = WorkspaceMetrics.Space4, Children = { picture, navigation }
        };
        content.AddHandler(KeyDownEvent, OnInspectorStageKey, RoutingStrategies.Tunnel);

        _inspectorMediaStagePictureHost = picture;
        _inspectorMediaPosition = position;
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

    private bool CanPresentInspectorStage(GalleryEntry entry) => InspectorMediaStageHost.IsEffectivelyVisible
        && ActiveInspectorTab == InspectorDetailTab.Media && _inspectorMediaStamp is { } stamp && CanActivateInspectorThread(stamp)
        && InspectorMediaGrid.PreviewAllowed?.Invoke(entry) == true;

    private void RefreshInspectorStagedEntry()
    {
        if (InspectorMediaStage is not { } view || InspectorMediaStageVideo is not { } video || !InspectorMediaStageHost.IsVisible) return;
        if (InspectorMediaGrid.SelectedItem is not GalleryEntry entry || !CanPresentInspectorStage(entry))
        {
            ClearInspectorStagedEntry();
            return;
        }

        GalleryFitPreferences fit = ReaderSettingsPreferences.Gallery(_config);
        if (!ReferenceEquals(entry, _inspectorStagedEntry) || fit != _inspectorStageFit)
        {
            CancelInspectorStagePicture();
            _lastInspectorMediaPosition = null;
            _inspectorStagedEntry = entry;
            _inspectorStageFit = fit;
            view.ShowPlaceholder(Texts.T("reader.sidebar.loading"));
            string key = InspectorSplitKey(entry);
            view.Describe(string.Empty, InspectorSplitFileName(entry), string.Empty, canOpen: true, mediumKey: key);
            view.SetVideoFrameAspect(entry.Kind == SavedMediaKind.Video
                ? InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height) ?? InspectorPostMediaLayout.DefaultVideoAspect
                : null);
            if (entry is { Kind: SavedMediaKind.Video, Asset.PreviewOnly: false })
                video.Offer(_inspectorVideoController, key,
                    token => Task.FromResult<GalleryEntry?>(!token.IsCancellationRequested && ReferenceEquals(_inspectorStagedEntry, entry)
                        && CanPresentInspectorStage(entry) ? entry : null), InspectorSplitFileName(entry));
            else video.WithdrawPreview();
            QueueInspectorStageUpdate();
        }
        PresentInspectorMediaPosition();
    }

    private void PresentInspectorMediaPosition()
    {
        if (_inspectorMediaPosition is not { } position || _inspectorStagedEntry == null) return;
        position.IsVisible = true;
        int index = InspectorMediaGrid.SelectedIndex + 1;
        int count = InspectorMediaGrid.ItemCount;
        if (_lastInspectorMediaPosition == (index, count)) return;
        _lastInspectorMediaPosition = (index, count);
        string description = Texts.T("reader.sidebar.position", index, count);
        position.Reserve(FormattableString.CurrentCulture($"{count} / {count}"));
        position.CenterWidth = position.NaturalCenter();
        position.Present(index, count, description, marked: false, spaced: true);
        NavStepper.PresentArrow(position.Previous, index > 1, "gallery.previous", "downloads");
        NavStepper.PresentArrow(position.Next, index < count, "gallery.next", "downloads");
        InspectorMediaStage!.Announce(description + " · " + InspectorSplitFileName(_inspectorStagedEntry));
    }

    private void OnInspectorStageKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || ShortcutService.IsCapturing) return;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                StepInspectorStage(e.Key == Key.Right ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Space:
                if (!ReferenceEquals(e.Source, InspectorMediaStage)) return;
                OpenInspectorStageGallery(InspectorMediaStage!);
                e.Handled = true;
                break;
        }
    }

    private void StepInspectorStage(int delta)
    {
        if (_inspectorMediaPosition is not { } position) return;
        Button? focusedArrow = position.Previous.IsFocused ? position.Previous : position.Next.IsFocused ? position.Next : null;
        InspectorMediaGrid.SelectAndReveal(ReaderMediaSidebarRules.Step(InspectorMediaGrid.SelectedIndex, InspectorMediaGrid.ItemCount, delta));
        if (focusedArrow is { IsEnabled: false }) InspectorMediaStage?.Focus(NavigationMethod.Directional);
    }

    private void OpenInspectorStageGallery(Control origin)
    {
        if (_inspectorStageGalleryOpening || _inspectorStagedEntry is not { } entry || !CanPresentInspectorStage(entry)) return;
        _inspectorStageGalleryOpening = true;
        OpenActions.Start(async () =>
        {
            try { await RunInspectorTileActionAsync(InspectorPreviewAction.Gallery, entry, origin); }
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
            || InspectorMediaStage is not { Frame.Bounds: { Width: > 0, Height: > 0 } }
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
        _inspectorStagedEntry = null;
        CancelInspectorStagePicture();
        InspectorMediaStageVideo?.WithdrawPreview();
        InspectorMediaStage?.ShowEmpty();
        if (_inspectorMediaPosition is { } position) position.IsVisible = false;
    }

    private void StopInspectorMediaStage()
    {
        InspectorMediaStageHost.IsVisible = false;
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

    private bool CanHoverInspectorVideo(GalleryEntry entry) => _config.ReaderHoverVideoAutoplay && !MotionPolicy.Reduced
        && !ReaderMotion.Reduced && !VideoPosterDecoder.NativeReleaseFailed && !_playbackGate.GalleryOwnsPlayback
        && !ReferenceEquals(entry, _inspectorStagedEntry) && CanPresentInspectorStage(entry);

    private void EndInspectorVideoHover(bool resumeStage = true)
    {
        _inspectorVideoHoverTimer?.Stop();
        _inspectorVideoHoverTarget = null;
        if (_inspectorVideoHover is not { } hover) return;
        _inspectorVideoHover = null;
        OpenActions.Start(async () =>
        {
            await hover.Slot.CloseForShutdownAsync();
            // A failed native cleanup keeps the drawable with its hidden owner until shutdown.
            if (hover.Host.Children.Count == 1) hover.Frame.Children.Remove(hover.Host);
            else hover.Host.IsVisible = false;
            if (resumeStage) PlayInspectorStageVideo();
        }, "inspector.strip-video-release");
    }
}
