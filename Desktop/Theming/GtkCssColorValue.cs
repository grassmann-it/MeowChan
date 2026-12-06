using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

internal readonly record struct GtkCssColor(double R, double G, double B, double A = 1)
{
    internal Color Opaque => Color.FromRgb(Channel(R), Channel(G), Channel(B));

    internal Color CompositeOver(Color backdrop) => Color.FromRgb(
        Channel(R * A + backdrop.R / 255.0 * (1 - A)),
        Channel(G * A + backdrop.G / 255.0 * (1 - A)),
        Channel(B * A + backdrop.B / 255.0 * (1 - A)));

    internal GtkCssColor Mix(GtkCssColor other, double amount) => new(
        Unit(R + (other.R - R) * amount), Unit(G + (other.G - G) * amount),
        Unit(B + (other.B - B) * amount), Unit(A + (other.A - A) * amount));

    internal GtkCssColor Shade(double factor)
    {
        double min = Math.Min(R, Math.Min(G, B));
        double max = Math.Max(R, Math.Max(G, B));
        double lightness = (min + max) / 2;
        double delta = max - min;
        if (delta == 0) return FromHsl(0, 0, Unit(lightness * factor), A);

        double saturation = delta / (1 - Math.Abs(2 * lightness - 1));
        double hue = max == R ? (G - B) / delta
            : max == G ? (B - R) / delta + 2 : (R - G) / delta + 4;
        return FromHsl(60 * hue, Unit(saturation * factor), Unit(lightness * factor), A);
    }

    internal static GtkCssColor FromHsl(double hue, double saturation, double lightness, double alpha)
    {
        hue = (hue % 360 + 360) % 360 / 30;
        double chroma = saturation * Math.Min(lightness, 1 - lightness);
        return new(Component(0), Component(8), Component(4), alpha);

        double Component(double offset)
        {
            double position = (offset + hue) % 12;
            return lightness - chroma * Math.Clamp(Math.Min(position - 3, 9 - position), -1, 1);
        }
    }

    internal static double Unit(double value) => Math.Clamp(value, 0, 1);
    private static byte Channel(double value) => (byte)Math.Round(Unit(value) * 255, MidpointRounding.AwayFromZero);
}

/// <summary>Evaluates the small, bounded color grammar shared by GTK named colors and libadwaita variables.</summary>
internal sealed class GtkCssColorValue(IReadOnlyDictionary<string, string> definitions)
{
    internal const int MaximumDepth = 4;
    private readonly HashSet<string> _resolving = new(StringComparer.Ordinal);

    internal GtkCssColor? Resolve(string name) => Reference(name, 0);

    private GtkCssColor? Reference(string name, int depth)
    {
        if (depth > MaximumDepth || !definitions.TryGetValue(name, out string? expression) || !_resolving.Add(name))
            return null;
        try { return Evaluate(expression.AsSpan(), depth); }
        finally { _resolving.Remove(name); }
    }

    private GtkCssColor? Evaluate(ReadOnlySpan<char> value, int depth)
    {
        value = value.Trim();
        if (value.IsEmpty || depth > MaximumDepth) return null;
        if (value[0] == '#') return Hex(value[1..]);
        if (value[0] == '@' && IsName(value[1..])) return Reference(value.ToString(), depth + 1);

        int open = value.IndexOf('(');
        if (open < 0) return Named(value);
        if (depth == MaximumDepth || value[^1] != ')') return null;
        ReadOnlySpan<char> args = value[(open + 1)..^1];

        return value[..open].ToString().ToLowerInvariant() switch
        {
            "rgb" or "rgba" => Components(args, hsl: false),
            "hsl" or "hsla" => Components(args, hsl: true),
            "var" => Variable(args, depth + 1),
            "alpha" => Transform(args, depth + 1, "alpha"),
            "mix" => Transform(args, depth + 1, "mix"),
            "shade" => Transform(args, depth + 1, "shade"),
            "lighter" => Evaluate(args, depth + 1)?.Shade(1.3),
            "darker" => Evaluate(args, depth + 1)?.Shade(0.7),
            _ => null
        };
    }

    private GtkCssColor? Variable(ReadOnlySpan<char> args, int depth)
    {
        int comma = args.IndexOf(',');
        ReadOnlySpan<char> name = (comma < 0 ? args : args[..comma]).Trim();
        if (!name.StartsWith("--", StringComparison.Ordinal) || !IsName(name[2..])) return null;
        return Reference(name.ToString(), depth) ?? (comma < 0 ? null : Evaluate(args[(comma + 1)..], depth));
    }

    private GtkCssColor? Transform(ReadOnlySpan<char> args, int depth, string operation)
    {
        Span<Range> parts = stackalloc Range[3];
        int count = SplitCommas(args, parts);
        if (count != (operation == "mix" ? 3 : 2)
            || !TryNumber(args[parts[count - 1]], out double factor) || Math.Abs(factor) > 1024
            || Evaluate(args[parts[0]], depth) is not { } first)
            return null;

        return operation switch
        {
            "alpha" => first with { A = GtkCssColor.Unit(first.A * factor) },
            "shade" => first.Shade(factor),
            _ => Evaluate(args[parts[1]], depth) is { } second ? first.Mix(second, factor) : null
        };
    }

