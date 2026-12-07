using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// A text that is never narrower than a reserved sample text in its own font (<see cref="ReserveText"/> and optional
/// <see cref="ReserveTexts"/>), so a counter in front of buttons ("1 selected" → "1,234 selected") does not push the buttons along
/// while its number or status variant grows within the reserved samples. Without any sample it is an ordinary <see cref="TextBlock"/> (same styles).
/// </summary>
public sealed class ReservedTextBlock : TextBlock
{
    /// <summary>The widest text the block keeps room for, e.g. the counter with four digits.</summary>
    public static readonly StyledProperty<string?> ReserveTextProperty =
        AvaloniaProperty.Register<ReservedTextBlock, string?>(nameof(ReserveText));

    /// <summary>Additional candidate texts the block keeps room for alongside <see cref="ReserveText"/>, e.g. longer localized status variants.</summary>
    public static readonly StyledProperty<IReadOnlyList<string>?> ReserveTextsProperty =
        AvaloniaProperty.Register<ReservedTextBlock, IReadOnlyList<string>?>(nameof(ReserveTexts));

    static ReservedTextBlock() => AffectsMeasure<ReservedTextBlock>(ReserveTextProperty, ReserveTextsProperty);

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <inheritdoc cref="ReserveTextProperty"/>
    public string? ReserveText
    {
        get => GetValue(ReserveTextProperty);
        set => SetValue(ReserveTextProperty, value);
    }

    /// <inheritdoc cref="ReserveTextsProperty"/>
    public IReadOnlyList<string>? ReserveTexts
    {
        get => GetValue(ReserveTextsProperty);
        set => SetValue(ReserveTextsProperty, value);
    }

    // A detached text in the same font measures each sample (the block's own text layout always lays out its own text).
    private readonly TextBlock _sample = new();
    private readonly Dictionary<string, double> _sampleWidths = new(StringComparer.Ordinal);

    protected override Size MeasureOverride(Size availableSize)
    {
        Size size = base.MeasureOverride(availableSize);
        bool hasPrimary = !string.IsNullOrEmpty(ReserveText);
        IReadOnlyList<string>? extras = ReserveTexts;
        bool hasExtras = extras is { Count: > 0 };
        if (!hasPrimary && !hasExtras) return size;

        _sample.FontFamily = FontFamily; _sample.FontSize = FontSize; _sample.FontWeight = FontWeight; _sample.FontStyle = FontStyle;
        _sample.FontStretch = FontStretch; _sample.FontFeatures = FontFeatures; _sample.LetterSpacing = LetterSpacing;
        _sample.FlowDirection = FlowDirection;
        if (!_sample.IsMeasureValid) _sampleWidths.Clear();

        double width = size.Width;
        if (hasPrimary) width = Math.Max(width, MeasureSampleWidth(ReserveText!));
        if (hasExtras)
        {
            for (int i = 0; i < extras!.Count; i++)
            {
                string candidate = extras[i];
                if (!string.IsNullOrEmpty(candidate)) width = Math.Max(width, MeasureSampleWidth(candidate));
            }
        }
        return new Size(double.IsFinite(availableSize.Width) ? Math.Min(width, availableSize.Width) : width, size.Height);
    }

    private double MeasureSampleWidth(string text)
    {
        if (!_sampleWidths.TryGetValue(text, out double width))
        {
            _sample.Text = text;
            _sample.Measure(Size.Infinity);
            width = Math.Ceiling(_sample.DesiredSize.Width);
            if (_sampleWidths.Count >= 64) _sampleWidths.Clear();
            _sampleWidths[text] = width;
        }
        return width + Padding.Left + Padding.Right;
    }
}
