using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Effects;

namespace MeowChan.Desktop;

internal sealed partial class ReaderMediaSidebar
{
    private bool _dockStage, _dockStageHeader;
    private DockPictureChrome? _stageInfo, _stageFocus, _stageTransport;
    private OverlayLayer? _stageHeaderLayer;
    internal bool UsesCompactStage => _sectionLayout?.IsCompactDock == true;
    private bool UseCompactStageOverlay => UsesCompactStage && _infoPreferences.UseMediaControlsOverlay && !_postWithoutMedia
        && !(OperatingSystem.IsWindows() && _factPlayer?.SurfaceControl is LibVLCSharp.Avalonia.VideoView);

    private bool _keyboardPictureFocus;
    private (string? Medium, double Aspect)? _dockPosterAspect;
    private (string Medium, double Aspect)? _plannedSideAspect;

    internal double MediaSidePictureChromeHeight()
    {
        _stageFactSummary.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _stageFactSummary.DesiredSize.Height;
    }

    internal void UseResponsiveMediaPicture() => _image.StretchDirection = StretchDirection.Both;

    internal void SetPictureSplitLocked(bool locked) => _sectionLayout?.SetPictureSplitLocked(locked);
    internal void HoldMediaSideGeometry() => _sectionLayout?.HoldSideGeometry();
    internal void ReleaseMediaSideGeometry() => _sectionLayout?.ReleaseSideGeometry();
    internal void ResumeMediaSideGeometry() => _sectionLayout?.ResumeSideGeometry();
    internal void CommitMediaSideGeometry()
    {
        if (_sectionLayout is not { FitMediaSideStage: true, Horizontal: false }) return;
        if (CanExposeStageSections)
        {
            _sectionRefreshToken++;
            _sectionRefreshQueued = false;
            PublishStageSections(_mediumRevision);
        }
        ReleaseMediaSideGeometry();
    }
    internal void PlanMediaSideAspect(string medium, double? aspect)
    {
        _plannedSideAspect = aspect is > 0 ? (medium, aspect.Value) : null;
        _sectionLayout?.InvalidateMeasure();
    }

    private double? SideStageAspect() =>
        _sectionsObscured || IsStageSectionProtected
            || PictureIsStale || _postWithoutMedia || _fileName.Length == 0 ? null
        : _plannedSideAspect is { } planned && planned.Medium == _mediumKey ? planned.Aspect
        : _pictureKind == MediaBadgeKind.Video ? _videoSize is { Height: > 0 } video ? (double)video.Width / video.Height : DockPosterAspect
        : _bitmap is { PixelSize.Height: > 0 } ? BottomPictureAspect() : null;

    internal double? DockPosterAspect => _dockPosterAspect is { } poster && poster.Medium == _mediumKey
        ? poster.Aspect : null;

    private readonly TextBlock _stageFactSummary = new()
    {
        Name = "ReaderMediaSidebarFactSummary", Classes = { "workspace-meta", "tnum" },
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
        Margin = new Thickness(WorkspaceMetrics.Space8, 0), IsVisible = false,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right
    };

    private void PresentStageFactSummary(bool exposed)
    {
        if (!_dockStage) return;
        string? format = System.IO.Path.GetExtension(_fileName).TrimStart('.').ToUpperInvariant();
        string? bytes = (_savedBytes ?? _sourceBytes) is long size ? SizeText.Format(size) : null;
        string text = exposed ? string.Join(" · ", new[] { CurrentDimensions, bytes, format }
            .Where(value => !string.IsNullOrWhiteSpace(value))) : string.Empty;
        _stageFactSummary.Text = text;
        ToolTip.SetTip(_stageFactSummary, text);
        bool reserveLine = !UsesCompactStage && _sectionLayout is { FitMediaSideStage: true, Horizontal: false };
        _stageFactSummary.MinHeight = reserveLine ? WorkspaceMetrics.Space16 : 0;
        _stageFactSummary.IsVisible = reserveLine || text.Length > 0;
        FactsFlyout.Summary = exposed ? bytes : null;
    }

