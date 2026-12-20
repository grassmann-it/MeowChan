using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    [JsonConverter(typeof(DesktopPreferenceTrueBooleanConverter))]
    public bool WideSidebarAutoOpen { get; set; } = true;

    internal const int WideSidebarThresholdDefault = 1600, WideSidebarThresholdMinimum = 1200, WideSidebarThresholdMaximum = 3840;
    private int _wideSidebarThreshold = WideSidebarThresholdDefault;
    public int WideSidebarThreshold
    {
        get => _wideSidebarThreshold;
        set => _wideSidebarThreshold = Math.Clamp(value, WideSidebarThresholdMinimum, WideSidebarThresholdMaximum);
    }

    [JsonConverter(typeof(DesktopPreferenceBooleanConverter))]
    public bool ReaderMediaSidebarClosedWide { get; set; }
    [JsonConverter(typeof(DesktopPreferenceBooleanConverter))]
    public bool TaggingPagePanelClosedWide { get; set; }

    [JsonIgnore] internal bool WideSidebarResetRequested { get; set; }

    internal bool HasWideSidebarChoices => ReaderMediaSidebarClosedWide || TaggingPagePanelClosedWide
        || DownloadsInspectorClosedWide || BooruMediaSidebarClosedWide
        || Desktop.MediaPageLayout.Parse(MediaLayout, MediaBooruMode).PanelClosedWide != default;

    internal void ResetWideSidebarChoices()
    {
        ReaderMediaSidebarClosedWide = TaggingPagePanelClosedWide = false;
        DownloadsInspectorClosedWide = BooruMediaSidebarClosedWide = false;
        var layout = Desktop.MediaPageLayout.Parse(MediaLayout, MediaBooruMode);
        if (layout.PanelClosedWide != default) MediaLayout = (layout with { PanelClosedWide = default }).Format();
    }

    internal const int MediaDockKeepActionsBelowDefault = 200, MediaDockKeepActionsBelowMinimum = 160, MediaDockKeepActionsBelowMaximum = 480;
    private int _mediaDockKeepActionsBelow = MediaDockKeepActionsBelowDefault;
    public int MediaDockKeepActionsBelow
    {
        get => _mediaDockKeepActionsBelow;
        set => _mediaDockKeepActionsBelow = Math.Clamp(value, MediaDockKeepActionsBelowMinimum, MediaDockKeepActionsBelowMaximum);
    }

    internal const int MediaDockColumnsFromDefault = 1600, MediaDockColumnsFromMinimum = 1200, MediaDockColumnsFromMaximum = 3840;
    private int _mediaDockColumnsFrom = MediaDockColumnsFromDefault;
    public int MediaDockColumnsFrom
    {
        get => _mediaDockColumnsFrom;
        set => _mediaDockColumnsFrom = Math.Clamp(value, MediaDockColumnsFromMinimum, MediaDockColumnsFromMaximum);
    }

    internal const int MediaDockAutoHeightPercentDefault = 45, MediaDockAutoHeightPercentMinimum = 20, MediaDockAutoHeightPercentMaximum = 60;
    private int _mediaDockAutoHeightPercent = MediaDockAutoHeightPercentDefault;
    public int MediaDockAutoHeightPercent
    {
        get => _mediaDockAutoHeightPercent;
        set => _mediaDockAutoHeightPercent = Math.Clamp(value, MediaDockAutoHeightPercentMinimum, MediaDockAutoHeightPercentMaximum);
    }

    internal const int MediaPanelDockHeightDefault = AdaptiveMediaDockRules.BottomHeightDefault;
    internal const int MediaPanelDockHeightMinimum = AdaptiveMediaDockRules.BottomHeightMinimum;
    internal const int MediaPanelDockHeightMaximum = AdaptiveMediaDockRules.BottomHeightMaximum;

    internal const int ReaderMediaSidebarDockHeightDefault = AdaptiveMediaDockRules.BottomHeightDefault;
    internal const int ReaderMediaSidebarDockHeightMinimum = AdaptiveMediaDockRules.BottomHeightMinimum;
    internal const int ReaderMediaSidebarDockHeightMaximum = AdaptiveMediaDockRules.BottomHeightMaximum;

    internal const int TaggingPanelDockHeightDefault = 340;
    internal const int TaggingPanelDockHeightMinimum = AdaptiveMediaDockRules.BottomHeightMinimum;
    internal const int TaggingPanelDockHeightMaximum = AdaptiveMediaDockRules.BottomHeightMaximum;

    internal const int BooruMediaSidebarDockHeightDefault = AdaptiveMediaDockRules.BottomHeightDefault;
    internal const int BooruMediaSidebarDockHeightMinimum = AdaptiveMediaDockRules.BottomHeightMinimum;
    internal const int BooruMediaSidebarDockHeightMaximum = AdaptiveMediaDockRules.BottomHeightMaximum;

    private MediaSidebarPlacement _mediaPanelPlacement = MediaSidebarPlacement.Auto;
    private MediaSidebarPlacement _readerMediaSidebarPlacement = MediaSidebarPlacement.Auto;
    private MediaSidebarPlacement _taggingPanelPlacement = MediaSidebarPlacement.Auto;
    private MediaSidebarPlacement _booruMediaSidebarPlacement = MediaSidebarPlacement.Auto;

    public bool ReaderMediaSidebarLayoutLocked { get; set; }
    public bool TaggingPanelLayoutLocked { get; set; }
    public bool BooruMediaSidebarLayoutLocked { get; set; }

    internal static MediaSidebarPlacement NormalizeMediaSidebarPlacement(MediaSidebarPlacement value) =>
        value is MediaSidebarPlacement.Right or MediaSidebarPlacement.Bottom or MediaSidebarPlacement.Top ? value : MediaSidebarPlacement.Auto;

    internal static MediaSidebarPlacement NormalizeBooruMediaSidebarPlacement(MediaSidebarPlacement value) =>
        value == MediaSidebarPlacement.Left ? value : NormalizeMediaSidebarPlacement(value);

    public MediaSidebarPlacement MediaPanelPlacement
    {
        get => _mediaPanelPlacement;
        set => _mediaPanelPlacement = NormalizeMediaSidebarPlacement(value);
    }

    [JsonConverter(typeof(DesktopPreferenceMediaDockHeightConverter))]
    public int MediaPanelDockHeight { get; set; } = MediaPanelDockHeightDefault;
    public bool MediaPanelDockHeightManual { get; set; }

    public MediaSidebarPlacement ReaderMediaSidebarPlacement
    {
        get => _readerMediaSidebarPlacement;
        set => _readerMediaSidebarPlacement = NormalizeMediaSidebarPlacement(value);
    }

    [JsonConverter(typeof(DesktopPreferenceMediaDockHeightConverter))]
    public int ReaderMediaSidebarDockHeight { get; set; } = ReaderMediaSidebarDockHeightDefault;
    public bool ReaderMediaSidebarDockHeightManual { get; set; }

    public MediaSidebarPlacement TaggingPanelPlacement
    {
        get => _taggingPanelPlacement;
        set => _taggingPanelPlacement = Enum.IsDefined(value) ? value : MediaSidebarPlacement.Auto;
    }

    [JsonConverter(typeof(DesktopPreferenceTaggingDockHeightConverter))]
    public int TaggingPanelDockHeight { get; set; } = TaggingPanelDockHeightDefault;
    public bool TaggingPanelDockHeightManual { get; set; }

    /// <summary>r98: the stage's width beside the tag editor in the bottom Tagging dock, as dragged (0 = the share the window gives it).</summary>
    public int TaggingPanelStageWidth { get; set; }

    internal const int TaggingPanelStageWidthMinimum = 160;
    internal const int TaggingPanelStageWidthMaximum = 2400;

    public MediaSidebarPlacement BooruMediaSidebarPlacement
    {
        get => _booruMediaSidebarPlacement;
        set => _booruMediaSidebarPlacement = NormalizeBooruMediaSidebarPlacement(value);
    }

    [JsonConverter(typeof(DesktopPreferenceMediaDockHeightConverter))]
    public int BooruMediaSidebarDockHeight { get; set; } = BooruMediaSidebarDockHeightDefault;
    public bool BooruMediaSidebarDockHeightManual { get; set; }

    internal const int BooruMediaStageWidthMinimum = 160;
    internal const int BooruMediaStageWidthMaximum = 2400;
    private int _booruMediaStageWidth;

    public int BooruMediaStageWidth
    {
        get => _booruMediaStageWidth;
        set => _booruMediaStageWidth = value <= 0 ? 0 : Math.Clamp(value, BooruMediaStageWidthMinimum, BooruMediaStageWidthMaximum);
    }

    private void ClampAdaptiveMediaDockSettings()
    {
        MediaPanelDockHeight = Math.Clamp(MediaPanelDockHeight, MediaPanelDockHeightMinimum, MediaPanelDockHeightMaximum);
        ReaderMediaSidebarDockHeight = Math.Clamp(ReaderMediaSidebarDockHeight, ReaderMediaSidebarDockHeightMinimum, ReaderMediaSidebarDockHeightMaximum);
        TaggingPanelDockHeight = Math.Clamp(TaggingPanelDockHeight, TaggingPanelDockHeightMinimum, TaggingPanelDockHeightMaximum);
        TaggingPanelStageWidth = TaggingPanelStageWidth <= 0 ? 0
            : Math.Clamp(TaggingPanelStageWidth, TaggingPanelStageWidthMinimum, TaggingPanelStageWidthMaximum);
        BooruMediaSidebarDockHeight = Math.Clamp(BooruMediaSidebarDockHeight, BooruMediaSidebarDockHeightMinimum, BooruMediaSidebarDockHeightMaximum);
    }

    private void ValidateAdaptiveMediaDockSettings()
    {
        if (!Enum.IsDefined(MediaPanelPlacement))
            throw new ArgumentOutOfRangeException(nameof(MediaPanelPlacement));
        if (MediaPanelDockHeight is < MediaPanelDockHeightMinimum or > MediaPanelDockHeightMaximum)
            throw new ArgumentOutOfRangeException(nameof(MediaPanelDockHeight),
                $"Supported range is {MediaPanelDockHeightMinimum} to {MediaPanelDockHeightMaximum}.");
        if (!Enum.IsDefined(ReaderMediaSidebarPlacement))
            throw new ArgumentOutOfRangeException(nameof(ReaderMediaSidebarPlacement));
        if (ReaderMediaSidebarDockHeight is < ReaderMediaSidebarDockHeightMinimum or > ReaderMediaSidebarDockHeightMaximum)
            throw new ArgumentOutOfRangeException(nameof(ReaderMediaSidebarDockHeight),
                $"Supported range is {ReaderMediaSidebarDockHeightMinimum} to {ReaderMediaSidebarDockHeightMaximum}.");
        if (!Enum.IsDefined(TaggingPanelPlacement))
            throw new ArgumentOutOfRangeException(nameof(TaggingPanelPlacement));
        if (TaggingPanelDockHeight is < TaggingPanelDockHeightMinimum or > TaggingPanelDockHeightMaximum)
            throw new ArgumentOutOfRangeException(nameof(TaggingPanelDockHeight),
                $"Supported range is {TaggingPanelDockHeightMinimum} to {TaggingPanelDockHeightMaximum}.");
        if (!Enum.IsDefined(BooruMediaSidebarPlacement))
            throw new ArgumentOutOfRangeException(nameof(BooruMediaSidebarPlacement));
        if (BooruMediaSidebarDockHeight is < BooruMediaSidebarDockHeightMinimum or > BooruMediaSidebarDockHeightMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruMediaSidebarDockHeight),
                $"Supported range is {BooruMediaSidebarDockHeightMinimum} to {BooruMediaSidebarDockHeightMaximum}.");
    }
}

internal class DesktopPreferenceMediaDockHeightConverter : JsonConverter<int>
{
    private readonly int _defaultHeight;

    public DesktopPreferenceMediaDockHeightConverter() : this(AdaptiveMediaDockRules.BottomHeightDefault) { }

    protected DesktopPreferenceMediaDockHeightConverter(int defaultHeight) => _defaultHeight = defaultHeight;
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return Math.Clamp(value, AdaptiveMediaDockRules.BottomHeightMinimum, AdaptiveMediaDockRules.BottomHeightMaximum);
        reader.Skip();
        return _defaultHeight;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}

internal sealed class DesktopPreferenceTaggingDockHeightConverter : DesktopPreferenceMediaDockHeightConverter
{
    public DesktopPreferenceTaggingDockHeightConverter() : base(Config.TaggingPanelDockHeightDefault) { }
}
