using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

internal sealed class GalleryToolbarPanel : GeometricCenterPanel, ILabelFitHost
{
    private const double RegionGap = WorkspaceMetrics.Space8;
    private bool _wrap;
    private bool _wrapEdges;
    private Button? _optionalAction;
    private Action<bool>? _showOptionalAction;
    private Func<bool>? _keepOptionalAction;
    private bool _optionalActionOffered;
    private double _optionalActionWidth;

    internal void ConfigureOptionalAction(Button action, Action<bool> show, Func<bool> keep)
    {
        _optionalAction = action;
        _showOptionalAction = show;
        _keepOptionalAction = keep;
        action.PropertyChanged += (_, e) =>
        {
            if (e.Property == Button.FontSizeProperty || e.Property == Button.FontFamilyProperty) InvalidateOptionalActionWidth();
        };
    }

    internal void OfferOptionalAction(bool offered)
    {
        if (_optionalActionOffered == offered) return;
        _optionalActionOffered = offered;
        if (!offered) _showOptionalAction?.Invoke(false);
        InvalidateMeasure();
    }

    internal void InvalidateOptionalActionWidth()
    {
        _optionalActionWidth = 0;
        InvalidateMeasure();
    }

    internal bool WrapWhenNarrow { get; init; }

    /// <summary>
    /// With <see cref="WrapWhenNarrow"/>: also wrap as soon as the pager cannot stand on the bar's geometric centre between the two edge
    /// regions (each needs half the bar minus half the pager minus the gap), instead of letting the pager dodge sideways.
    /// </summary>
    internal bool WrapToKeepCentre { get; init; }

    protected override Size MeasureOverride(Size availableSize)
    {
        Size size = base.MeasureOverride(availableSize);
        if (Children.Count < 3) return size;

        Control right = Children[2];
        // Every fitted label of the right region: the action buttons' contents and the labelled Layout and slideshow buttons (Tom, 06.12.2026:
        // the pager stays on the toolbar's centre in every mode, so whatever carries a label gives it up before the pager moves).
        GalleryToolbarActionContent[] Labels() => right.GetLogicalDescendants().OfType<GalleryToolbarActionContent>()
            .Where(label => label.IsEffectivelyVisible).ToArray();
        // Recover the icon-only width from either presentation. Keep pagination centred with an 8 DIP gap on each
        // side, then use the same budget on every measure so the result is independent of previous window sizes.
        double sideRoom = (availableSize.Width - Children[1].DesiredSize.Width) / 2 - RegionGap;
        if (_optionalActionOffered && double.IsFinite(sideRoom) && _optionalAction is { } action && _keepOptionalAction?.Invoke() != true)
        {
            if (!action.IsVisible && _optionalActionWidth == 0)
            {
                _showOptionalAction!(true);
                size = base.MeasureOverride(availableSize);
            }
            if (action.IsVisible) _optionalActionWidth = action.DesiredSize.Width + RegionGap;
            double minimalWidth = right.DesiredSize.Width - Labels().Where(label => label.ShowLabel).Sum(label => label.LabelWidth);
            if (!action.IsVisible) minimalWidth += _optionalActionWidth;
            bool fits = minimalWidth <= sideRoom;
            if (action.IsVisible != fits)
            {
                _showOptionalAction!(fits);
                size = base.MeasureOverride(availableSize);
            }
        }
        var labels = Labels();
        double iconWidth = right.DesiredSize.Width - labels.Where(label => label.ShowLabel).Sum(label => label.LabelWidth);
        double labelRoom = sideRoom >= Children[0].DesiredSize.Width ? sideRoom - iconWidth : 0;

        bool changed = false;
        foreach (var label in labels)
        {
            bool show = label.AllowLabel && labelRoom >= label.LabelWidth;
            if (show) labelRoom -= label.LabelWidth;
            if (label.ShowLabel == show) continue;
            label.ShowLabel = show;
            // Remeasure only when the presentation changes. Both modes use the same controls, including the tooltip anchor.
            for (Visual? current = label; current != null && current != this; current = current.GetVisualParent())
                if (current is Layoutable element) element.InvalidateMeasure();
            changed = true;
        }
        if (changed) size = base.MeasureOverride(availableSize);
        double edges = Children[0].DesiredSize.Width + Children[2].DesiredSize.Width;
        double sideBudget = (availableSize.Width - Children[1].DesiredSize.Width) / 2 - RegionGap;
        bool centreDodges = WrapToKeepCentre && (Children[0].DesiredSize.Width > sideBudget || Children[2].DesiredSize.Width > sideBudget);
        _wrap = WrapWhenNarrow && (centreDodges || edges + Children[1].DesiredSize.Width + 2 * RegionGap > availableSize.Width);
        _wrapEdges = _wrap && edges + RegionGap > availableSize.Width;
        KeyboardNavigation.SetTabIndex(Children[1], _wrap ? 2 : 1);
        KeyboardNavigation.SetTabIndex(right, _wrap ? 1 : 2);
        if (!_wrap) return size;
        double height = _wrapEdges
            ? Children[0].DesiredSize.Height + Children[2].DesiredSize.Height + 2 * RegionGap
            : Math.Max(Children[0].DesiredSize.Height, Children[2].DesiredSize.Height) + RegionGap;
        return new Size(size.Width, height + Children[1].DesiredSize.Height);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_wrap) return base.ArrangeOverride(finalSize);
        Control left = Children[0], center = Children[1], right = Children[2];
        double rightY = _wrapEdges ? left.DesiredSize.Height + RegionGap : 0;
        double centerY = Math.Max(left.DesiredSize.Height, rightY + right.DesiredSize.Height) + RegionGap;
        double centerWidth = Math.Min(center.DesiredSize.Width, finalSize.Width);
        double rightWidth = Math.Min(right.DesiredSize.Width, finalSize.Width);
        left.Arrange(new Rect(0, 0, Math.Min(left.DesiredSize.Width, finalSize.Width), left.DesiredSize.Height));
        right.Arrange(new Rect(finalSize.Width - rightWidth, rightY, rightWidth, right.DesiredSize.Height));
        center.Arrange(new Rect((finalSize.Width - centerWidth) / 2, centerY, centerWidth, center.DesiredSize.Height));
        return finalSize;
    }
}

