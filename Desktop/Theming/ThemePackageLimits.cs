using System;

namespace MeowChan.Desktop.Theming;

/// <summary>Limits shared by the theme manifest reader and package/asset admission.</summary>
internal readonly record struct ThemePackageLimits(int ManifestKiB, int TokenEntries, int PackMiB,
    int FontsMiB, int FontFileKiB, int FontFiles, int IconMaskMaxDimensionPx = 128, int IconCacheBudgetMiB = 8)
{
    internal const int PackDefault = 8, PackMinimum = 1, PackMaximum = 32;
    internal const int FontsDefault = 4, FontsMinimum = 1, FontsMaximum = 32;
    internal const int FontFileDefault = 1024, FontFileMinimum = 128, FontFileMaximum = 8192;
    internal const int FontFilesDefault = 12, FontFilesMinimum = 1, FontFilesMaximum = 12;

    internal const int IconMaskDefault = 128, IconMaskMinimum = 32, IconMaskMaximum = 256;
    internal const int IconCacheDefault = 8, IconCacheMinimum = 2, IconCacheMaximum = 32;

    internal static ThemePackageLimits Default { get; } = new(DesignTokenBounds.ThemeFileLimitKiBDefault,
        DesignTokenBounds.ThemeTokenMaxEntriesDefault, PackDefault, FontsDefault, FontFileDefault, FontFilesDefault);

    /// <summary>Tracks uncompressed sizes before assets are opened. A rejected entry leaves the budget intact.</summary>
    internal sealed class Budget(ThemePackageLimits limits)
    {
        private long _totalBytes, _fontBytes;
        private int _fontCount;

        internal int RemainingPackBytes => (int)(ThemePackArchive.PackBytes(limits) - _totalBytes);

        internal int NextFontBytes => _fontCount >= Math.Clamp(limits.FontFiles, FontFilesMinimum, FontFilesMaximum) ? 0
            : (int)Math.Min(Math.Clamp(limits.FontFileKiB, FontFileMinimum, FontFileMaximum) * 1024L,
                Math.Min(RemainingPackBytes,
                    Math.Clamp(limits.FontsMiB, FontsMinimum, FontsMaximum) * 1024L * 1024 - _fontBytes));

        internal bool TryAdd(long bytes, bool font)
        {
            if (bytes < 0 || bytes > RemainingPackBytes)
                return false;
            if (font && (bytes > NextFontBytes || _fontCount >= Math.Clamp(limits.FontFiles, FontFilesMinimum, FontFilesMaximum)))
                return false;

            _totalBytes += bytes;
            if (font)
            {
                _fontBytes += bytes;
                _fontCount++;
            }
            return true;
        }
    }
}
