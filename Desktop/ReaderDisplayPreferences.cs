using System;

namespace MeowChan.Desktop;

/// <summary>Reader display choices that are mapped to Config by P1.</summary>
internal sealed class ReaderDisplayPreferences
{
    // These are the product defaults and preference bounds. They deliberately live outside Config until P1 owns
    // persistence, but the reader uses the same clamping seam now so an invalid value can never reach layout/decoding.
    internal const int ReaderThumbnailWidthDefault = 96;
    internal const int ReaderThumbnailWidthMinimum = 64;
    internal const int ReaderThumbnailWidthMaximum = 480;

    internal const int ReaderOpeningMediaWidthDefault = 200;
    internal const int ReaderOpeningMediaWidthMinimum = 120;
    internal const int ReaderOpeningMediaWidthMaximum = 640;

    internal static int ClampOpeningMediaWidth(int value) =>
        Math.Clamp(value, ReaderOpeningMediaWidthMinimum, ReaderOpeningMediaWidthMaximum);

    internal static int PostPreviewEdge(int preferred, double width, double textRoom) =>
        width >= Math.Max(400, preferred + textRoom) ? preferred : WorkspaceMetrics.PostThumbnailEdge;

    // Reader media size (R6). "Textless" is a post with no text of its own: its image is shown larger. The focused card's media can
    // be enlarged by a percentage, and an image can open an enlarged preview while the pointer rests on it.
    internal const int TextlessMediaWidthDefault = 360;
    internal const int TextlessMediaWidthMinimum = 120;
    internal const int TextlessMediaWidthMaximum = 960;
    internal const int FocusedMediaScaleDefault = 200;
    internal const int FocusedMediaScaleMinimum = 100;
    internal const int FocusedMediaScaleMaximum = 400;
    internal const int FocusedPostTopPaddingPercentDefault = 8;
    internal const int FocusedPostTopPaddingPercentMinimum = 0;
    internal const int FocusedPostTopPaddingPercentMaximum = 25;
    internal const int HoverEnlargeSizeDefault = 640;
    internal const int HoverEnlargeSizeMinimum = 240;
    internal const int HoverEnlargeSizeMaximum = 1600;
    internal const int HoverEnlargeDelayDefault = 350;
    internal const int HoverEnlargeDelayMinimum = 100;
    internal const int HoverEnlargeDelayMaximum = 2000;
    // The media sidebar of the large reader (R8): its width (also dragged with the splitter) and the reader width below which it
    // gives way to the posts. In device-independent pixels.
    internal const int MediaSidebarInfoMaximumShareDefault = 40, MediaSidebarInfoMaximumShareMinimum = 20, MediaSidebarInfoMaximumShareMaximum = 60;
    internal const int MediaSidebarWidthDefault = 480;
    internal const int MediaSidebarWidthMinimum = 240;
    internal const int MediaSidebarWidthMaximum = 1200;
    internal const int MediaSidebarReaderWidthDefault = 1280;
    internal const int MediaSidebarReaderWidthMinimum = 800;
    internal const int MediaSidebarReaderWidthMaximum = 3840;
    internal const int ContentWidthMinimum = 480;
    internal const int ContentWidthMaximum = 1200;
    // Several media in one post (R11). The sidebar's thumbnail strip shows at most this many files at once; a post with a little text
    // (at most this many characters, whitespace trimmed) shows its images as a two-column grid instead of a long column.
    internal const int MediaStripLimitDefault = 12;
    internal const int MediaStripLimitMinimum = 2;
    internal const int MediaStripLimitMaximum = 40;
    internal const int MediaGridTextLimitDefault = 280;
    internal const int MediaGridTextLimitMinimum = 0;
    internal const int MediaGridTextLimitMaximum = 2000;
    // The reading history (R5): places of the last threads read, one per thread.
    // RH1: 50 threads by default (10 to 500), so "Show full history…" holds more than the ten of the menu.
    internal const int ReadingHistoryLimitDefault = 50;
    internal const int ReadingHistoryLimitMinimum = 10;
    internal const int ReadingHistoryLimitMaximum = 500;
    // RH1: how many of those threads the "Continue reading" menu lists (the history window shows all of them).
    internal const int ReadingHistoryMenuEntriesDefault = 10;
    internal const int ReadingHistoryMenuEntriesMinimum = 3;
    internal const int ReadingHistoryMenuEntriesMaximum = 25;

