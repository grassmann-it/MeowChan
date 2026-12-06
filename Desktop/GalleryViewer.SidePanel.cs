using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

// V2 (PLAN-MEDIEN-VIEWER-UND-SEITE §1.1): the side panel host in the bordered slot of the post panel (_contextPanel, "GalleryContext").
// The slot keeps its placement (docked from 900 dip, over the picture below), its auto-hide hold while open (Reading), its work-view
// row "gallery.post-panel" and its focus return to the picture; the host adds the segment "Post | Tags", the isolated close button
// and the drag width. The post card is _context in a ScrollViewer; the tag panel (GalleryViewer.TagPanel.cs) puts its surface into
// the Tags slot while it is open. Shift+P shows the post, Primary+Shift+T (Ctrl+Shift+T / Cmd+Shift+T on macOS) the tags, Esc and × close the host.
internal sealed partial class GalleryViewer
{
    private GallerySidePanel _sidePanel = null!;
    private GalleryTagPanelPosition? _sidebarPosition;
    private double _panelWidth = Config.GalleryPanelWidthDefault;

    internal GallerySidePanel SidePanel => _sidePanel;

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
            if (_contextOpen) LayoutContext();
        }
    }

    // Docked beside the picture: the wish, as long as the picture keeps its minimum width.
    private double DockedContextWidth => GallerySidePanel.EffectiveWidth(_panelWidth, Bounds.Width, overlayOption: false, narrow: false, MinimumPictureWidth);

    /// <summary>Unified close button for gallery layers (side panel and shortcut help): 32×32 <see cref="PanelCloseButton"/> with <c>bar-flat</c>.</summary>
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
        _sidePanel = new GallerySidePanel(close) { PostContent = postContent };
        _sidePanel.ReserveContentInsets();
        _sidePanel.SegmentRequested += OnSidePanelSegmentRequested;
        _sidePanel.WidthDragged += width =>
        {
            _panelWidth = width;
            if (_contextOpen) LayoutContext();
        };
        _sidePanel.WidthCommitted += width =>
        {
            _panelWidth = width;
            PanelWidthChanged?.Invoke(width);
        };
        double inset = WorkspaceMetrics.SectionInset;
        _contextPanel.Padding = new Thickness(inset, MediaSidebarHeader.TopInset, inset, inset);
        _contextPanel.Child = _sidePanel;
        _contextPanel.AddHandler(InputElement.PointerPressedEvent, OnPanelControlPress, RoutingStrategies.Tunnel);
        _contextPanel.ContextRequested += OnPanelContextRequested;
        SyncSidePanel();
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
        bool tagsAvailable = _entry != null && _tagNames != null && !_terminalRetirement;
        _sidePanel.SetTagsAvailable(tagsAvailable, _tagsUnavailableReason);
        _sidePanel.Localize();
        RefreshPanelCounter(); // the host header's owner-supplied position text follows language changes too
        RefreshThreadDockSummary();
        _sidePanel.CloseButton.Localize(Texts.T("gallery.panel.close"));
    }

    private void RefreshPanelCounter()
    {
        if (_sidePanel == null) return;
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
            if (_tagPanelOpen) return;
            RequestTags(); // the owner opens the tag panel into the Tags slot (ShowTagPanel)
            if (_tagSurface is { } surface)
            {
                surface.FocusOnAttach = focusContent;
                if (focusContent) surface.FocusField();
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
        ReleaseTagPanel();
        EnsureContextCurrent();
        LayoutContext();
        UpdateContextButton();
        RefreshPlaybackControls();
        ContextOpenChanged?.Invoke(true);
    }
}
