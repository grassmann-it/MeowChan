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
using MeowChan.Desktop.Effects;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using SkiaSharp;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruMediaSidebar : Grid, IDisposable
{
    private const double Inset = WorkspaceMetrics.Space8;
    internal const double HandleMargin = 2;
    private const int PreviewEdge = 512;
    private const double RatingDotSize = 8;
    private CancellationTokenSource? _previewDecode;
    internal Task PreviewReady { get; private set; } = Task.CompletedTask;

    private readonly TextBlock _title = new()
    {
        Name = "BooruMediaTitle", Classes = { "media-post-file-title" }, VerticalAlignment = VerticalAlignment.Bottom,
        MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private string _postTitle = "", _provider = "";
    private readonly TextBlock _origin = new()
    {
        Classes = { "workspace-meta" }, TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly DockPictureChrome _pictureCorner, _transportChrome;
    private DockViewerBackdrop? _backdrop;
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
        Name = "BooruMediaHeader", ColumnDefinitions = new("Auto,*,Auto,Auto,Auto,Auto,Auto"), RowDefinitions = new("*,*"),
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
    private readonly StackPanel _videoTransport = new() { Classes = { "dock-stage-transport" } };
    private readonly Panel _previewFrame = new() { Background = Brushes.Transparent };
    private BooruInlinePlayback? _playback;
    private bool _playbackSuspended;
    private readonly TextBlock _placeholder = new()
    {
        Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(Inset),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _kind = WorkspaceChips.CreateCornerBadge("BooruMediaKind", HorizontalAlignment.Right, VerticalAlignment.Top);
    private readonly Grid _body = new() { Name = "BooruMediaBody" };
    private readonly Grid _detailsColumn = new();
    private bool _isBottomDock;
    internal Button SourceTagsButton { get; } = new()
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
    private readonly TabItem _postTab = new() { Name = "BooruMediaPostTab" };
    private readonly TabItem _archiveTab = new() { Name = "BooruMediaArchiveTab" };
    private readonly TabControl _tabs = new() { Name = "BooruMediaTabs", Classes = { "workspace-tab-headers" } };
    private readonly ScrollViewer _archiveContent = new()
    {
        Name = "BooruMediaArchiveContent", IsVisible = false,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Margin = new Thickness(Inset)
    };
    internal MediaFactsFlyout FactsFlyout { get; } = new("BooruMediaFacts");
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
    internal ToggleButton Info { get; } = new()
    {
        Name = "BooruMediaInfo", Classes = { "panel-action", WorkspaceIcons.SquareClass },
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, Padding = default
    };
    internal Action? FactsRefreshRequested { get; set; }
    internal Action<BooruResultTarget, byte[]>? PreviewDecodeFailed { get; set; }
    internal Button OpenGallery { get; } = new()
    {
        Name = "BooruMediaOpenGallery", Focusable = true, IsTabStop = true, ZIndex = 2, Classes = { "ghost" },
        Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, ClipToBounds = true,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center
    };
    internal Grid Actions { get; } = new()
    {
        Name = "BooruMediaActions", ColumnDefinitions = new("*,*"), ColumnSpacing = WorkspaceMetrics.Space8,
        Margin = new Thickness(Inset, 0, Inset, Inset),
        [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl)
    };

    internal void PresentArchiveAction(bool saved, Button? openMedia)
    {
        _postTab.Header = Texts.T("gallery.panel.post");
        _archiveTab.Header = Texts.T("booru.panel.inArchive", saved ? 1 : 0);
        AutomationProperties.SetName(_postTab, (string)_postTab.Header);
        AutomationProperties.SetName(_archiveTab, (string)_archiveTab.Header);
        _archiveTab.IsEnabled = saved && openMedia != null;
        _archiveContent.Content = openMedia;
        if (!_archiveTab.IsEnabled) _tabs.SelectedIndex = 0;
    }

    internal void ShowArchive()
    {
        if (!_archiveTab.IsEnabled) return;
        _tabs.SelectedIndex = 1;
        _archiveTab.Focus(WorkspaceFocusInput.Current);
    }

    // r93: the post's menu is the bar's "…" (the same menu as before, now under the picture instead of in the header).
    internal void SetPostMenu(Button? menu) => StageBar.Attach(MediaStageSlot.More, menu);

    /// <summary>r93: the shared stage bar under the preview: ‹ position › · ★ (source tags) · … (post menu) · ⤢ (gallery). No ♡ for a provider hit.</summary>
    internal MediaStageBar StageBar { get; } = new("BooruMediaStageBar");
    internal Button StageGallery { get; } = new() { Name = "BooruMediaStageGallery" };
    internal Control HeaderRow => _header;

    internal void InsertLayoutLock(Control indicator)
    {
        SetColumn(indicator, 5);
        SetRowSpan(indicator, 2);
        _header.Children.Insert(_header.Children.IndexOf(Close), indicator);
    }

    internal ContentControl Tags { get; } = new()
    {
        Name = "BooruMediaTags", Margin = new Thickness(Inset, 0), Focusable = false, IsTabStop = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    internal Control PreviewContextAnchor => _previewInteraction;
    internal BooruPreviewRevealScope? RevealScope { set => _presentation.RevealScope = value; }
    internal int InfoMaximumShare { get; set; } = Config.MediaSidebarInfoMaximumShareDefault;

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
                if (Tags.IsKeyboardFocusWithin || SourceTagsButton.IsFocused)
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
            CloseFlyouts();
            _isBottomDock = value;
        }
    }

    internal bool ShowsSourceTagContent => _sourceTagsFlyout.IsOpen;
    internal void CloseSourceTags() => _sourceTagsFlyout.Hide();
    internal Control PreviewFrameForTests => _previewFrame;
    internal Control DetailsColumnForTests => _detailsColumn;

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
        Margin = new Thickness(HandleMargin, 0, 0, 0); // the 6 DIP handle and this margin keep the former 8 DIP gap to the hits
        RowDefinitions = new RowDefinitions("Auto,Auto,*");
        ClipToBounds = true;
        _title.Margin = new Thickness(WorkspaceMetrics.IconTextGap, 0, 0, 0);
        SetColumn(_title, 1);
        _origin.Margin = _title.Margin;
        SetColumn(_origin, 1);
        SetRow(_origin, 1);
        foreach (Control action in new Control[] { Select, Info, Close })
            SetRowSpan(action, 2);
        foreach (Button action in new Button[] { Info, Close })
            DockStageMetrics.SizeAction(action, DockStageMetrics.CompactControl);
        SetColumn(Info, 3);
        SetColumn(Close, 6);
        IconLabel sourceTags = new(CommandBindings.NamedIcon("tag"), new TextBlock { IsVisible = false });
        SourceTagsButton.Content = sourceTags;
        SourceTagsButton.Margin = default;
        SourceTagsButton.Classes.Remove("panel-action");
        StageGallery.Content = CommandBindings.Icon("gallery.open");
        AutomationProperties.SetAutomationId(StageGallery, StageGallery.Name);
        StageGallery.Click += (_, e) =>
        {
            e.Handled = true;
            if (OpenGallery.IsEffectivelyEnabled) OpenGallery.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        StageBar.Attach(MediaStageSlot.Rate, SourceTagsButton);
        StageBar.Attach(MediaStageSlot.Enlarge, StageGallery);
        AutomationProperties.SetAutomationId(SourceTagsButton, SourceTagsButton.Name);
        _sourceTagsFlyout.OverlayInputPassThroughElement = SourceTagsButton;
        Border sourceTagsFrame = new() { Classes = { "dock-media-flyout-frame" }, Child = _sourceTagsScroll };
        _sourceTagsFlyout.FlyoutPresenterClasses.Add("dock-media-flyout");
        _sourceTagsFlyout.Content = sourceTagsFrame;
        _sourceTagsScroll.Content = Tags;
        SourceTagsButton.Click += (_, _) =>
        {
            if (_sourceTagsFlyout.IsOpen) { _sourceTagsFlyout.Hide(); return; }
            FactsFlyout.Hide();
            if (DockFlyoutPlacement.Prepare(_sourceTagsFlyout, sourceTagsFrame, SourceTagsButton, this, _header,
                DockFlyoutPlacement.RatingWidth))
                _sourceTagsFlyout.ShowAt(SourceTagsButton);
        };
        _sourceTagsFlyout.Opened += (_, _) => TagsFlyoutChanged?.Invoke();
        _sourceTagsFlyout.Closed += (_, _) => Dispatcher.UIThread.Post(() => TagsFlyoutChanged?.Invoke(), DispatcherPriority.Background);
        _header.Children.AddRange([Select, _title, _origin, Close]);
        Actions.Margin = new Thickness(Inset, Inset, Inset, 0);
        Info.Click += (_, _) => ToggleFacts();
        FactsFlyout.Closed += (_, _) => Info.IsChecked = false;
        Select.Click += (_, _) => { if (_target is { } shown) SelectionToggled?.Invoke(shown.Post.PostId); };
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
        _openGallerySurface.VerticalAlignment = VerticalAlignment.Bottom;
        _openGallerySurface.Margin = new Thickness(0, 0, WorkspaceMetrics.Space8, 0);
        OpenGallery.SizeChanged += (_, e) =>
        {
            _openGallerySurface.Width = e.NewSize.Width;
            _openGallerySurface.Height = e.NewSize.Height;
        };
        _pictureCorner = new DockPictureChrome(PictureAspect) { ZIndex = 3 };
        _transportChrome = new DockPictureChrome(PictureAspect, bottomBand: true) { ZIndex = 4, Child = _videoTransport };
        _previewInteraction.Children.AddRange([_presentation, _placeholder, _kind, _openGallerySurface, OpenGallery, _pictureCorner, _transportChrome]);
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
            if (_presentation.IsKeyboardFocusWithin || ReferenceEquals(e.Source, this)) _playback?.TryToggle(e);
        }, RoutingStrategies.Tunnel);
        AutomationProperties.SetAccessibilityView(_image, AccessibilityView.Raw);
        foreach (Control control in new Control[] { this, _header, _title, Select, Info, Close, OpenGallery, _image,
            Actions, Tags, _tabs, _postTab, _archiveTab, _archiveContent })
            AutomationProperties.SetAutomationId(control, control.Name);
        _tabs.Styles.Add(new Style(selector => selector.OfType<TabItem>())
        {
            Setters =
            {
                new Setter(TabItem.BorderThicknessProperty, new Thickness(0, 0, 0, WorkspaceMetrics.Space2)),
                new Setter(TabItem.CornerRadiusProperty, default(CornerRadius))
            }
        });
        _tabs.Styles.Add(new Style(selector => selector.OfType<TabItem>().Class(":selected"))
        {
            Setters = { new Setter(BackgroundProperty, Brushes.Transparent) }
        });
        _tabs.Items.Add(_postTab);
        _tabs.Items.Add(_archiveTab);
        _tabs.SelectedIndex = 0;
        _tabs.SelectionChanged += (_, _) =>
        {
            bool archive = _tabs.SelectedIndex == 1;
            if (archive) CloseFlyouts();
            _body.IsVisible = !archive;
            _archiveContent.IsVisible = archive;
        };
        SetRow(_tabs, 1);
        _detailsColumn.Children.Add(Actions);
        SetRow(_body, 2);
        SetRow(_archiveContent, 2);
        SetRow(StageBar, 1);
        _body.Children.AddRange([_previewFrame, StageBar, _detailsColumn]);
        _body.RowDefinitions = new RowDefinitions("*,Auto,Auto");
        SetRow(_detailsColumn, 2);
        ApplyBodyLayout();
        Children.AddRange([_header, _tabs, _body, _archiveContent]);
        AutomationProperties.SetControlTypeOverride(this, Avalonia.Automation.Peers.AutomationControlType.Group);
        AttachedToVisualTree += (_, _) =>
        {
            ObserveVisibility();
            if (_target is { } target) DescribeSelectionPosition(target.Post.PostId, Select.IsChecked == true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            CloseFlyouts();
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
            _tabs.SelectedIndex = 0;
            _archiveContent.Offset = default;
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
        OpenGallery.Margin = canPlay ? new Thickness(0, 0, WorkspaceMetrics.Space8, 0) : default;
        if (canPlay) OpenGallery.VerticalAlignment = VerticalAlignment.Bottom;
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
        _postTitle = Texts.T("booru.ui.post.title", post.PostId);
        _title.Text = _postTitle;
        _origin.Text = string.Join(" · ", new[] { post.Score is { } score ? Texts.T("booru.ui.result.short.score", score.ToString("N0", Texts.Culture)) : null, post.Tags.FirstOrDefault()?.Name }
            .Where(value => !string.IsNullOrEmpty(value)));
        ToolTip.SetTip(_origin, _origin.Text);
        RefreshStageBackdrop();
        AutomationProperties.SetName(_title, _postTitle);
        ToolTip.SetTip(_title, _postTitle);
        CommandBindings.Apply(Info, "media.sidebar.info", iconOnly: true, keyContext: "booru");
        AutomationProperties.SetName(this, Texts.T("action.details"));
        AutomationProperties.SetName(Tags, Texts.T("booru.tags.sourceLabel"));
        ((IconLabel)SourceTagsButton.Content!).Text = Texts.T("booru.tags.sourceLabel");
        UpdateTagsVisibility();
        AutomationProperties.SetName(SourceTagsButton, Texts.T("booru.tags.sourceLabel"));
        AutomationProperties.SetHelpText(SourceTagsButton, Texts.T("booru.tags.sourceCount", post.Tags.Length));
        ToolTip.SetTip(SourceTagsButton, AutomationProperties.GetName(SourceTagsButton));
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
        FactsFlyout.Body.Content = facts;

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
        SourceTagsButton.IsVisible = _showSourceTags && _row is { } row && row.Post.Post.Fields.HasFlag(BooruFieldPresence.Tags);
        if (!SourceTagsButton.IsVisible) _sourceTagsFlyout.Hide();
    }

    internal void ToggleFacts()
    {
        if (_target is null)
        {
            Info.IsChecked = false;
            return;
        }
        _sourceTagsFlyout.Hide();
        TopLevel.GetTopLevel(this)?.UpdateLayout();
        FactsFlyout.Toggle(Info, this, _header, InfoMaximumShare);
    }

    private void CloseFlyouts()
    {
        _sourceTagsFlyout.Hide();
        FactsFlyout.Hide();
    }

    private BooruPreviewTreatment TreatmentFor(BooruPostView post) =>
        AllowsMedia?.Invoke(post) == false ? BooruPreviewTreatment.Hide
        : Treatment?.Invoke(post) ?? BooruPreviewTreatment.Show;

    internal void RefreshPreviewTreatment()
    {
        if (_disposed || _target is not { } target) return;
        _presentation.SetTreatment(TreatmentFor(target.Post), resetReveal: true);
        _backdrop?.Refresh();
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
            _pictureCorner.InvalidateArrange();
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
        _pictureCorner.InvalidateArrange();
        _transportChrome.InvalidateMeasure();
        RefreshStageBackdrop();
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
        if (_showPreview && _pictureCorner.Child == null)
        {
            _header.Children.Remove(Info);
            Info.Classes.Add("dock-stage-info");
            _pictureCorner.Child = Info;
        }
        else if (!_showPreview && _pictureCorner.Child != null)
        {
            _pictureCorner.Child = null;
            Info.Classes.Remove("dock-stage-info");
            _header.Children.Insert(_header.Children.Count - 1, Info);
        }
        _body.RowDefinitions[0].Height = _showPreview ? GridLength.Star : new GridLength(0);
        _body.RowDefinitions[2].Height = _showPreview ? GridLength.Auto : GridLength.Star;
        StageGallery.IsVisible = _showPreview;
        _detailsColumn.VerticalAlignment = _showPreview ? VerticalAlignment.Stretch : VerticalAlignment.Bottom;
        _previewFrame.VerticalAlignment = VerticalAlignment.Stretch;
        InvalidateMeasure();
    }

    private double? PictureAspect() => _playback?.IsPresenting == true && _target?.Post.Playback is { } playback
        && InspectorPostMediaLayout.Aspect(playback.Width, playback.Height) is { } aspect
            ? aspect : _bitmap is Bitmap bitmap ? bitmap.Size.Width / bitmap.Size.Height : null;

    internal void ConfigureStageBackdrop(Config config, Func<bool> privacyActive)
    {
        ViewerBackdropSettings settings = ViewerBackdropSettings.FromConfig(config);
        if (_backdrop == null && !ViewerBackdropPolicy.IsConfiguredEnabled(settings)) return;
        _backdrop ??= new DockViewerBackdrop(_previewInteraction, () => privacyActive()
            || _presentation.Treatment != BooruPreviewTreatment.Show);
        _backdrop.Configure(settings);
        RefreshStageBackdrop();
    }

    private void RefreshStageBackdrop() =>
        _backdrop?.Present(_showPreview && _target != null ? _target.Post.Identity.ToString() : null, _bitmap as Bitmap);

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
        if (!e.GetNewValue<bool>()) { _sample.Pause(); CloseFlyouts(); }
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
        CloseFlyouts();
        if (_target is null) return;
        _playback?.Slot.Present(null, false);
        BooruPreviewWork.Cancel(ref _previewDecode);
        PreviewReady = Task.CompletedTask;
        _sample.Reset(offered: false);
        SampleLoad = Task.CompletedTask;
        FactsFlyout.Body.Content = null;
        Tags.Content = null;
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
