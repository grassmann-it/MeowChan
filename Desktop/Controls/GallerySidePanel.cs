using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>What the gallery side panel shows: the post card or the quick tag panel. Exactly one is visible.</summary>
internal enum GallerySidePanelSegment { Post, Tags }

/// <summary>
/// The gallery side panel shows the medium counter and the Post and Tags switches on one row with the close button.
/// Below the header, only the content slot for <see cref="Segment"/> is visible.
/// A 6-dip grip on the left edge drags the width (<see cref="Config.GalleryPanelWidthMinimum"/>–<see cref="Config.GalleryPanelWidthMaximum"/>).
/// The host only shows state and raises requests: which segment may be shown, what closing does and where the width is kept is
/// the viewer's (GalleryViewer.SidePanel.cs). Focus order: segment, content, close.
/// </summary>
internal sealed class GallerySidePanel : MediaSidebarHeader
{
    /// <summary>The key of the preferred width in the layout profile's view preferences.</summary>
    internal const string WidthPreferenceKey = "gallery.panelWidth";
    internal const double GripWidth = 6;
    // The grip lies on the outer edge of the bordered slot (workspace-section, inset 16), not on the content.
    private const double SlotInset = WorkspaceMetrics.SectionInset;
    private readonly MediaSidebarTabs _tabs;
    private readonly ContentControl _postSlot;
    private readonly ContentControl _tagSlot;
    private readonly Border _grip = new() { Name = "GalleryPanelResize", Width = GripWidth, Background = Brushes.Transparent, Focusable = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch };
    private GallerySidePanelSegment _shown = GallerySidePanelSegment.Post;
    private bool _tagsAvailable = true;
    private string? _tagsUnavailableReason;
    private double? _dragStartX;
    private double _dragStartWidth;

    internal GallerySidePanel(PanelCloseButton close)
        : this(close, new MediaSidebarTabs("GalleryPanel"), new MediaPositionPill("GalleryPanelHeaderCounter"),
            ContentSlot("GalleryPanelPostContent"), ContentSlot("GalleryPanelTagContent")) { }

    private GallerySidePanel(PanelCloseButton close, MediaSidebarTabs tabs, MediaPositionPill position, ContentControl postSlot, ContentControl tagSlot)
        : base(tabs.Row, position, close, postSlot, tagSlot)
    {
        _tabs = tabs;
        Position = position;
        _postSlot = postSlot;
        _tagSlot = tagSlot;
        CloseButton = close;
        // The counter sits against the close button, not floating between it and the segments.
        position.HorizontalAlignment = HorizontalAlignment.Right;
        Name = "GallerySidePanel";
        RowDefinitions[1].Height = GridLength.Star;
        _grip.Margin = new Thickness(-SlotInset, -MediaSidebarHeader.TopInset, 0, -SlotInset);
        Children.Add(_grip); SetRowSpan(_grip, 2);
        PostButton.Click += (_, _) => OnSegmentClick(GallerySidePanelSegment.Post);
        TagsButton.Click += (_, _) => OnSegmentClick(GallerySidePanelSegment.Tags);
        _grip.PointerPressed += OnGripPressed;
        _grip.PointerMoved += OnGripMoved;
        _grip.PointerReleased += OnGripReleased;
        _grip.PointerCaptureLost += (_, _) => EndDrag(commit: true);
        // The resize cursor needs the platform's cursor factory, so it is set once the grip is shown in a window.
        _grip.AttachedToVisualTree += (_, _) => _grip.Cursor ??= new Cursor(StandardCursorType.SizeWestEast);
        Localize();
        ApplySegment();
    }

    private static ContentControl ContentSlot(string name) => new()
    {
        Name = name, Focusable = false, Margin = new Thickness(0, 12, 0, 0)
    };

    internal void ReserveContentInsets()
    {
        // The slot's presenter clips its children to the slot. Extend the slot itself so it can paint the scroll bar and the bottom-docked thread surface flush with the panel edges.
        _postSlot.Margin = new Thickness(0, 12, -WorkspaceMetrics.PanelScrollGutter, 0);
        _tagSlot.Margin = new Thickness(-SlotInset, 12, -SlotInset, -SlotInset);
    }

