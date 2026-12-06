using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

[JsonConverter(typeof(InspectorSplitModeConverter))]
public enum InspectorSplitMode { Auto, On, Off }

[JsonConverter(typeof(InspectorPreviewStartupConverter))]
public enum InspectorPreviewStartup { Last, Collapsed, Expanded }

public partial class Config
{
    internal const int InspectorTileCountDefault = 48, InspectorTileCountMinimum = 6, InspectorTileCountMaximum = 240;
    internal const int InspectorTileSizeDefault = 72, InspectorTileSizeMinimum = 56, InspectorTileSizeMaximum = 120;
    internal const int InspectorPostLimitDefault = 24, InspectorPostLimitMinimum = 5, InspectorPostLimitMaximum = 100;
    // Share of the space available to the details and preview rows, after their fixed chrome.
    internal const int InspectorHeaderPercentDefault = 30, InspectorHeaderPercentMinimum = 20, InspectorHeaderPercentMaximum = 50;
    // MR-02: an opened post's image may take this share of the visible list height; the strip beside a large image holds this many thumbnails.
    internal const int InspectorMediaHeightPercentDefault = 60, InspectorMediaHeightPercentMinimum = 30, InspectorMediaHeightPercentMaximum = 90;
    internal const int InspectorMediaStripDefault = 4, InspectorMediaStripMinimum = 2, InspectorMediaStripMaximum = 8;
    // MR-05: lines of a quoted post shown inside an opened post, and how many answering posts its "Replies" line lists before "+n more".
    internal const int InspectorQuoteLinesDefault = 6, InspectorQuoteLinesMinimum = 2, InspectorQuoteLinesMaximum = 20;
    internal const int InspectorReplyRefsDefault = 12, InspectorReplyRefsMinimum = 4, InspectorReplyRefsMaximum = 48;
    internal const int InspectorSplitPostsPercentDefault = 42, InspectorSplitPostsPercentMinimum = 30, InspectorSplitPostsPercentMaximum = 70;
    internal const int InspectorExcerptLinesDefault = 3, InspectorExcerptLinesMinimum = 1, InspectorExcerptLinesMaximum = 8;
    internal const double DownloadsInspectorDockWidthDefault = 320, DownloadsInspectorDockWidthMinimum = 288,
        DownloadsInspectorDockWidthMaximum = 1200, DownloadsInspectorDockWidthWide = 560, DownloadsInspectorDockWidthReading = 880;
    private int _inspectorSplitPostsPercent = InspectorSplitPostsPercentDefault;
    private int _inspectorExcerptLines = InspectorExcerptLinesDefault;
    private InspectorSplitMode _inspectorSplitMode;
    private double _downloadsInspectorDockWidth = DownloadsInspectorDockWidthDefault;
    private int _inspectorPostLimit = InspectorPostLimitDefault;
    private double _inspectorHeaderPercent = InspectorHeaderPercentDefault;
    private int _inspectorMediaHeightPercent = InspectorMediaHeightPercentDefault;
    private int _inspectorMediaStrip = InspectorMediaStripDefault;
    private int _inspectorQuoteLines = InspectorQuoteLinesDefault;
    private int _inspectorReplyRefs = InspectorReplyRefsDefault;
    private int _inspectorTileCount = InspectorTileCountDefault;
    private int _inspectorTileSize = InspectorTileSizeDefault;

    [JsonConverter(typeof(DownloadsInspectorDockWidthConverter))]
    public double DownloadsInspectorDockWidth
    {
        get => _downloadsInspectorDockWidth;
        set => _downloadsInspectorDockWidth = double.IsFinite(value)
            ? Math.Clamp(value, DownloadsInspectorDockWidthMinimum, DownloadsInspectorDockWidthMaximum)
            : DownloadsInspectorDockWidthDefault;
    }

    public int InspectorPostLimit
    {
        get => _inspectorPostLimit;
        set => _inspectorPostLimit = Math.Clamp(value, InspectorPostLimitMinimum, InspectorPostLimitMaximum);
    }

