using System;

namespace MeowChan.Desktop;

internal static class ReaderSettingsPreferences
{
    internal static ReaderDateStyle DateStyle(Config config) => Enum.TryParse(config.ReaderDateStyle, out ReaderDateStyle style) && Enum.IsDefined(style)
        ? style : ReaderDateStyle.System;
    internal static ReaderSpoilerMode Spoilers(Config config) => Enum.TryParse(config.ReaderSpoilers, out ReaderSpoilerMode mode) && Enum.IsDefined(mode)
        ? mode : ReaderSpoilerMode.Hide;

    internal static GalleryFitPreferences Gallery(Config config) => new(config.GalleryFitUpscaleLimited,
        GalleryFitPreferences.ClampPercent(config.GalleryFitMaxUpscalePercent))
        { PreviewMaximumPixels = config.SidebarPreviewMaximumPixels };

    internal static void Apply(ArchivePage reader, Config config)
    {
        // Capture the original reader place before any of the inherited layout preferences are updated.
        reader.ApplyReaderDisplayPreferences(config.ReaderThumbnailWidth, DateStyle(config),
            config.ReaderThreadingDepth, ReaderMediaPreferences.From(config), config.ReaderOpeningMediaWidth);
        Config.DialogPageLimitOptions pageLimits = config.GetDialogPageLimitOptions().Clamped();
        reader.FilenameSearchPageSize = pageLimits.FilenameSearchPageSize;
        reader.MediaHashSearchPageSize = pageLimits.MediaHashSearchPageSize;
        reader.ApplyReaderTypography(config.EffectiveReaderFontDip, config.EffectiveReaderLineHeightPercent);
        reader.ApplyReaderColorScheme(config.ReaderColorScheme);
        reader.ReadingFontSizePreference = config.EffectiveReaderFontDip;
        reader.ReaderLineHeightFactorPreference = config.EffectiveReaderLineHeightFactor;
        reader.ReaderFoldLinesPreference = config.ReaderFoldLines;
        reader.ReaderSpoilerModePreference = Spoilers(config);
        reader.ReaderFindHistoryLimitPreference = config.ReaderFindHistoryLimit;
        reader.ReaderTagQuickSuggestionLimitPreference = config.ReaderTagQuickSuggestionLimit;
        reader.QuotePreviewMaxLines = config.ReaderPreviewLines;
        reader.QuotePreviewDelayMilliseconds = config.ReaderPreviewDelayMs;
        reader.QuotePreviewVideoAutoplay = config.ReaderQuotePreviewAutoplay;
        reader.QuotePreviewVideoMuted = config.ReaderQuotePreviewMuted;
        reader.InlineReplyPageSize = config.ReaderReplyStep;
        reader.ReplyCardMaxLines = config.ReaderReplyLines;
        reader.ReaderAutomaticReplyLimit = config.ReaderAutomaticReplyLimit;
        reader.ReaderReplyExpansionPreference = config.ReaderReplyExpansion;
        reader.ReaderMediaSidebarFit = Gallery(config);
        ReaderPreviewAspectMemo.Shared.Capacity = config.ReaderPreviewSizeMemory;
        reader.ReaderPreviewPrefetchPosts = config.ReaderPreviewPrefetchPosts;
        reader.ArchivePageSizePreference = config.ArchivePageSize;
        reader.ArchiveThreadPreviewSizePreference = config.ArchiveThreadPreviewSize;
        reader.ThreadStripCardMinWidthPreference = config.ArchiveThreadStripCardMinWidth;
        reader.ReaderFindLimitsPreference = config.GetArchiveLimitsOptions().Clamped().ToReaderFindLimits();
    }
}
