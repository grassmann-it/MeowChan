using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

[JsonConverter(typeof(InspectorSplitModeConverter))]
public enum InspectorSplitMode { Auto, On, Off }

[JsonConverter(typeof(InspectorDetailTabConverter))]
public enum InspectorDetailTab { Info, Posts, Media, Last, Problems }

[JsonConverter(typeof(DetailsDockSizeConverter))]
public enum DetailsDockSize { Bar, Compact, Half, Large, Custom }

public partial class Config
{
    internal const int InspectorTileCountDefault = 48, InspectorTileCountMinimum = 6, InspectorTileCountMaximum = 240;
    // A horizontal dock keeps the preview beside the list even in the 180 DIP preset.
    // The transport overlays the picture when less than 200 DIP remain below the tabs.
    internal const double InspectorStageRightMinimumHeight = 420, InspectorStageBottomMinimumHeight = 72;
    internal const double InspectorStageMinimumPaneHeight = 140, InspectorStageMinimumPaneWidth = 240;
    private const double InspectorStageHorizontalChrome = 24;
    internal const double InspectorStageRightMinimumWidth = InspectorStageMinimumPaneWidth + InspectorStageHorizontalChrome;
    internal const double InspectorStageBottomMinimumWidth =
        InspectorStageMinimumPaneWidth * 2 + DetailsDockRules.Grip + InspectorStageHorizontalChrome;
    internal const double InspectorStageRightSideBySideMinimumWidth =
        ThreadPreviewRules.SplitPostsMinimum + DetailsDockRules.Grip + ThreadPreviewRules.SplitMediaMinimum;
    internal const int InspectorStageRightPercentDefault = 100 - InspectorSplitPostsPercentDefault, InspectorStageBottomPercentDefault = 60, InspectorStageStackedPercentDefault = 70;
    internal const int InspectorPostsStageStackedPercentDefault = 40;
    internal const int InspectorStagePercentMinimum = 25, InspectorStagePercentMaximum = 75;
    internal const int InspectorTileSizeDefault = 72, InspectorTileSizeMinimum = 56, InspectorTileSizeMaximum = 120;
    internal const int InspectorTileMinimumEdgeDefault = 140, InspectorTileMaximumEdgeDefault = 260;
    internal const int InspectorTileEdgeMinimum = 56, InspectorTileEdgeMaximum = 480;
    internal const int InspectorPostLimitDefault = 24, InspectorPostLimitMinimum = 5, InspectorPostLimitMaximum = 100;
    // MR-02: an opened post's image may take this share of the visible list height; the strip beside a large image holds this many thumbnails.
    private const int PreviousInspectorMediaHeightPercentDefault = 60;
    internal const int InspectorMediaHeightPercentDefault = 100, InspectorMediaHeightPercentMinimum = 30, InspectorMediaHeightPercentMaximum = 100;
    internal const int InspectorMediaStripDefault = 4, InspectorMediaStripMinimum = 2, InspectorMediaStripMaximum = 8;
    // MR-05: lines of a quoted post shown inside an opened post, and how many answering posts its "Replies" line lists before "+n more".
    internal const int InspectorQuoteLinesDefault = 6, InspectorQuoteLinesMinimum = 2, InspectorQuoteLinesMaximum = 20;
    internal const int InspectorReplyRefsDefault = 12, InspectorReplyRefsMinimum = 4, InspectorReplyRefsMaximum = 48;
    internal const int InspectorSplitPostsPercentDefault = 42, InspectorSplitPostsPercentMinimum = 30, InspectorSplitPostsPercentMaximum = 70;
    internal const int InspectorExcerptLinesDefault = 3, InspectorExcerptLinesMinimum = 1, InspectorExcerptLinesMaximum = 8;
    internal const double DownloadsInspectorDockWidthDefault = 320, DownloadsInspectorDockWidthMinimum = 288,
        DownloadsInspectorDockWidthMaximum = 1200, DownloadsInspectorDockWidthWide = 560, DownloadsInspectorDockWidthReading = 880;
    internal const int InspectorCompactThumbnailBelowDefault = 520, InspectorCompactThumbnailBelowMinimum = 400, InspectorCompactThumbnailBelowMaximum = 800;
    private int _inspectorCompactThumbnailBelow = InspectorCompactThumbnailBelowDefault;

    public int InspectorCompactThumbnailBelow
    {
        get => _inspectorCompactThumbnailBelow;
        set => _inspectorCompactThumbnailBelow = Math.Clamp(value, InspectorCompactThumbnailBelowMinimum, InspectorCompactThumbnailBelowMaximum);
    }

