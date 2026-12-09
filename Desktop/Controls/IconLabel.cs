using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>A leading icon slot and a text field, with an optional trailing icon.</summary>
internal class IconLabel : Panel
{
    public static readonly StyledProperty<double> LabelGapProperty =
        AvaloniaProperty.Register<IconLabel, double>(nameof(LabelGap), WorkspaceMetrics.IconTextGap);

    public static readonly StyledProperty<bool> ReserveCompactMenuSlotsProperty =
        AvaloniaProperty.Register<IconLabel, bool>(nameof(ReserveCompactMenuSlots));

    static IconLabel() => AffectsMeasure<IconLabel>(LabelGapProperty, ReserveCompactMenuSlotsProperty);

    private bool _showLabel = true;
    private bool _textFirst;
    private Control? _tipOwner;
    private IDisposable? _tip;
    private string? _tipText;
    private IDisposable? _hiddenLabel;
    private Size? _naturalTextSize;
    private double _textMeasureScale;
    private bool _fitHostUpdateQueued;

    // The TabItem template supplies a Viewbox and a header presenter as its two children.
    public IconLabel() => UseLayoutRounding = false;

    internal IconLabel(Control icon, TextBlock label, bool wrap = false, Control? trailingIcon = null) : this()
    {
        label.UseLayoutRounding = false;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.TextAlignment = TextAlignment.Center;
        label.MaxLines = wrap ? 2 : 1;
        label.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.PropertyChanged += OnLabelMetricsChanged;
        Children.Add(new Viewbox { Child = icon, UseLayoutRounding = false, IsHitTestVisible = false });
        Children.Add(label);
        if (trailingIcon != null) Children.Add(trailingIcon);
    }

    public double LabelGap { get => GetValue(LabelGapProperty); set => SetValue(LabelGapProperty, value); }
    public bool ReserveCompactMenuSlots { get => GetValue(ReserveCompactMenuSlotsProperty); set => SetValue(ReserveCompactMenuSlotsProperty, value); }
    public bool SlotThenCenter { get; set; }
    internal bool TextFirst
    {
        get => _textFirst;
        set
        {
            if (_textFirst == value) return;
            _textFirst = value;
            InvalidateArrange();
        }
    }
    internal double IconOnlyBelowWidth { get; init; }
    internal Thickness LabelInset { get; init; }
    internal Control Icon { get => IconSlot.Child!; set => IconSlot.Child = value; }
    internal TextBlock Label => (TextBlock)Children[1];
    internal string Text { get => Label.Text ?? string.Empty; set => Label.Text = value; }
    internal double? FixedSlotWidth { get; init; }
    internal double SlotWidth => FixedSlotWidth ?? (IconSlot.Child is IconGlyph glyph && WorkspaceIcons.IsChevron(glyph.Role)
        ? glyph.SlotSize : SlotForFont(Children[1].GetValue(TextElement.FontSizeProperty)));
    internal double LabelWidth => NaturalTextSize().Width + LeadingGap;

    internal bool ShowLabel
    {
        get => _showLabel;
        set
        {
            if (_showLabel == value) return;
            _showLabel = value;
            InvalidateMeasure();
        }
    }

    internal static bool IsTextMetricProperty(AvaloniaProperty property) =>
        property == TextBlock.TextProperty || property == TextBlock.FontFamilyProperty
        || property == TextBlock.FontSizeProperty || property == TextBlock.FontStyleProperty
        || property == TextBlock.FontWeightProperty || property == TextBlock.FontStretchProperty
        || property == TextBlock.FontFeaturesProperty || property == TextBlock.LetterSpacingProperty
        || property == FlowDirectionProperty || property == TextBlock.LineHeightProperty;