    public double InspectorHeaderPercent
    {
        get => _inspectorHeaderPercent;
        set => _inspectorHeaderPercent = double.IsFinite(value)
            ? Math.Clamp(value, InspectorHeaderPercentMinimum, InspectorHeaderPercentMaximum)
            : InspectorHeaderPercentDefault;
    }

    public InspectorPreviewStartup InspectorPreviewStartup { get; set; }

    internal bool GetInspectorPreviewStartupExpanded() => InspectorPreviewStartup switch
    {
        InspectorPreviewStartup.Expanded => true,
        InspectorPreviewStartup.Collapsed => false,
        _ => GetLayoutProfile(WorkspaceMode).InspectorPreviewExpanded
    };

    public InspectorSplitMode InspectorSplitMode
    {
        get => _inspectorSplitMode;
        set => _inspectorSplitMode = Enum.IsDefined(value) ? value : InspectorSplitMode.Auto;
    }

    public int InspectorSplitPostsPercent
    {
        get => _inspectorSplitPostsPercent;
        set => _inspectorSplitPostsPercent = Math.Clamp(value, InspectorSplitPostsPercentMinimum, InspectorSplitPostsPercentMaximum);
    }

    public int InspectorExcerptLines
    {
        get => _inspectorExcerptLines;
        set => _inspectorExcerptLines = Math.Clamp(value, InspectorExcerptLinesMinimum, InspectorExcerptLinesMaximum);
    }

    public int InspectorMediaHeightPercent
    {
        get => _inspectorMediaHeightPercent;
        set => _inspectorMediaHeightPercent = Math.Clamp(value, InspectorMediaHeightPercentMinimum, InspectorMediaHeightPercentMaximum);
    }

    public int InspectorMediaStrip
    {
        get => _inspectorMediaStrip;
        set => _inspectorMediaStrip = Math.Clamp(value, InspectorMediaStripMinimum, InspectorMediaStripMaximum);
    }

    public int InspectorQuoteLines
    {
        get => _inspectorQuoteLines;
        set => _inspectorQuoteLines = Math.Clamp(value, InspectorQuoteLinesMinimum, InspectorQuoteLinesMaximum);
    }

    public int InspectorReplyRefs
    {
        get => _inspectorReplyRefs;
        set => _inspectorReplyRefs = Math.Clamp(value, InspectorReplyRefsMinimum, InspectorReplyRefsMaximum);
    }

    public int InspectorTileCount
    {
        get => _inspectorTileCount;
        set => _inspectorTileCount = Math.Clamp(value, InspectorTileCountMinimum, InspectorTileCountMaximum);
    }

    public int InspectorTileSize
    {
        get => _inspectorTileSize;
        set => _inspectorTileSize = Math.Clamp(value, InspectorTileSizeMinimum, InspectorTileSizeMaximum);
    }
}

internal sealed class DownloadsInspectorDockWidthConverter : JsonConverter<double>
{
    public override bool HandleNull => true;

    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out double value))
            return value;
        reader.Skip();
        return Config.DownloadsInspectorDockWidthDefault;
    }

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}

internal sealed class InspectorSplitModeConverter : JsonConverter<InspectorSplitMode>
{
    public override bool HandleNull => true;

    public override InspectorSplitMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse(reader.GetString(), ignoreCase: true, out InspectorSplitMode mode)
            && Enum.IsDefined(mode)) return mode;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)
            && Enum.IsDefined((InspectorSplitMode)value)) return (InspectorSplitMode)value;
        reader.Skip();
        return InspectorSplitMode.Auto;
    }

    public override void Write(Utf8JsonWriter writer, InspectorSplitMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

internal sealed class InspectorPreviewStartupConverter : JsonConverter<InspectorPreviewStartup>
{
    public override bool HandleNull => true;

    public override InspectorPreviewStartup Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse(reader.GetString(), ignoreCase: true, out InspectorPreviewStartup mode)
            && Enum.IsDefined(mode)) return mode;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)
            && Enum.IsDefined((InspectorPreviewStartup)value)) return (InspectorPreviewStartup)value;
        reader.Skip();
        return InspectorPreviewStartup.Last;
    }

    public override void Write(Utf8JsonWriter writer, InspectorPreviewStartup value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