    internal const int InspectorMediaInfoWidthDefault = 320, InspectorMediaInfoWidthMinimum = 200, InspectorMediaInfoWidthMaximum = 400;
    private int _inspectorMediaInfoWidth = InspectorMediaInfoWidthDefault;

    public int InspectorMediaInfoWidth
    {
        get => _inspectorMediaInfoWidth;
        set => _inspectorMediaInfoWidth = Math.Clamp(value, InspectorMediaInfoWidthMinimum, InspectorMediaInfoWidthMaximum);
    }

    private int _inspectorSplitPostsPercent = InspectorSplitPostsPercentDefault;
    private int _inspectorExcerptLines = InspectorExcerptLinesDefault;
    private InspectorSplitMode _inspectorSplitMode;
    private double? _downloadsInspectorDockWidth;
    private int _inspectorPostLimit = InspectorPostLimitDefault;
    private int _inspectorMediaHeightPercent = InspectorMediaHeightPercentDefault;
    private int _inspectorMediaStrip = InspectorMediaStripDefault;
    private int _inspectorQuoteLines = InspectorQuoteLinesDefault;
    private int _inspectorReplyRefs = InspectorReplyRefsDefault;
    private int _inspectorTileCount = InspectorTileCountDefault;
    private int _inspectorPostsStageStackedPercent = InspectorPostsStageStackedPercentDefault;
    private int _inspectorStageStackedPercent = InspectorStageStackedPercentDefault;
    private int _inspectorStageRightPercent = InspectorStageRightPercentDefault;
    private int _inspectorStageBottomPercent = InspectorStageBottomPercentDefault;
    private int _inspectorTileSize = InspectorTileSizeDefault;
    private int _inspectorTileMinimumEdge = InspectorTileMinimumEdgeDefault;
    private int _inspectorTileMaximumEdge = InspectorTileMaximumEdgeDefault;

    private bool _downloadsInspectorClosedWide;

    // A queued save must not undo the next gesture, even if it starts its I/O
    // after that gesture. Only a live config needs to track edits, not its clones.
    private readonly object _dockGate = new();
    private Dictionary<string, long>? _dockEdits;
    private long _dockRevision;

    internal long CaptureDockEdits()
    {
        lock (_dockGate)
        {
            _dockEdits ??= new(StringComparer.Ordinal);
            return _dockRevision;
        }
    }

