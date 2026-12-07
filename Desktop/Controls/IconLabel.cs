using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>A leading icon slot and a text field, with an optional trailing icon.</summary>
internal class IconLabel : Panel
{
    public static readonly StyledProperty<double> LabelGapProperty =
        AvaloniaProperty.Register<IconLabel, double>(nameof(LabelGap), WorkspaceMetrics.IconTextGap);

    static IconLabel() => AffectsMeasure<IconLabel>(LabelGapProperty);

    private bool _showLabel = true;
    private bool _textFirst;
    private Control? _tipOwner;
    private IDisposable? _tip;
    private string? _tipText;
    private IDisposable? _hiddenLabel;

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
        label.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty
                && this.GetVisualAncestors().OfType<Button>().FirstOrDefault()?.Parent is ActionToolBar toolbar)
                toolbar.InvalidateLabelWidths();
        };
        Children.Add(new Viewbox { Child = icon, UseLayoutRounding = false, IsHitTestVisible = false });
        Children.Add(label);
        if (trailingIcon != null) Children.Add(trailingIcon);
    }

    public double LabelGap { get => GetValue(LabelGapProperty); set => SetValue(LabelGapProperty, value); }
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
    internal double SlotWidth => IconSlot.Child is IconGlyph glyph && WorkspaceIcons.IsChevron(glyph.Role)
        ? glyph.SlotSize : SlotForFont(Children[1].GetValue(TextElement.FontSizeProperty));
    internal double LabelWidth { get; private set; }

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

    internal double MeasureLabelWidth()
    {
        Children[1].Measure(Size.Infinity);
        return Children[1].DesiredSize.Width + LabelGap;
    }

    private Viewbox IconSlot => (Viewbox)Children[0];
    private bool _labelFits;

    protected override Size MeasureOverride(Size availableSize)
    {
        Control label = Children[1];
        Control? trailing = Children.Count > 2 && Children[2].IsVisible ? Children[2] : null;
        trailing?.Measure(availableSize);
        double trailingWidth = trailing is null ? 0 : trailing.DesiredSize.Width + LabelGap;
        double slot = IconSlot.IsVisible ? SlotWidth : 0;
        IconSlot.Measure(new Size(slot, slot));
        double width = MeasureLabelWidth() - (slot > 0 ? 0 : LabelGap);
        if (LabelWidth != width)
        {
            LabelWidth = width;
            // A hidden label can change width without changing the content's desired size.
            if (this.GetVisualAncestors().FirstOrDefault(ancestor => ancestor is ILabelFitHost) is Layoutable host)
                host.InvalidateMeasure();
        }

        _labelFits = ShowLabel && label.IsVisible && (IconOnlyBelowWidth == 0
            || availableSize.Width >= Math.Max(IconOnlyBelowWidth, slot + width + trailingWidth + LabelInset.Left + LabelInset.Right));
        double inset = _labelFits ? LabelInset.Left + LabelInset.Right : 0;
        double labelSpace = Math.Max(0, availableSize.Width - slot - trailingWidth - inset - LeadingGap);
        if (_labelFits && (labelSpace < label.DesiredSize.Width || availableSize.Height < label.DesiredSize.Height))
            label.Measure(new Size(labelSpace, availableSize.Height));
        double height = Math.Max(slot, Math.Max(label.DesiredSize.Height, trailing?.DesiredSize.Height ?? 0));
        return new Size(slot + (_labelFits ? label.DesiredSize.Width + LeadingGap : 0) + trailingWidth + inset, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control label = Children[1];
        Control? trailing = Children.Count > 2 && Children[2].IsVisible ? Children[2] : null;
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
        if (_labelFits)
        {
            _hiddenLabel?.Dispose();
            _hiddenLabel = null;
        }
        else _hiddenLabel ??= label.SetValue(OpacityProperty, 0, BindingPriority.Animation);
        label.Arrange(_labelFits ? new Rect(Round(labelStart), centerY - textHeight / 2, textWidth, textHeight) : default);
        if (trailing != null)
            trailing.Arrange(new Rect(Round(x + contentWidth - trailing.DesiredSize.Width), centerY - trailing.DesiredSize.Height / 2,
                trailing.DesiredSize.Width, trailing.DesiredSize.Height));

        TextBlock? text = label as TextBlock ?? (label as ContentPresenter)?.Child as TextBlock;
        bool trimmed = text != null && (!_labelFits || textWidth == 0 || text.TextLayout.TextLines.Any(line => line.HasCollapsed));
        UpdateTooltip(trimmed ? text?.Text : null);
        return finalSize;
    }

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
