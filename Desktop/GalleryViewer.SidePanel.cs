using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Feedback;

namespace MeowChan.Desktop;

// V2 (PLAN-MEDIEN-VIEWER-UND-SEITE §1.1): the side panel host in the bordered slot of the post panel (_contextPanel, "GalleryContext").
// Post can lie over the picture. Tags docks when the viewer is narrow or short, keeping its editor clear of the footer. The slot keeps
// its auto-hide hold while open (Reading), its work-view row "gallery.post-panel" and its focus return to the picture. The host adds
// the segment "Post | Tags", the isolated close button
// and the drag width. The post card is _context in a ScrollViewer; the tag panel (GalleryViewer.TagPanel.cs) puts its surface into
// the Tags slot while it is open. Shift+P shows the post, Primary+Shift+T (Ctrl+Shift+T / Cmd+Shift+T on macOS) the tags, Esc and × close the host.
internal sealed partial class GalleryViewer
{
    /// <summary>The width of the drag handle between the picture and the docked side panel.</summary>
    internal const double PanelSplitterWidth = PanelResizeGrip.DockGap;

    /// <summary>The distance one arrow key moves the panel handle (the dock grip's keyboard step).</summary>
    internal const double PanelSplitterStep = 16;

    private const double CompactTagSidebarHeight = 500;

    private GallerySidePanel _sidePanel = null!;
    private GridSplitter _panelSplitter = null!;
    private Thumb _overlayGrip = null!;
    private GalleryTagPanelPosition? _sidebarPosition;
    private double _panelWidth = Config.GalleryPanelWidthDefault;
    private double _committedPanelWidth = Config.GalleryPanelWidthDefault; // the width last handed to the owner (or read from the profile)

    private bool UseCompactTagSidebar => _tagPanelOpen && Bounds.Width > 0
        && (Bounds.Width < CompactPostWidth || Bounds.Height is > 0 and <= CompactTagSidebarHeight);

    internal GallerySidePanel SidePanel => _sidePanel;

    /// <summary>The visible, focusable handle between the picture and the docked side panel (tests).</summary>
    internal GridSplitter PanelSplitter => _panelSplitter;

    /// <summary>The focusable handle at the left edge of the panel while it lies over the picture (tests).</summary>
    internal Thumb OverlayGrip => _overlayGrip;

    /// <summary>Raised once when a drag of the panel's edge ends, with the clamped width the owner keeps in the layout profile.</summary>
    internal event Action<double>? PanelWidthChanged;

    /// <summary>The preferred panel width (dip) from the layout profile; clamped to the panel's limits.</summary>
    internal double PanelWidth
    {
        get => _panelWidth;
        set
        {
            double width = GallerySidePanel.ClampWidth(value);
            if (width == _panelWidth) return;
            _panelWidth = width;
            _committedPanelWidth = width;
            if (_contextOpen) LayoutContext();
        }
    }

    // Docked beside the picture: the wish, as long as the picture keeps its minimum width.
    private double DockedContextWidth => GallerySidePanel.EffectiveWidth(_panelWidth, Bounds.Width, overlayOption: false, narrow: false, MinimumPictureWidth);

    /// <summary>The shared 28 DIP close button for the gallery side panel and shortcut help.</summary>
    internal static PanelCloseButton CreatePanelCloseButton(string name, Action close)
    {
        PanelCloseButton button = new(name)
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        button.Classes.Add("bar-flat");
        button.Click += (_, _) => close();
        return button;
    }

    private void CreateSidePanel(Control postContent)
    {
        // The × keeps the name every smoke uses; it closes the whole host and the focus returns to the picture.
        PanelCloseButton close = CreatePanelCloseButton("GalleryReturnImage", () => { if (_contextOpen) SetContextOpen(false); });
        _sidePanel = new GallerySidePanel(close) { PostContent = postContent, Classes = { ToastHost.RightPaneClass } };
        _sidePanel.ReserveContentInsets();
        _sidePanel.SegmentRequested += OnSidePanelSegmentRequested;
        _panelSplitter = new PanelResizeGrip
        {
            Name = "GalleryPanelResize", Orientation = Orientation.Vertical,
            Width = PanelSplitterWidth,
            KeyboardIncrement = PanelSplitterStep
        };
        // The splitter's resize cursor needs the platform's cursor factory; set the direction once it is shown.
        _panelSplitter.AttachedToVisualTree += (_, _) =>
        {
            _panelSplitter.ResizeDirection = GridResizeDirection.Columns;
            _panelSplitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
        };
        AutomationProperties.SetAutomationId(_panelSplitter, _panelSplitter.Name);
        _panelSplitter.DragCompleted += (_, _) => CommitPanelWidth();
        _panelSplitter.KeyUp += (_, _) => CommitPanelWidth();
        Grid.SetColumn(_panelSplitter, 1);
        Grid.SetRowSpan(_panelSplitter, 3);
        _body.Children.Add(_panelSplitter);
        CreateOverlayGrip();
        double inset = WorkspaceMetrics.SectionInset;
        _contextPanel.Padding = new Thickness(inset, MediaSidebarHeader.TopInset, inset, inset);
        _contextPanel.Child = _sidePanel;
        _contextPanel.AddHandler(InputElement.PointerPressedEvent, OnPanelControlPress, RoutingStrategies.Tunnel);
        _contextPanel.ContextRequested += OnPanelContextRequested;
        LocalizePanelSplitter();
        SyncSidePanel();
    }

