using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using SkiaSharp;

namespace MeowChan.Desktop.Booru;

internal sealed record BooruGalleryPageBoundary(string Title, string? Action);

/// <summary>Which picture of the open post is on the stage.</summary>
internal enum BooruGalleryPicture { None, Preview, Sample, Original, Playback }

/// <summary>Where the larger (sample) version of the open post stands.</summary>
internal enum BooruGallerySampleState { NotOffered, Deferred, Loading, Shown, Failed, PixelLimit, TimedOut }

/// <summary>The docks around the stage: later panels (tags, details, comments) and a filmstrip are put here, nothing else changes.</summary>
internal enum BooruGalleryDock { Left, Right, Bottom }

/// <summary>The "Shown" fact of the Details panel: which picture is on view and where the larger version stands.</summary>
internal readonly record struct BooruGalleryShown(string Text, bool Failed, bool CanRetry);

/// <summary>The words of the gallery's status line (pure), composed from facts the row already has.</summary>
internal static class BooruGalleryStatus
{
    /// <summary>"Reduced-size version (sample)", "Preview · Larger version loading…", a failure in warning tone with a retry where it can help.</summary>
    internal static BooruGalleryShown Shown(BooruResultRowView row, BooruGalleryPicture picture, BooruGallerySampleState sample,
        BooruGallerySampleLimits limits, BooruPreviewState? preview = null)
    {
        if (picture == BooruGalleryPicture.Original)
            return new(Texts.T("booru.mediaRole.Original"), Failed: false, CanRetry: false);
        if (picture == BooruGalleryPicture.Playback && row.Post.Playback is { } media)
            return new(Texts.T("booru.mediaRole." + media.Role), Failed: false, CanRetry: false);
        List<string> parts = new();
        if (picture == BooruGalleryPicture.Preview) parts.Add(Texts.T("booru.mediaRole.Preview"));
        else if (picture == BooruGalleryPicture.Sample) parts.Add(Texts.T("booru.mediaRole.Sample"));
        else parts.Add(BooruText.PreviewPlaceholder(preview ?? row.Preview));
        int limitMiB = limits.Bytes > 0 ? limits.Bytes / (1024 * 1024) : Config.BooruGallerySampleMiBDefault;
        int maximumPixels = limits.MaximumPixels > 0 ? limits.MaximumPixels : Config.BooruGalleryMaximumPixelsDefault;
        int timeout = limits.TimeoutSeconds > 0 ? limits.TimeoutSeconds : Config.BooruGalleryTimeoutSecondsDefault;
        switch (sample)
        {
            case BooruGallerySampleState.Loading: parts.Add(Texts.T("booru.gallery.sample.loading")); break;
            case BooruGallerySampleState.NotOffered when picture != BooruGalleryPicture.Sample: parts.Add(Texts.T("booru.gallery.sample.none")); break;
            case BooruGallerySampleState.Failed: parts.Add(Texts.T("booru.gallery.sample.failed", limitMiB)); break;
            case BooruGallerySampleState.PixelLimit: parts.Add(Texts.T("booru.gallery.sample.pixelLimit", maximumPixels)); break;
            case BooruGallerySampleState.TimedOut: parts.Add(Texts.T("booru.gallery.sample.timeout", timeout)); break;
        }
        bool failed = sample is BooruGallerySampleState.Failed or BooruGallerySampleState.PixelLimit or BooruGallerySampleState.TimedOut;
        return new(string.Join(" · ", parts.Select(part => part.TrimEnd('.', '。'))), failed,
            sample is BooruGallerySampleState.Failed or BooruGallerySampleState.TimedOut);
    }

    /// <summary>"Post #12 · Danbooru rating: General · Shown: preview · larger version loading… · Original available".</summary>
    internal static string Line(BooruResultRowView row, BooruGalleryPicture picture, BooruGallerySampleState sample, int limitMiB,
        int maximumPixels = Config.BooruGalleryMaximumPixelsDefault, int timeoutSeconds = Config.BooruGalleryTimeoutSecondsDefault,
        BooruPreviewState? preview = null)
    {
        List<string> parts = new()
        {
            Texts.T("booru.ui.post.title", row.Post.PostId),
            BooruText.ProviderRating(row.Post)
        };
        if (picture == BooruGalleryPicture.Preview) parts.Add(Texts.T("booru.gallery.shown.preview"));
        else if (picture == BooruGalleryPicture.Sample) parts.Add(Texts.T("booru.gallery.shown.sample"));
        else if (picture == BooruGalleryPicture.Original) parts.Add(Texts.T("booru.mediaRole.Original"));
        else if (picture == BooruGalleryPicture.Playback && row.Post.Playback is { } media)
            parts.Add(Texts.T("booru.mediaRole." + media.Role));
        else parts.Add(BooruText.PreviewPlaceholder(preview ?? row.Preview));
        switch (picture is BooruGalleryPicture.Playback or BooruGalleryPicture.Original ? BooruGallerySampleState.Shown : sample)
        {
            case BooruGallerySampleState.Loading: parts.Add(Texts.T("booru.gallery.sample.loading")); break;
            case BooruGallerySampleState.NotOffered: parts.Add(Texts.T("booru.gallery.sample.none")); break;
            case BooruGallerySampleState.Failed: parts.Add(Texts.T("booru.gallery.sample.failed", limitMiB)); break;
            case BooruGallerySampleState.PixelLimit: parts.Add(Texts.T("booru.gallery.sample.pixelLimit", maximumPixels)); break;
            case BooruGallerySampleState.TimedOut: parts.Add(Texts.T("booru.gallery.sample.timeout", timeoutSeconds)); break;
        }
        parts.Add(BooruText.Load(row) ?? BooruText.Original(row.Post.OriginalAccess, row.Post.IsDeleted || row.Post.IsBanned, row.Post.SourceId));
        if (row.Load == BooruRowLoad.Idle && BooruText.LocalLoad(row) is { } local) parts.Add(local);
        return string.Join(" · ", parts.Select(part => part.TrimEnd('.', '。')));
    }
}

/// <summary>
/// The third result view of the Danbooru page: one large image of the current page at a time, inside the tab (no window). The frame is a
/// toolbar, a stage with a source-tag panel and the status line. Loading is progressive and only for the open post: the preview that Search already fetched is
/// shown at once, then the provider's sample (the reduced-size version) replaces it through <see cref="IBooruSamplePort"/>; moving to another
/// post cancels the sample that is still loading, and a sample is never fetched for a page ahead. The original is never fetched for display.
/// </summary>
internal sealed partial class BooruGalleryPanel : Border, IDisposable
{
    internal const string PanelName = "BooruGallery";
    internal const string ImageName = "BooruGalleryImage";