    internal ToggleButton PostButton => _tabs.Post;
    internal ToggleButton TagsButton => _tabs.Tags;
    internal PanelCloseButton CloseButton { get; }
    internal Control Grip => _grip;
    internal ContentControl PostSlot => _postSlot;
    internal ContentControl TagSlot => _tagSlot;
    internal MediaPositionPill Position { get; }

    /// <summary>The post card (built and kept by the viewer).</summary>
    internal Control? PostContent { get => _postSlot.Content as Control; set => _postSlot.Content = value; }

    /// <summary>The tag panel's surface while it is open (TP2 sets the QuickTagSurface here), otherwise null.</summary>
    internal Control? TagContent { get => _tagSlot.Content as Control; set => _tagSlot.Content = value; }

    /// <summary>The segment shown now. Setting it only switches visibility; both contents stay instantiated.</summary>
    internal GallerySidePanelSegment Segment
    {
        get => _shown;
        set { _shown = value; ApplySegment(); }
    }

    /// <summary>
    /// Raised when the person picks a segment (click or ←/→). The viewer decides and sets <see cref="Segment"/>. The flag says whether
    /// the focus goes into the content (a click) or stays on the segment (the arrow keys, so the next arrow still works).
    /// </summary>
    internal event Action<GallerySidePanelSegment, bool>? SegmentRequested;

    /// <summary>Raised while the grip is dragged, with the clamped width the panel asks for.</summary>
    internal event Action<double>? WidthDragged;

    /// <summary>Raised once when a drag ends, with the last clamped width (the one to keep).</summary>
    internal event Action<double>? WidthCommitted;

    /// <summary>The Tags segment is offered only when the shown medium can be tagged; the reason is its tooltip otherwise.</summary>
    internal void SetTagsAvailable(bool available, string? reason)
    {
        if (_tagsAvailable == available && _tagsUnavailableReason == reason) return;
        _tagsAvailable = available;
        _tagsUnavailableReason = available ? null : reason;
        Localize();
        ApplySegment();
    }

    /// <summary>Labels, accessible names and tooltips from the current language and shortcuts.</summary>
    internal void Localize()
    {
        _tabs.Localize(_tagsAvailable ? null : _tagsUnavailableReason);
        string resize = Texts.T("gallery.panel.resize", Config.GalleryPanelWidthMinimum, Config.GalleryPanelWidthMaximum);
        ToolTip.SetTip(_grip, resize);
        AutomationProperties.SetName(_grip, resize);
    }

    private void ApplySegment()
    {
        bool tags = _shown == GallerySidePanelSegment.Tags;
        _postSlot.IsVisible = !tags;
        _tagSlot.IsVisible = tags;
        _tabs.SelectTags(tags);
        // The shown segment stays usable (it is the current state); the other is offered when available.
        TagsButton.IsEnabled = tags || _tagsAvailable;
    }

    private void OnSegmentClick(GallerySidePanelSegment segment)
    {
        ApplySegment(); // a ToggleButton flips itself on click; the shown state is the viewer's
        if (segment != _shown) SegmentRequested?.Invoke(segment, true);
    }

    /// <summary>
    /// ←/→ while a segment button has the focus: Left picks Post, Right picks Tags (when available) and the focus moves to that button.
    /// Returns true when handled, so the gallery does not page to the next medium.
    /// </summary>
    internal bool RouteSegmentKey(KeyEventArgs e)
    {
        if (e.Handled || ArrowTarget(e.Key, e.KeyModifiers) is not { } target) return false;
        if (!PostButton.IsFocused && !TagsButton.IsFocused) return false;
        // An arrow pointing at the segment that is already shown is still a gallery
        // navigation command. The post edge indicator focuses the Post segment;
        // swallowing its first Left would make the native key look like a reveal-only
        // press instead of moving to the previous medium.
        if (target == _shown) return false;
        e.Handled = true;
        if (target == GallerySidePanelSegment.Tags && !_tagsAvailable) return true;
        SegmentRequested?.Invoke(target, false);
        (_shown == GallerySidePanelSegment.Tags ? TagsButton : PostButton).Focus(NavigationMethod.Directional);
        return true;
    }

