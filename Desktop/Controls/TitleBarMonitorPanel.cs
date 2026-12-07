using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

internal sealed class TitleBarMonitorPanel : StackPanel
{
    internal readonly record struct RateBlock(IoGraph Graph, TextBlock PrimaryWord, TextBlock PrimaryValue,
        TextBlock SecondaryWord, TextBlock SecondaryValue);

    internal StackPanel? Status { get; set; }
    internal RateBlock? Network { get; set; }
    internal RateBlock? Disk { get; set; }
    internal bool StackedRates { get; set; }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Size size = base.ArrangeOverride(finalSize);
        double? network = AlignRates(Network), disk = AlignRates(Disk);
        double? center = network is { } first && disk is { } second ? (first + second) / 2 : network ?? disk;
        if (Status is { IsVisible: true } status && center is { } y)
        {
            Rect bounds = status.Bounds;
            status.Arrange(new Rect(bounds.X, y - bounds.Height / 2, bounds.Width, bounds.Height));
        }
        return size;
    }

    private double? AlignRates(RateBlock? rates)
    {
        if (rates is not { } block) return null;
        if (!block.PrimaryValue.IsEffectivelyVisible
            || block.PrimaryValue.TranslatePoint(default, this) is not { } primaryOrigin
            || block.SecondaryValue.TranslatePoint(default, this) is not { } secondaryOrigin)
        {
            block.Graph.SetPlotRange(null);
            return null;
        }

        double primary = primaryOrigin.Y + Baseline(block.PrimaryValue);
        double secondary = secondaryOrigin.Y + Baseline(block.SecondaryValue);
        AlignWord(block.PrimaryWord, primary);
        AlignWord(block.SecondaryWord, secondary);
        TextBlock rate = block.PrimaryValue;
        double capHeight = CapHeight(new Typeface(rate.FontFamily, rate.FontStyle, rate.FontWeight, rate.FontStretch), rate.FontSize);
        block.Graph.SetPlotRange(!StackedRates && block.Graph.IsEffectivelyVisible
            && block.Graph.TranslatePoint(default, this) is { } graphOrigin
            ? (primary - graphOrigin.Y, capHeight)
            : null);
        // Center the status counters between the two rate lines below any heading.
        return (primary + secondary) / 2 - capHeight / 2;
    }

    private void AlignWord(TextBlock word, double baseline)
    {
        if (!word.IsVisible || word.GetVisualParent() is not { } cell
            || cell.TranslatePoint(default, this) is not { } origin) return;
        double offset = baseline - origin.Y - word.Bounds.Top - Baseline(word);
        // The direction and its value have different font sizes but share a baseline.
        if (word.RenderTransform is TranslateTransform transform) transform.Y = offset;
        else word.RenderTransform = new TranslateTransform(0, offset);
    }

    private static double Baseline(TextBlock text)
    {
        var layout = text.TextLayout;
        // TextBlock centers the layout vertically when the line box is clipped.
        double top = Math.Min(0, text.Bounds.Height - layout.Height) / 2;
        return top + layout.Baseline;
    }

    internal static double CapHeight(Typeface typeface, double fontSize)
    {
        GlyphTypeface face = typeface.GlyphTypeface;
        if (face.CharacterToGlyphMap.TryGetGlyph('H', out ushort glyph)
            && face.TryGetGlyphMetrics(glyph, out GlyphMetrics metrics) && metrics.YBearing > 0)
            return fontSize * metrics.YBearing / face.Metrics.DesignEmHeight;

        using TextLayout capital = new("H", typeface, fontSize, null);
        return capital.Extent > 0 ? capital.Extent : fontSize * 0.7;
    }
}