    private readonly BooruGallerySampleLoader _sample = new();
    private readonly BooruPreviewPresentation _presentation;
    private readonly Panel _playbackPicture = new();
    private BooruInlinePlayback? _playback;
    private Control? _stageVideoTransport;
    internal Func<BooruPostView, BooruPreviewTreatment>? Treatment { get; set; }
    private BooruResultRowView? CurrentRow => _rows.FirstOrDefault(row => row.Post.Identity == _currentPost);
    internal Func<BooruPostView, bool>? AllowsMedia { get; set; }
    private readonly Image _image = new() { Name = ImageName, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both };
    private readonly TextBlock _placeholder = new() { Name = "BooruGalleryPlaceholder", Classes = { "workspace-meta" }, TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _stageKind = WorkspaceChips.CreateCornerBadge("BooruGalleryStageKind", HorizontalAlignment.Left, VerticalAlignment.Top);
    private readonly Border _stage = new() { Name = "BooruGalleryStage", Focusable = true, IsTabStop = true, ClipToBounds = true, MinHeight = 320 };
    internal const string StageBackground = "Workspace.Elevation.E0";
    private readonly BooruGalleryToolbar _toolbar;
    private readonly PointerFocusReclaim? _toolbarFocus;
    // The screen reader's line (booru-design-final 3.4): in the tree at no size, polite, one sentence per post, selection or failure
    // change ("Post #410802, 13 of 20, Questionable, selected"). The full status sentence is the stage's help text; nothing below the
    // stage takes room any more.
    private readonly TextBlock _status = new()
    {
        Name = "BooruGalleryStatus", Classes = { "workspace-meta", "tnum" }, Width = 0, Height = 0, ClipToBounds = true,
        IsHitTestVisible = false, Focusable = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };
    private (string Post, int Index, int Count, bool Selected, BooruGallerySampleState Sample, string Language)? _announced;
    private readonly ContentControl _left = new() { Name = "BooruGalleryDockLeft", IsVisible = false };
    private readonly ContentControl _right = new() { Name = "BooruGalleryDockRight", IsVisible = false };
    private readonly ContentControl _bottom = new() { Name = "BooruGalleryDockBottom", IsVisible = false };
    // Stage overlays while the Details panel is closed: the post's download and its menu at the top right (booru-design-final 3.4).
    private readonly StackPanel _stageActions = new()
    {
        Name = "BooruGalleryStageActionRow", Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4,
        Margin = new Thickness(WorkspaceMetrics.Space4)
    };
    private readonly Panel _stageActionsHost = new()
    {
        Name = "BooruGalleryStageActions", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(WorkspaceMetrics.Space8), IsVisible = false
    };
    // The selection check box of the post at the top left of the stage, in the tiles' style (only while the Details panel is closed).
    private readonly Panel _stageSelectHost = new()
    {
        Name = "BooruGalleryStageSelect", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space8, 0, WorkspaceMetrics.Space8), IsVisible = false
    };
    private readonly Panel _endCard = new()
    {
        Name = "BooruGalleryEndCard", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(WorkspaceMetrics.Space8), IsVisible = false
    };
    private readonly TextBlock _endCardTitle = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _endCardAction = new() { Name = "BooruGalleryEndPage", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _endCardActionLabel = new();
    private readonly IconGlyph _endCardBackIcon = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronLeft);
    private readonly IconGlyph _endCardForwardIcon = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight);
    private int _endCardDirection;
    private bool _stageOverlays;
    // Pointer zones at the stage's edges (56 DIP, above the video transport): a click or tap moves to the neighbouring post of this page. They are not
    // keyboard stops and not in the automation tree (Left/Right and the toolbar reach the same), and they turn no page.
    internal const double EdgeZoneWidth = 56;
    private const double HairlineBorder = 1;
    private readonly Border _previousZone = EdgeZone("BooruGalleryEdgePrevious", HorizontalAlignment.Left, WorkspaceIcons.ChevronLeft);
    private readonly Border _nextZone = EdgeZone("BooruGalleryEdgeNext", HorizontalAlignment.Right, WorkspaceIcons.ChevronRight);
    // The larger version loading: a 2 DIP line at the stage's bottom edge (still under reduced motion); a failure leaves the preview and
    // shows a warning mark with the reason in its tooltip (the full text is the Details panel's "Shown" fact).
    private readonly ProgressBar _sampleProgress = new()
    {
        Name = "BooruGallerySampleProgress", Height = 2, MinHeight = 0, MinWidth = 0, VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Stretch, IsHitTestVisible = false, IsVisible = false, Minimum = 0, Maximum = 1, Value = 1
    };
    private readonly Border _sampleWarning = new()
    {
        Name = "BooruGallerySampleWarning", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(WorkspaceMetrics.Space8), Padding = new Thickness(WorkspaceMetrics.Space4), IsVisible = false,
        Background = Brushes.Transparent
    };
    private BooruSearchView? _resultView;
    private ImmutableArray<BooruResultRowView> _rows = ImmutableArray<BooruResultRowView>.Empty;
    private BooruPostKey? _currentPost;
    private string? _currentId => _currentPost?.PostId;
    private byte[]? _previewBytes;
    private IImage? _previewBitmap;
    private IImage? _sampleBitmap;
    private BooruGalleryPicture _picture;
    private CancellationTokenSource? _originalDecode;
    private (BooruResultTarget Target, BooruGallerySampleLimits Limits)? _originalRequest;
    internal Func<BooruPostKey, BooruGallerySampleLimits, CancellationToken, Task<Bitmap?>>? DecodeSavedOriginal { get; set; }
    internal Task SavedOriginalReady { get; private set; } = Task.CompletedTask;
    private BooruGallerySampleLimits _appliedLimits;
    private bool _requestSample;
    private bool _samplesSuspended;
    private bool _disposed;

    internal BooruGalleryPanel(bool inline = false)
    {
        _toolbar = new BooruGalleryToolbar("BooruGallery", inline: inline) { IsVisible = false };
        Name = PanelName;
        Classes.Add("booru-gallery");
        Focusable = false;
        AutomationProperties.SetControlTypeOverride(this, AutomationControlType.Group);
        Styles.Add(new Style(selector => selector.OfType<Border>().Class("booru-stage-overlay"))
        {
            Setters =
            {
                new Setter(OpacityProperty, 0.92),
                new Setter(BorderThicknessProperty, new Thickness(HairlineBorder))
            }
        });
        Styles.Add(new Style(selector => selector.Is<TopLevel>().Class("high-contrast").Descendant().OfType<Border>().Class("booru-stage-overlay"))
        {
            Setters =
            {
                new Setter(OpacityProperty, 1d),
                new Setter(BorderThicknessProperty, new Thickness(2))
            }
        });
        Styles.Add(new Style(selector => selector.Is<TopLevel>().Class("high-contrast").Descendant().OfType<Border>().Class("booru-stage"))
        {
            Setters =
            {
                new Setter(BorderBrushProperty, new DynamicResourceExtension("Workspace.ControlBorder")),
                new Setter(BorderThicknessProperty, new Thickness(HairlineBorder))
            }
        });

        Border focusRingInner = new() { Classes = { "booru-stage-focus-inner" }, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(focusRingInner, AccessibilityView.Raw);
        Border focusRing = new() { Classes = { "booru-stage-focus" }, IsHitTestVisible = false, Child = focusRingInner };
        AutomationProperties.SetAccessibilityView(focusRing, AccessibilityView.Raw);
        _sample.AllowsMedia = post => AllowsMedia?.Invoke(post) != false && Treatment?.Invoke(post) != BooruPreviewTreatment.Hide;
        _playbackPicture.Children.Add(_image);
        _presentation = new(_playbackPicture, () => CurrentRow is { } row && AllowsMedia?.Invoke(row.Post) != false
            && Treatment?.Invoke(row.Post) != BooruPreviewTreatment.Hide, shortcutContext: CommandCatalog.BooruInlineGallery,
            hint: inline ? BooruPreviewHint.Full : BooruPreviewHint.Pill)
        {
            BlurReason = () => CurrentRow is { } row ? this.BlurReason?.Invoke(row.Post) : null,
            OpenContentRules = () => this.OpenContentRules?.Invoke()
        };
        _stageActionsHost.Children.AddRange([StageOverlaySurface(), _stageActions]);
        AutomationProperties.SetAutomationId(_stageActionsHost, _stageActionsHost.Name);
        AutomationProperties.SetAutomationId(_stageSelectHost, _stageSelectHost.Name);
        // Focus order on the stage: the stage itself, the selection, the download, the post menu.
        Panel stageContent = new() { Children = { _presentation, _placeholder } };
        if (inline)
        {
            // Siblings above the presentation: moving the pointer into a zone leaves the picture, so a revealed preview blurs again.
            _previousZone.PointerPressed += (_, e) => MoveByZone(e, -1, _previousZone);
            _nextZone.PointerPressed += (_, e) => MoveByZone(e, 1, _nextZone);
            ApplyOverlaySurface(_sampleWarning);
            _sampleWarning.Child = new TextBlock { Text = "!", Classes = { "workspace-warning" },
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 16, TextAlignment = TextAlignment.Center };
            AutomationProperties.SetAutomationId(_sampleWarning, _sampleWarning.Name);
            AutomationProperties.SetAutomationId(_sampleProgress, _sampleProgress.Name);
            AutomationProperties.SetAccessibilityView(_sampleProgress, AccessibilityView.Raw);
            stageContent.Children.AddRange([_previousZone, _nextZone, _sampleProgress, _sampleWarning]);
        }
        if (inline)
        {
            _toolbar.Select.Margin = new Thickness(WorkspaceMetrics.Space8, 0);
            _stageSelectHost.Children.AddRange([StageOverlaySurface(), _toolbar.Select]);
            _stageKind.Margin = new Thickness(WorkspaceMetrics.Space4);
            _presentation.PictureExposureChanged += UpdateStageKindVisibility;
            stageContent.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, Children = { _stageSelectHost, _stageKind }
            });
            _endCard.Children.AddRange([StageOverlaySurface(), new StackPanel
            {
                Margin = new Thickness(WorkspaceMetrics.Space8), Spacing = WorkspaceMetrics.Space4,
                Children = { _endCardTitle, _endCardAction }
            }]);
            AutomationProperties.SetAutomationId(_endCard, _endCard.Name);
            AutomationProperties.SetAutomationId(_endCardAction, _endCardAction.Name);
            _endCardAction.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.IconTextGapCompact,
                Children = { _endCardBackIcon, _endCardActionLabel, _endCardForwardIcon }
            };
            _endCardAction.Click += (_, _) => ConfirmPageBoundary();
            stageContent.Children.Add(_endCard);
        }
        stageContent.Children.AddRange([_stageActionsHost, focusRing]);
        _stage.Child = stageContent;
        _stage[!BackgroundProperty] = new DynamicResourceExtension(StageBackground);
        _stage[!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Card");
        AddHandler(KeyDownEvent, (_, e) => RouteKey(e), RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => _presentation.RevealKeyUp(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        _stage.LostFocus += (_, _) => _presentation.EndKeyboardReveal();
        _stage.Classes.Add("booru-stage");
        AutomationProperties.SetControlTypeOverride(_stage, AutomationControlType.Image);
        AutomationProperties.SetAutomationId(_image, ImageName);
        AutomationProperties.SetAccessibilityView(_image, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(_placeholder, AccessibilityView.Raw);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        _toolbar.Move = Move;
        if (inline) _toolbar.ShowBoundary = ShowPageBoundary;
        _toolbar.MoveToBoundary = last => MoveTo(last ? _rows.Length - 1 : 0);
        _toolbar.ToggleSelection = ToggleSelection;
        _toolbar.Load = () => { if (_currentId is { } id) DownloadRequested?.Invoke(id); };
        _toolbar.OpenPost = () => { if (_currentPost is not null) OpenPostRequested?.Invoke(); };
        _toolbar.OpenWindow = () => { if (_currentId is { } id) OpenWindowRequested?.Invoke(id); };
        _toolbar.Close = () => LeaveRequested?.Invoke();
        if (!inline) _toolbarFocus = PointerFocusReclaim.Attach(_toolbar, () => FocusStage(NavigationMethod.Pointer));

        Grid middle = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        _left.Margin = new Thickness(0, 0, WorkspaceTokens.Space(8), 0);
        middle.Children.Add(_left);
        Grid.SetColumn(_stage, 1);
        middle.Children.Add(_stage);
        Grid.SetColumn(_right, 2);
        middle.Children.Add(_right);
        Grid.SetColumn(_status, 1);
        middle.Children.Add(_status);
        _right.VerticalContentAlignment = VerticalAlignment.Stretch;

        StackPanel frame = new() { Spacing = WorkspaceTokens.Space(8) };
        if (!inline) frame.Children.Add(_toolbar);
        // The source tags and the credit moved into the Details panel beside the results (one panel for list, grid and gallery).
        frame.Children.AddRange([middle, _bottom]);
        Child = frame;
        AttachedToVisualTree += (_, _) => ObserveVisibility();
        DetachedFromVisualTree += (_, _) => StopObservingVisibility();
    }

    /// <summary>The post on the stage (null before the first <see cref="Show"/>).</summary>
    internal BooruPostKey? CurrentPost => _currentPost;
    internal string? CurrentPostId => _currentId;
    internal BooruGalleryPicture Picture => _playback?.IsPresenting == true ? BooruGalleryPicture.Playback : _picture;
    internal IImage? ArchiveThumbnail => _presentation.Treatment == BooruPreviewTreatment.Show
        ? _sampleBitmap ?? _previewBitmap : null;
    internal BooruPreviewState? PreviewDisplayState { get; private set; }
    internal bool HasDecodedPictureForTests => _previewBitmap != null || _sampleBitmap != null || _image.Source != null;
    internal BooruGallerySampleState SampleState => _sample.State;
    internal Control Stage => _stage;
    /// <summary>The full status sentence of the post on the stage (the stage's help text).</summary>
    internal string StatusText => AutomationProperties.GetHelpText(_stage) ?? string.Empty;
    /// <summary>The last sentence the screen reader was given for the stage.</summary>
    internal string AnnouncementText => _status.Text ?? string.Empty;
    internal Button DownloadButton => _toolbar.Download;
    internal Func<int, BooruGalleryPageBoundary?>? PageBoundary { get; set; }
    internal Action<int>? PageBoundaryConfirmed { get; set; }
    internal CheckBox SelectBox => _toolbar.Select;
    internal int CurrentIndex => IndexOf(_currentId);
    internal int VisiblePostCount => _rows.Length;
    internal void ToggleFullscreen() => _toolbar.ToggleFullscreen();

    /// <summary>The overlay row at the top right of the stage; the page puts the download and the post menu here.</summary>
    internal StackPanel StageActions => _stageActions;

    /// <summary>True while the Details panel is not shown beside the results: the post's actions then sit on the stage.</summary>
    internal bool ShowStageOverlays
    {
        get => _stageOverlays;
        set
        {
            if (_stageOverlays == value) return;
            _stageOverlays = value;
            UpdateStageOverlays();
        }
    }

    private void UpdateStageOverlays()
    {
        bool shown = _stageOverlays && _currentPost is not null;
        bool returnFocus = !shown && (_stageActionsHost.IsKeyboardFocusWithin || _stageSelectHost.IsKeyboardFocusWithin);
        _stageActionsHost.IsVisible = shown;
        _stageSelectHost.IsVisible = shown;
        if (returnFocus) FocusStage(WorkspaceFocusInput.Current);
    }

    private static Border EdgeZone(string name, HorizontalAlignment side, string chevron)
    {
        IconGlyph icon = new()
        {
            Role = chevron, SlotSize = WorkspaceMetrics.ChevronNormal,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            [!IconGlyph.ForegroundProperty] = new DynamicResourceExtension("Workspace.OnMediaOverlayScrim")
        };
        Border badge = new()
        {
            Classes = { "booru-edge-badge" }, IsVisible = false, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(WorkspaceMetrics.Space8), BorderThickness = new Thickness(1),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.MediaOverlayScrim"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.MediaOverlayBorder"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control"),
            [!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.OnMediaOverlayScrim"),
            Child = icon
        };
        Border zone = new()
        {
            Name = name, Width = EdgeZoneWidth, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent, Focusable = false, IsTabStop = false, Child = badge
        };
        AutomationProperties.SetAccessibilityView(zone, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        // The chevron shows only while the pointer is in the zone (the cursor is made then: it needs the platform's cursor factory).
        zone.PointerEntered += (_, _) =>
        {
            badge.IsVisible = true;
            if (zone.Cursor is null) zone.Cursor = new Cursor(StandardCursorType.Hand);
        };
        zone.PointerExited += (_, _) => badge.IsVisible = false;
        return zone;
    }

    private void MoveByZone(PointerPressedEventArgs e, int delta, Border zone)
    {
        PointerPointProperties point = e.GetCurrentPoint(zone).Properties;
        if (e.Pointer.Type == PointerType.Mouse && !point.IsLeftButtonPressed) return;
        e.Handled = true;
        if (!ShowPageBoundary(delta)) Move(delta);
    }

    internal Control PreviousEdgeZone => _previousZone;
    internal Control NextEdgeZone => _nextZone;
    internal Control SampleProgress => _sampleProgress;
    internal Control SampleWarning => _sampleWarning;
    internal BooruPreviewPresentation Presentation => _presentation;

    internal void ConfigurePlayback(BooruSearchModel search, Func<BooruPlaybackOptions> options,
        Func<VideoDecodingSession?> decoding, Func<BooruResultTarget, bool> current)
    {
        _playback = new(_stage, _playbackPicture, null, search, options, decoding, playing =>
        {
            TrackStageVideoTransport();
            UpdatePlaybackPicture(playing);
            if (CurrentRow is { } row) DescribeStage(row);
            StageChanged?.Invoke();
        }, current: current, fullscreen: _toolbar.ToggleFullscreen, preview: _image);
        _playbackPicture.Children.Add(_playback.Slot.PlayButton!);
        _presentation.PictureExposureChanged += RefreshPlayback;
    }

    internal BooruInlinePlayback? PlaybackForTests => _playback;

    internal System.Threading.Tasks.Task PlaybackCleanup => _playback?.Slot.Cleanup ?? System.Threading.Tasks.Task.CompletedTask;

    internal void RefreshPlayback()
    {
        if (_playback is null) return;
        _playback.Slot.Present(_disposed || _samplesSuspended || _currentId is null ? null : TargetFor(_currentId),
            _presentation.IsPictureExposed);
    }

    private void UpdatePlaybackPicture(bool presenting)
    {
        _image.IsVisible = !presenting;
        _placeholder.IsVisible = !presenting && _picture == BooruGalleryPicture.None
            && _presentation.Treatment != BooruPreviewTreatment.Hide;
    }

    private void TrackStageVideoTransport()
    {
        if (_stageVideoTransport is { } previous) previous.SizeChanged -= OnStageVideoTransportSizeChanged;
        _stageVideoTransport = _playback?.ActiveVideoTransport;
        if (_stageVideoTransport is { } current) current.SizeChanged += OnStageVideoTransportSizeChanged;
        SetStageTransportInset(_stageVideoTransport?.Bounds.Height ?? 0);
    }

    private void OnStageVideoTransportSizeChanged(object? sender, SizeChangedEventArgs e) =>
        SetStageTransportInset(e.NewSize.Height);

    private void SetStageTransportInset(double height)
    {
        _previousZone.Margin = _nextZone.Margin = new Thickness(0, 0, 0, height);
        double space = WorkspaceMetrics.Space8;
        _sampleWarning.Margin = new Thickness(space, space, space, space + height);
    }

    /// <summary>An opaque E4 surface with a crisp border and the control radius, for small overlays over arbitrary artwork.</summary>
    internal static void ApplyOverlaySurface(Border border)
    {
        border[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E4");
        border[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.ControlBorder");
        border.BorderThickness = new Thickness(1);
        border[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
    }

    /// <summary>Bordered E4 behind stage overlays (92 % normally, 100 % with 2-DIP outline in High Contrast).</summary>
    internal static Border StageOverlaySurface() => new()
    {
        Classes = { "booru-stage-overlay" }, IsHitTestVisible = false,
        [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E4"),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.ControlBorder"),
        [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control"),
        [!Border.BoxShadowProperty] = new DynamicResourceExtension("Workspace.Shadow.Overlay")
    };

    internal double StageChromeHeight => Chrome(_bottom);

    private static double Chrome(Control control) =>
        control.IsVisible ? control.Bounds.Height + WorkspaceTokens.Space(8) : 0;

    internal BooruResultTarget? TargetFor(string postId) =>
        _resultView is { } view && _rows.FirstOrDefault(row => row.Post.PostId == postId) is { } row
            ? BooruResultTarget.From(view, row) : null;

    /// <summary>How long a post must stay open before its sample is requested, so flipping through posts sends nothing (a pause, not a limit of the user's data; tests shorten it).</summary>
    internal TimeSpan SampleDelay { get; set; } = BooruGallerySampleLoader.DefaultDelay;

    /// <summary>Decodes still-image bytes to at most the given width (null: not decodable); the seam lets tests run without a rendering platform.</summary>
    internal Func<byte[], int, IImage?>? Decoder { get; set; }

    /// <summary>The stage height fitted to the results viewport, with a minimum on a short window.</summary>
    internal double StageHeight
    {
        get => _stage.Height;
        set => _stage.Height = Math.Max(_stage.MinHeight, value);
    }

    internal Func<BooruGallerySampleLimits>? SampleSettings { get; set; }
    /// <summary>The sample source; null when there is none (the preview then stays).</summary>
    internal Func<IBooruSamplePort?>? Samples { get; set; }
    internal Func<string, bool>? IsSelected { get; set; }
    internal Action<string>? SelectionToggled { get; set; }
    internal Action<string>? DownloadRequested { get; set; }
    /// <summary>Why the post on the stage is blurred (its rating in the warning tone, or preview privacy); named on the stage's chip.</summary>
    internal Func<BooruPostView, (string Text, bool Warning)?>? BlurReason { get; set; }
    /// <summary>The shield's command, offered on a hidden preview.</summary>
    internal Action? OpenContentRules { get; set; }
    internal Action? OpenPostRequested { get; set; }
    internal Action<string>? OpenWindowRequested { get; set; }
    /// <summary>The person moved to another post (the cursor follows).</summary>
    internal Action<string>? Moved { get; set; }
    /// <summary>The person asked to leave the gallery (Escape).</summary>
    internal Action? LeaveRequested { get; set; }
    /// <summary>The picture or the larger version of the post on the stage changed (the Details panel shows it under "Shown").</summary>
    internal Action? StageChanged { get; set; }
    internal Action<BooruResultRevision, BooruPostKey, byte[]>? PreviewDecodeFailed { get; set; }
    internal BooruGallerySampleLimits SampleLimits => _sample.Limits;

    /// <summary>Asks for the larger version of the post on the stage again after it failed or timed out.</summary>
    internal void RetrySample()
    {
        if (_disposed || CurrentRow is not { } row
            || _sample.State is not (BooruGallerySampleState.Failed or BooruGallerySampleState.TimedOut)) return;
        _sample.Reset(Samples?.Invoke() != null && row.Post.SampleUrl is not null);
        _requestSample = true;
        StartSampleIfVisible(row);
        StartOriginalIfVisible(row);
        Render(row);
    }

    /// <summary>Puts <paramref name="content"/> (null: nothing) into a dock around the stage. An empty dock takes no room.</summary>
    internal void SetDock(BooruGalleryDock dock, Control? content)
    {
        ContentControl host = dock switch { BooruGalleryDock.Left => _left, BooruGalleryDock.Right => _right, _ => _bottom };
        host.Content = content;
        host.IsVisible = content is not null;
    }

    internal void FocusStage(NavigationMethod method)
    {
        if (!_disposed && _currentId is not null && _stage.IsEffectivelyVisible) _stage.Focus(method);
    }

    private void RouteKey(KeyEventArgs e)
    {
        if (_currentId is null || e.Handled) return;
        if (_endCard.IsVisible && e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DismissPageBoundary(returnFocus: true);
                return;
            }
            if (e.Key == Key.Enter && _endCardAction.IsVisible && !_endCardAction.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                ConfirmPageBoundary();
                return;
            }
        }
        // The confirmation button handles Enter/Space through the native Button route.
        if (_endCardAction.IsKeyboardFocusWithin && e.Key is Key.Enter or Key.Space) return;
        if (_stage.IsKeyboardFocusWithin && _playback?.TryToggle(e) == true) return;
        if (_stage.IsKeyboardFocusWithin && _playback?.TryRouteSpeed(e) == true) return;
        _toolbar.RouteKey(e, _stage, _presentation);
    }

    private bool ShowPageBoundary(int delta)
    {
        if (!IsPageBoundary(delta) || PageBoundary?.Invoke(delta) is not { } boundary) return false;
        if (_endCard.IsVisible && _endCardDirection == delta) return true;
        _endCardDirection = delta;
        PresentPageBoundary(boundary);
        _endCard.IsVisible = true;
        if (_endCardAction.IsVisible) _endCardAction.Focus(NavigationMethod.Directional);
        return true;
    }

    private bool IsPageBoundary(int delta)
    {
        int index = CurrentIndex;
        return index >= 0 && index == (delta < 0 ? 0 : _rows.Length - 1);
    }

    private void PresentPageBoundary(BooruGalleryPageBoundary boundary)
    {
        _endCardTitle.Text = boundary.Title;
        _endCardActionLabel.Text = boundary.Action;
        _endCardBackIcon.IsVisible = _endCardDirection < 0;
        _endCardForwardIcon.IsVisible = _endCardDirection > 0;
        AutomationProperties.SetName(_endCard, boundary.Title);
        _endCardAction.IsVisible = boundary.Action is not null;
        AutomationProperties.SetName(_endCardAction, boundary.Action is null ? null : boundary.Title + " · " + boundary.Action);
    }

    private void ConfirmPageBoundary()
    {
        if (!_endCard.IsVisible || !IsPageBoundary(_endCardDirection)
            || PageBoundary?.Invoke(_endCardDirection)?.Action is null) return;
        int direction = _endCardDirection;
        DismissPageBoundary(returnFocus: true);
        PageBoundaryConfirmed?.Invoke(direction);
    }

    private void DismissPageBoundary(bool returnFocus)
    {
        if (!_endCard.IsVisible) return;
        if (returnFocus || _endCard.IsKeyboardFocusWithin) FocusStage(NavigationMethod.Directional);
        _endCard.IsVisible = false;
    }

    /// <summary>
    /// Shows <paramref name="postId"/> of <paramref name="view"/>'s page. Another post than before: the sample load of the old one is cancelled,
    /// its pictures are released and the preview is shown at once. A change to the display limits replaces both pictures for the current post.
    /// </summary>
    internal void Show(BooruSearchView view, string? postId, bool requestSample = false)
    {
        if (_disposed) return;
        bool revisionChanged = _resultView?.ResultRevision != view.ResultRevision;
        if (revisionChanged || _resultView?.Page != view.Page)
            DismissPageBoundary(returnFocus: false);
        _resultView = view;
        _rows = view.Rows;
        BooruResultRowView? row = _rows.FirstOrDefault(candidate => candidate.Post.PostId == postId);
        if (row is null)
        {
            ResetPost(null);
            return;
        }
        BooruGallerySampleLimits limits = PreviewLimits();
        bool postChanged = _currentPost != row.Post.Identity;
        bool limitsChanged = _appliedLimits.DisplayLimits != limits.DisplayLimits;
        bool wasHidden = _presentation.Treatment == BooruPreviewTreatment.Hide;
        if (postChanged) ResetPost(row.Post.Identity);
        else if (revisionChanged) _playback?.Slot.Present(null, false);
        _appliedLimits = limits;
        ApplyPreviewTreatment(row, resetReveal: postChanged || limitsChanged || revisionChanged);
        if (postChanged || limitsChanged || revisionChanged || row.Load != BooruRowLoad.AlreadyLoaded)
        {
            ResetOriginalRequest();
            if (_picture == BooruGalleryPicture.Original && !limitsChanged && !revisionChanged)
            {
                ReleaseHiddenPictures();
                ShowPreview(row);
            }
        }
        if (postChanged || limitsChanged) _sample.Reset(Samples?.Invoke() != null && row.Post.SampleUrl is not null);
        if (_presentation.Treatment == BooruPreviewTreatment.Hide)
            ReleaseHiddenPictures();
        else if (postChanged || limitsChanged || revisionChanged)
        {
            _image.Source = null;
            ReleaseShown(_sampleBitmap);
            _sampleBitmap = null;
            _picture = BooruGalleryPicture.None;
            ShowPreview(row);
        }
        else if (_picture is not (BooruGalleryPicture.Sample or BooruGalleryPicture.Original)
            && (!ReferenceEquals(_previewBytes, row.PreviewBytes) || wasHidden && _picture == BooruGalleryPicture.None))
            ShowPreview(row);
        _requestSample |= requestSample || !view.Restored;
        StartSampleIfVisible(row);
        StartOriginalIfVisible(row);
        Render(row);
    }

    /// <summary>Another view is shown: cancels a sample that is still loading and releases the pictures.</summary>
    internal void Release()
    {
        if (_disposed) return;
        _resultView = null;
        _rows = ImmutableArray<BooruResultRowView>.Empty;
        ResetPost(null);
    }

    /// <summary>
    /// Releases decoded preview and sample bitmaps while the Booru page or main window is hidden,
    /// keeping the current post and row list intact so returning re-decodes locally without network I/O.
    /// </summary>
    internal void ReleaseHiddenPictures()
    {
        if (_disposed) return;
        ResetOriginalRequest();
        _presentation.SetTreatment(_presentation.Treatment, resetReveal: true);
        _playback?.Slot.Present(null, false);
        BooruPreviewWork.Cancel(ref _previewDecode);
        if (_sample.State == BooruGallerySampleState.Shown || _picture == BooruGalleryPicture.Original)
            _sample.Reset(Samples?.Invoke() != null && CurrentRow?.Post.SampleUrl is not null);
        else _sample.Pause();
        _previewBytes = null;
        PreviewDisplayState = null;
        _picture = BooruGalleryPicture.None;
        _image.Source = null;
        ReleaseShown(_previewBitmap);
        _previewBitmap = null;
        ReleaseShown(_sampleBitmap);
        _sampleBitmap = null;
    }

    /// <summary>Restores the current post's preview (and resumes its sample if visible) after being hidden.</summary>
    internal void RestoreHiddenPictures()
    {
        if (_disposed || CurrentRow is not { } row) return;
        ApplyPreviewTreatment(row);
        if (_presentation.Treatment == BooruPreviewTreatment.Hide) return;
        if (_picture == BooruGalleryPicture.None && _previewBytes == null) ShowPreview(row);
        StartSampleIfVisible(row);
        StartOriginalIfVisible(row);
        Render(row);
    }

    private void ResetPost(BooruPostKey? post)
    {
        ResetOriginalRequest();
        _playback?.Slot.Present(null, false);
        DismissPageBoundary(returnFocus: false);
        BooruPreviewWork.Cancel(ref _previewDecode);
        _sample.Reset(offered: false);
        _requestSample = false;
        _currentPost = post;
        _toolbar.IsVisible = post is not null;
        if (post is null)
        {
            _announced = null;
            _status.Text = null;
        }
        UpdateStageOverlays();
        _previewBytes = null;
        PreviewDisplayState = null;
        _picture = BooruGalleryPicture.None;
        _image.Source = null;
        ((TextBlock)_stageKind.Child!).Text = null;
        _stageKind.IsVisible = false;
        _presentation.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        ReleaseShown(_previewBitmap);
        _previewBitmap = null;
        ReleaseShown(_sampleBitmap);
        _sampleBitmap = null;
    }

    private static void Release(IImage? image) => (image as IDisposable)?.Dispose();

    private static void ReleaseShown(IImage? image)
    {
        if (image is Bitmap bitmap) PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.BooruGallery, primary: true);
        Release(image);
    }

    private CancellationTokenSource? _previewDecode;

    private BooruGallerySampleLimits PreviewLimits() => SampleSettings?.Invoke() ?? BooruGallerySampleLimits.FromSettings();

    private void ShowPreview(BooruResultRowView row)
    {
        BooruPreviewWork.Cancel(ref _previewDecode);
        _previewBytes = _presentation.Treatment == BooruPreviewTreatment.Hide ? null : row.PreviewBytes;
        PreviewDisplayState = null;
        SetPreview(null);
        BooruGallerySampleLimits limits = _appliedLimits;
        if (_resultView is not { } view || AllowsMedia?.Invoke(row.Post) == false || row.Preview != BooruPreviewState.Ready) return;
        if (_previewBytes is not { Length: > 0 } bytes)
        {
            PreviewDisplayState = BooruPreviewState.None;
            return;
        }
        if (bytes.Length > limits.Bytes)
        {
            PreviewDisplayState = BooruPreviewState.ByteLimit;
            return;
        }
        int width = Math.Min(512, limits.MaximumWidth);
        if (Decoder is { } fixture)
        {
            SetPreview(fixture(bytes, width));
            return;
        }

        _previewDecode = new CancellationTokenSource();
        BooruResultRevision revision = view.ResultRevision;
        OpenActions.Start(() => BooruPreviewWork.RunAsync(Dispatcher,
            () => DecodeBitmap(bytes, width, limits.MaximumPixels), decoded =>
            {
                if (_disposed || _currentPost != row.Post.Identity || !ReferenceEquals(_previewBytes, bytes)
                    || _picture is BooruGalleryPicture.Sample or BooruGalleryPicture.Original) return false;
                ApplyPreviewTreatment(row);
                if (_presentation.Treatment == BooruPreviewTreatment.Hide) return false;
                SetPreview(decoded.Bitmap);
                PreviewDisplayState = decoded.State switch
                {
                    BooruGallerySampleState.PixelLimit => BooruPreviewState.PixelLimit,
                    BooruGallerySampleState.Failed => BooruPreviewState.Unavailable,
                    _ => null
                };
                if (decoded.State == BooruGallerySampleState.Failed)
                    PreviewDecodeFailed?.Invoke(revision, row.Post.Identity, bytes);
                if (_rows.FirstOrDefault(current => current.Post.Identity == row.Post.Identity) is { } current) Render(current);
                return true;
            }, decoded => Release(decoded.Bitmap), _previewDecode.Token), "booru.gallery.preview");
    }

    private void SetPreview(IImage? bitmap)
    {
        if (bitmap is Bitmap shown) PreviewPixelBudget.Shared.TryShow(shown, PreviewOwner.BooruGallery, primary: true, direct: true);
        _image.Source = _sampleBitmap ?? bitmap;
        ReleaseShown(_previewBitmap);
        _previewBitmap = bitmap;
        if (_sampleBitmap is null) _picture = bitmap is null ? BooruGalleryPicture.None : BooruGalleryPicture.Preview;
    }

    internal void SuspendSamples(bool suspended)
    {
        _samplesSuspended = suspended;
        if (suspended) _sample.Pause();
        else ResumeWhenVisible();
        RefreshPlayback();
    }

    internal void RefreshPreviewTreatment()
    {
        if (_disposed || CurrentRow is not { } row) return;
        bool wasHidden = _presentation.Treatment == BooruPreviewTreatment.Hide;
        ApplyPreviewTreatment(row, resetReveal: true);
        if (_presentation.Treatment == BooruPreviewTreatment.Hide) ReleaseHiddenPictures();
        else
        {
            if (wasHidden && _picture == BooruGalleryPicture.None) ShowPreview(row);
            StartSampleIfVisible(row);
            StartOriginalIfVisible(row);
        }
        Render(row);
    }

    private void ApplyPreviewTreatment(BooruResultRowView row, bool resetReveal = false)
    {
        if (_resultView is not { } view) return;
        _presentation.SetResultTreatment(view.ResultRevision, row.Post.Identity,
            AllowsMedia?.Invoke(row.Post) == false ? BooruPreviewTreatment.Hide
                : Treatment?.Invoke(row.Post) ?? BooruPreviewTreatment.Show, resetReveal);
    }

    private void UpdateStageKindVisibility() => _stageKind.IsVisible = _presentation.IsPictureExposed
        && !string.IsNullOrEmpty(((TextBlock)_stageKind.Child!).Text);

    private void StartSampleIfVisible(BooruResultRowView row)
    {
        if (!_requestSample || !CanShowSample || _picture == BooruGalleryPicture.Original || AllowsMedia?.Invoke(row.Post) == false
            || Treatment?.Invoke(row.Post) == BooruPreviewTreatment.Hide || _playback?.IsPresenting == true) return;
        BooruPostKey identity = row.Post.Identity;
        _sample.Start(Samples?.Invoke(), row.Post, SampleSettings, SampleDelay, Decode, bitmap => ApplySample(identity, bitmap),
            () =>
            {
                if (!_disposed && CanShowSample && _currentPost == identity
                    && _rows.FirstOrDefault(candidate => candidate.Post.Identity == identity) is { } current) Render(current);
            });
    }

    private void ResetOriginalRequest()
    {
        _originalRequest = null;
        BooruPreviewWork.Cancel(ref _originalDecode);
    }

    private void StartOriginalIfVisible(BooruResultRowView row)
    {
        if (DecodeSavedOriginal is not { } decode || !CanShowSample || _resultView is not { } view
            || row.Load != BooruRowLoad.AlreadyLoaded || _picture == BooruGalleryPicture.Original
            || row.Post.Original is not { } original
            || SavedMediaTypes.Classify("original." + (original.Extension ?? Path.GetExtension(original.Url?.AbsolutePath))?.TrimStart('.')) != SavedMediaKind.Image
            || _presentation.Treatment == BooruPreviewTreatment.Hide) return;
        var target = BooruResultTarget.From(view, row);
        var request = (Target: target, Limits: _appliedLimits);
        if (_originalRequest == request) return;
        ResetOriginalRequest();
        _originalRequest = request;
        _originalDecode = new CancellationTokenSource();
        CancellationToken token = _originalDecode.Token;
        SavedOriginalReady = OpenActions.StartObserved(async () =>
        {
            Bitmap? bitmap = null;
            try
            {
                bitmap = await decode(row.Post.Identity, request.Limits, token);
                if (bitmap == null || token.IsCancellationRequested || _originalRequest != request
                    || CurrentRow is not { Load: BooruRowLoad.AlreadyLoaded } current) return;
                if (!ApplySample(row.Post.Identity, bitmap, BooruGalleryPicture.Original)) return;
                bitmap = null;
                _sample.Reset(offered: false);
                Render(current);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally { bitmap?.Dispose(); }
        }, "booru.gallery.saved-original");
    }

    private (IImage? Bitmap, BooruGallerySampleState State) Decode(byte[] bytes, int width, int maximumPixels)
    {
        if (Decoder is not { } decoder) return DecodeBitmap(bytes, width, maximumPixels);
        IImage? bitmap = decoder(bytes, width);
        return (bitmap, bitmap is null ? BooruGallerySampleState.Failed : BooruGallerySampleState.Shown);
    }

    private bool ApplySample(BooruPostKey identity, IImage bitmap, BooruGalleryPicture picture = BooruGalleryPicture.Sample)
    {
        if (_disposed || !CanShowSample || _currentPost != identity || _picture == BooruGalleryPicture.Original
            || CurrentRow is not { } row) return false;
        ApplyPreviewTreatment(row);
        if (_presentation.Treatment == BooruPreviewTreatment.Hide) return false;
        BooruPreviewWork.Cancel(ref _previewDecode);
        if (bitmap is Bitmap shown) PreviewPixelBudget.Shared.TryShow(shown, PreviewOwner.BooruGallery, primary: true, direct: true);
        _image.Source = bitmap;
        ReleaseShown(_sampleBitmap);
        _sampleBitmap = bitmap;
        _picture = picture;
        ReleaseShown(_previewBitmap);
        _previewBitmap = null;
        return true;
    }

    private void Render(BooruResultRowView row)
    {
        string id = row.Post.PostId;
        ItemStepper? items = _toolbar.Items;
        Button? focusedNavigation = items?.Previous.IsFocused == true ? items.Previous : items?.Next.IsFocused == true ? items.Next : null;
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(focusedNavigation);
        _toolbar.Present(row, IndexOf(id), _rows.Length, IsSelected?.Invoke(id) == true);

        RefreshPlayback();
        UpdatePlaybackPicture(_playback?.IsPresenting == true);
        _placeholder.Text = BooruText.PreviewPlaceholder(PreviewDisplayState ?? row.Preview);
        ((TextBlock)_stageKind.Child!).Text = BooruText.PreviewKind(row.Post);
        UpdateStageKindVisibility();
        AutomationProperties.SetName(_stage, Texts.T("booru.ui.post.title", id));
        BooruGallerySampleLimits limits = _sample.Limits;
        DescribeStage(row);
        Announce(row, IndexOf(id), _rows.Length, IsSelected?.Invoke(id) == true, limits);
        PresentStageHints(row, IndexOf(id), limits);
        AutomationProperties.SetName(this, Texts.T("booru.gallery.listName"));
        // A button that became disabled (the first or last post) must not take the keyboard focus with it.
        if (focusedNavigation is { IsEnabled: false }) FocusStage(method);
        StageChanged?.Invoke();
    }

    private void DescribeStage(BooruResultRowView row)
    {
        BooruGallerySampleLimits limits = _sample.Limits;
        string line = BooruGalleryStatus.Line(row, Picture, _sample.State,
            limits.Bytes / (1024 * 1024), limits.MaximumPixels, limits.TimeoutSeconds, PreviewDisplayState);
        AutomationProperties.SetHelpText(_stage, line);
    }

    /// <summary>The edge zones at the page's ends, the loading line and the failure mark of the larger version.</summary>
    private void PresentStageHints(BooruResultRowView row, int index, BooruGallerySampleLimits limits)
    {
        _previousZone.IsVisible = index > 0 || index == 0 && PageBoundary?.Invoke(-1) is not null;
        _nextZone.IsVisible = index >= 0 && (index < _rows.Length - 1 || PageBoundary?.Invoke(1) is not null);
        if (_endCard.IsVisible)
        {
            if (!IsPageBoundary(_endCardDirection) || PageBoundary?.Invoke(_endCardDirection) is not { } boundary)
                DismissPageBoundary(returnFocus: false);
            else
            {
                if (boundary.Action is null && _endCardAction.IsFocused) FocusStage(NavigationMethod.Directional);
                PresentPageBoundary(boundary);
            }
        }
        bool loading = _sample.State == BooruGallerySampleState.Loading;
        _sampleProgress.IsVisible = loading;
        _sampleProgress.IsIndeterminate = loading && MeowChan.Desktop.Motion.MotionPolicy.IsFull;
        bool failed = _sample.State is BooruGallerySampleState.Failed or BooruGallerySampleState.PixelLimit or BooruGallerySampleState.TimedOut;
        _sampleWarning.IsVisible = failed;
        string? reason = failed ? BooruGalleryStatus.Shown(row, _picture, _sample.State, limits, PreviewDisplayState).Text : null;
        ToolTip.SetTip(_sampleWarning, reason);
        AutomationProperties.SetName(_sampleWarning, reason);
    }

    /// <summary>One polite sentence per post, selection or failure change; a new preview or sample alone says nothing.</summary>
    private void Announce(BooruResultRowView row, int index, int count, bool selected, BooruGallerySampleLimits limits)
    {
        BooruGallerySampleState sample = _sample.State is BooruGallerySampleState.Failed or BooruGallerySampleState.PixelLimit
            or BooruGallerySampleState.TimedOut ? _sample.State : BooruGallerySampleState.Shown;
        var key = (row.Post.PostId, index, count, selected, sample, Texts.Language);
        if (_announced == key) return;
        _announced = key;
        List<string> facts = [BooruText.Rating(row.Post.Rating)];
        if (selected) facts.Add(Texts.T("media.tile.selected"));
        if (sample != BooruGallerySampleState.Shown)
            facts.Add(BooruGalleryStatus.Shown(row, _picture, _sample.State, limits, PreviewDisplayState).Text);
        _status.Text = Texts.T("booru.gallery.announce", row.Post.PostId, index + 1, count, string.Join(", ", facts));
    }

    internal void Move(int delta)
    {
        if (_currentId is null) return;
        int index = IndexOf(_currentId);
        int target = Math.Clamp(index + delta, 0, _rows.Length - 1);
        if (index < 0 || target == index) return;
        Moved?.Invoke(_rows[target].Post.PostId);
    }

    private int IndexOf(string? postId)
    {
        for (int index = 0; index < _rows.Length; index++)
            if (_rows[index].Post.PostId == postId) return index;
        return -1;
    }

    private void MoveTo(int target)
    {
        if (_rows.IsEmpty) return;
        string id = _rows[Math.Clamp(target, 0, _rows.Length - 1)].Post.PostId;
        if (id != _currentId) Moved?.Invoke(id);
    }

    private void ToggleSelection()
    {
        if (_currentId is { } id) SelectionToggled?.Invoke(id);
    }

    internal static (Bitmap? Bitmap, BooruGallerySampleState State) DecodeBitmap(byte[] bytes, int maximumWidth, int maximumPixels)
    {
        try
        {
            using MemoryStream stream = new(bytes, writable: false);
            using SKManagedStream managed = new(stream, disposeManagedStream: false);
            using SKCodec? codec = SKCodec.Create(managed);
            if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0) return (null, BooruGallerySampleState.Failed);
            if ((long)codec.Info.Width * codec.Info.Height > maximumPixels) return (null, BooruGallerySampleState.PixelLimit);
            stream.Position = 0;
            Bitmap? bitmap = ImageOrientation.DecodeToWidth(stream, Math.Min(ImageOrientation.DisplaySize(codec).Width, maximumWidth));
            return (bitmap, bitmap is null ? BooruGallerySampleState.Failed : BooruGallerySampleState.Shown);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException) { return (null, BooruGallerySampleState.Failed); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ResetOriginalRequest();
        _presentation.PictureExposureChanged -= RefreshPlayback;
        _playback?.Dispose();
        BooruPreviewWork.Cancel(ref _previewDecode);
        _toolbarFocus?.Dispose();
        _sample.Pause();
        // May run on any thread (the page is disposed by its host): only what is not a control is touched here.
        ReleaseShown(_previewBitmap);
        ReleaseShown(_sampleBitmap);
        _previewBitmap = _sampleBitmap = null;
    }
}
