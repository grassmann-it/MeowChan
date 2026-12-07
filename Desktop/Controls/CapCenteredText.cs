using System;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace MeowChan.Desktop.Controls;

/// <summary>Centers a pill's single line on the midpoint of the font's capitals.</summary>
internal sealed class CapCenteredText : AvaloniaObject
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<CapCenteredText, TextBlock, bool>("Enabled");

    private static readonly ConditionalWeakTable<TextBlock, Alignment> Alignments = new();

    static CapCenteredText() => EnabledProperty.Changed.AddClassHandler<TextBlock>((text, _) =>
    {
        if (GetEnabled(text))
        {
            Alignments.GetValue(text, block => new Alignment(block));
        }
        else if (Alignments.TryGetValue(text, out Alignment? alignment))
        {
            alignment.Remove();
            Alignments.Remove(text);
        }
    });

    public static bool GetEnabled(TextBlock text) => text.GetValue(EnabledProperty);
    public static void SetEnabled(TextBlock text, bool value) => text.SetValue(EnabledProperty, value);

    private sealed class Alignment
    {
        private readonly TextBlock _text;
        private readonly TranslateTransform _offset = new();
        private TextLayout? _layout;
        private double _height;

        internal Alignment(TextBlock text)
        {
            _text = text;
            text.RenderTransform = _offset;
            text.LayoutUpdated += Update;
        }

        internal void Remove()
        {
            _text.LayoutUpdated -= Update;
            if (ReferenceEquals(_text.RenderTransform, _offset)) _text.ClearValue(Visual.RenderTransformProperty);
        }

        private void Update(object? sender, EventArgs e)
        {
            if (!_text.IsEffectivelyVisible || _text.Bounds.Height <= 0) return;
            TextLayout layout = _text.TextLayout;
            double height = _text.Bounds.Height;
            if (ReferenceEquals(layout, _layout) && height == _height) return;
            _layout = layout;
            _height = height;
            if (layout.TextLines.Count != 1)
            {
                _offset.Y = 0;
                return;
            }
            var typeface = new Typeface(_text.FontFamily, _text.FontStyle, _text.FontWeight, _text.FontStretch);
            _offset.Y = (Math.Max(height, layout.Height) + TitleBarMonitorPanel.CapHeight(typeface, _text.FontSize)) / 2
                - layout.Baseline;
        }
    }
}
