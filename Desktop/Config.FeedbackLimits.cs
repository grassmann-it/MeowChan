using System;

namespace MeowChan;

public partial class Config
{
    // f-H3: shell feedback pacing as profile settings. The defaults are the values ToastDuration and
    // TileHoverPreview used before this file existed, so unchanged profiles keep their behaviour.
    /// <summary>Seconds a toast that offers an action (such as Undo) stays open.</summary>
    public int ToastActionSeconds { get; set; } = ToastActionSecondsDefault;
    internal const int ToastActionSecondsDefault = 10;
    internal const int ToastActionSecondsMinimum = 1;
    internal const int ToastActionSecondsMaximum = 60;
    /// <summary>Seconds a warning toast stays open; error toasts stay until dismissed.</summary>
    public int ToastWarningSeconds { get; set; } = ToastWarningSecondsDefault;
    internal const int ToastWarningSecondsDefault = 6;
    internal const int ToastWarningSecondsMinimum = 1;
    internal const int ToastWarningSecondsMaximum = 60;
    /// <summary>Shortest reading time of an informational toast; longer texts add extra time on top.</summary>
    public int ToastMinimumSeconds { get; set; } = ToastMinimumSecondsDefault;
    internal const int ToastMinimumSecondsDefault = 3;
    internal const int ToastMinimumSecondsMinimum = 1;
    internal const int ToastMinimumSecondsMaximum = 30;
    /// <summary>Longest reading time of an informational toast, whatever the text length. A value below <see cref="ToastMinimumSeconds"/> follows that minimum.</summary>
    public int ToastMaximumSeconds { get; set; } = ToastMaximumSecondsDefault;
    internal const int ToastMaximumSecondsDefault = 8;
    internal const int ToastMaximumSecondsMinimum = 1;
    internal const int ToastMaximumSecondsMaximum = 60;
    /// <summary>Milliseconds the pointer must rest on a tile before its hover preview appears.</summary>
    public int TileHoverDelayMilliseconds { get; set; } = TileHoverDelayMillisecondsDefault;
    internal const int TileHoverDelayMillisecondsDefault = 400;
    internal const int TileHoverDelayMillisecondsMinimum = 50;
    internal const int TileHoverDelayMillisecondsMaximum = 3000;
    /// <summary>Largest edge length of the tile hover preview in pixels; larger pictures are scaled down.</summary>
    public int TileHoverMaximumEdgePixels { get; set; } = TileHoverMaximumEdgePixelsDefault;
    internal const int TileHoverMaximumEdgePixelsDefault = 480;
    internal const int TileHoverMaximumEdgePixelsMinimum = 160;
    internal const int TileHoverMaximumEdgePixelsMaximum = 1200;
    /// <summary>Milliseconds focus must rest on a grid tile after an arrow-key move before the stage loads that medium.</summary>
    public int GridArrowDebounceMilliseconds { get; set; } = GridArrowDebounceMillisecondsDefault;
    internal const int GridArrowDebounceMillisecondsDefault = 150;
    internal const int GridArrowDebounceMillisecondsMinimum = 0;
    internal const int GridArrowDebounceMillisecondsMaximum = 1000;

    internal int ClampedGridArrowDebounceMilliseconds =>
        Math.Clamp(GridArrowDebounceMilliseconds, GridArrowDebounceMillisecondsMinimum, GridArrowDebounceMillisecondsMaximum);

    /// <summary>The six feedback limits read together by the shell's toast and hover-preview callers.</summary>
    internal readonly record struct FeedbackLimitOptions(int ToastActionSeconds, int ToastWarningSeconds,
        int ToastMinimumSeconds, int ToastMaximumSeconds, int TileHoverDelayMilliseconds, int TileHoverMaximumEdgePixels)
    {
        // Every field is clamped to its own bounds. The two reading-time bounds are independent numbers
        // the settings editor validates per field, so ToastMaximumSeconds below ToastMinimumSeconds is not
        // an error here: the clamped maximum follows the minimum, which keeps Math.Clamp in ToastDuration.For
        // from ever seeing a minimum above its maximum (the reading-time branch applies Math.Max as well).
        internal FeedbackLimitOptions Clamped()
        {
            int minimum = Math.Clamp(ToastMinimumSeconds, ToastMinimumSecondsMinimum, ToastMinimumSecondsMaximum);
            return new(
                Math.Clamp(ToastActionSeconds, ToastActionSecondsMinimum, ToastActionSecondsMaximum),
                Math.Clamp(ToastWarningSeconds, ToastWarningSecondsMinimum, ToastWarningSecondsMaximum),
                minimum,
                Math.Max(minimum, Math.Clamp(ToastMaximumSeconds, ToastMaximumSecondsMinimum, ToastMaximumSecondsMaximum)),
                Math.Clamp(TileHoverDelayMilliseconds, TileHoverDelayMillisecondsMinimum, TileHoverDelayMillisecondsMaximum),
                Math.Clamp(TileHoverMaximumEdgePixels, TileHoverMaximumEdgePixelsMinimum, TileHoverMaximumEdgePixelsMaximum));
        }
    }

    internal FeedbackLimitOptions GetFeedbackLimitOptions() => new(ToastActionSeconds, ToastWarningSeconds,
        ToastMinimumSeconds, ToastMaximumSeconds, TileHoverDelayMilliseconds, TileHoverMaximumEdgePixels);
}