    // The panel over the picture (narrow viewer or overlay option) has no body column to split, so it keeps its own handle at its left edge:
    // dragging or Left/Right (16 dip, Left widens) changes the same kept width within the same limits.
    private void CreateOverlayGrip()
    {
        _overlayGrip = new Thumb
        {
            Name = "GalleryPanelResizeOverlay",
            Width = PanelSplitterWidth,
            Focusable = true,
            IsVisible = false,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.SizeWestEast)
        };
        AutomationProperties.SetAutomationId(_overlayGrip, _overlayGrip.Name);
        _overlayGrip.DragDelta += (_, e) => { ResizeOverlayPanel(-e.Vector.X); e.Handled = true; };
        _overlayGrip.DragCompleted += (_, _) => CommitPanelWidth();
        _overlayGrip.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key != Key.Left && e.Key != Key.Right) return;
            ResizeOverlayPanel(e.Key == Key.Left ? PanelSplitterStep : -PanelSplitterStep);
            e.Handled = true;
        };
        _overlayGrip.KeyUp += (_, _) => CommitPanelWidth();
    }

    private void ResizeOverlayPanel(double delta)
    {
        if (_terminalRetirement || !_overlayGrip.IsVisible) return;
        double current = _contextPanel.Width is { } w && double.IsFinite(w) && w > 0 ? w : _panelWidth;
        double width = GallerySidePanel.ClampWidth(current + delta);
        if (width == _panelWidth) return;
        _panelWidth = width;
        LayoutContext();
    }

    private void OnPanelControlPress(object? sender, PointerPressedEventArgs e)
    {
        if (!ItemActivation.IsOwnedByInteractivePart(e.Source, _contextPanel))
            ContextClick.RequestOnMacControlPress(e, _contextPanel);
    }

    private void OnPanelContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || !_contextOpen || _entry == null || ItemActivation.IsOwnedByInteractivePart(e.Source, _contextPanel)) return;
        ShowMediaMenu(anchor: _contextPanel, keyboard: !e.TryGetPosition(_contextPanel, out _));
        e.Handled = true;
    }

    // Segment, availability of Tags, labels and the close button's name from the viewer's state (also after a language change).
    private void SyncSidePanel()
    {
        if (_sidePanel == null) return;
        _sidePanel.Segment = _tagPanelOpen ? GallerySidePanelSegment.Tags : GallerySidePanelSegment.Post;
        bool tagsAvailable = _entry is { } entry && !_terminalRetirement && AllowsMedia?.Invoke(entry) != false
            && (_tagNames != null || CanReuseQueueTagTargetDuringRefresh(entry));
        _sidePanel.SetTagsAvailable(tagsAvailable, _tagsUnavailableReason);
        _sidePanel.Localize();
        LocalizePanelSplitter();
        RefreshPanelCounter(); // the host header's owner-supplied position text follows language changes too
        RefreshThreadDockSummary();
        _sidePanel.CloseButton.Localize(Texts.T("gallery.panel.close"));
    }

    /// <summary>The handle's accessible name and tooltip (the resize limits) in the current language.</summary>
    private void LocalizePanelSplitter()
    {
        if (_panelSplitter == null || _overlayGrip == null) return;
        string resize = Texts.T("gallery.panel.resize", Config.GalleryPanelWidthMinimum, Config.GalleryPanelWidthMaximum);
        AutomationProperties.SetName(_panelSplitter, resize);
        ToolTip.SetTip(_panelSplitter, resize);
        AutomationProperties.SetName(_overlayGrip, resize);
        ToolTip.SetTip(_overlayGrip, resize);
    }

    /// <summary>
    /// Lays the body's columns for the docked panel: the picture keeps its minimum, the handle takes its fixed column and the panel
    /// column carries the wished width. When the panel is laid over the picture instead, the picture takes the whole body again.
    /// </summary>
    private void ApplyPanelColumns(bool docked, double top, double bottom)
    {
        ColumnDefinitions columns = _body.ColumnDefinitions;
        if (docked)
        {
            // The native fallback must keep the panel beside the video even in a narrow window.
            columns[0].MinWidth = UseCompactTagSidebar || _nativeOverlayFallback
                ? Math.Clamp(Bounds.Width - Config.GalleryPanelWidthMinimum - PanelSplitterWidth, 0, MinimumPictureWidth)
                : MinimumPictureWidth;
            columns[0].MaxWidth = double.PositiveInfinity;
            columns[0].Width = new GridLength(1, GridUnitType.Star);
            columns[1].Width = new GridLength(PanelSplitterWidth);
            columns[2].MinWidth = Config.GalleryPanelWidthMinimum;
            columns[2].MaxWidth = Config.GalleryPanelWidthMaximum;
            columns[2].Width = new GridLength(DockedContextWidth);
            _panelSplitter.Margin = new Thickness(0, top, 0, bottom);
            _panelSplitter.IsVisible = true;
        }
        else
        {
            columns[0].MinWidth = 0;
            columns[0].MaxWidth = double.PositiveInfinity;
            columns[0].Width = new GridLength(1, GridUnitType.Star);
            columns[1].Width = new GridLength(0);
            columns[2].MinWidth = 0;
            columns[2].MaxWidth = double.PositiveInfinity;
            columns[2].Width = new GridLength(0);
            _panelSplitter.IsVisible = false;
        }
    }

    /// <summary>One save after dragging or an arrow key: the column's width becomes the kept panel width.</summary>
    private void CommitPanelWidth()
    {
        if (_terminalRetirement || _body.ColumnDefinitions.Count < 3) return;
        double actual;
        if (_overlayGrip.IsVisible) actual = _panelWidth;
        else if (_panelSplitter.IsEffectivelyVisible)
        {
            ColumnDefinition column = _body.ColumnDefinitions[2];
            actual = column.Width.IsAbsolute ? column.Width.Value : column.ActualWidth;
        }
        else return;
        if (!double.IsFinite(actual) || actual <= 0) return;
        double width = GallerySidePanel.ClampWidth(actual);
        _panelWidth = width;
        if (Math.Abs(width - _committedPanelWidth) < 1) return;
        _committedPanelWidth = width;
        PanelWidthChanged?.Invoke(width);
    }

    private void RefreshPanelCounter()
    {
        if (_sidePanel == null || _detailsPending) return;
        GalleryTagPanelPosition? position = _sidebarPosition;
        bool marked = _marks is { Count: > 0 } marks && _entry is { } entry && _tagOwner is { } owner
            && owner.SubjectOf(entry, out _) is { } subject && marks.IsMarked(subject);
        _sidePanel.Position.Show(position, marked);
    }

    private void OnSidePanelSegmentRequested(GallerySidePanelSegment segment, bool focusContent)
    {
        if (!_contextOpen || _terminalRetirement) return;
        if (segment == GallerySidePanelSegment.Tags)
        {
            if (_tagPanelOpen)
            {
                if (focusContent) _tagSurface?.FocusFieldWithoutScrolling();
                return;
            }
            if (_taggingOwner is { } owner)
            {
                if (_entry is { } entry && AllowsMedia?.Invoke(entry) != false
                    && (CanReuseQueueTagTargetDuringRefresh(entry) || !_detailsPending && CanOpenTagPanel))
                    ShowTagPanel(owner, focusField: focusContent);
                return;
            }
            RequestTags();
            if (_tagSurface is { } surface)
            {
                surface.FocusOnAttach = focusContent;
                if (focusContent) surface.FocusFieldWithoutScrolling();
            }
            return;
        }
        if (!_tagPanelOpen) return;
        ShowPostSegment();
        if (focusContent) _sidePanel.FocusContent();
    }

    // The post takes the host over from the tag panel (and is remembered as open): Shift+P, the Post segment.
    private bool _postFactsVisible = true;

    private void TogglePostFacts()
    {
        if (!PostContextVisible)
        {
            _postFactsVisible = true;
            _contextDirty = true;
            ToggleContext();
            return;
        }
        _postFactsVisible = !_postFactsVisible;
        UpdateContext();
    }

    private void ShowPostSegment()
    {
        if (_tagging != null && _tagPanelOpen) ParkQueueTagPanel();
        else ReleaseTagPanel();
        OnFooterWorkChanged();
        EnsureContextCurrent();
        RefreshGalleryPostReplies();
        LayoutContext();
        UpdateContextButton();
        RefreshPlaybackControls();
        ContextOpenChanged?.Invoke(true);
    }
}
