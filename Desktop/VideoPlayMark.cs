using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

/// <summary>
/// The size and place of the video play mark on a preview (pure functions, no control). The mark scales with the picture that is
/// really shown: <see cref="Ratio"/> of its shorter side, between <see cref="MinimumDiameter"/> and <see cref="MaximumDiameter"/>, and
/// never larger than that shorter side, so it cannot overflow a tiny picture. It sits on the centre of the shown picture, not of the
/// slot that holds it. The mark itself is never a click target (it is not hit-testable): the whole picture stays the target, which
/// keeps a circle of less than 24 dip, and any larger one, as easy to hit as the picture is.
/// </summary>
internal static class VideoPlayMark
{
    /// <summary>The diameter as a share of the picture's shorter side.</summary>
    internal const double Ratio = 0.45;
    /// <summary>The share on a dense surface (a filmstrip tile of 64 dip gets the smallest circle); the same limits apply.</summary>
    internal const double DenseRatio = 0.32;
    /// <summary>The smallest and the largest circle (dip); a picture shorter than the smallest gets a circle as small as its shorter side.</summary>
    internal const double MinimumDiameter = 20, MaximumDiameter = 44;
    /// <summary>The triangle's share of the circle, as the 44 dip badge had it (14 x 18 dip).</summary>
    internal const double GlyphWidthRatio = 14d / 44, GlyphHeightRatio = 18d / 44;

    /// <summary>The circle's diameter on a picture of this size; 0 when there is no usable picture.</summary>
    internal static double Diameter(Size picture) => Diameter(picture, Ratio);

    /// <summary>The circle's diameter at another share of the shorter side (<see cref="DenseRatio"/>); the limits stay.</summary>
    internal static double Diameter(Size picture, double ratio)
    {
        double shorter = Math.Min(picture.Width, picture.Height);
        if (!double.IsFinite(shorter) || shorter <= 0) return 0;
        return Math.Min(shorter, Math.Clamp(ratio * shorter, MinimumDiameter, MaximumDiameter));
    }

    // The look of the mark, shared with the media badges (MediaBadges.cs): the one place that holds the colours of the dark, theme-independent
    // overlay (palette item 4), so the badges add no colour of their own. Brushes are immutable and need no render platform.
    /// <summary>The dark disc (about 80 percent of 0D1016) and the ring around it (70 percent white).</summary>
    internal static readonly Color DiscColor = Color.FromArgb(205, 13, 16, 22), RingColor = Color.FromArgb(180, 255, 255, 255);
    internal static readonly IBrush DiscBrush = new ImmutableSolidColorBrush(DiscColor);
    internal static readonly IBrush RingBrush = new ImmutableSolidColorBrush(RingColor);
    /// <summary>The glyph and text on the disc.</summary>
    internal static readonly IBrush GlyphBrush = Brushes.White;

    internal static bool IsHighContrast(Control? owner = null)
    {
        if (owner != null && TopLevel.GetTopLevel(owner)?.Classes.Contains("high-contrast") == true) return true;
        try { return Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High; }
        catch { return false; }
    }

    internal static IBrush ResolveMediaOverlayScrim(Control owner) =>
        owner.TryFindResource("Workspace.MediaOverlayScrim", owner.ActualThemeVariant, out object? resource) && resource is IBrush brush
            ? brush : DiscBrush;

    internal static IBrush ResolveMediaOverlayBorder(Control owner) =>
        owner.TryFindResource("Workspace.MediaOverlayBorder", owner.ActualThemeVariant, out object? resource) && resource is IBrush brush
            ? brush : RingBrush;

    internal static IBrush ResolveOnMediaOverlayScrim(Control owner) =>
        owner.TryFindResource("Workspace.OnMediaOverlayScrim", owner.ActualThemeVariant, out object? resource) && resource is IBrush brush
            ? brush : GlyphBrush;
    /// <summary>
    /// The favourite heart (red) and the rating star (gold) on the disc: the Dark tones of Workspace.Favorite and Workspace.Rating, because the
    /// disc is dark in both themes (at least 3.5:1 and 7.5:1 on the disc over a white picture). <see cref="GlyphColor"/> is the white of every
    /// other icon and of the text.
    /// </summary>
    internal static readonly Color FavoriteColor = Color.FromArgb(255, 0xFF, 0x5C, 0x6C), RatingColor = Color.FromArgb(255, 0xFF, 0xD7, 0x00),
        GlyphColor = Color.FromArgb(255, 255, 255, 255);

