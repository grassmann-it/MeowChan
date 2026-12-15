using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>Right-aligned count in a slot measured independently of the current value.</summary>
internal sealed class TitleBarCount : TemplatedControl
{
    private static readonly FontFeatureCollection TabularFigures = FontFeatureCollection.Parse("tnum");
    private const string OverflowText = "999+";

    static TitleBarCount()
    {
        AffectsMeasure<TitleBarCount>(FontFamilyProperty, FontSizeProperty, FontStyleProperty, FontWeightProperty, FontStretchProperty);
        AffectsRender<TitleBarCount>(TextElement.ForegroundProperty);
    }

    public TitleBarCount()
    {
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ThemeRuntime.FollowApplied(this, () =>
        {
            InvalidateMeasure();
            InvalidateVisual();
        });
    }

    internal string Text { get; private set; } = "–";

    internal void SetCount(long? count)
    {
        string text = count > 999 ? OverflowText : count?.ToString(CultureInfo.InvariantCulture) ?? "–";
        if (Text == text) return;
        Text = text;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        using TextLayout reserve = Shape(OverflowText);
        using TextLayout suffix = Shape("+");
        // A custom UI font may lack tnum. Also reserve the widest possible triplet with that font.
        double digitWidth = 0;
        for (char digit = '0'; digit <= '9'; digit++)
        {
            using TextLayout layout = Shape(digit.ToString());
            digitWidth = Math.Max(digitWidth, layout.Width);
        }
        return new Size(Math.Ceiling(Math.Max(3 * digitWidth + suffix.Width, reserve.Width)), Math.Ceiling(reserve.Height));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        using TextLayout layout = Shape(Text);
        double capHeight = TitleBarMonitorPanel.CapHeight(Typeface, FontSize);
        double top = (Bounds.Height + capHeight) / 2 - layout.Baseline;
        layout.Draw(context, new Point(Bounds.Width - layout.Width, top));
    }

    private Typeface Typeface => new(FontFamily, FontStyle, FontWeight, FontStretch);

    private TextLayout Shape(string text) => new(text, Typeface, FontSize, Foreground, fontFeatures: TabularFigures);
}
