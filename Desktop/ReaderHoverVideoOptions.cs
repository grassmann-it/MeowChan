using System;
using System.Collections.Generic;

namespace MeowChan.Desktop;

internal readonly record struct ReaderHoverVideoOptions(bool Autoplay, int DelayMs, int MaxFileMiB, int MaxMegapixels,
    bool IntervalInSeconds, int Interval)
{
    internal const int MaximumFrames = 20;
    internal static ReaderHoverVideoOptions Default { get; } = new(true, Config.ReaderHoverVideoDelayMsDefault,
        Config.ReaderHoverVideoMaxFileMiBDefault, Config.ReaderHoverVideoMaxMegapixelsDefault, false,
        Config.ReaderHoverVideoIntervalDefault);

    internal static ReaderHoverVideoOptions From(Config config) => new(config.ReaderHoverVideoAutoplay,
        Math.Clamp(config.ReaderHoverVideoDelayMs, Config.ReaderHoverVideoDelayMsMinimum, Config.ReaderHoverVideoDelayMsMaximum),
        Math.Clamp(config.ReaderHoverVideoMaxFileMiB, Config.ReaderHoverVideoMaxFileMiBMinimum, Config.ReaderHoverVideoMaxFileMiBMaximum),
        Math.Clamp(config.ReaderHoverVideoMaxMegapixels, Config.ReaderHoverVideoMaxMegapixelsMinimum, Config.ReaderHoverVideoMaxMegapixelsMaximum),
        config.ReaderHoverVideoIntervalMode == Config.ReaderHoverVideoSeconds,
        Math.Clamp(config.ReaderHoverVideoInterval, Config.ReaderHoverVideoIntervalMinimum, Config.ReaderHoverVideoIntervalMaximum));

    internal bool AllowsPlayback(long bytes, uint width, uint height) => Autoplay
        && bytes > 0 && bytes <= (long)MaxFileMiB * 1024 * 1024 && width > 0 && height > 0
        && (ulong)width * height <= (ulong)MaxMegapixels * 1_000_000;

    internal IEnumerable<long> FramePositions(long durationMs)
    {
        if (durationMs <= 0) yield break;
        // For long clips, take every nth configured position across the whole duration.
        long intervalMs = Interval * 1000L;
        long lastIndex = IntervalInSeconds ? (durationMs - 1) / intervalMs : 99 / Interval;
        long stride = lastIndex / MaximumFrames + 1;
        long previous = -1;
        for (long index = 0; index <= lastIndex; index += stride)
        {
            long percent = IntervalInSeconds ? 0 : index * Interval;
            long position = IntervalInSeconds ? index * intervalMs
                : durationMs / 100 * percent + durationMs % 100 * percent / 100;
            if (position == previous) continue;
            previous = position;
            yield return position;
        }
        // An interval longer than a short clip still gives it a second sample.
        if (previous == 0 && durationMs > 1) yield return durationMs / 2;
    }
}
