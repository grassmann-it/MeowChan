using System;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>Reserves a trailing chevron slot while preserving the button's content presenter and chrome.</summary>
internal sealed class FlyoutButtonPresenter : ContentPresenter
{
    protected override Type StyleKeyOverride => typeof(ContentPresenter);

    private IconGlyph? _chevron;
    private Button? _owner;
    private double _segmentWidth;
    private bool _compact;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TemplatedParent is Button owner && UsesFlyoutPresentation(owner))
        {
            _owner = owner;
            owner.PropertyChanged += OnButtonChanged;
            owner.Classes.CollectionChanged += OnButtonClassesChanged;
            InvalidateMeasure();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_owner is { } owner)
        {
            owner.PropertyChanged -= OnButtonChanged;
            owner.Classes.CollectionChanged -= OnButtonClassesChanged;
            _owner = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void OnButtonChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (ActionToolBar.IsFlyoutProperty(change.Property) || change.Property == ActionToolBar.IsActionItemProperty)
            InvalidateMeasure();
    }

    private void OnButtonClassesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_chevron is not { IsVisible: true } || TemplatedParent is not Button button) return;
        UpdateDirection(button);
        if (_compact != IsCompact(button)) InvalidateMeasure();
    }

    private bool IsCompact(Button button) =>
        Child is IconGlyph or PathIcon || button.Classes.Contains("icon-only")
        || button.Classes.Contains(WorkspaceIcons.SquareClass)
        || (!button.Classes.Contains(ActionToolBarPanel.ReducedPseudoClass)
            && (button.Classes.Contains("bar-label-compact") || button.Classes.Contains("bar-icons-only")));

    private static bool UsesFlyoutPresentation(Button button) =>
        button is DropDownButton or SplitMenuButton || button.GetValue(ActionToolBar.IsActionItemProperty);

    protected override Size MeasureOverride(Size availableSize)
    {
        _segmentWidth = 0;
        if (TemplatedParent is not Button button
            || !UsesFlyoutPresentation(button)
            || !ActionToolBar.ShowsFlyoutChevron(button))
        {
            if (_chevron != null) _chevron.IsVisible = false;
            return base.MeasureOverride(availableSize);
        }

        _compact = IsCompact(button);

        // Existing content templates may already supply the shared glyph.
        if (Child is IconGlyph { Role: WorkspaceIcons.ChevronDown or WorkspaceIcons.ChevronUp }
            || Child?.GetVisualDescendants().OfType<IconGlyph>()
                .Any(icon => icon.IsVisible && (icon.Role is WorkspaceIcons.ChevronDown or WorkspaceIcons.ChevronUp)) == true)
        {
            if (_chevron != null) _chevron.IsVisible = false;
            return base.MeasureOverride(availableSize);
        }

        if (_chevron == null)
        {
            _chevron = WorkspaceIcons.CreateChevron();
            _chevron.Name = "PART_FlyoutChevron";
            LogicalChildren.Add(_chevron);
            VisualChildren.Add(_chevron);
        }
        _chevron.IsVisible = true;
        _chevron.SlotSize = _compact ? WorkspaceMetrics.ChevronCompact : WorkspaceMetrics.ChevronNormal;
        UpdateDirection(button);
        _chevron.Measure(availableSize);

        _segmentWidth = _chevron.SlotSize + (Child != null && !_compact ? WorkspaceMetrics.IconTextGap : 0);
        Size content = base.MeasureOverride(availableSize.WithWidth(Math.Max(0, availableSize.Width - _segmentWidth)));
        double height = _chevron.DesiredSize.Height + Padding.Top + Padding.Bottom + BorderThickness.Top + BorderThickness.Bottom;
        double faceWidth = _compact
            ? Math.Max(content.Width, WorkspaceMetrics.InputHeight + Padding.Left + Padding.Right + BorderThickness.Left + BorderThickness.Right)
            : content.Width;
        return new Size(faceWidth + _segmentWidth, Math.Max(content.Height, height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_segmentWidth == 0) return base.ArrangeOverride(finalSize);

        Rect inner = new Rect(finalSize).Deflate(Padding + BorderThickness);
        double contentWidth = Math.Max(0, inner.Width - _segmentWidth);
        if (!_compact && HorizontalContentAlignment != HorizontalAlignment.Stretch)
            contentWidth = Math.Min(contentWidth, Child?.DesiredSize.Width ?? 0);
        double spare = Math.Max(0, inner.Width - contentWidth - _segmentWidth);
        double x = inner.X + (HorizontalContentAlignment switch
        {
            HorizontalAlignment.Center => spare / 2,
            HorizontalAlignment.Right => spare,
            _ => 0
        });
        if (Child is { } child)
        {
            double childWidth = _compact ? Math.Min(contentWidth, child.DesiredSize.Width) : contentWidth;
            double childX = _compact ? x + (contentWidth - childWidth) / 2 : x;
            double contentHeight = VerticalContentAlignment == VerticalAlignment.Stretch
                ? inner.Height : Math.Min(inner.Height, child.DesiredSize.Height);
            double y = inner.Y + (VerticalContentAlignment switch
            {
                VerticalAlignment.Center => (inner.Height - contentHeight) / 2,
                VerticalAlignment.Bottom => inner.Height - contentHeight,
                _ => 0
            });
            child.Arrange(new Rect(childX, y, childWidth, contentHeight));
        }
        IconGlyph chevron = _chevron!;
        chevron.Arrange(new Rect(x + contentWidth + _segmentWidth - chevron.SlotSize, inner.Y,
            chevron.SlotSize, inner.Height));
        return finalSize;
    }

    private void UpdateDirection(Button button) =>
        _chevron!.Role = button.Classes.Contains(":flyout-open") || button.Classes.Contains("popup-open")
            ? WorkspaceIcons.ChevronUp : WorkspaceIcons.ChevronDown;
}
