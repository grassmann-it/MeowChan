using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// A panel that decides which <see cref="GalleryToolbarActionContent"/> labels of its buttons show. A content whose label width changed
/// while the label is hidden (its own size did not change then) asks the nearest host to measure again.
/// </summary>
internal interface ILabelFitHost { }

/// <summary>
/// The action row of a details panel (Downloads inspector; Tom 05.12.2026: "labels beside the icons while there is room"). One row,
/// never wrapped, with the bar gap of the toolbars between its items. Three steps in a fixed order, decided from measured widths
/// (no width constants per language), so the same state at the same width always gives the same row:
/// <list type="number">
/// <item>Room for everything: every action shows icon and label, and the <see cref="OptionalProperty"/> actions (those the "More"
/// menu of the row also carries) stand on the row with their labels.</item>
/// <item>Less room: the optional actions go back to "More", the last one first.</item>
/// <item>Still less: labels go, from the last action of the row to the first; the icon stays, tooltip and accessible name keep
/// naming it.</item>
/// </list>
/// Optional actions with an icon-and-label presentation compete at their icon width. The row spends the remaining room on labels
/// in order. The standing actions never leave the row: the owner keeps few enough that their icons fit its narrowest width.
/// </summary>
/// <remarks>
/// A label is a <see cref="GalleryToolbarActionContent"/> (the gallery toolbar's icon and label): it measures its text also while hidden,
/// so no pass has to show a label to learn its width. An item may be a button or a panel of buttons (a group that shows and hides as one).
/// The row owns <c>IsVisible</c> of its optional items; their owner states availability with <see cref="OfferedProperty"/> and gives the
/// menu entry of the same action the opposite visibility (<see cref="OnRow"/>).
/// </remarks>
public sealed class ActionLabelRow : Panel, ILabelFitHost
{
    /// <summary>The gap between two items: the toolbars' item gap (Workspace.Space.BarGap).</summary>
    public const double ItemGap = ActionToolBarPanel.ItemGap;

    /// <summary>The item also has an entry in the row's "More" menu and stands on the row while its compact presentation fits.</summary>
    public static readonly AttachedProperty<bool> OptionalProperty =
        AvaloniaProperty.RegisterAttached<ActionLabelRow, Control, bool>("Optional");
    public static bool GetOptional(Control item) => item.GetValue(OptionalProperty);
    public static void SetOptional(Control item, bool optional) => item.SetValue(OptionalProperty, optional);

    /// <summary>Whether the state offers an optional item at all (the selection has such an action). The row then decides whether it shows.</summary>
    public static readonly AttachedProperty<bool> OfferedProperty =
        AvaloniaProperty.RegisterAttached<ActionLabelRow, Control, bool>("Offered", true);
    public static bool GetOffered(Control item) => item.GetValue(OfferedProperty);
    public static void SetOffered(Control item, bool offered) => item.SetValue(OfferedProperty, offered);

    // The width an optional item had when it last stood on the row. A parked item is invisible and has no size, so the decision whether
    // it fits uses this width; without one the item comes back once to be measured (ActionToolBarPanel keeps its BarWidth the same way).
    private static readonly AttachedProperty<double> RowWidthProperty =
        AvaloniaProperty.RegisterAttached<ActionLabelRow, Control, double>("RowWidth", double.NaN);
    private static readonly AttachedProperty<double> OptionalLabelWidthProperty =
        AvaloniaProperty.RegisterAttached<ActionLabelRow, Control, double>("OptionalLabelWidth");

    private bool _preferOptionalLabels;
    internal bool PreferOptionalLabels
    {
        get => _preferOptionalLabels;
        set
        {
            if (_preferOptionalLabels == value) return;
            _preferOptionalLabels = value;
            InvalidateMeasure();
        }
    }

    internal event EventHandler? ProjectionChanged;
    internal Func<bool>? HoldProjection { get; set; }
    internal IReadOnlyList<Control> TrailingActions { get; set; } = [];