/// <summary>
/// Icon and label of an action whose label a panel shows only while there is room (<see cref="ILabelFitHost"/>: the gallery toolbar and
/// the details action row). The label is measured also while hidden, so the panel knows its width without showing it first.
/// </summary>
internal sealed class GalleryToolbarActionContent : Panel
{
    private readonly TextBlock _label = new() { Classes = { "panel-action-label" }, IsHitTestVisible = false, Opacity = 0 };

    internal GalleryToolbarActionContent(Control icon, string text)
    {
        IsHitTestVisible = false;
        _label.Text = text;
        AutomationProperties.SetAccessibilityView(_label, AccessibilityView.Raw);
        Children.Add(icon);
        Children.Add(_label);
    }

    /// <summary>Gap between icon and label in dip (a multiple of 4).</summary>
    internal double LabelGap { get; init; } = WorkspaceMetrics.Space4;
    /// <summary>False while the owner wants the icon alone whatever the room (the compact toolbar); the panel never shows the label then.</summary>
    internal bool AllowLabel
    {
        get => _allowLabel;
        set { if (_allowLabel == value) return; _allowLabel = value; if (!value) ShowLabel = false; InvalidateMeasure(); }
    }
    private bool _allowLabel = true;

    internal string Text { get => _label.Text ?? string.Empty; set => _label.Text = value; }
    internal double LabelWidth { get; private set; }
    internal bool ShowLabel
    {
        get => _label.Opacity == 1;
        set => _label.Opacity = value ? 1 : 0;
    }
    internal Control Icon { get => Children[0]; set => Children[0] = value; }

    protected override Size MeasureOverride(Size availableSize)
    {
        Control icon = Icon;
        icon.Measure(Size.Infinity);
        _label.Measure(Size.Infinity);
        double width = _label.DesiredSize.Width + LabelGap;
        if (LabelWidth != width)
        {
            LabelWidth = width;
            // The label may be hidden, so this content's own size did not change: tell the panel that fits the labels (gallery toolbar,
            // details action row) that the width it decides on is another one now.
            foreach (Visual ancestor in this.GetVisualAncestors())
                if (ancestor is ILabelFitHost and Layoutable host) { host.InvalidateMeasure(); break; }
        }
        return new Size(icon.DesiredSize.Width + (ShowLabel ? LabelWidth : 0),
            Math.Max(icon.DesiredSize.Height, _label.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control icon = Icon;
        Size size = icon.DesiredSize;
        icon.Arrange(new Rect(new Point(0, (finalSize.Height - size.Height) / 2), size));
        Size text = _label.DesiredSize;
        _label.Arrange(ShowLabel ? new Rect(new Point(size.Width + LabelGap, (finalSize.Height - text.Height) / 2), text) : default);
        return finalSize;
    }
}