    internal void UseDockStage()
    {
        if (_dockStage) return;
        _dockStage = true;
        Grid.SetRow(_stageFactSummary, 1);
        _card.Children.Add(_stageFactSummary);
        Grid.SetRowSpan(_emptyState, 1);
        // The card inset is a dynamic resource binding that a plain value does not end: the theme put the 8 DIP inset back once the
        // stage was attached (the Media stage then began at 56 instead of directly under its 48 DIP header). A new local binding
        // replaces it for good.
        this[!PaddingProperty] = new Avalonia.Data.Binding { Source = new Thickness() };
        Padding = BorderThickness = default;
        _card.Margin = _frame.Margin = default;
        if (_videoFrame != null) _videoFrame.Margin = default;
        _edge.IsVisible = false;
        _placeholder.Background = null;
        _card[!Panel.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0");
        _frame.Background = Brushes.Transparent;
        _image.StretchDirection = StretchDirection.DownOnly;
        FocusAdorner = _frame.FocusAdorner = null;
        _stageFocus = new DockPictureChrome(() => PictureIsStale ? null : PictureOverlayAspect(), fillPicture: true, image: _image)
        {
            IsVisible = false, IsHitTestVisible = false, ZIndex = 5,
            Child = new Border
            {
                BorderThickness = new Thickness(WorkspaceMetrics.Space2),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.FocusRing"),
                [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
            }
        };
        _frame.Children.Add(_stageFocus);
        GotFocus += (_, e) =>
        {
            _keyboardPictureFocus = (ReferenceEquals(e.Source, this) || ReferenceEquals(e.Source, _frame))
                && e.NavigationMethod != NavigationMethod.Pointer;
            RefreshStageFocus();
        };
        LostFocus += (_, _) => { _keyboardPictureFocus = false; RefreshStageFocus(); };
        _card.Children.Remove(_videoRow);
        Grid.SetRow(_videoRow, 0);
        _videoRow.VerticalAlignment = VerticalAlignment.Bottom;
        _videoRow.Margin = new Thickness(WorkspaceMetrics.Space8);
        _videoRow.ZIndex = 3;
        if (_videoFrame == null) _frame.Children.Add(_videoRow);
        else
        {
            // The fitted video frame clips its children to the picture. Its sibling can use the letterbox.
            _stageTransport = new DockPictureChrome(() => _videoFrame.Aspect, bottomBand: true, fittedFrame: _frame)
            {
                Child = _videoRow, ZIndex = 3
            };
            _card.Children.Add(_stageTransport);
        }
        _videoRow.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) _sectionLayout?.InvalidateMeasure();
        };
        if (!_frameOnly || _stageFacts)
        {
            _header.RemoveInfoAction(InfoToggle);
            InfoToggle.Classes.Remove("media-header-action");
            DockStageMetrics.SizeAction(InfoToggle, DockStageMetrics.CompactControl);
            InfoToggle.Classes.Add("dock-stage-info");
            _stageInfo = new DockPictureChrome(PictureOverlayAspect, image: _image) { Child = InfoToggle, ZIndex = 4 };
            _frame.Children.Add(_stageInfo);
        }
        UpdateCardRows();
    }