    /// <summary>The segment an arrow key picks (Left: Post, Right: Tags), or null for any other key or with a modifier.</summary>
    internal static GallerySidePanelSegment? ArrowTarget(Key key, KeyModifiers modifiers) => modifiers != KeyModifiers.None ? null
        : key == Key.Left ? GallerySidePanelSegment.Post : key == Key.Right ? GallerySidePanelSegment.Tags : null;

    /// <summary>Moves the focus to the first focusable control of the shown content (a selectable text only when nothing else is there).</summary>
    internal bool FocusContent()
    {
        ContentControl slot = _shown == GallerySidePanelSegment.Tags ? _tagSlot : _postSlot;
        InputElement[] candidates = slot.GetLogicalDescendants().OfType<InputElement>()
            .Where(element => element.Focusable && element.IsEffectivelyEnabled && element.IsEffectivelyVisible).ToArray();
        InputElement? target = candidates.FirstOrDefault(element => element is not SelectableTextBlock) ?? candidates.FirstOrDefault();
        return target?.Focus(NavigationMethod.Tab) == true;
    }

    // ---- width ----

    /// <summary>A wished width within the panel's limits; anything not finite is the default.</summary>
    internal static double ClampWidth(double requested) => double.IsFinite(requested)
        ? Math.Clamp(Math.Round(requested), Config.GalleryPanelWidthMinimum, Config.GalleryPanelWidthMaximum)
        : Config.GalleryPanelWidthDefault;

    /// <summary>The width a drag asks for: the grip is on the left edge of a right-aligned panel, so moving left widens it.</summary>
    internal static double DragWidth(double startWidth, double startX, double currentX) => ClampWidth(startWidth + startX - currentX);

    /// <summary>
    /// The width the panel gets in a viewer of <paramref name="viewerWidth"/>. Docked (from 900 dip) it keeps the wish while the picture
    /// keeps <paramref name="minimumPicture"/>; laid over the picture below 900 dip it keeps that strip of the picture free as far as the
    /// minimum width allows (the existing narrow rule); with the overlay option it only has to fit the viewer.
    /// </summary>
    internal static double EffectiveWidth(double preferred, double viewerWidth, bool overlayOption, bool narrow, double minimumPicture)
    {
        double wish = ClampWidth(preferred);
        if (viewerWidth <= 0) return wish;
        double fit = Math.Max(0, viewerWidth - 24);
        if (overlayOption) return Math.Min(wish, fit);
        if (narrow) return Math.Min(fit, Math.Clamp(viewerWidth - minimumPicture - 24, Config.GalleryPanelWidthMinimum, wish));
        return Math.Min(wish, Math.Max(0, viewerWidth - minimumPicture - 8));
    }

    private Control? Slot => Parent as Control;

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_grip).Properties.IsLeftButtonPressed || Slot is not { } slot) return;
        _dragStartX = e.GetPosition(null).X;
        _dragStartWidth = slot.Bounds.Width > 0 ? slot.Bounds.Width : Config.GalleryPanelWidthDefault;
        e.Pointer.Capture(_grip);
        e.Handled = true;
    }

    private void OnGripMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStartX is not double start) return;
        WidthDragged?.Invoke(DragWidth(_dragStartWidth, start, e.GetPosition(null).X));
        e.Handled = true;
    }

    private void OnGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragStartX is not double start) return;
        double width = DragWidth(_dragStartWidth, start, e.GetPosition(null).X);
        _dragStartX = null;
        e.Pointer.Capture(null);
        WidthDragged?.Invoke(width);
        WidthCommitted?.Invoke(width);
        e.Handled = true;
    }

    private void EndDrag(bool commit)
    {
        if (_dragStartX == null) return;
        _dragStartX = null;
        if (commit && Slot is { } slot && slot.Bounds.Width > 0) WidthCommitted?.Invoke(ClampWidth(slot.Bounds.Width));
    }
}
