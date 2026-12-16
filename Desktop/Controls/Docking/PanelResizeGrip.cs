using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls.Docking;

// GridSplitter supplies the Thumb input surface. The owner defines how movement changes its layout.
internal class PanelResizeGrip : GridSplitter
{
    public const double Gutter = WorkspaceMetrics.Space8;
    public const double ContentGap = 2 * Gutter;
    public const double DockGap = ContentGap + 2;
    internal const double KeyboardStep = WorkspaceMetrics.Space8;
    private const double GripLength = WorkspaceMetrics.InputHeight, GripThickness = WorkspaceMetrics.Space2;

    private double? _dragOrigin;
    private bool _dragging;
    private bool _drawHandleOnly;
    private Orientation _orientation = Orientation.Horizontal;

    public PanelResizeGrip()
    {
        Classes.Add("panel-resize-grip");
        Focusable = true;
        ZIndex = 2;
        Template = new FuncControlTemplate<GridSplitter>((_, _) => new Border
        {
            [!Border.BackgroundProperty] = new TemplateBinding(BackgroundProperty)
        });
        AttachedToVisualTree += (_, _) => ApplyCursor();
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ThemeRuntime.FollowApplied(this, InvalidateVisual);
        PointerCaptureLost += (_, _) => SetDragging(false);
    }

    public Orientation Orientation
    {
        get => _orientation;
        set
        {
            if (_orientation == value) return;
            _orientation = value;
            CancelDrag();
            if (this.IsAttachedToVisualTree()) ApplyCursor(force: true);
            else Cursor = null;
            InvalidateVisual();
        }
    }

    private void ApplyCursor(bool force = false)
    {
        if (!IsEnabled)
        {
            Cursor = null;
            return;
        }
        if (!force && Cursor != null) return;
        try
        {
            Cursor = new Cursor(_orientation == Orientation.Horizontal
                ? StandardCursorType.SizeNorthSouth : StandardCursorType.SizeWestEast);
        }
        catch (Exception error) when (error is InvalidOperationException or NullReferenceException) { }
    }
    internal bool? AdaptiveDockBottomMode { get; set; }
    internal bool AllowShiftDrag { get; set; }
    internal bool ShiftDown { get; private set; }
    public bool DrawHandleOnly
    {
        get => _drawHandleOnly;
        set
        {
            _drawHandleOnly = value;
            Classes.Set("handle-only", value);
            InvalidateVisual();
        }
    }

    private void SetDragging(bool dragging)
    {
        if (_dragging == dragging) return;
        _dragging = dragging;
        if (DrawHandleOnly) InvalidateVisual();
    }

    internal void CancelDrag()
    {
        _dragOrigin = null;
        SetDragging(false);
    }

    internal static Rect HandleBounds(Size size, Orientation orientation)
    {
        bool horizontal = orientation == Orientation.Horizontal;
        double length = Math.Min(GripLength, horizontal ? size.Width : size.Height);
        Size handle = horizontal ? new Size(length, GripThickness) : new Size(GripThickness, length);
        return new Rect(new Point((size.Width - handle.Width) / 2, (size.Height - handle.Height) / 2), handle);
    }
    internal Action? ResizeStarted { get; set; }
    internal Action<double>? ResizeMoved { get; set; }
    internal Action? ResizeCompleted { get; set; }
    internal Func<Key, bool>? ResizeKey { get; set; }
    internal Action? ResetRequested { get; set; }

    protected override Type StyleKeyOverride => typeof(GridSplitter);