    private void EditDock<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        lock (_dockGate)
        {
            field = value;
            if (_dockEdits != null) _dockEdits[property] = ++_dockRevision;
        }
    }

    internal void CopyDockFrom(Config saved, IReadOnlyDictionary<string, long>? queued = null)
    {
        lock (_dockGate)
        {
            bool CanApply(string property) => queued == null ||
                (queued.TryGetValue(property, out long atSave)
                    && (_dockEdits == null || !_dockEdits.TryGetValue(property, out long edit) || edit <= atSave));

            if (CanApply(nameof(ThreadPreviewPlacement))) _threadPreviewPlacement = saved.ThreadPreviewPlacement;
            if (CanApply(nameof(DownloadsLayoutLocked))) _downloadsLayoutLocked = saved.DownloadsLayoutLocked;
            if (CanApply(nameof(DownloadsPanelDrag))) _downloadsPanelDrag = saved.DownloadsPanelDrag;
            if (CanApply(nameof(DownloadsInspectorClosedWide))) _downloadsInspectorClosedWide = saved.DownloadsInspectorClosedWide;
            if (CanApply(nameof(DownloadsDetailsDockSize))) _downloadsDetailsDockSize = saved.DownloadsDetailsDockSize;
            if (CanApply(nameof(DownloadsDetailsDockHeight))) _downloadsDetailsDockHeight = saved.DownloadsDetailsDockHeight;
            if (CanApply(nameof(InspectorSplitPostsPercent))) _inspectorSplitPostsPercent = saved.InspectorSplitPostsPercent;
            if (CanApply(nameof(InspectorStageRightPercent))) _inspectorStageRightPercent = saved.InspectorStageRightPercent;
            if (CanApply(nameof(InspectorStageBottomPercent))) _inspectorStageBottomPercent = saved.InspectorStageBottomPercent;
            if (CanApply(nameof(InspectorStageBottomPercentManual))) _inspectorStageBottomPercentManual = saved.InspectorStageBottomPercentManual;
            if (CanApply(nameof(InspectorPostsStageStackedPercent))) _inspectorPostsStageStackedPercent = saved.InspectorPostsStageStackedPercent;
            if (CanApply(nameof(InspectorStageStackedPercent))) _inspectorStageStackedPercent = saved.InspectorStageStackedPercent;
        }
    }

    [JsonConverter(typeof(DesktopPreferenceBooleanConverter))]
    public bool DownloadsInspectorClosedWide
    {
        get => _downloadsInspectorClosedWide;
        set => EditDock(ref _downloadsInspectorClosedWide, value);
    }

    [JsonConverter(typeof(DownloadsInspectorDockWidthConverter))]
    public double? DownloadsInspectorDockWidth
    {
        get => _downloadsInspectorDockWidth;
        set => _downloadsInspectorDockWidth = value is double width && double.IsFinite(width)
            ? Math.Clamp(width, DownloadsInspectorDockWidthMinimum, DownloadsInspectorDockWidthMaximum)
            : null;
    }

    internal const double DownloadsDetailsDockHeightDefault = 280, DownloadsDetailsDockHeightMaximum = 4096;
    internal const int DownloadsDetailsListRowsDefault = 3, DownloadsDetailsListRowsMinimum = 2, DownloadsDetailsListRowsMaximum = 8;

    private DetailsDockSize _downloadsDetailsDockSize = DetailsDockSize.Half;
    private double _downloadsDetailsDockHeight = DownloadsDetailsDockHeightDefault;
    private int _downloadsDetailsListRows = DownloadsDetailsListRowsDefault;

    public DetailsDockSize DownloadsDetailsDockSize
    {
        get => _downloadsDetailsDockSize;
        set => EditDock(ref _downloadsDetailsDockSize, Enum.IsDefined(value) ? value : DetailsDockSize.Half);
    }

    [JsonConverter(typeof(DownloadsDetailsDockHeightConverter))]
    public double DownloadsDetailsDockHeight
    {
        get => _downloadsDetailsDockHeight;
        set => EditDock(ref _downloadsDetailsDockHeight, double.IsFinite(value)
            ? Math.Clamp(value, DetailsDockRules.CompactHeight, DownloadsDetailsDockHeightMaximum)
            : DownloadsDetailsDockHeightDefault);
    }

    public int DownloadsDetailsListRows
    {
        get => _downloadsDetailsListRows;
        set => _downloadsDetailsListRows = Math.Clamp(value, DownloadsDetailsListRowsMinimum, DownloadsDetailsListRowsMaximum);
    }

    public int InspectorPostLimit
    {
        get => _inspectorPostLimit;
        set => _inspectorPostLimit = Math.Clamp(value, InspectorPostLimitMinimum, InspectorPostLimitMaximum);
    }

    public InspectorDetailTab InspectorStartupTab { get; set; } = InspectorDetailTab.Posts;
    public bool DownloadsOpeningPostExpanded { get; set; }
    public bool? DownloadsOpeningPostChoice { get; set; }
    public bool InspectorPostsWithMedia { get; set; }

    public InspectorDetailTab LastInspectorTab { get; set; } = InspectorDetailTab.Posts;
    [JsonConverter(typeof(WatcherInspectorDetailTabConverter))]
    public InspectorDetailTab LastWatcherInspectorTab { get; set; } = InspectorDetailTab.Info;

    internal InspectorDetailTab GetInspectorStartupTab(bool watcher)
    {
        InspectorDetailTab tab = InspectorStartupTab == InspectorDetailTab.Last
            ? (watcher ? LastWatcherInspectorTab : LastInspectorTab) : InspectorStartupTab;
        if (tab is InspectorDetailTab.Info or InspectorDetailTab.Posts or InspectorDetailTab.Media) return tab;
        return watcher ? InspectorDetailTab.Info : InspectorDetailTab.Posts;
    }

    public InspectorSplitMode InspectorSplitMode
    {
        get => _inspectorSplitMode;
        set => _inspectorSplitMode = Enum.IsDefined(value) ? value : InspectorSplitMode.Auto;
    }

    public int InspectorSplitPostsPercent
    {
        get => _inspectorSplitPostsPercent;
        set => EditDock(ref _inspectorSplitPostsPercent, Math.Clamp(value, InspectorSplitPostsPercentMinimum, InspectorSplitPostsPercentMaximum));
    }

    public bool InspectorSplitFacts { get; set; }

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

    public int InspectorPostsStageStackedPercent
    {
        get => _inspectorPostsStageStackedPercent;
        set => EditDock(ref _inspectorPostsStageStackedPercent, Math.Clamp(value, InspectorStagePercentMinimum, InspectorStagePercentMaximum));
    }

    public int InspectorStageStackedPercent
    {
        get => _inspectorStageStackedPercent;
        set => EditDock(ref _inspectorStageStackedPercent, Math.Clamp(value, InspectorStagePercentMinimum, InspectorStagePercentMaximum));
    }

    public int InspectorStageRightPercent
    {
        get => _inspectorStageRightPercent;
        set => EditDock(ref _inspectorStageRightPercent, Math.Clamp(value, InspectorStagePercentMinimum, InspectorStagePercentMaximum));
    }

    [JsonConverter(typeof(DesktopPreferenceBooleanConverter))]
    public bool InspectorStageBottomPercentManual
    {
        get => _inspectorStageBottomPercentManual;
        set => EditDock(ref _inspectorStageBottomPercentManual, value);
    }

    private bool _inspectorStageBottomPercentManual;

    public int InspectorStageBottomPercent
    {
        get => _inspectorStageBottomPercent;
        set => EditDock(ref _inspectorStageBottomPercent, Math.Clamp(value, InspectorStagePercentMinimum, InspectorStagePercentMaximum));
    }

    internal static int InspectorStagePercentDefault(bool bottom, bool stacked = false, bool posts = false) =>
        stacked ? (posts ? InspectorPostsStageStackedPercentDefault : InspectorStageStackedPercentDefault)
            : bottom ? InspectorStageBottomPercentDefault : InspectorStageRightPercentDefault;

    internal int InspectorStagePercent(bool bottom, bool stacked = false, bool posts = false) =>
        stacked ? (posts ? InspectorPostsStageStackedPercent : InspectorStageStackedPercent)
            : bottom ? InspectorStageBottomPercent : InspectorStageRightPercent;

    internal void SetInspectorStagePercent(bool bottom, int percent, bool stacked = false, bool posts = false, bool manual = true)
    {
        if (stacked && posts) InspectorPostsStageStackedPercent = percent;
        else if (stacked) InspectorStageStackedPercent = percent;
        else if (bottom)
        {
            InspectorStageBottomPercent = percent;
            InspectorStageBottomPercentManual = manual;
        }
        else InspectorStageRightPercent = percent;
    }

    public int InspectorTileSize
    {
        get => _inspectorTileSize;
        set => _inspectorTileSize = Math.Clamp(value, InspectorTileSizeMinimum, InspectorTileSizeMaximum);
    }

    public int InspectorTileMinimumEdge
    {
        get => _inspectorTileMinimumEdge;
        set => _inspectorTileMinimumEdge = Math.Clamp(value, InspectorTileEdgeMinimum, InspectorTileEdgeMaximum);
    }

    public int InspectorTileMaximumEdge
    {
        get => Math.Max(_inspectorTileMinimumEdge, _inspectorTileMaximumEdge);
        set => _inspectorTileMaximumEdge = Math.Clamp(value, InspectorTileEdgeMinimum, InspectorTileEdgeMaximum);
    }
}

