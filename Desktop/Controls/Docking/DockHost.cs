using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>Standalone D1-P demonstration, with no gallery, profile or command dependencies.</summary>
internal sealed class DockHost : Decorator
{
    private const int Middle = 1, Tracks = 3;
    private readonly Grid _grid = new() { ColumnDefinitions = new("0,*,0"), RowDefinitions = new("0,*,0") };
    private readonly Slot[] _slots;
    private readonly Border _image;
    private readonly TextBlock _imageLabel = new();
    private Size? _viewport;
    private DockEdge? _open;
    private bool _explicitOpen;

    internal DockHost()
    {
        ClipToBounds = true;
        _image = new Border { Child = _imageLabel, Focusable = true, Name = "DockImage" };
        _imageLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _imageLabel.VerticalAlignment = VerticalAlignment.Center;
        _image[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        Place(_image, Middle, Middle);
        _grid.Children.Add(_image);
        _slots = [
            CreateSlot(DockEdge.Top, "media.filters", "filter"),
            CreateSlot(DockEdge.Left, "archive.filter.source", "panel-left"),
            CreateSlot(DockEdge.Right, "detail.post", "panel-right"),
            CreateSlot(DockEdge.Bottom, "gallery.layout.filmstrip", "film")
        ];
        Child = _grid;
        RefreshText();
        UpdateVisibility();
    }

    internal DockPlan Plan { get; private set; }
    internal DockWish GetWish(DockEdge edge) => _slots[(int)edge].Wish;

    internal void SetWish(DockEdge edge, DockWish wish)
    {
        Slot slot = _slots[(int)edge];
        wish = wish with { Extent = DockPlan.NormalizeExtent(edge, wish.Extent) };
        if (slot.Wish == wish) return;
        slot.Wish = wish;
        if (_viewport is { } size) Apply(size);
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // In scrollable/unbounded parents, give the demonstration a finite design surface.
        Size size = new(double.IsFinite(availableSize.Width) ? availableSize.Width : 1440,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 720);
        if (_viewport != size) Apply(size);
        _grid.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_viewport != finalSize)
        {
            Apply(finalSize);
            _grid.Measure(finalSize);
        }
        _grid.Arrange(new Rect(finalSize));
        return finalSize;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Texts.Changed += LanguageChanged;
        RefreshText();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Texts.Changed -= LanguageChanged;
        _open = null;
        _explicitOpen = false;
        UpdateVisibility();
        base.OnDetachedFromVisualTree(e);
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) RefreshText();
        else Dispatcher.Post(() => { if (this.IsAttachedToVisualTree()) RefreshText(); });
    }

    private void RefreshText()
    {
        _imageLabel.Text = Texts.T("import.kind.image");
        AutomationProperties.SetName(_image, _imageLabel.Text);
        foreach (Slot slot in _slots)
        {
            string caption = Texts.T(slot.TitleKey);
            slot.Label.Text = caption;
            AutomationProperties.SetName(slot.Trigger, caption);
            AutomationProperties.SetName(slot.Grip, caption);
            ToolTip.SetTip(slot.Trigger, caption);
            ToolTip.SetTip(slot.Grip, Texts.T("gallery.layout.reset"));
            slot.Close.Content = Texts.T("action.close");
        }
    }

    private Slot CreateSlot(DockEdge edge, string titleKey, string icon)
    {
        Border frame = new() { ClipToBounds = true, Name = $"Dock{edge}" };
        frame[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel");
        frame[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Divider");
        TextBlock label = new() { TextWrapping = TextWrapping.Wrap, Margin = new(WorkspaceMetrics.Space8) };
        Button close = new() { Name = $"Dock{edge}Close", HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel content = new() { Margin = new(WorkspaceMetrics.Space4) };
        DockPanel.SetDock(close, Dock.Right);
        content.Children.Add(close);
        content.Children.Add(label);
        frame.Child = content;

        Grip grip = new(this, edge);
        // The rail button is deliberate; the same button sits *over* the image edge in auto-hide.
        Button trigger = new()
        {
            Name = $"Dock{edge}Trigger", Content = CommandBindings.IconFromKey(icon, deferMask: true), ZIndex = 3,
            Width = DockPlan.RailSize, Height = DockPlan.RailSize,
            MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        Slot slot = new(edge, titleKey, frame, label, grip, trigger, close);
        trigger.Click += (_, _) =>
        {
            if (_open == edge && _explicitOpen) CloseOverlay();
            else OpenOverlay(slot, explicitOpen: true);
        };
        close.Click += (_, _) => CloseOverlay();
        trigger.PointerEntered += (_, e) =>
        {
            if (e.Pointer.Type == PointerType.Mouse && Plan[edge].Mode == DockMode.AutoHide &&
                (_open == null || (!_explicitOpen && !HasSlotFocus(_slots[(int)_open.Value]))))
                OpenOverlay(slot, explicitOpen: false);
        };
        trigger.PointerExited += (_, _) => ScheduleHoverClose(slot);
        frame.PointerExited += (_, _) => ScheduleHoverClose(slot);
        frame.LostFocus += (_, _) => ScheduleHoverClose(slot);
        trigger.LostFocus += (_, _) => ScheduleHoverClose(slot);
        frame.KeyDown += (_, e) => OverlayKey(slot, e);
        trigger.KeyDown += (_, e) => OverlayKey(slot, e);
        _grid.Children.Add(frame);
        _grid.Children.Add(grip);
        _grid.Children.Add(trigger);
        return slot;
    }

    private void Apply(Size viewport)
    {
        if (_viewport != viewport)
            foreach (Slot slot in _slots) slot.Grip.StopDrag();
        _viewport = viewport;
        Plan = DockPlan.Fit(viewport, GetWish(DockEdge.Top), GetWish(DockEdge.Left), GetWish(DockEdge.Right), GetWish(DockEdge.Bottom));

        Slot? focused = FocusedSlot();
        if (_open is { } open && !CanReveal(Plan[open]))
        {
            _open = null;
            _explicitOpen = false;
        }
        foreach (Slot slot in _slots) Position(slot, Plan[slot.Edge]);
        UpdateVisibility();
        if (focused is { } previous && !HasSlotFocus(previous)) FocusFallback(previous);
    }

    private void Position(Slot slot, DockPlacement placement)
    {
        DockEdge edge = slot.Edge;
        bool side = DockPlan.IsSide(edge), start = edge is DockEdge.Top or DockEdge.Left;
        int outer = start ? 0 : Tracks - 1;
        bool pinned = placement.Mode == DockMode.Pinned, rail = placement.Mode == DockMode.Rail;
        if (side)
        {
            _grid.ColumnDefinitions[outer].Width = new(placement.Reserved);
            Place(slot.Frame, pinned ? outer : Middle, 0, rows: Tracks);
            Place(slot.Grip, outer, 0, rows: Tracks);
            Place(slot.Trigger, rail ? outer : Middle, Middle);
            slot.Frame.Width = pinned ? double.NaN : placement.Extent;
        }
        else
        {
            _grid.RowDefinitions[outer].Height = new(placement.Reserved);
            Place(slot.Frame, Middle, pinned ? outer : Middle);
            Place(slot.Grip, Middle, outer);
            Place(slot.Trigger, Middle, rail ? outer : Middle);
            slot.Frame.Height = pinned ? double.NaN : placement.Extent;
        }
        HorizontalAlignment horizontal = start ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        VerticalAlignment vertical = start ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        slot.Frame.HorizontalAlignment = side && !pinned ? horizontal : HorizontalAlignment.Stretch;
        slot.Frame.VerticalAlignment = !side && !pinned ? vertical : VerticalAlignment.Stretch;
        slot.Trigger.HorizontalAlignment = side && !rail ? horizontal : HorizontalAlignment.Center;
        slot.Trigger.VerticalAlignment = !side && !rail ? vertical : VerticalAlignment.Center;
        slot.Frame.ZIndex = pinned ? 0 : 2;
        if (pinned)
        {
            slot.Frame.ClearValue(Border.CornerRadiusProperty);
            slot.Frame.CornerRadius = default;
        }
        else
        {
            slot.Frame[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Overlay");
        }
        slot.Frame.BorderThickness = pinned ? default : new(1);
    }

    private static void Place(Control control, int column, int row, int rows = 1)
    {
        Grid.SetColumn(control, column);
        Grid.SetRow(control, row);
        Grid.SetRowSpan(control, rows);
    }

    private static bool CanReveal(DockPlacement placement) =>
        placement.Extent > 0 && placement.Mode is DockMode.AutoHide or DockMode.Rail;

    private void UpdateVisibility()
    {
        foreach (Slot slot in _slots)
        {
            DockPlacement placement = Plan[slot.Edge];
            bool pinned = _viewport.HasValue && placement.Mode == DockMode.Pinned;
            bool overlay = _open == slot.Edge;
            slot.Grip.IsVisible = pinned;
            slot.Trigger.IsVisible = CanReveal(placement);
            slot.Close.IsVisible = overlay;
            slot.Frame.IsVisible = pinned || overlay;
        }
    }

    private void OpenOverlay(Slot slot, bool explicitOpen)
    {
        if (!CanReveal(Plan[slot.Edge])) return;
        _open = slot.Edge;
        _explicitOpen = explicitOpen;
        UpdateVisibility();
        if (explicitOpen) slot.Close.Focus();
    }

    private void CloseOverlay()
    {
        if (_open is not { } edge) return;
        Slot slot = _slots[(int)edge];
        bool restoreFocus = slot.Frame.IsKeyboardFocusWithin;
        _open = null;
        _explicitOpen = false;
        UpdateVisibility();
        if (restoreFocus) FocusFallback(slot);
    }

    private void ScheduleHoverClose(Slot slot)
    {
        if (_open != slot.Edge || _explicitOpen) return;
        // Let pointer/focus routing finish before checking whether it crossed into the other half of the overlay.
        Dispatcher.Post(() =>
        {
            if (_open == slot.Edge && !_explicitOpen && !HasSlotFocus(slot) &&
                !slot.Frame.IsPointerOver && !slot.Trigger.IsPointerOver)
                CloseOverlay();
        }, DispatcherPriority.Input);
    }

    private void OverlayKey(Slot slot, KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _open == slot.Edge)
        {
            CloseOverlay();
            e.Handled = true;
        }
    }

    private Slot? FocusedSlot()
    {
        foreach (Slot slot in _slots)
            if (HasSlotFocus(slot)) return slot;
        return null;
    }

    private static bool HasSlotFocus(Slot slot) =>
        (slot.Close.IsVisible && slot.Frame.IsKeyboardFocusWithin) ||
        (slot.Trigger.IsVisible && slot.Trigger.IsKeyboardFocusWithin) ||
        (slot.Grip.IsVisible && slot.Grip.IsKeyboardFocusWithin);

    private void FocusFallback(Slot slot)
    {
        if (slot.Trigger.IsVisible && slot.Trigger.Focus()) return;
        if (slot.Grip.IsVisible && slot.Grip.Focus()) return;
        _image.Focus();
    }

    private void Resize(DockEdge edge, double extent)
    {
        DockPlacement placement = Plan[edge];
        if (placement.Mode != DockMode.Pinned) return;
        double next = Math.Clamp(extent, DockPlan.Minimum(edge), placement.ResizeMaximum);
        // A clamped/no-op gesture must not overwrite a larger, currently unfit wish.
        if (next != placement.Extent) SetWish(edge, new(DockMode.Pinned, next));
    }

    private sealed record Slot(DockEdge Edge, string TitleKey, Border Frame, TextBlock Label, Grip Grip, Button Trigger, Button Close)
    {
        internal DockWish Wish { get; set; } = DockWish.Default(Edge);
    }

    private sealed class Grip : GridSplitter
    {
        private readonly DockHost _host;
        private readonly DockEdge _edge;
        private readonly bool _side;
        private readonly int _sign;
        private (double Origin, double Extent)? _drag;

        internal Grip(DockHost host, DockEdge edge)
        {
            _host = host;
            _edge = edge;
            _side = DockPlan.IsSide(edge);
            _sign = edge is DockEdge.Top or DockEdge.Left ? 1 : -1;
            Name = $"Dock{edge}Grip";
            Focusable = true;
            ZIndex = 1;
            ResizeDirection = _side ? GridResizeDirection.Columns : GridResizeDirection.Rows;
            if (_side)
            {
                Width = WorkspaceMetrics.Space8;
                HorizontalAlignment = _sign > 0 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            }
            else
            {
                Height = WorkspaceMetrics.Space8;
                VerticalAlignment = _sign > 0 ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            }
            Template = new FuncControlTemplate<GridSplitter>((_, _) => new Border { Background = Brushes.Transparent });
            ActualThemeVariantChanged += (_, _) => InvalidateVisual();
            ThemeRuntime.FollowApplied(this, InvalidateVisual);
        }

        protected override Type StyleKeyOverride => typeof(GridSplitter);

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            string token = IsFocused ? "Workspace.FocusRing"
                : IsPointerOver ? "Workspace.DividerStrong"
                : "Workspace.Divider";
            if (this.TryFindResource(token, ActualThemeVariant, out object? value) && value is IBrush brush)
            {
                double thickness = IsFocused ? 2 : 1;
                // The hit target is inside the dock; the hairline is flush with its inner edge.
                Rect line = _side
                    ? new(_sign > 0 ? Bounds.Width - thickness : 0, 0, thickness, Bounds.Height)
                    : new(0, _sign > 0 ? Bounds.Height - thickness : 0, Bounds.Width, thickness);
                context.FillRectangle(brush, line);
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsFocusedProperty || change.Property == IsPointerOverProperty) InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            // Option/Cmd/Ctrl/Shift chords, Tab and Space remain with native navigation or the enclosing view.
            if (e.KeyModifiers != KeyModifiers.None || !IsFocused || _drag.HasValue) return;
            int direction = (e.Key, _side) switch
            {
                (Key.Left, true) or (Key.Up, false) => -1,
                (Key.Right, true) or (Key.Down, false) => 1,
                _ => 0
            };
            if (direction == 0) return;
            _host.Resize(_edge, _host.Plan[_edge].Extent + direction * _sign * WorkspaceMetrics.Space8);
            e.Handled = true;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.KeyModifiers != KeyModifiers.None) return;
            Focus(NavigationMethod.Pointer);
            if (e.ClickCount == 2)
            {
                StopDrag();
                _host.SetWish(_edge, DockWish.Default(_edge));
                e.Handled = true;
                return;
            }
            base.OnPointerPressed(e);
        }

        // Keep Thumb pointer tracking, but the plan owns all grid sizes. The splitter's native
        // mutation of individual tracks would bypass responsive floors and preference handling.
        protected override void OnDragStarted(VectorEventArgs e)
        {
            if (Offset() is { } origin) _drag = (origin, _host.Plan[_edge].Extent);
        }

        protected override void OnDragDelta(VectorEventArgs e)
        {
            if (_drag is { } drag && Offset() is { } offset)
                _host.Resize(_edge, drag.Extent + _sign * (offset - drag.Origin + (_side ? e.Vector.X : e.Vector.Y)));
        }

        protected override void OnDragCompleted(VectorEventArgs e) => StopDrag();

        internal void StopDrag() => _drag = null;

        private double? Offset() => this.TranslatePoint(default, _host) is { } point ? (_side ? point.X : point.Y) : null;
    }
}
