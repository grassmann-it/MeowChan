using MeowChan.Desktop.Localization;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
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
    private double _optionalActionScale;
    private Control? _labelRegion;
    private GalleryToolbarActionContent[] _labels = [];
    private readonly List<Panel> _labelPanels = [];
    private readonly List<ContentControl> _labelOwners = [];
    private bool _labelsDirty = true;

    private void AttachLabels(Control right)
    {
        if (!_labelsDirty && ReferenceEquals(right, _labelRegion)) return;
        DetachLabels();
        _labelRegion = right;
        _labelsDirty = false;
        ILogical[] descendants = right.GetSelfAndLogicalDescendants().ToArray();
        _labels = descendants.OfType<GalleryToolbarActionContent>()
            .OrderByDescending(label => label.FindLogicalAncestorOfType<Button>()?.Name == "GalleryToggleContext").ToArray();
        foreach (ILogical node in descendants)
        {
            if (node is Panel panel)
            {
                _labelPanels.Add(panel);
                panel.Children.CollectionChanged += OnLabelChildrenChanged;
            }
            if (node is ContentControl owner)
            {
                _labelOwners.Add(owner);
                owner.PropertyChanged += OnLabelOwnerChanged;
            }
        }
        _optionalActionWidth = 0;
    }

    private void DetachLabels()
    {
        foreach (Panel panel in _labelPanels) panel.Children.CollectionChanged -= OnLabelChildrenChanged;
        foreach (ContentControl owner in _labelOwners) owner.PropertyChanged -= OnLabelOwnerChanged;
        _labelPanels.Clear();
        _labelOwners.Clear();
        _labels = [];
        _labelRegion = null;
        _labelsDirty = true;
    }

    private void OnLabelChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) => DirtyLabels();
    private void OnLabelOwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ContentControl.ContentProperty) DirtyLabels();
    }

    private void DirtyLabels()
    {
        _labelsDirty = true;
        InvalidateMeasure();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachLabels();
        base.OnDetachedFromVisualTree(e);
    }

    private double RemovableLabelWidth()
    {
        double width = 0;
        foreach (GalleryToolbarActionContent label in _labels)
        {
            if (!label.ShowLabel || !label.IsEffectivelyVisible) continue;
            double removable = label.LabelWidth;
            if (label.FindLogicalAncestorOfType<Button>() is { } button)
            {
                // Removing a label can leave the button at its styled minimum width.
                double minimum = Math.Max(button.MinWidth, double.IsNaN(button.Width) ? 0 : button.Width)
                    + button.Margin.Left + button.Margin.Right;
                removable = Math.Min(removable, Math.Max(0, button.DesiredSize.Width - minimum));
            }
            width += removable;
        }
        return width;
    }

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
        AttachLabels(right);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        if (_optionalActionScale != scale)
        {
            _optionalActionScale = scale;
            _optionalActionWidth = 0;
        }
        // Recover the icon-only width from either presentation and budget room around the centred pager.
        double sideRoom = (availableSize.Width - Children[1].DesiredSize.Width) / 2 - RegionGap;
        if (_optionalActionOffered && double.IsFinite(sideRoom) && _optionalAction is { } action && _keepOptionalAction?.Invoke() != true)
        {
            if (!action.IsVisible && _optionalActionWidth == 0)
            {
                _showOptionalAction!(true);
                InvalidateActionRegion(action);
                size = base.MeasureOverride(availableSize);
            }
            if (action.IsVisible)
            {
                double labelWidth = action.Content is GalleryToolbarActionContent { ShowLabel: true } content ? content.LabelWidth : 0;
                _optionalActionWidth = action.DesiredSize.Width - labelWidth + RegionGap;
            }
            double minimalWidth = right.DesiredSize.Width - RemovableLabelWidth();
            if (!action.IsVisible) minimalWidth += _optionalActionWidth;
            bool fits = minimalWidth <= sideRoom;
            if (action.IsVisible != fits)
            {
                _showOptionalAction!(fits);
                InvalidateActionRegion(action);
                size = base.MeasureOverride(availableSize);
            }
        }
        double iconWidth = right.DesiredSize.Width - RemovableLabelWidth();
        double labelRoom = sideRoom >= Children[0].DesiredSize.Width ? sideRoom - iconWidth : 0;

        bool changed = false;
        foreach (GalleryToolbarActionContent label in _labels)
        {
            if (!label.IsEffectivelyVisible) continue;
            double labelWidth = label.LabelWidth;
            // Button layout rounding can shift the recovered icon width when its label changes.
            double returnRoom = label.ShowLabel ? 0 : ToolbarLabelTiers.LabelReturnRoom;
            bool show = label.AllowLabel && labelRoom >= labelWidth + returnRoom;
            if (show) labelRoom -= labelWidth;
            if (label.ShowLabel == show) continue;
            label.ShowLabel = show;
            // Remeasure only when the presentation changes. Both modes use the same controls, including the tooltip anchor.
            InvalidateActionRegion(label);
            changed = true;
        }
        if (changed) size = base.MeasureOverride(availableSize);
        // A button at its styled minimum can absorb part of the label. Use the
        // remaining measured space after fitting the other actions.
        if (changed && sideRoom >= Children[0].DesiredSize.Width)
        {
            double remaining = sideRoom - right.DesiredSize.Width - ToolbarLabelTiers.LabelReturnRoom;
            bool recovered = false;
            foreach (GalleryToolbarActionContent label in _labels)
            {
                if (label.ShowLabel || !label.AllowLabel || !label.IsEffectivelyVisible || label.LabelWidth > remaining) continue;
                remaining -= label.LabelWidth;
                label.ShowLabel = true;
                InvalidateActionRegion(label);
                recovered = true;
            }
            if (recovered) size = base.MeasureOverride(availableSize);
        }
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

    private void InvalidateActionRegion(Control action)
    {
        // The visibility change invalidates the immediate parent. The action is nested inside the region measured by the toolbar.
        for (Visual? current = action; current != null && current != this; current = current.GetVisualParent())
            if (current is Layoutable element) element.InvalidateMeasure();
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
internal sealed class GalleryToolbarActionContent : IconLabel
{
    internal GalleryToolbarActionContent(Control icon, string text, Control? trailingIcon = null)
        : base(icon, new TextBlock { Text = text, Classes = { "panel-action-label" } }, trailingIcon: trailingIcon)
    {
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(Label, AccessibilityView.Raw);
        ShowLabel = false;
    }

    internal string? FullText { get; init; }
    internal string? ShortText { get; init; }
    // A later state may offer this action. Use its place when fitting labels so preceding buttons stay put.
    internal bool ReserveSlot { get; init; }
    internal IReadOnlyList<string> ReserveFull { get; init; } = [];
    internal IReadOnlyList<string> ReserveShort { get; init; } = [];

    internal double PreferredButtonWidth { get; init; }
    internal double FullLabelWidth => Math.Max(WidthFor(FullText ?? Text, ReserveFull), PreferredButtonWidth - WorkspaceMetrics.InputHeight);
    internal double ShortLabelWidth => WidthFor(ShortText ?? FullText ?? Text, ReserveShort);

    internal void UseShortLabel(bool useShort)
    {
        string? text = useShort ? ShortText : FullText;
        if (text != null && text != Text) Text = text;
    }

    private double WidthFor(string text, IReadOnlyList<string> reserve)
    {
        double width = Measure(text);
        foreach (string candidate in reserve) width = Math.Max(width, Measure(candidate));
        return Math.Ceiling(width + LabelGap);

        double Measure(string candidate) => new FormattedText(candidate, Texts.Culture, Label.FlowDirection,
            new Typeface(Label.FontFamily, Label.FontStyle, Label.FontWeight, Label.FontStretch),
            Label.FontSize, Label.Foreground).WidthIncludingTrailingWhitespace;
    }

    /// <summary>False while the owner chooses icon-only presentation for the compact toolbar.</summary>
    internal bool AllowLabel
    {
        get => _allowLabel;
        set
        {
            if (_allowLabel == value) return;
            _allowLabel = value;
            if (!value) ShowLabel = false;
            InvalidateMeasure();
        }
    }

    private bool _allowLabel = true;
}