    private void OnLabelMetricsChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (!IsTextMetricProperty(change.Property) && change.Property != TextBlock.PaddingProperty) return;
        _naturalTextSize = null;
        if (this.FindLogicalAncestorOfType<ActionToolBar>() is { } bar)
        {
            if (change.Property == TextBlock.TextProperty) bar.InvalidateLabelWidths();
            else bar.InvalidateActionMetrics();
        }
        if (!_fitHostUpdateQueued
            && this.GetVisualAncestors().FirstOrDefault(ancestor => ancestor is ILabelFitHost) is Layoutable host)
        {
            // A compact item can keep the same desired size when its text changes.
            _fitHostUpdateQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _fitHostUpdateQueued = false;
                if (host.IsVisualAncestorOf(this)) host.InvalidateMeasure();
            }, DispatcherPriority.Loaded);
        }
    }

    internal double MeasureLabelWidth() => NaturalTextSize().Width + LabelGap;

    internal double WidthForLabel(bool showLabel)
    {
        Control? trailing = Children.Count > 2 ? Children[2] : null;
        if (!showLabel && UsesCompactMenuSlots(trailing))
            return WorkspaceMetrics.InputHeight + WorkspaceMetrics.ChevronCompact;
        trailing?.Measure(Size.Infinity);
        double icon = IconSlot.IsVisible ? SlotWidth : 0;
        double tail = trailing == null ? 0 : trailing.DesiredSize.Width + LabelGap;
        return icon + tail + (showLabel ? LabelWidth + LabelInset.Left + LabelInset.Right : 0);
    }

    private Size NaturalTextSize()
    {
        Control label = Children[1];
        if (!label.IsVisible) return default;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        if (_naturalTextSize is { } cached && _textMeasureScale == scale) return cached;
        label.Measure(Size.Infinity);
        if (!label.IsVisible) return default;
        _textMeasureScale = scale;
        Size size = label.DesiredSize;
        _naturalTextSize = size;
        return size;
    }

    internal Viewbox IconSlot => (Viewbox)Children[0];
    private bool _labelFits;

    protected override Size MeasureOverride(Size availableSize)
    {
        Control label = Children[1];
        Control? trailing = Children.Count > 2 && Children[2].IsVisible ? Children[2] : null;
        trailing?.Measure(availableSize);
        double slot = IconSlot.IsVisible ? SlotWidth : 0;
        IconSlot.Measure(new Size(slot, slot));
        if ((!ShowLabel || !label.IsVisible) && UsesCompactMenuSlots(trailing))
            return new Size(WorkspaceMetrics.InputHeight + WorkspaceMetrics.ChevronCompact,
                Math.Max(slot, WorkspaceMetrics.ChevronCompact));
        double trailingWidth = trailing is null ? 0 : trailing.DesiredSize.Width + LabelGap;
        Size natural = label is TextBlock ? NaturalTextSize() : default;
        double labelInset = LabelInset.Left + LabelInset.Right;
        double labelNeed = slot + natural.Width + LeadingGap + trailingWidth + labelInset;
        _labelFits = ShowLabel && label.IsVisible && (IconOnlyBelowWidth == 0
            || availableSize.Width >= Math.Max(IconOnlyBelowWidth, labelNeed));
        double inset = _labelFits ? labelInset : 0;
        double labelSpace = Math.Max(0, availableSize.Width - slot - trailingWidth - inset - LeadingGap);
        if (_labelFits)
        {
            bool constrained = label is not TextBlock || labelSpace < natural.Width || availableSize.Height < natural.Height;
            label.Measure(constrained ? new Size(labelSpace, availableSize.Height) : Size.Infinity);
        }
        else if (label.IsVisible && !label.IsMeasureValid)
        {
            label.Measure(Size.Infinity);
        }
        if (_labelFits)
        {
            _hiddenLabel?.Dispose();
            _hiddenLabel = null;
        }
        else _hiddenLabel ??= label.SetValue(OpacityProperty, 0, BindingPriority.Animation);
        double labelHeight = _labelFits ? label.DesiredSize.Height : natural.Height;
        double height = Math.Max(slot, Math.Max(labelHeight, trailing?.DesiredSize.Height ?? 0));
        return new Size(slot + (_labelFits ? label.DesiredSize.Width + LeadingGap : 0) + trailingWidth + inset, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control label = Children[1];
        Control? trailing = Children.Count > 2 && Children[2].IsVisible ? Children[2] : null;
        if ((!ShowLabel || !label.IsVisible) && UsesCompactMenuSlots(trailing))
        {
            double iconSize = IconSlot.IsVisible ? SlotWidth : 0;
            double leftEdge = (finalSize.Width - WorkspaceMetrics.InputHeight - WorkspaceMetrics.ChevronCompact) / 2;
            double middle = finalSize.Height / 2;
            IconSlot.Arrange(new Rect(leftEdge + (WorkspaceMetrics.InputHeight - iconSize) / 2, middle - iconSize / 2,
                iconSize, iconSize));
            label.Arrange(default);
            trailing!.Arrange(new Rect(leftEdge + WorkspaceMetrics.InputHeight, middle - WorkspaceMetrics.ChevronCompact / 2,
                WorkspaceMetrics.ChevronCompact, WorkspaceMetrics.ChevronCompact));
            UpdateTooltip((label as TextBlock)?.Text);
            return finalSize;
        }
        double trailingWidth = trailing is null ? 0 : trailing.DesiredSize.Width + LabelGap;
        double slot = IconSlot.IsVisible ? SlotWidth : 0;
        double left = _labelFits ? LabelInset.Left : 0;
        double right = _labelFits ? LabelInset.Right : 0;
        double room = Math.Max(0, finalSize.Width - left - right - slot - trailingWidth - LeadingGap);
        bool fill = SlotThenCenter && _labelFits;
        double textWidth = _labelFits ? (fill ? room : Math.Min(room, label.DesiredSize.Width)) : 0;
        double contentWidth = slot + (_labelFits ? LeadingGap + textWidth : 0) + trailingWidth;
        double scale = LayoutHelper.GetLayoutScale(this);
        double Round(double offset) => LayoutHelper.RoundLayoutValue(offset, scale);
        double x = Round(left + (fill ? 0 : (finalSize.Width - left - right - contentWidth) / 2));
        double centerY = Round(finalSize.Height / 2);
        double labelStart = TextFirst ? x : x + slot + LeadingGap;
        double iconStart = TextFirst && _labelFits ? x + textWidth + LeadingGap : x;
        IconSlot.Arrange(new Rect(Round(iconStart), centerY - slot / 2, slot, slot));
        double textHeight = label.DesiredSize.Height;
        label.Arrange(_labelFits ? new Rect(Round(labelStart), centerY - textHeight / 2, textWidth, textHeight) : default);
        if (trailing != null)
            trailing.Arrange(new Rect(Round(x + contentWidth - trailing.DesiredSize.Width), centerY - trailing.DesiredSize.Height / 2,
                trailing.DesiredSize.Width, trailing.DesiredSize.Height));

        TextBlock? text = label as TextBlock ?? (label as ContentPresenter)?.Child as TextBlock;
        bool trimmed = text != null && (!_labelFits || textWidth == 0 || text.TextLayout.TextLines.Any(line => line.HasCollapsed));
        UpdateTooltip(trimmed ? text?.Text : null);
        return finalSize;
    }

    private bool UsesCompactMenuSlots(Control? trailing) =>
        ReserveCompactMenuSlots && trailing is IconGlyph { Role: WorkspaceIcons.ChevronDown or WorkspaceIcons.ChevronUp };

    private double LeadingGap => IconSlot.IsVisible ? LabelGap : 0;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _tipOwner = this.GetVisualAncestors().OfType<ContentControl>().FirstOrDefault();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UpdateTooltip(null);
        _tipOwner = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateTooltip(string? text)
    {
        if (_tipOwner is null || _tipText == text) return;
        _tip?.Dispose();
        _tipText = text;
        // Shortcut and status tooltips set by the owner take precedence.
        _tip = string.IsNullOrEmpty(text) ? null : _tipOwner.SetValue(ToolTip.TipProperty, text, BindingPriority.Style);
    }

    internal static double SlotForFont(double fontSize) => fontSize switch
    {
        <= 12 => WorkspaceMetrics.IconCompact,
        <= 13 => WorkspaceMetrics.IconNormal,
        <= 15 => WorkspaceMetrics.IconLarge,
        _ => WorkspaceMetrics.IconTitle
    };
}
