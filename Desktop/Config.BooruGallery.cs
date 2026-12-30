using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;

namespace MeowChan;

[JsonConverter(typeof(DesktopPreferenceBooruGalleryDockViewConverter))]
public enum BooruGalleryDockView { Tiles, List }

public sealed record BooruDetailSectionChoices(bool? Info = null, bool? Tags = null);
public sealed record BooruDetailSectionPreferences
{
    public BooruDetailSectionChoices List { get; init; } = new();
    public BooruDetailSectionChoices Grid { get; init; } = new();
    public BooruDetailSectionChoices Gallery { get; init; } = new();
}

public partial class Config
{
    [JsonInclude, JsonConverter(typeof(DesktopPreferenceStringConverter))]
    internal string BooruViewerPlacement { get; set; } = string.Empty;

    internal (Size Size, PixelPoint Position)? ReadBooruViewerBounds()
    {
        string[] bounds = BooruViewerPlacement.Split(' ', 5);
        if (bounds.Length != 4
            || !double.TryParse(bounds[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double width)
            || !double.TryParse(bounds[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double height)
            || !int.TryParse(bounds[2], CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(bounds[3], CultureInfo.InvariantCulture, out int y)
            || !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return null;
        return (new Size(width, height), new PixelPoint(x, y));
    }

    internal void WriteBooruViewerBounds((Size Size, PixelPoint Position) bounds) =>
        BooruViewerPlacement = FormattableString.Invariant(
            $"{bounds.Size.Width:R} {bounds.Size.Height:R} {bounds.Position.X} {bounds.Position.Y}");

    public int BooruVideoAutoplayMaxMiB { get; set; } = BooruVideoAutoplayMaxMiBDefault;
    internal const int BooruVideoAutoplayMaxMiBDefault = ReaderHoverVideoMaxFileMiBDefault;
    internal const int BooruVideoAutoplayMaxMiBMinimum = ReaderHoverVideoMaxFileMiBMinimum;
    internal const int BooruVideoAutoplayMaxMiBMaximum = ReaderHoverVideoMaxFileMiBMaximum;

    public int BooruGalleryMaximumPixels { get; set; } = BooruGalleryMaximumPixelsDefault;
    internal const int BooruGalleryMaximumPixelsDefault = 40_000_000;
    internal const int BooruGalleryMaximumPixelsMinimum = 1_000_000;
    internal const int BooruGalleryMaximumPixelsMaximum = 80_000_000;

    public int BooruGalleryMaximumWidth { get; set; } = BooruGalleryMaximumWidthDefault;
    internal const int BooruGalleryMaximumWidthDefault = 2_048;
    internal const int BooruGalleryMaximumWidthMinimum = 256;
    internal const int BooruGalleryMaximumWidthMaximum = 4_096;

    public int BooruGalleryTimeoutSeconds { get; set; } = BooruGalleryTimeoutSecondsDefault;
    internal const int BooruGalleryTimeoutSecondsDefault = 60;
    internal const int BooruGalleryTimeoutSecondsMinimum = 1;
    internal const int BooruGalleryTimeoutSecondsMaximum = 90;

    internal const int BooruGalleryDockHeightDefault = 240;
    internal const int BooruGalleryDockHeightMinimum = 128;
    internal const int BooruGalleryDockHeightMaximum = 640;

    [JsonConverter(typeof(DesktopPreferenceBooruGalleryDockHeightConverter))]
    public int BooruGalleryDockHeight { get; set; } = BooruGalleryDockHeightDefault;
    [JsonConverter(typeof(DesktopPreferenceTrueBooleanConverter))]
    public bool BooruGalleryDockOpen { get; set; } = true;
    public BooruGalleryDockView BooruGalleryDockView { get; set; } = global::MeowChan.BooruGalleryDockView.Tiles;

    private string _booruGalleryTileSize = nameof(Desktop.MediaTileSize.Medium);
    [JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string BooruGalleryTileSize
    {
        get => _booruGalleryTileSize;
        set => _booruGalleryTileSize = Desktop.Controls.MediaTileSizes.Parse(value).ToString();
    }
    private string _booruGalleryTileFit = "Crop";
    [JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string BooruGalleryTileFit
    {
        get => _booruGalleryTileFit;
        set => _booruGalleryTileFit = Desktop.Booru.BooruTilePreferences.ParseFit(value).ToString();
    }
    private string _booruGalleryTileInfo = "Hover";
    [JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string BooruGalleryTileInfo
    {
        get => _booruGalleryTileInfo;
        set => _booruGalleryTileInfo = Desktop.Booru.BooruTilePreferences.ParseInfo(value).ToString();
    }

    public BooruDetailSectionPreferences? BooruDetailSections { get; set; }

    internal BooruDetailSectionPreferences EffectiveBooruDetailSections
    {
        get
        {
            if (BooruDetailSections is { } saved) return saved;
            BooruDetailSectionChoices legacy = new(BooruMediaInfoExpanded ? true : null, BooruSourceTagsExpanded ? null : false);
            return new() { List = legacy, Grid = legacy, Gallery = legacy };
        }
    }

    private void ValidateBooruGalleryLimits()
    {
        if (BooruVideoAutoplayMaxMiB is < BooruVideoAutoplayMaxMiBMinimum or > BooruVideoAutoplayMaxMiBMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruVideoAutoplayMaxMiB));
        if (BooruGalleryDockHeight is < BooruGalleryDockHeightMinimum or > BooruGalleryDockHeightMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruGalleryDockHeight),
                $"Supported range is {BooruGalleryDockHeightMinimum} to {BooruGalleryDockHeightMaximum}.");
        if (!Enum.IsDefined(BooruGalleryDockView))
            throw new ArgumentOutOfRangeException(nameof(BooruGalleryDockView));
        if (BooruGalleryMaximumPixels is < BooruGalleryMaximumPixelsMinimum or > BooruGalleryMaximumPixelsMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruGalleryMaximumPixels), $"Supported range is {BooruGalleryMaximumPixelsMinimum} to {BooruGalleryMaximumPixelsMaximum}.");
        if (BooruGalleryMaximumWidth is < BooruGalleryMaximumWidthMinimum or > BooruGalleryMaximumWidthMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruGalleryMaximumWidth), $"Supported range is {BooruGalleryMaximumWidthMinimum} to {BooruGalleryMaximumWidthMaximum}.");
        if (BooruGalleryTimeoutSeconds is < BooruGalleryTimeoutSecondsMinimum or > BooruGalleryTimeoutSecondsMaximum)
            throw new ArgumentOutOfRangeException(nameof(BooruGalleryTimeoutSeconds), $"Supported range is {BooruGalleryTimeoutSecondsMinimum} to {BooruGalleryTimeoutSecondsMaximum}.");
    }

    private void CopyBooruGalleryLimitsFrom(Config source)
    {
        BooruVideoAutoplayMaxMiB = source.BooruVideoAutoplayMaxMiB;
        // The bar's height, state and view are changed directly by the Booru view while Settings is open: only a value the draft changed against
        // its loaded baseline takes over (a draft without a baseline compares with the live value, as before).
        if (source.BooruGalleryDockHeight != (source.SettingsBaselineBooruDockHeight ?? BooruGalleryDockHeight))
            BooruGalleryDockHeight = source.BooruGalleryDockHeight;
        if (source.BooruGalleryDockOpen != (source.SettingsBaselineBooruDockOpen ?? BooruGalleryDockOpen))
            BooruGalleryDockOpen = source.BooruGalleryDockOpen;
        if (source.BooruGalleryDockView != (source.SettingsBaselineBooruDockView ?? BooruGalleryDockView))
            BooruGalleryDockView = source.BooruGalleryDockView;
        BooruGalleryTileSize = source.BooruGalleryTileSize;
        BooruGalleryTileFit = source.BooruGalleryTileFit;
        BooruGalleryTileInfo = source.BooruGalleryTileInfo;
        BooruDetailSections = source.BooruDetailSections;
        BooruGalleryMaximumPixels = source.BooruGalleryMaximumPixels;
        BooruGalleryMaximumWidth = source.BooruGalleryMaximumWidth;
        BooruGalleryTimeoutSeconds = source.BooruGalleryTimeoutSeconds;
    }
}

internal sealed class DesktopPreferenceBooruGalleryDockHeightConverter : JsonConverter<int>
{
    public DesktopPreferenceBooruGalleryDockHeightConverter() { }
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return Math.Clamp(value, Config.BooruGalleryDockHeightMinimum, Config.BooruGalleryDockHeightMaximum);
        reader.Skip();
        return Config.BooruGalleryDockHeightDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}

internal sealed class DesktopPreferenceBooruGalleryDockViewConverter : JsonConverter<BooruGalleryDockView>
{
    public DesktopPreferenceBooruGalleryDockViewConverter() { }
    public override bool HandleNull => true;

    public override BooruGalleryDockView Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse(reader.GetString(), ignoreCase: true, out BooruGalleryDockView view)
            && Enum.IsDefined(view)) return view;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)
            && Enum.IsDefined((BooruGalleryDockView)value)) return (BooruGalleryDockView)value;
        reader.Skip();
        return BooruGalleryDockView.Tiles;
    }

    public override void Write(Utf8JsonWriter writer, BooruGalleryDockView value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