    private static GtkCssColor? Components(ReadOnlySpan<char> args, bool hsl)
    {
        Span<Range> parts = stackalloc Range[4];
        bool legacy = args.Contains(',');
        int count = legacy ? SplitCommas(args, parts) : SplitComponents(args, parts);
        if (count is not (3 or 4)) return null;

        double alpha = 1;
        if (count == 4 && !TryComponent(args[parts[3]], 1, false, out alpha)) return null;
        if (hsl)
        {
            if (!TryHue(args[parts[0]], out double hue)
                || !TryComponent(args[parts[1]], 1, true, out double saturation)
                || !TryComponent(args[parts[2]], 1, true, out double lightness)) return null;
            return GtkCssColor.FromHsl(hue, saturation, lightness, alpha);
        }

        if (!TryComponent(args[parts[0]], 255, false, out double red)
            || !TryComponent(args[parts[1]], 255, false, out double green)
            || !TryComponent(args[parts[2]], 255, false, out double blue)) return null;
        return new GtkCssColor(red, green, blue, alpha);
    }

    private static int SplitComponents(ReadOnlySpan<char> text, Span<Range> parts)
    {
        int count = 0, position = 0;
        bool alpha = false;
        while (position < text.Length)
        {
            char current = text[position];
            if (char.IsWhiteSpace(current)) { position++; continue; }
            if (current == '/' && count == 3 && !alpha) { alpha = true; position++; continue; }
            if (count == parts.Length || (count == 3 && !alpha) || current == '/') return -1;

            int start = position;
            while (position < text.Length && !char.IsWhiteSpace(text[position]) && text[position] != '/') position++;
            parts[count++] = start..position;
        }

        return alpha && count != 4 ? -1 : count;
    }

    private static int SplitCommas(ReadOnlySpan<char> text, Span<Range> parts)
    {
        int count = 0, start = 0, parentheses = 0;
        for (int i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(': parentheses++; break;
                case ')': if (--parentheses < 0) return -1; break;
                case ',' when parentheses == 0:
                    if (count == parts.Length - 1) return -1;
                    parts[count++] = start..i;
                    start = i + 1;
                    break;
            }
        }

        if (parentheses != 0) return -1;
        parts[count++] = start..text.Length;
        return count;
    }

    private static bool TryComponent(ReadOnlySpan<char> text, double divisor, bool requirePercent, out double value)
    {
        text = text.Trim();
        bool percent = text.EndsWith("%", StringComparison.Ordinal);
        if (percent) { divisor = 100; text = text[..^1]; }
        bool valid = TryNumber(text, out value) && (!requirePercent || percent);
        value = GtkCssColor.Unit(value / divisor);
        return valid;
    }

    private static bool TryHue(ReadOnlySpan<char> text, out double hue)
    {
        text = text.Trim();
        double factor = 1;
        if (text.EndsWith("turn", StringComparison.OrdinalIgnoreCase)) { factor = 360; text = text[..^4]; }
        else if (text.EndsWith("grad", StringComparison.OrdinalIgnoreCase)) { factor = 0.9; text = text[..^4]; }
        else if (text.EndsWith("rad", StringComparison.OrdinalIgnoreCase)) { factor = 180 / Math.PI; text = text[..^3]; }
        else if (text.EndsWith("deg", StringComparison.OrdinalIgnoreCase)) text = text[..^3];
        bool valid = TryNumber(text, out hue);
        hue = hue % (360 / factor) * factor;
        return valid;
    }

    private static bool TryNumber(ReadOnlySpan<char> text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static GtkCssColor? Hex(ReadOnlySpan<char> text)
    {
        int digits = text.Length;
        if (digits is not (3 or 4 or 6 or 8)
            || !uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint raw))
            return null;

        bool shortHex = digits < 5;
        int bits = shortHex ? 4 : 8;
        uint mask = shortHex ? 15u : 255u;
        uint alpha = digits is 4 or 8 ? Take() : mask;
        uint blue = Take();
        uint green = Take();
        return new GtkCssColor(raw / (double)mask, green / (double)mask, blue / (double)mask, alpha / (double)mask);

        uint Take()
        {
            uint channel = raw & mask;
            raw >>= bits;
            return channel;
        }
    }

    private static GtkCssColor? Named(ReadOnlySpan<char> text)
    {
        if (text.Equals("transparent", StringComparison.OrdinalIgnoreCase)) return new GtkCssColor(0, 0, 0, 0);
        if (text.Equals("rebeccapurple", StringComparison.OrdinalIgnoreCase)) return Hex("663399");
        foreach (char character in text)
            if (!char.IsAsciiLetter(character)) return null;
        string name = text.ToString().ToLowerInvariant().Replace("grey", "gray", StringComparison.Ordinal);
        return Color.TryParse(name, out Color color)
            ? new GtkCssColor(color.R / 255.0, color.G / 255.0, color.B / 255.0, color.A / 255.0)
            : null;
    }

    internal static bool IsNameChar(char character) => char.IsAsciiLetterOrDigit(character) || character is '_' or '-';

    internal static bool IsName(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return false;
        foreach (char character in text)
            if (!IsNameChar(character)) return false;
        return true;
    }
}