    internal int ReaderThumbnailWidth
    {
        get => _readerThumbnailWidth;
        set => _readerThumbnailWidth = ClampThumbnailWidth(value);
    }

    /// <summary>The reader media size switches and their numbers (R6); applied live, only the textless part rebuilds the posts.</summary>
    internal ReaderMediaPreferences Media
    {
        get => _media;
        set => _media = value.Clamped();
    }

    internal ReaderDateStyle ReaderDateStyle
    {
        get => _readerDateStyle;
        set => _readerDateStyle = Enum.IsDefined(value) ? value : ReaderDateStyle.System;
    }

    private ReaderMediaPreferences _media = ReaderMediaPreferences.Default;
    private int _readerThumbnailWidth = ReaderThumbnailWidthDefault;
    internal int OpeningMediaWidth { get; set; } = ReaderOpeningMediaWidthDefault;
    private ReaderDateStyle _readerDateStyle;

    internal static int ClampThumbnailWidth(int value) =>
        Math.Clamp(value, ReaderThumbnailWidthMinimum, ReaderThumbnailWidthMaximum);

    /// <summary>Returns the image width used by the normal or detached large reader.</summary>
    internal static int EffectiveThumbnailWidth(int value, bool largeReader)
    {
        int width = ClampThumbnailWidth(value);
        return largeReader ? width * 3 / 2 : width;
    }

    /// <summary>
    /// Returns decoder bounds for a reader thumbnail. Normal thumbnails retain the 240-pixel floor and a 3/4 height
    /// bound; the large reader keeps its established 1040×720 decode budget.
    /// </summary>
    internal static ThumbnailDecodeBounds DecodeBounds(int value, bool largeReader)
    {
        int width = ClampThumbnailWidth(value);
        return largeReader
            ? new ThumbnailDecodeBounds(1040, 720)
            : new ThumbnailDecodeBounds(Math.Max(240, width), Math.Max(1, Math.Max(240, width) * 3 / 4));
    }

    /// <summary>
    /// Decoder bounds for a preview drawn <paramref name="displayWidth"/> wide (the effective width, already scaled for the large reader).
    /// For the ordinary widths this is exactly <see cref="DecodeBounds"/>; wider previews (textless posts, the enlarged focused card)
    /// grow the bounds with them, so a larger image is never a stretched small one.
    /// </summary>
    internal static ThumbnailDecodeBounds DecodeBoundsForWidth(int displayWidth, bool largeReader)
    {
        int width = Math.Max(1, displayWidth);
        return largeReader
            ? new ThumbnailDecodeBounds(Math.Max(1040, width), Math.Max(720, width * 3 / 4))
            : new ThumbnailDecodeBounds(Math.Max(240, width), Math.Max(1, Math.Max(240, width) * 3 / 4));
    }

    /// <summary>
    /// The image width of a post that has no text of its own: the textless width (scaled like the thumbnail in the large reader), never
    /// narrower than the ordinary preview width. With "larger images" off it is the ordinary width.
    /// </summary>
    internal static int EffectiveTextlessWidth(int thumbnailWidth, ReaderMediaPreferences media, bool largeReader)
    {
        int ordinary = EffectiveThumbnailWidth(thumbnailWidth, largeReader);
        if (!media.TextlessLarge) return ordinary;
        int textless = Math.Clamp(media.TextlessWidth, TextlessMediaWidthMinimum, TextlessMediaWidthMaximum);
        return Math.Max(ordinary, largeReader ? textless * 3 / 2 : textless);
    }

