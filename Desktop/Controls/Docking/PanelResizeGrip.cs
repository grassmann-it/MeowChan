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
    private double? _dragOrigin;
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
    }

    public Orientation Orientation
    {
        get => _orientation;
        set
        {
            if (_orientation == value) return;
            _orientation = value;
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
    public bool DrawHandleOnly { get; set; }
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
            token = IsPointerOver || _dragOrigin.HasValue ? "Workspace.Accent" : "Workspace.Line.Strong";
        if (!this.TryFindResource(token, ActualThemeVariant, out object? value) || value is not IBrush brush) return;

        bool horizontal = Orientation == Orientation.Horizontal;
        double length = horizontal ? Bounds.Width : Bounds.Height;
        double thickness = horizontal ? Bounds.Height : Bounds.Width;
        if (!DrawHandleOnly)
        {
            double line = IsFocused ? 2 : 1;
            context.FillRectangle(brush, horizontal ? new Rect(0, 0, length, line) : new Rect(0, 0, line, length));
        }

        double pillLength = Math.Min(WorkspaceMetrics.InputHeight, Math.Max(0, length - WorkspaceMetrics.Space16));
        if (pillLength <= 0) return;
        double pillThickness = IsFocused && !DrawHandleOnly ? 3 : 2;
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
            if (!IsEnabled) _dragOrigin = null;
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
        if (ResizeMoved == null) { base.OnDragStarted(e); return; }
        _dragOrigin = Offset();
        if (DrawHandleOnly) InvalidateVisual();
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
        if (!IsEffectivelyEnabled) { _dragOrigin = null; return; }
        if (ResizeMoved == null) { base.OnDragCompleted(e); return; }
        if (!_dragOrigin.HasValue) return;
        _dragOrigin = null;
        if (DrawHandleOnly) InvalidateVisual();
        ResizeCompleted?.Invoke();
    }

    private double? Offset() => TopLevel.GetTopLevel(this) is { } root && this.TranslatePoint(default, root) is { } point
        ? Orientation == Orientation.Horizontal ? point.Y : point.X
        : null;
}