    /// <summary>
    /// The heart on the disc as shown now: the Dark tone of the favourite colour in use (a preset's or the user's own), because the disc is
    /// dark in both themes; <see cref="FavoriteColor"/> while the runtime palette is not installed.
    /// </summary>
    internal static Color CurrentFavoriteColor => CurrentDark(Controls.FavoriteStar.Token, FavoriteColor);

    /// <summary>The rating star on the disc as shown now, like <see cref="CurrentFavoriteColor"/>.</summary>
    internal static Color CurrentRatingColor => CurrentDark(Controls.RatingStar.Token, RatingColor);

    private static Color CurrentDark(string token, Color builtIn) =>
        Theming.ThemeRuntime.Current(Avalonia.Styling.ThemeVariant.Dark) is { Colors: var inUse } && inUse.TryGetValue(token, out Color color) ? color : builtIn;

    /// <summary>The triangle's bounding box for a circle of this diameter.</summary>
    internal static Size GlyphSize(double diameter) => new(diameter * GlyphWidthRatio, diameter * GlyphHeightRatio);

    /// <summary>
    /// How far right of the circle's centre the triangle's bounding box sits: a sixth of its width puts the triangle's centre of mass
    /// (a third from its base), not its box, on the circle's centre. The optical offset the 44 dip badge had (2 of 14 dip), scaled.
    /// </summary>
    internal static double GlyphOffset(double diameter) => GlyphSize(diameter).Width / 6;

    /// <summary>The circle's square on the picture's rectangle: centred on it, inside it.</summary>
    internal static Rect Place(Rect picture) => Place(picture, Ratio);

    /// <summary>The circle's square at another share of the shorter side.</summary>
    internal static Rect Place(Rect picture, double ratio)
    {
        double diameter = Diameter(picture.Size, ratio);
        return new Rect(picture.Center.X - diameter / 2, picture.Center.Y - diameter / 2, diameter, diameter);
    }
}

/// <summary>
/// The play mark: a disc with a triangle. It takes its size from <see cref="Diameter"/> (the owner derives it from the shown picture
/// with <see cref="VideoPlayMark.Diameter"/>), has the same dark look in both themes and is not hit-testable.
/// </summary>
internal sealed class VideoPlayMarkView : Border
{
    private readonly Path _glyph = new()
    {
        Stretch = Stretch.Uniform, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private double _diameter = double.NaN;

    internal VideoPlayMarkView()
    {
        IsHitTestVisible = false;
        BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center;
        // Theme-independent on purpose (palette review, item 4): the mark lies on arbitrary pictures, and a light disc on a light picture
        // has too little contrast. Dark disc, white triangle and ring in both themes.
        Background = new SolidColorBrush(VideoPlayMark.DiscColor);
        BorderBrush = new SolidColorBrush(VideoPlayMark.RingColor);
        _glyph.Fill = VideoPlayMark.GlyphBrush;
        // Parsed on first use from the UI path: Geometry.Parse needs the render platform, never a static initializer.
        IconRole.FollowGlyph(_glyph, "video-play");
        Child = _glyph;
        Diameter = VideoPlayMark.MaximumDiameter;
        AttachedToVisualTree += (_, _) => RefreshThemeBrushes();
        ActualThemeVariantChanged += (_, _) => RefreshThemeBrushes();
        Theming.ThemeRuntime.FollowApplied(this, RefreshThemeBrushes);
    }

    private void RefreshThemeBrushes()
    {
        Background = this.TryFindResource("Workspace.MediaOverlayScrim", ActualThemeVariant, out object? scrim) && scrim is IBrush scrimBrush
            ? scrimBrush : new SolidColorBrush(VideoPlayMark.DiscColor);
        BorderBrush = this.TryFindResource("Workspace.MediaOverlayBorder", ActualThemeVariant, out object? border) && border is IBrush borderBrush
            ? borderBrush : new SolidColorBrush(VideoPlayMark.RingColor);
        _glyph.Fill = VideoPlayMark.ResolveOnMediaOverlayScrim(this);
    }

    /// <summary>The circle's diameter (dip); the triangle and its optical offset follow.</summary>
    internal double Diameter
    {
        get => _diameter;
        set
        {
            if (!double.IsFinite(value) || value < 0 || value == _diameter) return;
            _diameter = value;
            Width = Height = value;
            CornerRadius = new CornerRadius(value / 2);
            Size glyph = VideoPlayMark.GlyphSize(value);
            _glyph.Width = glyph.Width; _glyph.Height = glyph.Height;
            // A left margin of twice the offset moves the centred box by the offset.
            _glyph.Margin = new Thickness(VideoPlayMark.GlyphOffset(value) * 2, 0, 0, 0);
        }
    }
}