    /// <summary>The percentage the focused card's media is drawn at: 100 while the option is off.</summary>
    internal static int FocusedScalePercent(ReaderMediaPreferences media) =>
        media.FocusedEnlarge ? Math.Clamp(media.FocusedScalePercent, FocusedMediaScaleMinimum, FocusedMediaScaleMaximum) : 100;

    internal readonly record struct ThumbnailDecodeBounds(int MaximumWidth, int MaximumHeight);
}

/// <summary>
/// The reader's media size choices as one value. The three switches are also quick toggles in the reader's View menu; the numbers are
/// settings with default, minimum and maximum. "Focused" media is the single media presentation the reader shows enlarged: the inline
/// card today, the full-height media sidebar later (<see cref="ReaderFocusedMedia"/> is the shared seam).
/// </summary>
internal readonly record struct ReaderMediaPreferences(bool TextlessLarge, int TextlessWidth, bool FocusedEnlarge,
    int FocusedScalePercent, bool HoverEnlarge, int HoverSize, int HoverDelayMs)
{
    internal static ReaderMediaPreferences Default { get; } = new(true, ReaderDisplayPreferences.TextlessMediaWidthDefault,
        false, ReaderDisplayPreferences.FocusedMediaScaleDefault, true, ReaderDisplayPreferences.HoverEnlargeSizeDefault,
        ReaderDisplayPreferences.HoverEnlargeDelayDefault);

    internal ReaderHoverVideoOptions HoverVideo { get; init; } = ReaderHoverVideoOptions.Default;

    internal int FocusedPostTopPaddingPercent { get; init; } = ReaderDisplayPreferences.FocusedPostTopPaddingPercentDefault;

    /// <summary>The media sidebar of the large reader (R8) presents the focused post's media in its own column; on by default.</summary>
    internal bool Sidebar { get; init; } = true;
    /// <summary>The switched-on sidebar shows also beside the posts of the archive view, not only in the large reader (Off / Large reader only / Always).</summary>
    internal bool SidebarAlways { get; init; }
    /// <summary>The sidebar sits right of the posts instead of left.</summary>
    internal int ControlsIdleHideMs { get; init; } = Config.ControlsIdleHideMsDefault;
    internal bool MediaSidebarAutoHide { get; init; } = true;
    internal bool UseMediaControlsOverlay { get; init; } = true;
    internal int MediaControlsHideMs { get; init; } = Config.MediaControlsHideMsDefault;
    internal int MediaDockAutoHeightPercent { get; init; } = Config.MediaDockAutoHeightPercentDefault;
    internal bool WideSidebarAutoOpen { get; init; } = true;
    internal int WideSidebarThreshold { get; init; } = Config.WideSidebarThresholdDefault;
    internal bool SidebarClosedWide { get; init; }
    internal bool TaggingPagePanelClosedWide { get; init; }
    internal int MediaDockColumnsFrom { get; init; } = Config.MediaDockColumnsFromDefault;
    internal int MediaDockKeepActionsBelow { get; init; } = Config.MediaDockKeepActionsBelowDefault;
    internal bool MediaSidebarPinned { get; init; }
    internal bool MediaSidebarFacts { get; init; } = true;
    internal string MediaSidebarInfo { get; init; } = "Auto";
    internal int MediaSidebarInfoMaximumShare { get; init; } = ReaderDisplayPreferences.MediaSidebarInfoMaximumShareDefault;
    internal bool SidebarRight { get; init; } = true;
    internal int SidebarWidth { get; init; } = ReaderDisplayPreferences.MediaSidebarWidthDefault;
    internal MediaSidebarPlacement SidebarPlacement { get; init; } = MediaSidebarPlacement.Auto;
    internal bool SidebarLayoutLocked { get; init; }
    internal bool SidebarDockHeightManual { get; init; }
    internal int SidebarDockHeight { get; init; } = AdaptiveMediaDockRules.BottomHeightDefault;
    /// <summary>Below this reader width the sidebar gives way to the posts (it stays chosen and returns when the reader is wider).</summary>
    internal int SidebarMinimumReaderWidth { get; init; } = ReaderDisplayPreferences.MediaSidebarReaderWidthDefault;
    internal int ContentMinimumWidth { get; init; } = ReaderDisplayPreferences.ContentWidthMinimum;
    /// <summary>The most files the sidebar's thumbnail strip shows at once (R11); acts live.</summary>
    internal int StripLimit { get; init; } = ReaderDisplayPreferences.MediaStripLimitDefault;
    /// <summary>Posts with several images and little text show them as a two-column grid (R11); rebuilds the posts.</summary>
    internal bool MediaGrid { get; init; } = true;
    /// <summary>"Little text": at most this many characters.</summary>
    internal int GridTextLimit { get; init; } = ReaderDisplayPreferences.MediaGridTextLimitDefault;
    /// <summary>Videos in the reader and "Clicking a medium" (R10): sidebar by default; acts live (no post is rebuilt).</summary>
    internal ReaderInlineVideoOptions Video { get; init; } = ReaderInlineVideoOptions.Default with { Enabled = true };

    internal static ReaderMediaPreferences From(Config config) => new(config.ReaderTextlessLargeImages, config.ReaderTextlessMediaWidth,
        config.ReaderFocusedMediaEnlarge, config.ReaderFocusedMediaScalePercent, config.ReaderHoverEnlarge, config.ReaderHoverEnlargeSize,
        config.ReaderHoverEnlargeDelayMs)
    {
        FocusedPostTopPaddingPercent = config.ReaderFocusedPostTopPaddingPercent,
        HoverVideo = ReaderHoverVideoOptions.From(config),
        Sidebar = config.ReaderMediaSidebar,
        SidebarAlways = config.ReaderMediaSidebarScope == Config.ReaderMediaSidebarScopeAlways,
        SidebarRight = config.ReaderMediaSidebarSide == Config.ReaderMediaSidebarSideRight,
        ControlsIdleHideMs = config.ControlsIdleHideMs,
        MediaSidebarAutoHide = config.MediaSidebarAutoHide,
        UseMediaControlsOverlay = config.MediaControls == Config.MediaControlsOverlay,
        MediaControlsHideMs = config.MediaControlsHideMs,
        MediaDockAutoHeightPercent = config.MediaDockAutoHeightPercent,
        WideSidebarAutoOpen = config.WideSidebarAutoOpen,
        WideSidebarThreshold = config.WideSidebarThreshold,
        SidebarClosedWide = config.ReaderMediaSidebarClosedWide,
        TaggingPagePanelClosedWide = config.TaggingPagePanelClosedWide,
        MediaDockColumnsFrom = config.MediaDockColumnsFrom,
        MediaDockKeepActionsBelow = config.MediaDockKeepActionsBelow,
        MediaSidebarFacts = config.MediaSidebarFacts,
        MediaSidebarPinned = config.MediaSidebarPinned,
        MediaSidebarInfo = config.MediaSidebarInfo,
        MediaSidebarInfoMaximumShare = config.MediaSidebarInfoMaximumShare,
        SidebarWidth = config.ReaderMediaSidebarWidth,
        SidebarPlacement = config.ReaderMediaSidebarPlacement,
        SidebarLayoutLocked = config.ReaderMediaSidebarLayoutLocked,
        SidebarDockHeight = config.ReaderMediaSidebarDockHeight,
        SidebarDockHeightManual = config.ReaderMediaSidebarDockHeightManual,
        SidebarMinimumReaderWidth = config.ReaderMediaSidebarMinimumWidth,
        ContentMinimumWidth = config.ReaderContentMinimumWidth,
        Video = ReaderInlineVideoOptions.From(config),
        StripLimit = config.ReaderMediaStripLimit,
        MediaGrid = config.ReaderMediaGrid,
        GridTextLimit = config.ReaderMediaGridTextLimit
    };

    internal ReaderMediaPreferences Clamped() => this with
    {
        TextlessWidth = Math.Clamp(TextlessWidth, ReaderDisplayPreferences.TextlessMediaWidthMinimum, ReaderDisplayPreferences.TextlessMediaWidthMaximum),
        FocusedScalePercent = Math.Clamp(FocusedScalePercent, ReaderDisplayPreferences.FocusedMediaScaleMinimum, ReaderDisplayPreferences.FocusedMediaScaleMaximum),
        FocusedPostTopPaddingPercent = Math.Clamp(FocusedPostTopPaddingPercent, ReaderDisplayPreferences.FocusedPostTopPaddingPercentMinimum,
            ReaderDisplayPreferences.FocusedPostTopPaddingPercentMaximum),
        HoverSize = Math.Clamp(HoverSize, ReaderDisplayPreferences.HoverEnlargeSizeMinimum, ReaderDisplayPreferences.HoverEnlargeSizeMaximum),
        HoverDelayMs = Math.Clamp(HoverDelayMs, ReaderDisplayPreferences.HoverEnlargeDelayMinimum, ReaderDisplayPreferences.HoverEnlargeDelayMaximum),
        MediaSidebarInfo = Config.NormalizeSidebarInfo(MediaSidebarInfo),
        MediaControlsHideMs = Math.Clamp(MediaControlsHideMs, Config.MediaControlsHideMsMinimum, Config.MediaControlsHideMsMaximum),
        MediaDockAutoHeightPercent = Math.Clamp(MediaDockAutoHeightPercent, Config.MediaDockAutoHeightPercentMinimum, Config.MediaDockAutoHeightPercentMaximum),
        MediaDockColumnsFrom = Math.Clamp(MediaDockColumnsFrom, Config.MediaDockColumnsFromMinimum, Config.MediaDockColumnsFromMaximum),
        MediaDockKeepActionsBelow = Math.Clamp(MediaDockKeepActionsBelow, Config.MediaDockKeepActionsBelowMinimum, Config.MediaDockKeepActionsBelowMaximum),
        MediaSidebarInfoMaximumShare = Math.Clamp(MediaSidebarInfoMaximumShare, Config.MediaSidebarInfoMaximumShareMinimum, Config.MediaSidebarInfoMaximumShareMaximum),
        SidebarWidth = Math.Clamp(SidebarWidth, ReaderDisplayPreferences.MediaSidebarWidthMinimum, ReaderDisplayPreferences.MediaSidebarWidthMaximum),
        SidebarPlacement = Config.NormalizeMediaSidebarPlacement(SidebarPlacement),
        SidebarDockHeight = Math.Clamp(SidebarDockHeight, AdaptiveMediaDockRules.BottomHeightMinimum, AdaptiveMediaDockRules.BottomHeightMaximum),
        SidebarMinimumReaderWidth = Math.Clamp(SidebarMinimumReaderWidth, ReaderDisplayPreferences.MediaSidebarReaderWidthMinimum,
            ReaderDisplayPreferences.MediaSidebarReaderWidthMaximum),
        ContentMinimumWidth = Math.Clamp(ContentMinimumWidth, ReaderDisplayPreferences.ContentWidthMinimum, ReaderDisplayPreferences.ContentWidthMaximum),
        Video = Video.Clamped(),
        StripLimit = Math.Clamp(StripLimit, ReaderDisplayPreferences.MediaStripLimitMinimum, ReaderDisplayPreferences.MediaStripLimitMaximum),
        GridTextLimit = Math.Clamp(GridTextLimit, ReaderDisplayPreferences.MediaGridTextLimitMinimum, ReaderDisplayPreferences.MediaGridTextLimitMaximum)
    };

    /// <summary>What changes the posts' own images (and so rebuilds them): the focus and hover options act live.</summary>
    internal bool SamePostImages(ReaderMediaPreferences other) =>
        TextlessLarge == other.TextlessLarge && (!TextlessLarge || TextlessWidth == other.TextlessWidth)
        && MediaGrid == other.MediaGrid && (!MediaGrid || GridTextLimit == other.GridTextLimit);
}

internal enum ReaderDateStyle
{
    System = 0,
    Long = 1,
    SinceOp = 2,
    RelativeToNow = 3
}
