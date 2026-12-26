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
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Effects;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using SkiaSharp;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruMediaSidebar : Grid, IDisposable
{
    // This button sits above the picture. The transparent root retains the hit area,
    // while the keyboard focus adorner comes from the same style as other buttons.
    private static readonly FuncControlTemplate<Button> PreviewClickTemplate =
        new((_, _) => new Border { Background = Brushes.Transparent });
    private const double Inset = WorkspaceMetrics.Space8;
    private const int PreviewEdge = 512;
    private const double RatingDotSize = 8;
    private CancellationTokenSource? _previewDecode;
    private CancellationTokenSource? _originalDecode;
    private (BooruResultTarget Target, BooruGallerySampleLimits Limits)? _originalRequest;
    private BooruGallerySampleLimits _appliedLimits = BooruGallerySampleLimits.FromSettings();
    internal Task PreviewReady { get; private set; } = Task.CompletedTask;
    internal Task SavedOriginalReady { get; private set; } = Task.CompletedTask;
    internal Func<BooruPostKey, BooruGallerySampleLimits, CancellationToken, Task<Bitmap?>>? DecodeSavedOriginal { get; set; }

    private readonly TextBlock _title = new()
    {
        Name = "BooruMediaTitle", FontWeight = FontWeight.SemiBold,
        [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Body.Size"),
        [!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.Type.Body.LineHeight"),
        VerticalAlignment = VerticalAlignment.Center, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly TextBlock _summary = new()
    {
        Name = "BooruMediaSummary", Classes = { "muted", "tnum" },
        [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Type.Caption.Size"),
        [!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.Type.Caption.LineHeight"),
        MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly Border _summaryRating = new()
    {
        Name = "BooruMediaSummaryRating", Width = RatingDotSize, Height = RatingDotSize,
        CornerRadius = new CornerRadius(RatingDotSize / 2), VerticalAlignment = VerticalAlignment.Center
    };
    private string _postTitle = "", _provider = "";
    private readonly DockPictureChrome _transportChrome;
    // A local favorite has no meaning for a provider hit (Tom, 25.11. 14:48); the header's first slot selects the post instead
    // (Tom, 07.12.: the check box sits next to "Post #…", the target it names).
    internal CheckBox Select { get; } = new()
    {
        Name = "BooruMediaSelect", Width = SelectSlot, Height = SelectSlot, MinWidth = 0, MinHeight = 0, Padding = default,
        Focusable = true, IsTabStop = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private const double SelectSlot = 24;
    /// <summary>The person toggled the selection of the shown post with the header's check box.</summary>
    internal Action<string>? SelectionToggled { get; set; }
    private readonly Grid _header = new()
    {
        Name = "BooruMediaHeader", ColumnDefinitions = new("Auto,*,Auto,Auto,Auto"),
        Height = DockStageMetrics.HeaderHeight, Background = Brushes.Transparent,
        Margin = new Thickness(WorkspaceMetrics.Space12, 0, WorkspaceMetrics.Space4, 0)
    };
    private readonly Image _image = new() { Name = "BooruMediaPreview", Stretch = Stretch.Uniform };
    private readonly SidebarGifPlayback _gif;
    private readonly Panel _playbackPicture = new();
    private readonly Panel _previewInteraction = new();
    private readonly Border _openGallerySurface = BooruGalleryPanel.StageOverlaySurface();
    private bool _previewAnimated, _localAnimation;
    private string? _previewKind;
    private Control? _openPlaybackIcon;
    private readonly StackPanel _videoTransport = new() { Margin = new Thickness(WorkspaceMetrics.Space8), Classes = { "dock-stage-transport" } };
    private readonly Panel _previewFrame = new() { Background = Brushes.Transparent };
    private BooruInlinePlayback? _playback;
    private bool _playbackSuspended;
    private readonly TextBlock _placeholder = new()
    {
        Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(Inset),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _kind = WorkspaceChips.CreateCornerBadge("BooruMediaKind", HorizontalAlignment.Right, VerticalAlignment.Top);
    private readonly BooruGallerySampleLoader _sample = new();
    private readonly BooruPreviewPresentation _presentation;
    internal Func<BooruPostView, BooruPreviewTreatment>? Treatment { get; set; }
    internal Func<BooruPostView, bool>? AllowsMedia { get; set; }
    private readonly List<Visual> _visibilityAncestors = new();
    private BooruResultTarget? _target;
    private BooruResultRowView? _row;
    private bool _saved;
    private bool _showPreview = true;
    private (BooruGalleryPicture Picture, BooruGallerySampleState Sample, BooruGallerySampleLimits Limits, BooruPreviewState? Preview)? _stage;
    private (BooruResultRowView Row, BooruGalleryPicture Picture, BooruGallerySampleState Sample, BooruPreviewState? Preview, bool Saved, string Language)? _factsKey;
    private readonly BooruAttribution _attribution = new();
    private byte[]? _previewBytes;
    private int _previewMaximumPixels;
    private BooruPreviewState? _previewDisplayState;
    private IDisposable? _bitmap;
    private BooruGalleryPicture _picture;
    private bool _disposed;

    internal Func<TimeSpan, CancellationToken, Task>? SampleDelayAsync { get; set; }
    internal Task SampleLoad { get; private set; } = Task.CompletedTask;
    internal BooruGalleryPicture Picture => _playback?.IsPresenting == true ? BooruGalleryPicture.Playback : _picture;
    internal bool HasDecodedPictureForTests => _bitmap != null || _image.Source != null;
    private bool CanShowOriginal => !_disposed && _showPreview && !_playbackSuspended
        && _visibilityAncestors.Count > 0 && IsEffectivelyVisible;

    internal PanelCloseButton Close { get; } = new("BooruMediaClose")
    {
        Focusable = true, IsTabStop = true,
        [!WidthProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
        [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl)
    };
    internal Action? FactsRefreshRequested { get; set; }
    internal Action<BooruResultTarget, byte[]>? PreviewDecodeFailed { get; set; }
    internal Button OpenGallery { get; } = new()
    {
        Name = "BooruMediaOpenGallery", Focusable = true, IsTabStop = true, ZIndex = 2, Classes = { "ghost" },
        Template = PreviewClickTemplate,
        Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, ClipToBounds = true,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center
    };
    internal Control HeaderRow => _header;

    internal void InsertLayoutLock(Control indicator)
    {
        SetColumn(indicator, 3);
        _header.Children.Insert(_header.Children.IndexOf(Close), indicator);
    }

    internal Control PreviewContextAnchor => _previewInteraction;
    internal BooruPreviewRevealScope? RevealScope { set => _presentation.RevealScope = value; }

    /// <summary>The person asked for the larger version again after it failed (the "Shown" fact).</summary>
    internal Action? RetrySampleRequested { get; set; }
    internal Action<string>? OpenOriginalSource { get => _attribution.OpenSource; set => _attribution.OpenSource = value; }

    /// <summary>
    /// True in the list and the grid: the panel shows its own preview (a click opens the gallery). False in the gallery, where the stage
    /// shows the post: the panel then decodes no picture, requests no sample and lets go of the one it held.
    /// </summary>
    internal bool ShowPreview
    {
        get => _showPreview;
        set
        {
            if (_showPreview == value) return;
            _showPreview = value;
            _previewFrame.IsVisible = OpenGallery.IsVisible = value;
            UpdateStageGrip();
            RefreshPlayback();
            _stage = null;
            if (!value) ReleaseHiddenPicture();
            _factsKey = null;
            InvalidateMeasure();
        }
    }

    internal BooruMediaSidebar()
    {
        Name = "BooruMediaSidebar";
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel");
        IsVisible = false;
        Styles.Add(new Style(selector => selector.OfType<Button>().Class(WorkspaceChips.SourceButton).Class(":focus-visible")
            .Descendant().OfType<ChipOutline>())
        {
            Setters =
            {
                new Setter(ChipOutline.StrokeProperty, new DynamicResourceExtension("Workspace.FocusRing")),
                new Setter(ChipOutline.StrokeThicknessProperty, 2d),
                new Setter(ChipOutline.IsDashedProperty, false)
            }
        });
        Styles.Add(new Style(selector => selector.Is<TopLevel>().Class("high-contrast").Descendant()
            .OfType<ChipOutline>().Class("chip-source").Class("chip-quiet"))
        {
            Setters =
            {
                new Setter(ChipOutline.StrokeProperty, new DynamicResourceExtension("Workspace.ControlBorder")),
                new Setter(ChipOutline.StrokeThicknessProperty, 1d)
            }
        });
        RowDefinitions = new RowDefinitions("Auto,*");
        ClipToBounds = true;
        DockPanel summary = new() { HorizontalSpacing = WorkspaceMetrics.Space4, Children = { _summaryRating, _summary } };
        StackPanel headings = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(WorkspaceMetrics.IconTextGap, 0, WorkspaceMetrics.Space4, 0),
            Children = { _title, summary }
        };
        SetColumn(headings, 1);
        SetColumn(Close, 4);
        DockStageMetrics.SizeAction(Close, DockStageMetrics.CompactControl);
        _header.Children.AddRange([Select, headings, Close]);
        Select.Click += (_, _) => { if (_target is { } shown) SelectionToggled?.Invoke(shown.Post.PostId); };
        _kind.Margin = new Thickness(0, WorkspaceMetrics.Space4, WorkspaceMetrics.Space4, 0);
        _sample.AllowsMedia = post => AllowsMedia?.Invoke(post) != false && Treatment?.Invoke(post) != BooruPreviewTreatment.Hide;
        _playbackPicture.Children.Add(_image);
        _presentation = new(_playbackPicture, () => _target is { } target && AllowsMedia?.Invoke(target.Post) != false
            && Treatment?.Invoke(target.Post) != BooruPreviewTreatment.Hide, hint: BooruPreviewHint.Badge,
            pointerHost: _previewFrame);
        _gif = new(_image, () => _presentation.IsPictureExposed && !_playbackSuspended);
        _presentation.PictureExposureChanged += RefreshPictureExposure;
        _openGallerySurface.IsVisible = false;
        _openGallerySurface.ZIndex = OpenGallery.ZIndex - 1;
        _openGallerySurface.HorizontalAlignment = HorizontalAlignment.Right;
        _openGallerySurface.VerticalAlignment = VerticalAlignment.Bottom;
        _openGallerySurface.Margin = new Thickness(0, 0, WorkspaceMetrics.Space8, 0);
        OpenGallery.SizeChanged += (_, e) =>
        {
            _openGallerySurface.Width = e.NewSize.Width;
            _openGallerySurface.Height = e.NewSize.Height;
        };
        _transportChrome = new DockPictureChrome(PictureAspect, bottomBand: true) { ZIndex = 4, Child = _videoTransport };
        _previewInteraction.Children.AddRange([_presentation, _placeholder, _kind, _openGallerySurface, OpenGallery, _transportChrome]);
        Border frame = new()
        {
            ClipToBounds = true,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0"),
            Child = _previewInteraction
        };
        _previewFrame.Children.Add(frame);
        OpenGallery.VerticalAlignment = VerticalAlignment.Stretch;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (_presentation.IsKeyboardFocusWithin || ReferenceEquals(e.Source, this))
            {
                if (_playback?.TryToggle(e) != true) _playback?.TryRouteSpeed(e);
            }
        }, RoutingStrategies.Tunnel);
        AutomationProperties.SetAccessibilityView(_image, AccessibilityView.Raw);
        foreach (Control control in new Control[] { this, _header, _title, _summary, _summaryRating, Select, Close, OpenGallery, _image })
            AutomationProperties.SetAutomationId(control, control.Name);
        InitializeDetails();
        AutomationProperties.SetControlTypeOverride(this, Avalonia.Automation.Peers.AutomationControlType.Group);
        AttachedToVisualTree += (_, _) =>
        {
            ObserveVisibility();
            if (_target is { } target) DescribeSelectionPosition(target.Post.PostId, Select.IsChecked == true);
        };
        DetachedFromVisualTree += (_, _) => StopObservingVisibility();
    }

    internal void PresentSelection(bool marked, string postId)
    {
        Select.IsChecked = marked;
        string name = Texts.T("booru.panel.select", postId);
        string label = Texts.T("media.tile.selected");
        string? key = CommandCatalog.ShortcutTooltipDisplay(CommandCatalog.BooruSelectResult, "booru")
            ?.Replace("␣", Texts.T("key.space"), StringComparison.Ordinal);
        AutomationProperties.SetName(Select, name);
        AutomationProperties.SetAcceleratorKey(Select, key ?? string.Empty);
        DescribeSelectionPosition(postId, marked);
        ToolTip.SetTip(Select, key is null ? label : label + " · " + key);
    }

    private void DescribeSelectionPosition(string postId, bool marked)
    {
        GalleryTagPanelPosition? position = null;
        if (this.FindAncestorOfType<BooruWorkbenchView>() is { } workbench)
        {
            // Use the same filtered result order as the item stepper.
            var rows = workbench.Model.Search.View.VisibleRows;
            int index = rows.IndexWhere(row => row.Post.PostId == postId);
            if (index >= 0) position = new GalleryTagPanelPosition(index + 1, rows.Length, More: false);
        }
        AutomationProperties.SetHelpText(Select, MediaPositionText.Long(position, marked));
    }

    internal static bool IsSavedImageOriginal(BooruPostView post) =>
        post.Original is { } original
        && SavedMediaTypes.Classify("original." + (original.Extension ?? Path.GetExtension(original.Url?.AbsolutePath))?.TrimStart('.')) == SavedMediaKind.Image;

    private static bool IsAnimatedImageFormat(BooruPostView post)
    {
        string? extension = (post.Original?.Extension ?? Path.GetExtension(post.Original?.Url?.AbsolutePath))?.Trim().TrimStart('.');
        return string.Equals(extension, "gif", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, "apng", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, "webp", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MayAnimatePreview(BooruPostView post, byte[]? previewBytes) =>
        IsAnimatedImageFormat(post)
        || (previewBytes is { Length: > 0 } && GifFrameDecoder.HasGifHeader(previewBytes));

    private static bool IsAnimatedGif(byte[] bytes, int maximumPixels)
    {
        if (!GifFrameDecoder.HasGifHeader(bytes)) return false;
        try
        {
            using MemoryStream stream = new(bytes, writable: false);
            using SKManagedStream managed = new(stream, disposeManagedStream: false);
            using SKCodec? codec = SKCodec.Create(managed);
            if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Gif) return false;
            PixelSize display = ImageOrientation.DisplaySize(codec);
            return display.Width > 0 && display.Height > 0
                && (long)display.Width * display.Height <= Math.Min((long)maximumPixels, GifFrameDecoder.MaximumPixels)
                && codec.FrameCount is > 1 and <= GifFrameDecoder.MaximumFrames;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return false; }
    }

    internal void Present(BooruResultTarget target, BooruResultRowView row, bool saved, BooruGallerySampleLimits limits, string provider)
    {
        if (AllowsMedia?.Invoke(row.Post) == false)
        {
            Release();
            return;
        }
        if (_target != target)
        {
            Release();
            _target = target;
            _galleryArchiveThumbnail = null;
            _sample.Reset(_showPreview && row.Post.SampleUrl is not null);
        }
        _row = row;
        _provider = provider;
        _saved = saved;
        bool limitsChanged = _appliedLimits.DisplayLimits != limits.DisplayLimits;
        _appliedLimits = limits;
        int maximumPixels = limits.MaximumPixels;
        _presentation.SetResultTreatment(target.Revision, row.Post.Identity, TreatmentFor(row.Post));
        bool canPlay = _playback is not null && row.Post.Playback is not null;
        if (canPlay) OpenGallery.ClearValue(Button.TemplateProperty);
        else OpenGallery.Template = PreviewClickTemplate;
        OpenGallery.HorizontalAlignment = canPlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        OpenGallery.VerticalAlignment = canPlay ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        OpenGallery.Content = canPlay ? (_openPlaybackIcon ??= CommandBindings.IconFromKey("image", deferMask: true)) : null;
        OpenGallery.Padding = canPlay ? new Thickness(WorkspaceMetrics.Space8) : default;
        OpenGallery.Margin = canPlay ? new Thickness(0, 0, WorkspaceMetrics.Space8, 0) : default;
        if (canPlay) OpenGallery.VerticalAlignment = VerticalAlignment.Bottom;
        _kind.HorizontalAlignment = canPlay ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _kind.ZIndex = 2;
        _kind.Margin = canPlay ? new Thickness(WorkspaceMetrics.Space4, WorkspaceMetrics.Space4, 0, 0)
            : new Thickness(0, WorkspaceMetrics.Space4, WorkspaceMetrics.Space4, 0);
        Focusable = canPlay;
        _openGallerySurface.IsVisible = canPlay;
        RefreshPlayback();
        if (limitsChanged || !saved || row.Load != BooruRowLoad.AlreadyLoaded)
        {
            ResetOriginalRequest();
            if (_picture == BooruGalleryPicture.Original)
            {
                _previewBytes = null;
                _previewDisplayState = null;
                ReplacePicture(null, BooruGalleryPicture.None);
            }
        }
        // In the gallery the stage shows the post: the panel decodes nothing of its own.
        if (_showPreview && _presentation.Treatment == BooruPreviewTreatment.Hide)
            ReleaseHiddenPicture();
        else if (_showPreview
            && (_picture is not (BooruGalleryPicture.Sample or BooruGalleryPicture.Original)
                || (_picture == BooruGalleryPicture.Original && !_localAnimation && MayAnimatePreview(row.Post, row.PreviewBytes)))
            && (!ReferenceEquals(_previewBytes, row.PreviewBytes) || _previewMaximumPixels != maximumPixels))
        {
            _previewBytes = row.PreviewBytes;
            _previewMaximumPixels = maximumPixels;
            if (_picture != BooruGalleryPicture.Original) _previewDisplayState = null;
            BooruPreviewWork.Cancel(ref _previewDecode);
            PreviewReady = Task.CompletedTask;
            if (row.Preview == BooruPreviewState.Ready)
            {
                if (_previewBytes is not { Length: > 0 } bytes)
                {
                    if (_picture != BooruGalleryPicture.Original) _previewDisplayState = BooruPreviewState.None;
                }
                else if (bytes.Length > BooruPreviewHttp.MaximumPreviewBytes)
                {
                    if (_picture != BooruGalleryPicture.Original) _previewDisplayState = BooruPreviewState.ByteLimit;
                }
                else DecodePreviewAsync(target, row.Post, bytes, maximumPixels);
            }
        }

        BooruPostView post = row.Post;
        _postTitle = Texts.T("booru.ui.post.title", post.PostId);
        _title.Text = _postTitle;
        PresentSummary(post);
        AutomationProperties.SetName(_title, _postTitle);
        ToolTip.SetTip(_title, _postTitle);
        DescribeSections();
        AutomationProperties.SetName(this, Texts.T("action.details"));
        AutomationProperties.SetName(Tags, Texts.T("booru.tags.sourceLabel"));
        AutomationProperties.SetName(OpenGallery, CommandCatalog.Label("gallery.open") + " · " + _postTitle);
        ToolTip.SetTip(OpenGallery, AutomationProperties.GetName(OpenGallery));
        Close.Localize(Texts.T("media.panel.close"));
        _previewKind = BooruText.PreviewKind(post);
        ((TextBlock)_kind.Child!).Text = _previewKind;
        UpdatePlaybackPicture(_playback?.IsPresenting == true);
        _attribution.Present(post);
        StartOriginalIfVisible();
        PresentFacts();
        InvalidateMeasure();
    }

    private void PresentSummary(BooruPostView post)
    {
        string? rating = null;
        if (CanShowBooruDetails)
            rating = post.Rating != BooruRating.Unknown ? BooruTileMetrics.RatingCode(post.Rating)
                : string.IsNullOrWhiteSpace(post.RawRating) ? null : post.RawRating;
        string? score = post.Score is { } value ? Texts.T("booru.ui.result.short.score", value.ToString(Texts.Culture)) : null;
        string? dimensions = post.Original is { Width: > 0, Height: > 0 } original
            ? MediaFactGrid.FormatDimensions(original.Width.Value, original.Height.Value) : null;
        string? extension = post.Original?.Extension?.TrimStart('.').ToUpperInvariant();
        string? size = post.Original?.ExpectedSize is { } bytes ? SizeText.Format(bytes) : null;
        _summary.Text = string.Join(" · ", new[] { rating, score, dimensions, extension, size }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        _summary.IsVisible = _summary.Text.Length > 0;
        _summaryRating.IsVisible = rating is not null;
        _summaryRating[!Border.BackgroundProperty] = new DynamicResourceExtension(BooruText.RatingBrush(post.Rating));
        ToolTip.SetTip(_summary, _summary.Text);
    }

    internal bool CanShowBooruDetails => _presentation.IsPictureExposed
        && _row is { } row && AllowsMedia?.Invoke(row.Post) != false;

    internal static Control? CreateDetailRating(BooruPostView post)
    {
        string? rating = post.Rating != BooruRating.Unknown ? BooruText.Rating(post.Rating)
            : string.IsNullOrWhiteSpace(post.RawRating) ? null : BooruText.Rating(post.Rating) + " (" + post.RawRating + ")";
        if (rating is null) return null;
        string label = Texts.T("booru.facts.rating");
        string description = Texts.T("booru.rating.badge", rating);
        SelectableTextBlock value = MediaFactGrid.CreateValue(label, rating, "BooruMediaRating", wrapFully: true);
        value.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(value, description);
        ToolTip.SetTip(value, description);
        Border dot = new()
        {
            Name = "BooruMediaRatingDot", Width = RatingDotSize, Height = RatingDotSize,
            CornerRadius = new CornerRadius(RatingDotSize / 2),
            VerticalAlignment = VerticalAlignment.Center,
            [!Border.BackgroundProperty] = new DynamicResourceExtension(BooruText.RatingBrush(post.Rating))
        };
        AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw);
        DockPanel.SetDock(dot, Dock.Left);
        return new Border
        {
            Name = "BooruMediaRatingPill", Padding = new Thickness(8, 0), MinHeight = 22,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Raised"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Pill"),
            Child = new DockPanel { HorizontalSpacing = WorkspaceMetrics.Space4, Children = { dot, value } }
        };
    }

    /// <summary>The stage of the gallery reports its picture and sample here; the panel shows them under "Shown" (it has no picture of its own there).</summary>
    internal void PresentStage(BooruGalleryPicture picture, BooruGallerySampleState sample, BooruGallerySampleLimits limits,
        BooruPreviewState? preview = null)
    {
        if (_showPreview) return;
        _stage = (picture, sample, limits, preview);
        PresentFacts();
    }

    /// <summary>Rebuilds the fact grid when the post, the shown picture, the sample state or the language changed.</summary>
    private void PresentFacts()
    {
        if (_row is not { } row || !CanShowBooruDetails)
        {
            _factsKey = null;
            Facts.Content = null;
            UpdateFactsVisibility();
            return;
        }
        BooruGalleryPicture picture = _playback?.IsPresenting == true ? BooruGalleryPicture.Playback : _picture;
        BooruGallerySampleState sampleState = _sample.State;
        BooruGallerySampleLimits limits = _sample.Limits;
        BooruPreviewState? preview = _previewDisplayState;
        if (!_showPreview)
            (picture, sampleState, limits, preview) = _stage ?? (BooruGalleryPicture.None, BooruGallerySampleState.Deferred, default, null);
        var key = (row, picture, sampleState, preview, _saved, Texts.Language);
        if (_factsKey == key) return;
        _factsKey = key;
        BooruPostView post = row.Post;
        int? width = post.Original?.Width;
        int? height = post.Original?.Height;
        string? dimensions = width is > 0 && height is > 0 ? MediaFactGrid.FormatDimensions(width.Value, height.Value) : null;
        string? score = post.Score?.ToString(Texts.Culture);
        string? favorites = post.FavoriteCount?.ToString(Texts.Culture);
        string? scoreName = score is null ? null : Texts.T("booru.media.provider.score", score);

        string? sizeText = post.Original?.ExpectedSize is { } size ? SizeText.Format(size) : null;
        MediaFactGrid facts = new("BooruMediaFactGrid")
        {
            StackBelowWidth = DetailOptions.FactStackWidth, WrapValuesFully = true, CheckShortFactWidths = true
        };
        AddFact(Texts.T("booru.facts.score"), score, scoreName, "BooruMediaScore");
        facts.Add(Texts.T("media.fact.dimensions"), dimensions, "BooruMediaDimensions", shortFact: true);
        (string sourceName, _) = SplitSourceName(
            string.IsNullOrWhiteSpace(_provider) ? BooruText.ProviderName(post.SourceId) : _provider);
        string source = SzurubooruSource.Host(post.SourceId) ?? sourceName;
        string? file = post.Original?.Url is { IsAbsoluteUri: true } url
            ? Uri.UnescapeDataString(Path.GetFileName(url.AbsolutePath)) : null;
        string? format = FileFormat(post.Original?.Extension) ?? FileFormat(Path.GetExtension(file));
        AddWrappedFact(Texts.T("media.fact.file"), format, "BooruMediaFile", file, shortFact: true);
        if (CreateSourceLink?.Invoke(source) is { } sourceLink)
            facts.AddControl(Texts.T("booru.facts.source"), sourceLink, shortFact: true);
        else
            facts.Add(Texts.T("booru.facts.source"), source, "BooruMediaSource", shortFact: true);
        BooruGalleryShown shown = BooruGalleryStatus.Shown(row, picture, sampleState, limits, preview);
        if (shown.Failed)
        {
            TextBlock value = new()
            {
                Name = "BooruMediaShown", Text = shown.Text, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-warning", "tnum" },
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(value, value.Name);
            AutomationProperties.SetName(value, shown.Text);
            StackPanel line = new() { Spacing = WorkspaceMetrics.Space4, Children = { value } };
            if (shown.CanRetry)
            {
                Button retry = new() { Name = "BooruMediaShownRetry", Classes = { "subtle" }, HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetAutomationId(retry, retry.Name);
                CommandBindings.EnsureIconBeforeText(retry, "refresh-cw", wrapLabel: true);
                retry.Content = Texts.T("media.albums.reload");
                retry.Click += (_, _) => RetrySample();
                line.Children.Add(retry);
            }
            facts.AddControl(Texts.T("booru.facts.shown"), line);
        }
        else facts.Add(Texts.T("booru.facts.shown"), shown.Text, "BooruMediaShown");
        AddWrappedFact(Texts.T("booru.facts.size"), sizeText, "BooruMediaSize", shortFact: true);
        facts.Add(Texts.T("booru.ui.post.field.created"), post.CreatedAt is { } created ? TimestampText.Date(created) : null,
            "BooruMediaCreated", shortFact: true);
        facts.Add(Texts.T("booru.ui.post.field.favorites"), favorites, "BooruMediaFavorites", shortFact: true);
        facts.Add(Texts.T("booru.facts.original"), OriginalFact(row, _saved), "BooruMediaOriginal");
        if (_attribution.IsVisible)
        {
            if (_attribution.Parent is Panel previous) previous.Children.Remove(_attribution);
            facts.AddControl(Texts.T("booru.facts.credit"), _attribution);
        }
        else if (_attribution.Parent is Panel previous) previous.Children.Remove(_attribution);
        Facts.Content = facts;
        // A privacy change can restore the same result without rebuilding the dock.
        UpdateFactsVisibility();

        void AddWrappedFact(string label, string? value, string id, string? fullValue = null, bool shortFact = false)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            SelectableTextBlock fact = MediaFactGrid.CreateValue(label, value, id, fullValue: fullValue);
            fact.TextTrimming = TextTrimming.None;
            fact.MaxLines = 0;
            facts.AddControl(label, fact, shortFact);
        }

        void AddFact(string label, string? value, string? description, string id)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            facts.Add(label, value, id, shortFact: true);
            Control fact = facts.Children[^1];
            AutomationProperties.SetAutomationId(fact, id);
            AutomationProperties.SetName(fact, description);
            ToolTip.SetTip(fact, description);
        }
    }

    private static (string Name, string? Domain) SplitSourceName(string provider)
    {
        int domainStart = provider.LastIndexOf(" (", StringComparison.Ordinal);
        if (domainStart > 0 && provider.EndsWith(')'))
        {
            string domain = provider[(domainStart + 2)..^1];
            if (domain.Contains('.') && Uri.CheckHostName(domain) != UriHostNameType.Unknown)
                return (provider[..domainStart], domain);
        }
        return (provider, null);
    }

    internal static string? FileFormat(string? extension)
    {
        string? value = extension?.Trim().TrimStart('.');
        return value is { Length: > 0 and <= 10 } && value.All(char.IsAsciiLetterOrDigit)
            ? value.ToUpperInvariant() : null;
    }

    /// <summary>
    /// The original's state only when it is not simply available (that is what the active download button says): loading or failed,
    /// already saved, locked or withdrawn, or a local state that is not known yet.
    /// </summary>
    internal static string? OriginalFact(BooruResultRowView row, bool saved)
    {
        if (BooruText.Load(row) is { } load) return load;
        if (saved) return Texts.T("booru.ui.load.AlreadyLoaded");
        BooruPostView post = row.Post;
        bool withdrawn = post.IsDeleted || post.IsBanned;
        if (withdrawn || post.OriginalAccess != BooruOriginalAccess.Available)
            return BooruText.Original(post.OriginalAccess, withdrawn, post.SourceId);
        return BooruText.LocalLoad(row);
    }

    private void RetrySample()
    {
        if (_disposed || _target is null) return;
        if (_showPreview) _sample.Reset(_target.Post.SampleUrl is not null);
        _factsKey = null;
        RetrySampleRequested?.Invoke();
    }

    private BooruPreviewTreatment TreatmentFor(BooruPostView post) =>
        AllowsMedia?.Invoke(post) == false ? BooruPreviewTreatment.Hide
        : Treatment?.Invoke(post) ?? BooruPreviewTreatment.Show;

    internal Action? PictureExposureChanged { get; set; }

    private void RefreshPictureExposure()
    {
        if (_row is not { } row) return;
        PresentSummary(row.Post);
        UpdateTagsVisibility();
        DescribeTagsHeader();
        RefreshPlayback();
        PresentFacts();
        PictureExposureChanged?.Invoke();
    }

    internal void RefreshPreviewTreatment()
    {
        if (_disposed || _target is not { } target) return;
        _presentation.SetTreatment(TreatmentFor(target.Post), resetReveal: true);
        if (_row is { } row) PresentSummary(row.Post);
        RefreshArchiveThumbnail();
        UpdateTagsVisibility();
        DescribeTagsHeader();
        if (_presentation.Treatment == BooruPreviewTreatment.Hide)
        {
            Tags.Content = null;
            ReleaseHiddenPicture();
        }
        else StartOriginalIfVisible();
        PresentFacts();
        RefreshPlayback();
        UpdatePlaybackPicture(_playback?.IsPresenting == true);
    }

    internal void ConfigurePlayback(BooruSearchModel search, Func<BooruPlaybackOptions> options,
        Func<VideoDecodingSession?> decoding, Func<BooruResultTarget, bool> current)
    {
        _playback = new(this, _playbackPicture, _videoTransport, search, options, decoding, playing =>
        {
            UpdatePlaybackPicture(playing);
            _transportChrome.InvalidateMeasure();
            PresentFacts();
        }, current: current, preview: _image);
        _playbackPicture.Children.Add(_playback.Slot.PlayButton!);
    }

    internal BooruInlinePlayback? PlaybackForTests => _playback;

    internal Task PlaybackCleanup => Task.WhenAll(_playback?.Slot.Cleanup ?? Task.CompletedTask, _gif.Retirement);

    internal void SuspendPlayback(bool suspended)
    {
        _playbackSuspended = suspended;
        if (suspended) ResetOriginalRequest();
        else StartOriginalIfVisible();
        RefreshPlayback();
    }

    internal void RefreshPlayback()
    {
        _gif.Refresh();
        _playback?.Slot.Present(!_disposed && _showPreview && !_playbackSuspended && !_localAnimation ? _target : null,
            _presentation.IsPictureExposed);
        UpdatePlaybackPicture(_playback?.IsPresenting == true);
    }

    private void UpdatePlaybackPicture(bool presenting)
    {
        if (_image.IsVisible == presenting)
        {
            _image.IsVisible = !presenting;
            InvalidateMeasure();
        }
        bool hidden = _presentation.Treatment == BooruPreviewTreatment.Hide;
        _placeholder.Text = hidden ? Texts.T("booru.previewPrivacy.hidden")
            : _row is { } row ? BooruText.PreviewPlaceholder(_previewDisplayState ?? row.Preview) : null;
        _placeholder.IsVisible = !presenting && (hidden || _image.Source is null);
        _kind.IsVisible = _previewKind is not null && _presentation.IsPictureExposed;
    }

    internal void RequestSample(IBooruSamplePort? port, BooruResultTarget target, Func<BooruGallerySampleLimits> limits,
        Func<bool> current, Action changed)
    {
        if (_disposed || !_showPreview || _target != target || !this.IsAttachedToVisualTree() || !IsEffectivelyVisible
            || (_picture == BooruGalleryPicture.Original && (_localAnimation || !MayAnimatePreview(target.Post, _previewBytes)))
            || _playback?.IsPresenting == true) return;
        if (TreatmentFor(target.Post) == BooruPreviewTreatment.Hide) return;
        SampleLoad = _sample.Start(port, target.Post, limits, BooruGallerySampleLoader.DefaultDelay,
            static (bytes, width, pixels) => BooruGalleryPanel.DecodeBitmap(bytes, width, pixels),
            (image, bytes) =>
            {
                if (_disposed || _target != target || !IsEffectivelyVisible || !current()) return false;
                BooruPreviewTreatment treatment = TreatmentFor(target.Post);
                if (treatment == BooruPreviewTreatment.Hide) return false;
                bool gif = GifFrameDecoder.HasGifHeader(bytes);
                if (_picture == BooruGalleryPicture.Original)
                {
                    if (!IsAnimatedGif(bytes, _sample.Limits.MaximumPixels))
                    {
                        (image as IDisposable)?.Dispose();
                        return true;
                    }
                }
                else if (!gif && _previewAnimated && _picture == BooruGalleryPicture.Preview)
                {
                    (image as IDisposable)?.Dispose();
                    return true;
                }
                _presentation.SetTreatment(treatment);
                ReplacePicture(image, BooruGalleryPicture.Sample, gif ? bytes : null, _sample.Limits.MaximumPixels);
                return true;
            }, changed, SampleDelayAsync) ?? SampleLoad;
    }

    private void ResetOriginalRequest()
    {
        _originalRequest = null;
        BooruPreviewWork.Cancel(ref _originalDecode);
    }

    private void StartOriginalIfVisible()
    {
        if (DecodeSavedOriginal is not { } decode || !CanShowOriginal
            || _target is not { } target || _row is not { } row
            || !_saved || row.Load != BooruRowLoad.AlreadyLoaded
            || _picture == BooruGalleryPicture.Original
            || _localAnimation
            || !IsSavedImageOriginal(row.Post)
            || AllowsMedia?.Invoke(row.Post) == false
            || _presentation.Treatment == BooruPreviewTreatment.Hide
            || _playback?.IsPresenting == true) return;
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
                if (bitmap == null || token.IsCancellationRequested || _disposed || !CanShowOriginal
                    || _originalRequest != request || _target != target
                    || _row is not { Load: BooruRowLoad.AlreadyLoaded } current || !_saved
                    || _picture == BooruGalleryPicture.Original || _localAnimation
                    || _playback?.IsPresenting == true) return;
                BooruPreviewTreatment treatment = TreatmentFor(current.Post);
                if (treatment == BooruPreviewTreatment.Hide) return;
                if (!MayAnimatePreview(current.Post, _previewBytes))
                {
                    BooruPreviewWork.Cancel(ref _previewDecode);
                    _sample.Reset(offered: false);
                }
                _presentation.SetTreatment(treatment);
                ReplacePicture(bitmap, BooruGalleryPicture.Original);
                bitmap = null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally { bitmap?.Dispose(); }
        }, "booru.sidebar.saved-original");
    }

    private void DecodePreviewAsync(BooruResultTarget target, BooruPostView post, byte[] bytes, int maximumPixels)
    {
        _previewDecode = new CancellationTokenSource();
        PreviewReady = OpenActions.StartObserved(() => BooruPreviewWork.RunAsync(Dispatcher,
            () => DecodePreview(bytes, maximumPixels), decoded =>
            {
                if (_disposed || _target != target || !ReferenceEquals(_previewBytes, bytes)
                    || _picture == BooruGalleryPicture.Sample
                    || (_picture == BooruGalleryPicture.Original && (!decoded.Animated || decoded.Bitmap is null))) return false;
                BooruPreviewTreatment treatment = TreatmentFor(post);
                if (treatment == BooruPreviewTreatment.Hide) return false;
                _previewAnimated = decoded.Animated;
                _presentation.SetTreatment(treatment);
                _previewDisplayState = decoded.PixelLimit ? BooruPreviewState.PixelLimit
                    : decoded.Bitmap is null ? BooruPreviewState.Unavailable : null;
                ReplacePicture(decoded.Bitmap, decoded.Bitmap is null ? BooruGalleryPicture.None : BooruGalleryPicture.Preview,
                    decoded.Animated ? bytes : null, maximumPixels);
                PresentFacts();
                if (decoded.Bitmap is null && !decoded.PixelLimit) PreviewDecodeFailed?.Invoke(target, bytes);
                return true;
            }, decoded => decoded.Bitmap?.Dispose(), _previewDecode.Token), "booru.sidebar.preview");
    }

    private static (Bitmap? Bitmap, bool Animated, bool PixelLimit) DecodePreview(byte[] bytes, int maximumPixels)
    {
        try
        {
            using MemoryStream stream = new(bytes, writable: false);
            using SKManagedStream managed = new(stream, disposeManagedStream: false);
            using SKCodec? codec = SKCodec.Create(managed);
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0) return default;
            if ((long)codec.Info.Width * codec.Info.Height > maximumPixels) return (null, false, true);
            PixelSize display = ImageOrientation.DisplaySize(codec);
            double scale = Math.Min(1, (double)PreviewEdge / Math.Max(display.Width, display.Height));
            PixelSize scaled = new(Math.Max(1, (int)Math.Floor(display.Width * scale)),
                Math.Max(1, (int)Math.Floor(display.Height * scale)));
            bool animated = codec.EncodedFormat == SKEncodedImageFormat.Gif
                && (long)display.Width * display.Height <= GifFrameDecoder.MaximumPixels
                && codec.FrameCount is > 1 and <= GifFrameDecoder.MaximumFrames;
            return (ImageOrientation.DecodeScaled(codec, scaled), animated, false);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return default; }
    }

    private void ReplacePicture(IImage? image, BooruGalleryPicture picture, byte[]? gif = null, int maximumPixels = 0)
    {
        _gif.Clear();
        _localAnimation = image is Bitmap && gif is not null;
        if (picture == BooruGalleryPicture.None) _previewAnimated = false;
        if (image is Bitmap shown) PreviewPixelBudget.Shared.TryShow(shown, PreviewOwner.BooruSidebar, primary: true, direct: true);
        _image.Source = image;
        if (_bitmap is Bitmap previous) PreviewPixelBudget.Shared.Withdraw(previous, PreviewOwner.BooruSidebar, primary: true);
        _bitmap?.Dispose();
        _bitmap = image as IDisposable;
        _picture = picture;
        RefreshArchiveThumbnail();
        _transportChrome.InvalidateMeasure();
        InvalidateMeasure();
        RefreshPlayback();
        if (image is Bitmap poster && gif is not null)
        {
            PixelSize viewport = poster.PixelSize;
            _gif.Show(poster, async token => await GifFrameDecoder.OpenPreviewAsync(gif, maximumPixels, viewport, token));
        }
        PresentFacts();
    }

    private double? PictureAspect() => _playback?.IsPresenting == true && _target?.Post.Playback is { } playback
        && InspectorPostMediaLayout.Aspect(playback.Width, playback.Height) is { } aspect
            ? aspect : _bitmap is Bitmap bitmap ? bitmap.Size.Width / bitmap.Size.Height : null;

    private double? StageAspect()
    {
        if (PictureAspect() is { } aspect) return aspect;
        if (_presentation.Treatment == BooruPreviewTreatment.Hide || _row?.Post is not { } post)
            return null;
        // Reserve the preview's or original's aspect ratio while its bitmap is still being decoded.
        PluginSdk.BooruMediaVariant? preview = post.PreviewUrl is { } url
            ? post.Post.Media?.FirstOrDefault(media => media.Role == BooruMediaRole.Preview && media.Url == url)
            : null;
        return InspectorPostMediaLayout.Aspect(preview?.Width, preview?.Height)
            ?? InspectorPostMediaLayout.Aspect(post.Original?.Width, post.Original?.Height);
    }

    private void ObserveVisibility()
    {
        foreach (Visual ancestor in this.GetSelfAndVisualAncestors())
        {
            _visibilityAncestors.Add(ancestor);
            ancestor.PropertyChanged += AncestorVisibilityChanged;
        }
        StartOriginalIfVisible();
    }

    private void StopObservingVisibility()
    {
        foreach (Visual ancestor in _visibilityAncestors) ancestor.PropertyChanged -= AncestorVisibilityChanged;
        _visibilityAncestors.Clear();
        _sample.Pause();
        ResetOriginalRequest();
    }

    private void AncestorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (!e.GetNewValue<bool>())
        {
            _sample.Pause();
            ResetOriginalRequest();
        }
        else if (IsEffectivelyVisible)
        {
            StartOriginalIfVisible();
            FactsRefreshRequested?.Invoke();
        }
    }

    /// <summary>
    /// Releases the decoded sidebar preview/sample bitmap and GIF playback while the Booru page or main window
    /// is hidden, keeping the target post intact so returning re-decodes locally from its in-memory preview bytes.
    /// </summary>
    internal void ReleaseHiddenPicture()
    {
        if (_disposed || _target is null) return;
        _presentation.SetTreatment(_presentation.Treatment, resetReveal: true);
        _playback?.Slot.Present(null, false);
        BooruPreviewWork.Cancel(ref _previewDecode);
        PreviewReady = Task.CompletedTask;
        ResetOriginalRequest();
        SavedOriginalReady = Task.CompletedTask;
        if (_sample.State == BooruGallerySampleState.Shown || _picture == BooruGalleryPicture.Original)
            _sample.Reset(_target.Post.SampleUrl is not null);
        else _sample.Pause();
        _previewBytes = null;
        _previewDisplayState = null;
        _galleryArchiveThumbnail = null;
        ReplacePicture(null, BooruGalleryPicture.None);
    }

    internal bool HasTarget => _target is not null;
    internal BooruResultTarget? CurrentTarget => _target;

    internal void Release()
    {
        if (_target is null) return;
        _playback?.Slot.Present(null, false);
        BooruPreviewWork.Cancel(ref _previewDecode);
        PreviewReady = Task.CompletedTask;
        ResetOriginalRequest();
        SavedOriginalReady = Task.CompletedTask;
        _sample.Reset(offered: false);
        SampleLoad = Task.CompletedTask;
        _infoPopup.IsOpen = false;
        Facts.Content = null;
        Tags.Content = null;
        _postTitle = string.Empty;
        _title.Text = _summary.Text = _tagsHeading.Text = null;
        _summaryRating.IsVisible = false;
        ToolTip.SetTip(_title, null);
        ToolTip.SetTip(_summary, null);
        ToolTip.SetTip(TagsHeader, null);
        ToolTip.SetTip(OpenGallery, null);
        AutomationProperties.SetName(_title, null);
        AutomationProperties.SetName(TagsHeader, null);
        AutomationProperties.SetHelpText(TagsHeader, null);
        AutomationProperties.SetName(OpenGallery, null);
        PresentArchiveAction(null);
        _target = null;
        _row = null;
        UpdateTagsVisibility();
        _stage = null;
        _factsKey = null;
        if (_attribution.Parent is Panel facts) facts.Children.Remove(_attribution);
        _presentation.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        _previewBytes = null;
        _previewDisplayState = null;
        _galleryArchiveThumbnail = null;
        ReplacePicture(null, BooruGalleryPicture.None);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _presentation.PictureExposureChanged -= RefreshPictureExposure;
        _playback?.Dispose();
        StopObservingVisibility();
        Release();
    }
}