    internal void SetText(string name, string hint)
    {
        AutomationProperties.SetName(this, name);
        AutomationProperties.SetHelpText(this, hint);
        ToolTip.SetTip(this, name + "\n" + hint);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (DrawHandleOnly && !IsEffectivelyEnabled) return;

        string token = IsFocused ? "Workspace.FocusRing"
            : IsPointerOver ? "Workspace.DividerStrong"
            : "Workspace.Divider";
        if (DrawHandleOnly)
            token = IsPointerOver || _dragging ? "Workspace.Accent" : "Workspace.Line.Strong";
        if (!this.TryFindResource(token, ActualThemeVariant, out object? value) || value is not IBrush brush) return;

        if (DrawHandleOnly)
        {
            Rect handle = HandleBounds(Bounds.Size, Orientation);
            if (handle.Width > 0 && handle.Height > 0)
                context.DrawRectangle(brush, null, new RoundedRect(handle,
                    Math.Min(GripThickness / 2, DesignTokenRuntime.Current(ActualThemeVariant).Shape.MicroDip)));
            return;
        }

        bool horizontal = Orientation == Orientation.Horizontal;
        double length = horizontal ? Bounds.Width : Bounds.Height;
        double thickness = horizontal ? Bounds.Height : Bounds.Width;
        double line = IsFocused ? 2 : 1;
        double center = Math.Max(0, (thickness - line) / 2);
        context.FillRectangle(brush, horizontal ? new Rect(0, center, length, line) : new Rect(center, 0, line, length));

        double pillLength = Math.Min(WorkspaceMetrics.InputHeight, Math.Max(0, length - WorkspaceMetrics.Space16));
        if (pillLength <= 0) return;
        double pillThickness = IsFocused ? 3 : 2;
        double along = (length - pillLength) / 2;
        double across = (thickness - pillThickness) / 2;
        Rect pill = horizontal ? new Rect(along, across, pillLength, pillThickness) : new Rect(across, along, pillThickness, pillLength);
        context.DrawRectangle(brush, null, new RoundedRect(pill, pillThickness / 2));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEnabledProperty)
        {
            if (!IsEnabled) CancelDrag();
            if (this.IsAttachedToVisualTree()) ApplyCursor(force: true);
            else Cursor = null;
            InvalidateVisual();
        }
        else if (change.Property == IsFocusedProperty || change.Property == IsPointerOverProperty) InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!IsEffectivelyEnabled) return;
        if (ResizeMoved == null) { base.OnKeyDown(e); return; }
        if (e.KeyModifiers == KeyModifiers.None && IsFocused && !_dragOrigin.HasValue && ResizeKey?.Invoke(e.Key) == true)
            e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!IsEffectivelyEnabled) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || e.KeyModifiers != KeyModifiers.None && !(AllowShiftDrag && e.KeyModifiers == KeyModifiers.Shift)) return;
        ShiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        Focus(NavigationMethod.Pointer);
        if (e.ClickCount == 2 && ResetRequested is { } reset)
        {
            reset();
            e.Handled = true;
            return;
        }
        base.OnPointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (!IsEffectivelyEnabled) return;
        ShiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        base.OnPointerMoved(e);
    }

    protected override void OnDragStarted(VectorEventArgs e)
    {
        if (!IsEffectivelyEnabled) return;
        SetDragging(true);
        if (ResizeMoved == null) { base.OnDragStarted(e); return; }
        _dragOrigin = Offset();
        if (_dragOrigin.HasValue) ResizeStarted?.Invoke();
    }

    protected override void OnDragDelta(VectorEventArgs e)
    {
        if (!IsEffectivelyEnabled) return;
        if (ResizeMoved == null) { base.OnDragDelta(e); return; }
        if (_dragOrigin is not { } origin || Offset() is not { } offset) return;
        // Thumb measures from its original press in local coordinates. Compensate when layout moves the grip.
        ResizeMoved.Invoke(offset - origin + (Orientation == Orientation.Horizontal ? e.Vector.Y : e.Vector.X));
    }

    protected override void OnDragCompleted(VectorEventArgs e)
    {
        SetDragging(false);
        if (!IsEffectivelyEnabled) { _dragOrigin = null; return; }
        if (ResizeMoved == null) { base.OnDragCompleted(e); return; }
        if (!_dragOrigin.HasValue) return;
        _dragOrigin = null;
        ResizeCompleted?.Invoke();
    }

    private double? Offset() => TopLevel.GetTopLevel(this) is { } root && this.TranslatePoint(default, root) is { } point
        ? Orientation == Orientation.Horizontal ? point.Y : point.X
        : null;
}