    private void UseCompactStageChrome(MediaStageLayout stage, bool externalStage)
    {
        InitializeOverlayChrome();
        if (!_dockStageHeader)
            UseDockStageHeader(_rateAndTagButton, _headerFavorite, Open, InfoToggle);
        _card.Children.Remove(_stageFactSummary);
        _stageFactSummary.MinHeight = 0;
        _stageInfo?.Child = null;
        InfoToggle.Classes.Remove("dock-stage-info");
        _header.InsertStageInfoAction(InfoToggle);
        _stageHeaderLayer = new OverlayLayer { ZIndex = 3 };
        Grid.SetRow(_stageHeaderLayer, 1);
        _layout.Children.Add(_stageHeaderLayer);
        Control chromeOwner = externalStage ? stage : this;
        PointerFocusReclaim? reclaim = null;
        chromeOwner.AttachedToVisualTree += (_, _) => reclaim ??=
            PointerFocusReclaim.Attach(chromeOwner, () =>
            {
                if (UsesCompactStage && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is Window { IsActive: true })
                    Focus(NavigationMethod.Pointer);
            });
        chromeOwner.DetachedFromVisualTree += (_, _) =>
        {
            reclaim?.Dispose();
            reclaim = null;
        };
        if (externalStage)
        {
            // In Downloads the controls and the media view are siblings within the stage.
            stage.AddHandler(PointerMovedEvent, (_, _) => OnPointerActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
            stage.AddHandler(PointerPressedEvent, (_, _) => OnPointerActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
            stage.AddHandler(KeyDownEvent, (_, e) => ObserveStageKey(e), RoutingStrategies.Tunnel, handledEventsToo: true);
            stage.PointerEntered += (_, _) => OnPointerActivity();
            stage.GotFocus += (_, _) => RevealBars();
        }
        stage.Sections.SizeChanged += (_, _) => UpdateCompactTransportInset();
        stage.Sections.PresentationChanged += () =>
        {
            if (stage.Sections.HasOpenDrawer) RevealBars();
            else _idle = new(System.Diagnostics.Stopwatch.GetTimestamp());
            if (_horizontalMediaTagEdit && (_tagsSection?.Expanded != true || !stage.Sections.InfoVisible))
                CloseHorizontalMediaTagDock();
            UpdateBottomVideoFacts();
        };
        PositionBars();
        RevealBars();
    }

    private void PositionCompactStageChrome()
    {
        if (_sectionLayout is not { IsCompactDock: true } stage || _stageHeaderLayer == null) return;
        bool overlay = UseCompactStageOverlay;
        stage.ConfigureCompactOverlay(overlay);
        if (overlay)
        {
            stage.Sections.SetTabSummary(null);
            _header.SetStageOverlay(true, _stageFactSummary);
        }
        else
        {
            _header.SetStageOverlay(false, null);
            stage.Sections.SetTabSummary(_stageFactSummary);
        }
        _headBar.Classes.Set("media-sidebar-overlay", false);
        _headBar.Classes.Set("dock-controls-fade", overlay);
        _headBar.Classes.Set("dock-controls-overlay", overlay);
        _headBar.Classes.Set("dock-controls-scrim", overlay);
        SetHeadBarBackground(overlay ? null : "Workspace.Panel");
        Close.SetOverlayInk(overlay);
        UpdateCompactTransportInset();
    }

    private void SetCompactStageControls(bool shown, bool hitTest)
    {
        if (!UsesCompactStage) return;
        _headBar.Opacity = shown ? 1 : 0;
        _headBar.IsHitTestVisible = hitTest;
        _sectionLayout!.ShowCompactControls(shown, hitTest);
    }

    private void UpdateCompactTransportInset()
    {
        double bottom = UseCompactStageOverlay ? DockStageMetrics.CompactBandHeight : 0;
        if (UseCompactStageOverlay && _sections is { IsVisible: true, Horizontal: false } sections)
            bottom += sections.Bounds.Height;
        _videoRow.Margin = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space8, WorkspaceMetrics.Space8, WorkspaceMetrics.Space8 + bottom);
    }

    internal bool TryCloseStageDrawer() => UsesCompactStage && IsEffectivelyVisible && this.IsAttachedToVisualTree()
        && !HasBarPopup() && _sections!.CloseDrawer();

    private void ObserveStageKey(KeyEventArgs e)
    {
        if (!UsesCompactStage || ShortcutService.IsCapturing) return;
        if (UseCompactStageOverlay) OnPointerActivity();
        if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None
            && !MediaStageBar.IsPositionEditor(e.Source) && TryCloseStageDrawer())
            e.Handled = true;
    }

    private double? PictureOverlayAspect() => _videoFrame?.Aspect != null || _bitmap == null
        ? null : _bitmap.Size.Width / _bitmap.Size.Height;

    private void RefreshStageFocus()
    {
        if (_stageFocus == null) return;
        _stageFocus.IsVisible = _keyboardPictureFocus;
        _stageFocus.InvalidateArrange();
    }

    internal bool InStageChrome(object? source) => _dockStage && source is Visual visual
        && (InBar(InfoToggle, visual) || InBar(_videoRow, visual));


}
