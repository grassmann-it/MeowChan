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
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using SkiaSharp;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruMediaSidebar : Grid, IDisposable
{
    private const double Inset = WorkspaceMetrics.Space8;
    private const double InfoDividerThickness = 1;
    internal const double HandleMargin = 2;
    private const double TagRoom = 96;
    private const double MinimumPreviewHeight = 96;
    private const double WideSectionWidth = 480;
    private const double PreviewHeightRatio = 3d / 4;
    private const int PreviewEdge = 512;
    private const double RatingDotSize = 8;
    private CancellationTokenSource? _previewDecode;
    internal Task PreviewReady { get; private set; } = Task.CompletedTask;

    private readonly TextBlock _title = new()
    {
        Name = "BooruMediaTitle", Classes = { "card-title" }, VerticalAlignment = VerticalAlignment.Center,
        MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private string _postTitle = "", _postId = "", _provider = "";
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
        Name = "BooruMediaHeader", ColumnDefinitions = new("Auto,Auto,*,Auto"),
        [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
        Margin = new Thickness(Inset, WorkspaceMetrics.Space8, Inset, 0)
    };
    // The top rule and its padding occupy the same space as the Posts dock grip.
    private readonly Border _infoHeader = new()
    {
        Name = "BooruMediaInfoHeader", MinHeight = DetailsDockRules.Grip + DetailsDockRules.Head,
        Background = Brushes.Transparent, BorderThickness = new Thickness(0, InfoDividerThickness, 0, 0),
        Padding = new Thickness(Inset, DetailsDockRules.Grip - InfoDividerThickness, Inset, 0),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Divider")
    };
    private readonly IconGlyph _infoChevron = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight, compact: true);
    private readonly TextBlock _infoHeading = new() { Classes = { "section-title" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _infoSummary = new()
    {
        Name = "BooruMediaInfoSummary", Classes = { "workspace-meta", "muted", "tnum" }, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
        TextAlignment = TextAlignment.Right
    };
    private readonly TextBlock _infoSize = new()
    {
        Name = "BooruMediaInfoSize", Classes = { "workspace-meta", "muted", "tnum" }, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };
    private readonly Image _image = new() { Name = "BooruMediaPreview", Stretch = Stretch.Uniform };
    private readonly SidebarGifPlayback _gif;
    private readonly Panel _playbackPicture = new();
    private readonly Panel _previewInteraction = new();
    private readonly Border _openGallerySurface = BooruGalleryPanel.StageOverlaySurface();
    private bool _previewAnimated, _localAnimation;
    private string? _previewKind;
    private Control? _openPlaybackIcon;
    private readonly StackPanel _videoTransport = new();
    private readonly DockPanel _previewFrame = new() { Background = Brushes.Transparent };
    private BooruInlinePlayback? _playback;
    private bool _playbackSuspended;
    private readonly TextBlock _placeholder = new()
    {
        Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(Inset),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _kind = WorkspaceChips.CreateCornerBadge("BooruMediaKind", HorizontalAlignment.Right, VerticalAlignment.Top);
    private readonly Grid _body = new() { Name = "BooruMediaBody" };
    private readonly Grid _detailsColumn = new() { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
    private bool _isBottomDock;
    private readonly StackPanel _contentBody = new();
    private readonly Button _sourceTagsButton = new()
    {
        Name = "BooruMediaTagsFlyoutButton", Classes = { "panel-action", WorkspaceIcons.SquareClass },
        IsVisible = false, HorizontalAlignment = HorizontalAlignment.Right,
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, Margin = new Thickness(0, 0, Inset, 0)
    };
    private readonly ScrollViewer _sourceTagsScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly Flyout _sourceTagsFlyout = QuickTagPopover.CreateFlyout(_ => false);
    private readonly ScrollViewer _contentScroll = new()
    {
        Name = "BooruMediaContentScroll", Focusable = false, IsTabStop = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly ScrollViewer _facts = new()
    {
        Name = "BooruMediaFacts", Margin = new Thickness(Inset, 0), IsVisible = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly BooruGallerySampleLoader _sample = new();
    private readonly BooruPreviewPresentation _presentation;
    internal Func<BooruPostView, BooruPreviewTreatment>? Treatment { get; set; }
    internal Func<BooruPostView, bool>? AllowsMedia { get; set; }
    private readonly List<Visual> _visibilityAncestors = new();
    private BooruResultTarget? _target;
    private BooruResultRowView? _row;
    private bool _saved;
    private bool _showPreview = true;
    private bool _showSourceTags = true;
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
    internal bool HasDecodedPictureForTests => _bitmap != null || _image.Source != null;

    internal PanelCloseButton Close { get; } = new("BooruMediaClose")
    {
        Focusable = true, IsTabStop = true,
        [!WidthProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
        [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl)
    };
    internal DisclosureButton Info { get; } = new()
    {
        Name = "BooruMediaInfo", Classes = { "disclosure" }, Focusable = true, IsTabStop = true,
        [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    internal Action? FactsToggled { get; set; }
    internal Action? FactsRefreshRequested { get; set; }
    internal Action<BooruResultTarget, byte[]>? PreviewDecodeFailed { get; set; }
    internal Button OpenGallery { get; } = new()
    {
        Name = "BooruMediaOpenGallery", Focusable = true, IsTabStop = true, ZIndex = 2, Classes = { "ghost" },
        Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, ClipToBounds = true,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center
    };
    internal ActionLabelRow Actions { get; } = new()
    {
        Name = "BooruMediaActions", FitLabelsBeforeOverflow = true,
        [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl)
    };
    internal ContentControl Tags { get; } = new()
    {
        Name = "BooruMediaTags", Margin = new Thickness(Inset, 0), Focusable = false, IsTabStop = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    /// <summary>The heading of the source tags, a section that folds independently.</summary>
    internal DisclosureButton TagsHeader { get; } = new()
    {
        Name = "BooruMediaTagsHeader", Classes = { "disclosure" }, Focusable = true, IsTabStop = true, IsChecked = true,
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left
    };
    private readonly IconGlyph _tagsChevron = WorkspaceIcons.CreateChevron(compact: true);
    private readonly TextBlock _tagsHeading = new()
    {
        Name = "BooruMediaTagsCount", Classes = { "section-title", "tnum" }, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };
    internal Control PreviewContextAnchor => _previewInteraction;
    internal BooruPreviewRevealScope? RevealScope { set => _presentation.RevealScope = value; }
    internal bool TagsOpen => TagsHeader.IsChecked == true;
    private int _infoMaximumShare = Config.MediaSidebarInfoMaximumShareDefault;

    internal int InfoMaximumShare
    {
        get => _infoMaximumShare;
        set
        {
            if (_infoMaximumShare == value) return;
            _infoMaximumShare = value;
            InvalidateMeasure();
        }
    }

    internal void SetTagsOpen(bool open)
    {
        TagsHeader.IsChecked = open;
        UpdateTagsVisibility();
        DescribeTagsHeader();
    }

    /// <summary>The person folded or opened the source tags; the host builds or releases the chips.</summary>
    internal Action? TagsToggled { get; set; }
    internal Action? TagsFlyoutChanged { get; set; }
    /// <summary>The person asked for the larger version again after it failed (the "Shown" fact).</summary>
    internal Action? RetrySampleRequested { get; set; }
    internal Action<string>? OpenOriginalSource { get => _attribution.OpenSource; set => _attribution.OpenSource = value; }

    internal bool ShowSourceTags
    {
        get => _showSourceTags;
        set
        {
            if (_showSourceTags == value) return;
            if (!value)
            {
                if (TagsHeader.IsKeyboardFocusWithin || Tags.IsKeyboardFocusWithin || _sourceTagsButton.IsFocused)
                    Info.Focus(NavigationMethod.Tab);
                _sourceTagsFlyout.Hide();
            }
            _showSourceTags = value;
            UpdateTagsVisibility();
            InvalidateMeasure();
        }
    }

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
            ApplyBodyLayout();
            RefreshPlayback();
            _stage = null;
            if (!value) ReleaseHiddenPicture();
            _factsKey = null;
            InvalidateMeasure();
        }
    }

    internal bool IsBottomDock
    {
        get => _isBottomDock;
        set
        {
            if (_isBottomDock == value) return;
            bool restoreTagFocus = TagsHeader.IsFocused || Tags.IsKeyboardFocusWithin || _sourceTagsButton.IsFocused;
            _sourceTagsFlyout.Hide();
            _isBottomDock = value;
            if (value)
            {
                _contentBody.Children.Remove(Tags);
                _sourceTagsScroll.Content = Tags;
            }
            else
            {
                _sourceTagsScroll.Content = null;
                _contentBody.Children.Add(Tags);
            }
            UpdateTagsVisibility();
            ApplyBodyLayout();
            if (restoreTagFocus)
            {
                Control target = value ? _sourceTagsButton : TagsHeader;
                target.Focus(NavigationMethod.Tab);
            }
        }
    }

    internal bool ShowsSourceTagContent => _isBottomDock ? _sourceTagsFlyout.IsOpen : Tags.IsVisible;
    internal Control PreviewFrameForTests => _previewFrame;
    internal Control DetailsColumnForTests => _detailsColumn;

    internal BooruMediaSidebar()
    {
        Name = "BooruMediaSidebar";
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
        Margin = new Thickness(HandleMargin, 0, 0, 0); // the 6 DIP handle and this margin keep the former 8 DIP gap to the hits
        RowDefinitions = new RowDefinitions("Auto,*");
        ClipToBounds = true;
        _title.Margin = new Thickness(WorkspaceMetrics.IconTextGap, 0, 0, 0);
        SetColumn(_title, 1);
        SetColumn(Close, 3);
        SetColumn(_sourceTagsButton, 2);
        _sourceTagsButton.Content = CommandBindings.NamedIcon("tag");
        AutomationProperties.SetAutomationId(_sourceTagsButton, _sourceTagsButton.Name);
        _sourceTagsFlyout.Content = _sourceTagsScroll;
        _sourceTagsButton.Click += (_, _) =>
        {
            if (_sourceTagsFlyout.IsOpen) { _sourceTagsFlyout.Hide(); return; }
            Size room = TopLevel.GetTopLevel(this)?.ClientSize ?? Bounds.Size;
            _sourceTagsScroll.Width = QuickTagPopover.WidthFor(room.Width);
            _sourceTagsScroll.MaxHeight = Math.Max(0, room.Height / 2);
            _sourceTagsFlyout.ShowAt(_sourceTagsButton);
        };
        _sourceTagsFlyout.Opened += (_, _) => TagsFlyoutChanged?.Invoke();
        _sourceTagsFlyout.Closed += (_, _) => Dispatcher.UIThread.Post(() => TagsFlyoutChanged?.Invoke(), DispatcherPriority.Background);
        _header.Children.AddRange([Select, _title, _sourceTagsButton, Close]);
        _infoChevron.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(_infoHeading, 1);
        SetColumn(_infoSummary, 2);
        SetColumn(_infoSize, 3);
        Info.Content = new Grid
        {
            ColumnDefinitions = new("Auto,Auto,*,Auto"), ColumnSpacing = WorkspaceMetrics.IconTextGap,
            Children = { _infoChevron, _infoHeading, _infoSummary, _infoSize }
        };
        _infoHeader.Child = Info;
        TagsHeader.Margin = new Thickness(Inset, WorkspaceMetrics.Space12, Inset, 0);
        _previewFrame.Margin = new Thickness(Inset, Inset, Inset, 0);
        Actions.Margin = new Thickness(Inset, Inset, Inset, 0);
        Info.Click += (_, _) => ToggleFacts();
        Select.Click += (_, _) => { if (_target is { } shown) SelectionToggled?.Invoke(shown.Post.PostId); };
        _tagsChevron.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(_tagsHeading, 1);
        TagsHeader.Content = new Grid
        {
            ColumnDefinitions = new("Auto,*"), ColumnSpacing = WorkspaceMetrics.IconTextGap,
            Children = { _tagsChevron, _tagsHeading }
        };
        TagsHeader.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        UpdateTagsVisibility();
        TagsHeader.Click += (_, _) =>
        {
            UpdateTagsVisibility();
            DescribeTagsHeader();
            TagsToggled?.Invoke();
        };
        _kind.Margin = new Thickness(0, WorkspaceMetrics.Space4, WorkspaceMetrics.Space4, 0);
        _sample.AllowsMedia = post => AllowsMedia?.Invoke(post) != false && Treatment?.Invoke(post) != BooruPreviewTreatment.Hide;
        _playbackPicture.Children.Add(_image);
        _presentation = new(_playbackPicture, () => _target is { } target && AllowsMedia?.Invoke(target.Post) != false
            && Treatment?.Invoke(target.Post) != BooruPreviewTreatment.Hide, hint: BooruPreviewHint.Badge,
            pointerHost: _previewFrame);
        _gif = new(_image, () => _presentation.IsPictureExposed && !_playbackSuspended);
        _presentation.PictureExposureChanged += RefreshPlayback;
        _openGallerySurface.IsVisible = false;
        _openGallerySurface.ZIndex = OpenGallery.ZIndex - 1;
        _openGallerySurface.HorizontalAlignment = HorizontalAlignment.Right;
        _openGallerySurface.VerticalAlignment = VerticalAlignment.Top;
        OpenGallery.SizeChanged += (_, e) =>
        {
            _openGallerySurface.Width = e.NewSize.Width;
            _openGallerySurface.Height = e.NewSize.Height;
        };
        _previewInteraction.Children.AddRange([_presentation, _placeholder, _kind, _openGallerySurface, OpenGallery]);
        Border frame = new()
        {
            ClipToBounds = true,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Micro"),
            Child = _previewInteraction
        };
        DockPanel.SetDock(_videoTransport, Dock.Bottom);
        _previewFrame.Children.AddRange([_videoTransport, frame]);
        OpenGallery.VerticalAlignment = VerticalAlignment.Stretch;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (_presentation.IsKeyboardFocusWithin || ReferenceEquals(e.Source, this)) _playback?.TryToggle(e);
        }, RoutingStrategies.Tunnel);
        AutomationProperties.SetAccessibilityView(_image, AccessibilityView.Raw);
        foreach (Control control in new Control[] { this, _header, _title, Select, _infoHeader, Info, Close, OpenGallery, _image, Actions, _infoSummary, _infoSize, TagsHeader, _tagsHeading, Tags, _contentScroll, _facts })
            AutomationProperties.SetAutomationId(control, control.Name);
        _contentBody.Children.AddRange([Actions, TagsHeader, Tags]);
        _contentScroll.Content = _contentBody;
        SetRow(_contentScroll, 0);
        SetRow(_infoHeader, 1);
        SetRow(_facts, 2);
        _detailsColumn.Children.AddRange([_contentScroll, _infoHeader, _facts]);
        SetRow(_body, 1);
        _body.Children.AddRange([_previewFrame, _detailsColumn]);
        _body.RowDefinitions = new RowDefinitions("Auto,*");
        SetRow(_detailsColumn, 1);
        ApplyBodyLayout();
        Children.AddRange([_header, _body]);
        AutomationProperties.SetControlTypeOverride(this, Avalonia.Automation.Peers.AutomationControlType.Group);
        AttachedToVisualTree += (_, _) =>
        {
            ObserveVisibility();
            if (_target is { } target) DescribeSelectionPosition(target.Post.PostId, Select.IsChecked == true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _sourceTagsFlyout.Hide();
            StopObservingVisibility();
        };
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

    internal void Present(BooruResultTarget target, BooruResultRowView row, bool saved, int maximumPixels, string provider)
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
            _sample.Reset(_showPreview && row.Post.SampleUrl is not null);
            _contentScroll.Offset = default;
            _facts.Offset = default;
        }
        _row = row;
        _provider = provider;
        _saved = saved;
        _presentation.SetResultTreatment(target.Revision, row.Post.Identity, TreatmentFor(row.Post));
        bool canPlay = _playback is not null && row.Post.Playback is not null;
        OpenGallery.HorizontalAlignment = canPlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        OpenGallery.VerticalAlignment = canPlay ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        OpenGallery.Content = canPlay ? (_openPlaybackIcon ??= CommandBindings.IconFromKey("image", deferMask: true)) : null;
        OpenGallery.Padding = canPlay ? new Thickness(WorkspaceMetrics.Space8) : default;
        _kind.HorizontalAlignment = canPlay ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _kind.ZIndex = 2;
        _kind.Margin = canPlay ? new Thickness(WorkspaceMetrics.Space4, WorkspaceMetrics.Space4, 0, 0)
            : new Thickness(0, WorkspaceMetrics.Space4, WorkspaceMetrics.Space4, 0);
        Focusable = canPlay;
        _openGallerySurface.IsVisible = canPlay;
        RefreshPlayback();
        // In the gallery the stage shows the post: the panel decodes nothing of its own.
        if (_showPreview && _presentation.Treatment == BooruPreviewTreatment.Hide)
            ReleaseHiddenPicture();
        else if (_showPreview && _picture != BooruGalleryPicture.Sample
            && (!ReferenceEquals(_previewBytes, row.PreviewBytes) || _previewMaximumPixels != maximumPixels))
        {
            _previewBytes = row.PreviewBytes;
            _previewMaximumPixels = maximumPixels;
            _previewDisplayState = null;
            BooruPreviewWork.Cancel(ref _previewDecode);
            PreviewReady = Task.CompletedTask;
            ReplacePicture(null, BooruGalleryPicture.None);
            if (row.Preview == BooruPreviewState.Ready)
            {
                if (_previewBytes is not { Length: > 0 } bytes) _previewDisplayState = BooruPreviewState.None;
                else if (bytes.Length > BooruPreviewHttp.MaximumPreviewBytes) _previewDisplayState = BooruPreviewState.ByteLimit;
                else DecodePreviewAsync(target, row.Post, bytes, maximumPixels);
            }
        }

        BooruPostView post = row.Post;
        _postId = post.PostId;
        _postTitle = Texts.T("booru.ui.post.title", _postId);
        _title.Text = _postTitle;
        AutomationProperties.SetName(_title, _postTitle);
        ToolTip.SetTip(_title, _postTitle);
        _infoHeading.Text = Texts.T("gallery.toolbar.label.info");
        AutomationProperties.SetName(Info, _infoHeading.Text);
        AutomationProperties.SetName(this, Texts.T("action.details"));
        AutomationProperties.SetName(Tags, Texts.T("booru.tags.sourceLabel"));
        _tagsHeading.Text = Texts.T("booru.tags.sourceCount", post.Tags.Length);
        UpdateTagsVisibility();
        DescribeTagsHeader();
        AutomationProperties.SetName(OpenGallery, CommandCatalog.Label("gallery.open") + " · " + _postTitle);
        ToolTip.SetTip(OpenGallery, AutomationProperties.GetName(OpenGallery));
        Close.Localize(Texts.T("media.panel.close"));
        _previewKind = BooruText.PreviewKind(post);
        ((TextBlock)_kind.Child!).Text = _previewKind;
        UpdatePlaybackPicture(_playback?.IsPresenting == true);
        _attribution.Present(post);
        _factsKey = null;
        PresentFacts();
        InvalidateMeasure();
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
        if (_row is not { } row) return;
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
        string? rating = post.Rating != BooruRating.Unknown ? BooruText.Rating(post.Rating)
            : string.IsNullOrWhiteSpace(post.RawRating) ? null : BooruText.Rating(post.Rating) + " (" + post.RawRating + ")";
        string? score = post.Score?.ToString(Texts.Culture);
        string? favorites = post.FavoriteCount?.ToString(Texts.Culture);
        string? ratingName = rating is null ? null : Texts.T("booru.rating.badge", rating);
        string? scoreName = score is null ? null : Texts.T("booru.media.provider.score", score);

        string? sizeText = post.Original?.ExpectedSize is { } size ? SizeText.Format(size) : null;
        _infoSummary.Text = string.Join(" · ", new[]
        {
            rating, score is null ? null : Texts.T("booru.ui.result.short.score", score), dimensions
        }.Where(part => !string.IsNullOrEmpty(part)));
        ToolTip.SetTip(_infoSummary, _infoSummary.Text);
        _infoSize.Text = sizeText;
        UpdateInfoHeader();

        MediaFactGrid facts = new("BooruMediaFactGrid") { StackBelowWidth = 0 };
        if (rating is not null)
        {
            string label = Texts.T("booru.facts.rating");
            SelectableTextBlock value = MediaFactGrid.CreateValue(label, rating, "BooruMediaRating");
            AutomationProperties.SetName(value, ratingName);
            ToolTip.SetTip(value, ratingName);
            Border dot = new()
            {
                Name = "BooruMediaRatingDot", Width = RatingDotSize, Height = RatingDotSize,
                CornerRadius = new CornerRadius(RatingDotSize / 2),
                VerticalAlignment = VerticalAlignment.Center,
                [!Border.BackgroundProperty] = new DynamicResourceExtension(BooruText.RatingBrush(post.Rating))
            };
            SetColumn(value, 1);
            facts.AddControl(label, new Grid
            {
                ColumnDefinitions = new("Auto,*"), ColumnSpacing = WorkspaceMetrics.IconTextGap,
                Children = { dot, value }
            }, shortFact: true);
        }
        AddFact(Texts.T("booru.facts.score"), score, scoreName, "BooruMediaScore");
        facts.Add(Texts.T("booru.ui.post.field.favorites"), favorites, "BooruMediaFavorites", shortFact: true);
        facts.Add(Texts.T("media.fact.dimensions"), dimensions, "BooruMediaDimensions", shortFact: true);
        AddWrappedFact(Texts.T("booru.facts.size"), sizeText, "BooruMediaSize", shortFact: true);
        (string sourceName, string? sourceDomain) = SplitSourceName(
            string.IsNullOrWhiteSpace(_provider) ? BooruText.ProviderName(post.SourceId) : _provider);
        string source = SzurubooruSource.Host(post.SourceId) ?? sourceName;
        if (post.Original?.Url is { IsAbsoluteUri: true } url)
        {
            string file = Uri.UnescapeDataString(Path.GetFileName(url.AbsolutePath));
            AddWrappedFact(Texts.T("media.fact.file"), DisplayFileName(file, post, sourceName, sourceDomain), "BooruMediaFile", file);
        }
        AddWrappedFact(Texts.T("booru.facts.source"), source, "BooruMediaSource");
        facts.Add(Texts.T("booru.ui.post.field.created"), post.CreatedAt is { } created ? TimestampText.Date(created) : null,
            "BooruMediaCreated", shortFact: true);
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
        facts.Add(Texts.T("booru.facts.original"), OriginalFact(row, _saved), "BooruMediaOriginal");
        if (_attribution.IsVisible)
        {
            if (_attribution.Parent is Panel previous) previous.Children.Remove(_attribution);
            facts.AddControl(Texts.T("booru.facts.credit"), _attribution);
        }
        else if (_attribution.Parent is Panel previous) previous.Children.Remove(_attribution);
        _facts.Content = facts;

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

    private static string DisplayFileName(string file, BooruPostView post, string sourceName, string? sourceDomain)
    {
        string? canonicalHost = BooruPostLinks.Host(post.SourceId, post.Identity.InstanceId);
        string? postHost = post.PostUrl is { IsAbsoluteUri: true } postUrl ? postUrl.Host : null;
        string idPrefix = $" - {post.PostId} ";
        foreach (string? source in new[] { sourceName, sourceDomain, canonicalHost, postHost })
        {
            if (string.IsNullOrEmpty(source) || !file.StartsWith(source, StringComparison.OrdinalIgnoreCase)) continue;
            if (!file.AsSpan(source.Length).StartsWith(idPrefix, StringComparison.Ordinal)) continue;
            string name = file[(source.Length + idPrefix.Length)..];
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        return file;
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

    private void UpdateTagsVisibility()
    {
        bool available = _showSourceTags && _row is { } row && row.Post.Post.Fields.HasFlag(BooruFieldPresence.Tags);
        TagsHeader.IsVisible = available && !_isBottomDock;
        _sourceTagsButton.IsVisible = available && _isBottomDock;
        Tags.IsVisible = _isBottomDock ? available : TagsOpen && TagsHeader.IsVisible;
    }

    private void DescribeTagsHeader()
    {
        string tip = Texts.T(TagsOpen ? "booru.toolbar.hideTags" : "booru.toolbar.showTags");
        _tagsChevron.Role = TagsOpen ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        string label = Texts.T("booru.tags.sourceLabel");
        AutomationProperties.SetName(TagsHeader, label);
        AutomationProperties.SetHelpText(TagsHeader, tip);
        ToolTip.SetTip(TagsHeader, label);
        AutomationProperties.SetName(_sourceTagsButton, label);
        ToolTip.SetTip(_sourceTagsButton, label);
    }

    internal void ToggleFacts()
    {
        ShowFacts(!_facts.IsVisible);
        FactsToggled?.Invoke();
    }

    internal void ShowFacts(bool visible)
    {
        if (_facts.IsVisible == visible) return;
        if (!visible && _facts.IsKeyboardFocusWithin) Info.Focus();
        _facts.IsVisible = visible;
        Info.IsChecked = visible;
        UpdateInfoHeader();
        InvalidateMeasure();
    }

    private void UpdateInfoHeader()
    {
        bool expanded = _facts.IsVisible;
        _infoChevron.Role = expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        _infoSummary.IsVisible = !expanded && !string.IsNullOrEmpty(_infoSummary.Text);
        _infoSize.IsVisible = !expanded && !string.IsNullOrEmpty(_infoSize.Text);
        string tip = CommandBindings.Tooltip("media.sidebar.info", visibleLabel: _infoHeading.Text, keyContext: "booru");
        if (_infoSummary.IsVisible) tip += " · " + _infoSummary.Text;
        if (_infoSize.IsVisible) tip += " · " + _infoSize.Text;
        ToolTip.SetTip(Info, tip);
        AutomationProperties.SetHelpText(Info, tip);
    }

    private BooruPreviewTreatment TreatmentFor(BooruPostView post) =>
        AllowsMedia?.Invoke(post) == false ? BooruPreviewTreatment.Hide
        : Treatment?.Invoke(post) ?? BooruPreviewTreatment.Show;

    internal void RefreshPreviewTreatment()
    {
        if (_disposed || _target is not { } target) return;
        _presentation.SetTreatment(TreatmentFor(target.Post), resetReveal: true);
        if (_presentation.Treatment == BooruPreviewTreatment.Hide) ReleaseHiddenPicture();
        RefreshPlayback();
        UpdatePlaybackPicture(_playback?.IsPresenting == true);
    }

    internal void ConfigurePlayback(BooruSearchModel search, Func<BooruPlaybackOptions> options,
        Func<VideoDecodingSession?> decoding, Func<BooruResultTarget, bool> current)
    {
        _playback = new(this, _playbackPicture, _videoTransport, search, options, decoding, playing =>
        {
            UpdatePlaybackPicture(playing);
            PresentFacts();
        }, current: current, preview: _image);
        _playbackPicture.Children.Add(_playback.Slot.PlayButton!);
    }

    internal BooruInlinePlayback? PlaybackForTests => _playback;

    internal Task PlaybackCleanup => Task.WhenAll(_playback?.Slot.Cleanup ?? Task.CompletedTask, _gif.Retirement);

    internal void SuspendPlayback(bool suspended)
    {
        _playbackSuspended = suspended;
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
        _image.IsVisible = !presenting;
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
                if (!gif && _previewAnimated && _picture == BooruGalleryPicture.Preview)
                {
                    (image as IDisposable)?.Dispose();
                    return true;
                }
                _presentation.SetTreatment(treatment);
                ReplacePicture(image, BooruGalleryPicture.Sample, gif ? bytes : null, _sample.Limits.MaximumPixels);
                return true;
            }, changed, SampleDelayAsync) ?? SampleLoad;
    }

    private void DecodePreviewAsync(BooruResultTarget target, BooruPostView post, byte[] bytes, int maximumPixels)
    {
        _previewDecode = new CancellationTokenSource();
        PreviewReady = OpenActions.StartObserved(() => BooruPreviewWork.RunAsync(Dispatcher,
            () => DecodePreview(bytes, maximumPixels), decoded =>
            {
                if (_disposed || _target != target || !ReferenceEquals(_previewBytes, bytes)
                    || _picture == BooruGalleryPicture.Sample) return false;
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
        RefreshPlayback();
        if (image is Bitmap poster && gif is not null)
        {
            PixelSize viewport = poster.PixelSize;
            _gif.Show(poster, async token => await GifFrameDecoder.OpenPreviewAsync(gif, maximumPixels, viewport, token));
        }
        PresentFacts();
    }

    private void ApplyBodyLayout()
    {
        bool fill = _isBottomDock && _showPreview;
        _body.RowDefinitions[0].Height = fill ? GridLength.Star : GridLength.Auto;
        _body.RowDefinitions[1].Height = fill ? GridLength.Auto : GridLength.Star;
        _previewFrame.VerticalAlignment = fill ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        if (fill) _previewFrame.Height = double.NaN;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // The column gives the width now (the handle drags it), so an unset Width must not fall back to the default size.
        double width = double.IsFinite(Width) ? Math.Min(Width, availableSize.Width) : availableSize.Width;
        bool bounded = double.IsFinite(width);
        if (!bounded) width = Bounds.Width > 0 ? Bounds.Width : Config.MediaPanelWidthDefault;
        double detailsWidth = width;
        Size row = new(width, double.PositiveInfinity);
        Size detailsRow = row;
        bool paired = detailsWidth - 2 * Inset >= WideSectionWidth;
        if (_facts.Content is MediaFactGrid facts) facts.PairShortFacts = paired;
        if (Tags.Content is BooruSidebarTagGroups groups) groups.PairGroups = paired;
        _infoSize.MaxWidth = detailsWidth / 3;
        double closeWidth = double.IsFinite(Close.Width) ? Close.Width : WorkspaceMetrics.InputHeight;
        double titleRoom = Math.Max(0, width - 2 * Inset - SelectSlot - closeWidth
            - _title.Margin.Left - (_sourceTagsButton.IsVisible ? WorkspaceMetrics.InputHeight + Inset : 0));
        _title.MaxWidth = titleRoom;
        _title.Text = _postTitle.Length > 0 && new FormattedText(_postTitle, Texts.Culture, _title.FlowDirection,
            new Typeface(_title.FontFamily, _title.FontStyle, _title.FontWeight, _title.FontStretch),
            _title.FontSize, _title.Foreground).Width > titleRoom ? "#" + _postId : _postTitle;
        _header.Measure(row);
        _infoHeader.Measure(detailsRow);
        double infoHeight = _infoHeader.DesiredSize.Height;
        bool stackedPreview = _showPreview && !_isBottomDock;
        if (_isBottomDock || stackedPreview) Actions.Measure(detailsRow);
        double previewInset = stackedPreview ? _previewFrame.Margin.Top : 0;
        // Keep a full action row in the scroll viewport so the actions and tags can both be reached.
        double roomAfterActions = Math.Max(0, availableSize.Height - _header.DesiredSize.Height
            - infoHeight - Actions.DesiredSize.Height - previewInset);
        if (double.IsFinite(availableSize.Height))
        {
            double share = _infoMaximumShare / 100d;
            if (_isBottomDock) share = Math.Max(share, 0.5);
            double factsHeight = Math.Max(0, availableSize.Height * share - infoHeight);
            _facts.MaxHeight = _isBottomDock || stackedPreview ? Math.Min(factsHeight, roomAfterActions) : factsHeight;
        }
        else
        {
            _facts.MaxHeight = double.PositiveInfinity;
        }
        if (stackedPreview)
        {
            double previewWidth = Math.Max(0, width - _previewFrame.Margin.Left - _previewFrame.Margin.Right);
            double previewRoom = roomAfterActions;
            if (_facts.IsVisible && double.IsFinite(_facts.MaxHeight)) previewRoom -= _facts.MaxHeight;
            double tagRoom = _showSourceTags ? TagRoom : 0;
            double preferredPreview = Math.Max(MinimumPreviewHeight, previewRoom - tagRoom);
            double maximumPreview = previewWidth * (_showSourceTags ? PreviewHeightRatio : 1);
            _previewFrame.Height = Math.Min(preferredPreview, Math.Min(maximumPreview, previewRoom));
        }
        else if (_showPreview)
        {
            _previewFrame.Height = double.NaN;
        }
        return base.MeasureOverride(availableSize);
    }

    private void ObserveVisibility()
    {
        foreach (Visual ancestor in this.GetSelfAndVisualAncestors())
        {
            _visibilityAncestors.Add(ancestor);
            ancestor.PropertyChanged += AncestorVisibilityChanged;
        }
    }

    private void StopObservingVisibility()
    {
        foreach (Visual ancestor in _visibilityAncestors) ancestor.PropertyChanged -= AncestorVisibilityChanged;
        _visibilityAncestors.Clear();
        _sample.Pause();
    }

    private void AncestorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (!e.GetNewValue<bool>()) _sample.Pause();
        else if (IsEffectivelyVisible) FactsRefreshRequested?.Invoke();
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
        if (_sample.State == BooruGallerySampleState.Shown)
            _sample.Reset(_target.Post.SampleUrl is not null);
        else _sample.Pause();
        _previewBytes = null;
        _previewDisplayState = null;
        ReplacePicture(null, BooruGalleryPicture.None);
    }

    internal bool HasTarget => _target is not null;

    internal void Release()
    {
        _sourceTagsFlyout.Hide();
        if (_target is null) return;
        _playback?.Slot.Present(null, false);
        BooruPreviewWork.Cancel(ref _previewDecode);
        PreviewReady = Task.CompletedTask;
        _sample.Reset(offered: false);
        SampleLoad = Task.CompletedTask;
        _facts.Content = null;
        _infoSummary.Text = null;
        _infoSize.Text = null;
        UpdateInfoHeader();
        _target = null;
        _row = null;
        UpdateTagsVisibility();
        _stage = null;
        _factsKey = null;
        if (_attribution.Parent is Panel facts) facts.Children.Remove(_attribution);
        _presentation.SetTreatment(BooruPreviewTreatment.Show, resetReveal: true);
        _previewBytes = null;
        _previewDisplayState = null;
        ReplacePicture(null, BooruGalleryPicture.None);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _presentation.PictureExposureChanged -= RefreshPlayback;
        _playback?.Dispose();
        StopObservingVisibility();
        Release();
    }
}