    static ActionLabelRow()
    {
        OptionalProperty.Changed.AddClassHandler<Control>((item, _) => (item.Parent as ActionLabelRow)?.InvalidateMeasure());
        OfferedProperty.Changed.AddClassHandler<Control>((item, _) =>
        {
            // Not offered is a state, not a layout result: the item goes at once, so nothing reads a stale "on the row" before the next pass.
            ActionLabelRow? row = item.Parent as ActionLabelRow;
            if (GetOptional(item) && !GetOffered(item) && item.IsVisible)
            {
                if (row != null) row.Park(item);
                else item.IsVisible = false;
            }
            row?.InvalidateMeasure();
        });
    }

    public ActionLabelRow() => ActualThemeVariantChanged += (_, _) => ForgetOptionalWidths();

    /// <summary>Whether an optional item stands on the row now. Its entry in "More" is shown exactly when this is false.</summary>
    public static bool OnRow(Control item) => item.IsVisible;

    /// <summary>The label text of an optional item changed: its remembered width no longer holds.</summary>
    public static void ForgetWidth(Control item)
    {
        item.ClearValue(RowWidthProperty);
        (item.Parent as ActionLabelRow)?.InvalidateMeasure();
    }

    /// <summary>Clears every remembered optional width so the next measure learns current theme, density or font metrics.</summary>
    public void ForgetOptionalWidths()
    {
        bool any = false;
        foreach (Control child in Children)
        {
            if (!GetOptional(child) || double.IsNaN(child.GetValue(RowWidthProperty))) continue;
            child.ClearValue(RowWidthProperty);
            any = true;
        }
        if (any) InvalidateMeasure();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextElement.FontFamilyProperty
            || change.Property == TextElement.FontSizeProperty
            || change.Property == TextElement.FontStyleProperty
            || change.Property == TextElement.FontWeightProperty
            || change.Property == TextElement.FontStretchProperty)
            ForgetOptionalWidths();
    }

    // Takes an optional item off the row. Keyboard focus inside it moves to the next standing item after it (the "More" button that
    // carries the action from now on) or, when none follows (e.g. a board hides "More"), to the nearest preceding standing item instead
    // of being dropped; a focus the user moved elsewhere in the meantime wins.
    private void Park(Control item)
    {
        Control? successor = null;
        NavigationMethod method = NavigationMethod.Unspecified;
        if (item.IsKeyboardFocusWithin)
        {
            method = WorkspaceFocusInput.ForTransfer(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control);
            int index = Children.IndexOf(item);
            for (int next = index + 1; next < Children.Count && successor == null; next++)
                successor = FindFocusableStanding(Children[next]);
            for (int prev = index - 1; prev >= 0 && successor == null; prev--)
                successor = FindFocusableStanding(Children[prev]);
        }
        item.IsVisible = false;
        if (successor == null) return;
        Dispatcher.UIThread.Post(() =>
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            object? current = topLevel?.FocusManager?.GetFocusedElement();
            if ((current == null || ReferenceEquals(current, item) || ReferenceEquals(current, topLevel))
                && successor.IsEffectivelyVisible && successor.IsEffectivelyEnabled)
                successor.Focus(method);
        }, DispatcherPriority.Loaded);
    }

    private static Control? FindFocusableStanding(Control candidate)
    {
        if (!candidate.IsVisible || GetOptional(candidate)) return null;
        if (candidate is { IsEffectivelyEnabled: true, Focusable: true }) return candidate;
        if (candidate is Panel group)
            for (int i = group.Children.Count - 1; i >= 0; i--)
                if (FindFocusableStanding(group.Children[i]) is { } nested) return nested;
        return null;
    }

    private readonly List<GalleryToolbarActionContent> _slots = new();
    private readonly List<GalleryToolbarActionContent> _own = new();
    private readonly List<double> _slotWidths = new();
    private double[] _compact = Array.Empty<double>();
    private double[] _optionalLabels = Array.Empty<double>();
    private bool[] _optional = Array.Empty<bool>();
    private bool[] _visible = Array.Empty<bool>();
    private bool[] _parked = Array.Empty<bool>();
    private bool[] _labels = Array.Empty<bool>();

    /// <summary>The labels shown now, in row order (tests and smokes).</summary>
    internal IReadOnlyList<bool> ShownLabels
    {
        get
        {
            List<bool> shown = new();
            List<GalleryToolbarActionContent> labels = new();
            foreach (Control child in Children)
                if (child.IsVisible) CollectLabels(child, labels);
            foreach (GalleryToolbarActionContent label in labels) shown.Add(label.ShowLabel);
            return shown;
        }
    }

    private static void CollectLabels(Control item, List<GalleryToolbarActionContent> into)
    {
        if (item is ContentControl { Content: GalleryToolbarActionContent content }) into.Add(content);
        else if (item is Panel group)
            foreach (Control inner in group.Children)
                if (inner.IsVisible) CollectLabels(inner, into);
    }

    // Opacity carries the label state, which layout does not watch: every element from the content up to the item measures again
    // (along the visual tree, and along the logical one for a button whose template is not applied yet).
    private void SetLabel(GalleryToolbarActionContent content, bool show)
    {
        content.ShowLabel = show;
        for (Visual? current = content; current != null && !ReferenceEquals(current, this); current = current.GetVisualParent())
            if (current is Layoutable element) element.InvalidateMeasure();
        for (StyledElement? current = content; current != null && !ReferenceEquals(current, this); current = current.Parent)
            if (current is Layoutable element) element.InvalidateMeasure();
    }

    /// <summary>For a row of individual buttons, keep secondary icons before spending room on labels.</summary>
    internal bool FitLabelsBeforeOverflow { get; init; }

    private readonly List<(Button Button, GalleryToolbarActionContent? Content, double Full, bool Offered)> _fitted = new();

    private Size MeasureCompactLabels(Size availableSize)
    {
        _fitted.Clear();
        foreach (Control child in Children)
        {
            if (child is not Button button) continue;
            bool offered = GetOptional(button) ? GetOffered(button) : button.IsVisible;
            GalleryToolbarActionContent? content = button.Content as GalleryToolbarActionContent;
            if (offered || content?.ReserveSlot == true)
                _fitted.Add((button, content, content?.FullLabelWidth ?? 0, offered));
        }
        if (_fitted.Count == 0) return default;

        const double iconWidth = WorkspaceMetrics.InputHeight;
        double used = _fitted.Count * (iconWidth + ItemGap) - ItemGap + _fitted.Sum(item => item.Full);
        double room = availableSize.Width;
        var primary = _fitted[0];
        if (_compact.Length < _fitted.Count) _compact = new double[_fitted.Count];
        double[] widths = _compact;
        for (int i = 0; i < _fitted.Count; i++) widths[i] = iconWidth + _fitted[i].Full;
        for (int i = _fitted.Count - 1; i > 0 && used > room; i--)
        {
            used -= _fitted[i].Full;
            widths[i] = iconWidth;
        }

        bool shortPrimary = used > room && primary.Content?.ShortText != null;
        if (shortPrimary)
        {
            double shortWidth = primary.Content!.ShortLabelWidth;
            used += shortWidth - primary.Full;
            widths[0] = iconWidth + shortWidth;
        }
        double iconOnlyWidth = used - widths[0] + iconWidth;
        if (used > room && iconOnlyWidth <= room)
        {
            used = iconOnlyWidth;
            widths[0] = iconWidth;
        }
        for (int i = _fitted.Count - 1; i > 0 && used > room; i--)
        {
            if (!GetOptional(_fitted[i].Button)) continue;
            used -= widths[i] + ItemGap;
            widths[i] = 0;
        }
        if (used > room)
        {
            used -= widths[0] - iconWidth;
            widths[0] = iconWidth;
        }

        for (int i = 0; i < _fitted.Count; i++)
        {
            var (button, content, _, offered) = _fitted[i];
            if (widths[i] == 0 || !offered)
            {
                if (button.IsVisible) Park(button);
                if (widths[i] > 0) used -= widths[i] + ItemGap;
                continue;
            }
            button.IsVisible = true;
            if (content != null)
            {
                content.UseShortLabel(i == 0 && shortPrimary);
                bool show = widths[i] > iconWidth;
                if (content.ShowLabel != show) SetLabel(content, show);
            }
            button.Width = widths[i];
            button.Measure(Size.Infinity);
        }
        ProjectionChanged?.Invoke(this, EventArgs.Empty);
        return new Size(used, iconWidth);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (HoldProjection?.Invoke() == true) return MeasureVisibleActions();
        if (FitLabelsBeforeOverflow) return MeasureCompactLabels(availableSize);
        int count = Children.Count;
        if (_compact.Length < count)
        {
            int size = Math.Max(count, 8);
            _compact = new double[size]; _optionalLabels = new double[size];
            _optional = new bool[size]; _visible = new bool[size]; _parked = new bool[size];
        }
        Size unbounded = new(double.PositiveInfinity, double.PositiveInfinity);
        // The decision depends on widths only, never on what is shown now, so the first pass settles it. A second pass measures what the
        // first one changed; a third one is needed only when an optional item came back with another width than the remembered one.
        bool projectionChanged = false;
        for (int pass = 0; pass < 3; pass++)
        {
            bool fitOptionalIcons = false;
            _slots.Clear();
            _slotWidths.Clear();
            for (int i = 0; i < count; i++)
            {
                Control child = Children[i];
                bool optional = _optional[i] = GetOptional(child);
                if (optional)
                {
                    bool offered = GetOffered(child);
                    double known = child.GetValue(RowWidthProperty);
                    if (!offered) { if (child.IsVisible) Park(child); }
                    else if (!child.IsVisible && double.IsNaN(known))
                    {
                        child.IsVisible = true;
                        projectionChanged = true;
                    }
                    if (child.IsVisible)
                    {
                        _own.Clear();
                        CollectLabels(child, _own);
                        child.Measure(unbounded);
                        known = Math.Max(child.MinWidth + child.Margin.Left + child.Margin.Right,
                            child.DesiredSize.Width - _own.Where(label => label.ShowLabel).Sum(label => label.LabelWidth));
                        child.SetValue(RowWidthProperty, known);
                        child.SetValue(OptionalLabelWidthProperty, _own.Sum(label => label.LabelWidth));
                    }
                    _visible[i] = offered && !double.IsNaN(known);
                    _compact[i] = _visible[i] ? known : 0;
                    _optionalLabels[i] = _visible[i] ? child.GetValue(OptionalLabelWidthProperty) : 0;
                    if (PreferOptionalLabels) _compact[i] += _optionalLabels[i];
                    else fitOptionalIcons |= _optionalLabels[i] > 0;
                    continue;
                }
                child.Measure(unbounded);
                _visible[i] = child.IsVisible;
                double compact = child.DesiredSize.Width;
                if (child.IsVisible)
                {
                    int first = _slots.Count;
                    CollectLabels(child, _slots);
                    for (int slot = first; slot < _slots.Count; slot++)
                    {
                        _slotWidths.Add(_slots[slot].LabelWidth);
                        if (_slots[slot].ShowLabel) compact -= _slots[slot].LabelWidth;
                    }
                }
                _compact[i] = child.IsVisible ? Math.Max(child.MinWidth + child.Margin.Left + child.Margin.Right, compact) : 0;
            }
            int labels = _slots.Count + count;
            if (_labels.Length < labels) _labels = new bool[Math.Max(labels, 8)];
            ActionLabelPlan.Resolve(count, _compact, _optional, _visible, _slotWidths, availableSize.Width, ItemGap,
                _labels, _parked, fitOptionalIcons ? _optionalLabels : null);

            bool changed = false;
            for (int slot = 0; slot < _slots.Count; slot++)
            {
                bool show = _labels[slot];
                if (_slots[slot].ShowLabel == show) continue;
                SetLabel(_slots[slot], show);
                changed = true;
            }
            for (int i = 0; i < count; i++)
            {
                if (!_optional[i]) continue;
                Control child = Children[i];
                bool show = _visible[i] && !_parked[i];
                if (child.IsVisible != show)
                {
                    if (show) child.IsVisible = true;
                    else Park(child);
                    projectionChanged = changed = true;
                }
                if (!show) continue;
                _own.Clear();
                CollectLabels(child, _own);
                foreach (GalleryToolbarActionContent label in _own)
                {
                    bool showLabel = PreferOptionalLabels || _labels[_slots.Count + i];
                    if (label.ShowLabel == showLabel) continue;
                    SetLabel(label, showLabel);
                    changed = true;
                }
            }
            if (!changed) break;
        }

        Size measured = MeasureVisibleActions();
        if (projectionChanged) ProjectionChanged?.Invoke(this, EventArgs.Empty);
        return measured;
    }

    private Size MeasureVisibleActions()
    {
        double width = 0, height = 0;
        int shown = 0;
        foreach (Control child in Children)
        {
            child.Measure(Size.Infinity);
            if (!child.IsVisible) continue;
            width += child.DesiredSize.Width + (shown++ > 0 ? ItemGap : 0);
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double right = finalSize.Width;
        for (int index = TrailingActions.Count - 1; index >= 0; index--)
        {
            Control child = TrailingActions[index];
            if (!child.IsVisible) continue;
            right -= child.DesiredSize.Width;
            child.Arrange(new Rect(right, 0, child.DesiredSize.Width, finalSize.Height));
            right -= ItemGap;
        }
        double x = 0;
        bool first = true;
        foreach (Control child in Children)
        {
            if (!child.IsVisible || TrailingActions.Contains(child)) continue;
            if (!first) x += ItemGap;
            first = false;
            double width = child.DesiredSize.Width;
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}

/// <summary>The pure decision of an <see cref="ActionLabelRow"/>: which labels show and which optional items stay under "More".</summary>
public static class ActionLabelPlan
{
    // Layout rounding: a row that fits to the half pixel fits.
    private const double Tolerance = 0.5;

    /// <summary>
    /// <paramref name="compact"/> is each item's width without labels (for an optional item its full width with label),
    /// <paramref name="labelWidths"/> the extra width of each label of the visible standing items in row order.
    /// <paramref name="labels"/> gets one entry per label (shown or not), <paramref name="parked"/> one per item (true: an optional
    /// item that stays under "More"). Labels are given room in row order and stop at the first one that does not fit. Optional items
    /// are considered only when every label shows, in row order, and stop at the first one that does not fit
    /// (the tail rule of <see cref="ActionOverflowLayout"/>, allocation-free).
    /// An unbounded width shows everything.
    /// </summary>
    public static void Resolve(int count, double[] compact, bool[] optional, bool[] visible, IReadOnlyList<double> labelWidths,
        double available, double gap, bool[] labels, bool[] parked, double[]? optionalLabels = null)
    {
        bool unbounded = double.IsPositiveInfinity(available);
        double used = 0;
        int standing = 0;
        for (int i = 0; i < count; i++)
        {
            if (!visible[i] || optional[i]) continue;
            used += compact[i] + (standing++ > 0 ? gap : 0);
        }
        if (optionalLabels != null)
        {
            // Fit optional icons in order until the first overflow, then spend surplus on labels.
            bool overflow = false;
            for (int i = 0; i < count; i++)
            {
                parked[i] = false;
                if (!visible[i] || !optional[i]) continue;
                double cost = compact[i] + (standing > 0 ? gap : 0);
                overflow = overflow || used + cost > available + Tolerance;
                parked[i] = overflow;
                if (overflow) continue;
                used += cost;
                standing++;
            }
        }
        bool allLabels = true;
        for (int slot = 0; slot < labelWidths.Count; slot++)
        {
            bool fits = (allLabels || optionalLabels != null) && (unbounded || used + labelWidths[slot] <= available + Tolerance);
            labels[slot] = fits;
            if (fits) used += labelWidths[slot];
            else allLabels = false;
        }
        if (optionalLabels != null)
        {
            for (int i = 0; i < count; i++)
            {
                bool fits = visible[i] && optional[i] && !parked[i] && used + optionalLabels[i] <= available + Tolerance;
                labels[labelWidths.Count + i] = fits;
                if (fits) used += optionalLabels[i];
            }
            return;
        }

        // The optional items race for the room the standing ones left, by the toolbars' tail rule: in order, and what does not fit
        // (along with every later optional item) stays under "More", without allocating scratch arrays.
        double room = unbounded ? double.PositiveInfinity : available - used + Tolerance;
        double optionalWidth = 0;
        bool lead = standing > 0;
        bool spilling = !allLabels;
        for (int i = 0; i < count; i++)
        {
            if (!visible[i] || !optional[i]) { parked[i] = false; continue; }
            double width = compact[i] + (lead ? gap : 0);
            lead = true;
            if (spilling || optionalWidth + width > room) { parked[i] = true; spilling = true; }
            else { parked[i] = false; optionalWidth += width; }
        }
    }
}
