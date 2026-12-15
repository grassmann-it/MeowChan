using System;
using System.Threading;
using SkiaSharp;

namespace MeowChan.Desktop;

/// <summary>
/// Applies the configured Skia CPU resource and font glyph cache limits and purges Skia's native CPU caches
/// when the main window has been hidden in the tray or minimized. Skia's CPU caches (<see cref="SKGraphics"/>)
/// are mutex-protected and safe to configure or purge from worker threads without touching any GPU context.
/// </summary>
internal static class SkiaMemoryPolicy
{
    internal const long BytesPerMiB = 1024L * 1024L;

    private static volatile bool _nativeUnavailable;
    private static long _purgeRuns;
    private static long _appliedResourceCacheBytes = Config.SkiaResourceCacheMiBDefault * BytesPerMiB;
    private static long _appliedFontCacheBytes = Config.SkiaFontCacheMiBDefault * BytesPerMiB;

    /// <summary>Completed Skia native cache purges (tests, diagnostics).</summary>
    internal static long PurgeRuns => Interlocked.Read(ref _purgeRuns);

    /// <summary>Last configured Skia CPU resource cache byte limit.</summary>
    internal static long AppliedResourceCacheBytes => Interlocked.Read(ref _appliedResourceCacheBytes);

    /// <summary>Last configured Skia font glyph cache byte limit.</summary>
    internal static long AppliedFontCacheBytes => Interlocked.Read(ref _appliedFontCacheBytes);

    internal static long ResourceCacheBytesFor(int mebibytes) =>
        Math.Clamp(mebibytes, Config.SkiaResourceCacheMiBMinimum, Config.SkiaResourceCacheMiBMaximum) * BytesPerMiB;

    internal static long FontCacheBytesFor(int mebibytes) =>
        Math.Clamp(mebibytes, Config.SkiaFontCacheMiBMinimum, Config.SkiaFontCacheMiBMaximum) * BytesPerMiB;

    internal static void Apply(int resourceCacheMiB, int fontCacheMiB)
    {
        long resourceBytes = ResourceCacheBytesFor(resourceCacheMiB);
        long fontBytes = FontCacheBytesFor(fontCacheMiB);
        Interlocked.Exchange(ref _appliedResourceCacheBytes, resourceBytes);
        Interlocked.Exchange(ref _appliedFontCacheBytes, fontBytes);
        if (_nativeUnavailable) return;
        try
        {
            SKGraphics.SetResourceCacheTotalByteLimit(resourceBytes);
            SKGraphics.SetFontCacheLimit(fontBytes);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
        {
            _nativeUnavailable = true;
        }
    }

    internal static void PurgeAllCaches()
    {
        if (!_nativeUnavailable)
        {
            try { SKGraphics.PurgeAllCaches(); }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
            {
                _nativeUnavailable = true;
            }
        }
        Interlocked.Increment(ref _purgeRuns);
    }
}