internal sealed class DownloadsInspectorDockWidthConverter : JsonConverter<double?>
{
    public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out double value))
            return value;
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (value is double width) writer.WriteNumberValue(width);
        else writer.WriteNullValue();
    }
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

internal sealed class InspectorDetailTabConverter : JsonConverter<InspectorDetailTab>
{
    public override bool HandleNull => true;

    public override InspectorDetailTab Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse(reader.GetString(), ignoreCase: true, out InspectorDetailTab mode)
            && Enum.IsDefined(mode)) return mode;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)
            && Enum.IsDefined((InspectorDetailTab)value)) return (InspectorDetailTab)value;
        reader.Skip();
        return InspectorDetailTab.Posts;
    }

    public override void Write(Utf8JsonWriter writer, InspectorDetailTab value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

internal sealed class WatcherInspectorDetailTabConverter : JsonConverter<InspectorDetailTab>
{
    public override bool HandleNull => true;

    public override InspectorDetailTab Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse(reader.GetString(), ignoreCase: true, out InspectorDetailTab mode)
            && Enum.IsDefined(mode)) return mode;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)
            && Enum.IsDefined((InspectorDetailTab)value)) return (InspectorDetailTab)value;
        reader.Skip();
        return InspectorDetailTab.Info;
    }

    public override void Write(Utf8JsonWriter writer, InspectorDetailTab value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

internal sealed class DownloadsDetailsDockHeightConverter : JsonConverter<double>
{
    public override bool HandleNull => true;

    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out double value))
            return value;
        reader.Skip();
        return Config.DownloadsDetailsDockHeightDefault;
    }

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}

internal sealed class DetailsDockSizeConverter : JsonConverter<DetailsDockSize>
{
    public override bool HandleNull => true;

    public override DetailsDockSize Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse(reader.GetString(), ignoreCase: true, out DetailsDockSize size)
            && Enum.IsDefined(size)) return size;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)
            && Enum.IsDefined((DetailsDockSize)value)) return (DetailsDockSize)value;
        reader.Skip();
        return DetailsDockSize.Half;
    }

    public override void Write(Utf8JsonWriter writer, DetailsDockSize value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
