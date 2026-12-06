using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    internal const int InspectorTileCountDefault = 48, InspectorTileCountMinimum = 6, InspectorTileCountMaximum = 240;
    internal const int InspectorTileSizeDefault = 72, InspectorTileSizeMinimum = 56, InspectorTileSizeMaximum = 120;
    internal const int InspectorPostLimitDefault = 24, InspectorPostLimitMinimum = 5, InspectorPostLimitMaximum = 100;
    // MR-01: share of the details panel height the header may take before the post list; the list keeps the rest.
    internal const int InspectorHeaderPercentDefault = 30, InspectorHeaderPercentMinimum = 20, InspectorHeaderPercentMaximum = 50;
    // MR-02: an opened post's image may take this share of the visible list height; the strip beside a large image holds this many thumbnails.
    internal const int InspectorMediaHeightPercentDefault = 60, InspectorMediaHeightPercentMinimum = 30, InspectorMediaHeightPercentMaximum = 90;
    internal const int InspectorMediaStripDefault = 4, InspectorMediaStripMinimum = 2, InspectorMediaStripMaximum = 8;
    // MR-05: lines of a quoted post shown inside an opened post, and how many answering posts its "Replies" line lists before "+n more".
    internal const int InspectorQuoteLinesDefault = 6, InspectorQuoteLinesMinimum = 2, InspectorQuoteLinesMaximum = 20;
    internal const int InspectorReplyRefsDefault = 12, InspectorReplyRefsMinimum = 4, InspectorReplyRefsMaximum = 48;
    // MR-06 (Tom 06.12.2026): the dock reads up to 720; the splitter's double-click alternates Default and Wide.
    internal const double DownloadsInspectorDockWidthDefault = 320, DownloadsInspectorDockWidthMinimum = 288,
        DownloadsInspectorDockWidthMaximum = 720, DownloadsInspectorDockWidthWide = 560;
    private double _downloadsInspectorDockWidth = DownloadsInspectorDockWidthDefault;
    private int _inspectorPostLimit = InspectorPostLimitDefault;
    private int _inspectorHeaderPercent = InspectorHeaderPercentDefault;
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

    public int InspectorHeaderPercent
    {
        get => _inspectorHeaderPercent;
        set => _inspectorHeaderPercent = Math.Clamp(value, InspectorHeaderPercentMinimum, InspectorHeaderPercentMaximum);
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
