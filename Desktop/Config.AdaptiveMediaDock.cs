using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    internal const int MediaPanelDockHeightDefault = AdaptiveMediaDockRules.BottomHeightDefault;
    internal const int MediaPanelDockHeightMinimum = AdaptiveMediaDockRules.BottomHeightMinimum;
    internal const int MediaPanelDockHeightMaximum = AdaptiveMediaDockRules.BottomHeightMaximum;

    internal const int ReaderMediaSidebarDockHeightDefault = AdaptiveMediaDockRules.BottomHeightDefault;
    internal const int ReaderMediaSidebarDockHeightMinimum = AdaptiveMediaDockRules.BottomHeightMinimum;
    internal const int ReaderMediaSidebarDockHeightMaximum = AdaptiveMediaDockRules.BottomHeightMaximum;

    private MediaSidebarPlacement _mediaPanelPlacement = MediaSidebarPlacement.Auto;
    private MediaSidebarPlacement _readerMediaSidebarPlacement = MediaSidebarPlacement.Auto;

    public MediaSidebarPlacement MediaPanelPlacement
    {
        get => _mediaPanelPlacement;
        set => _mediaPanelPlacement = Enum.IsDefined(value) ? value : MediaSidebarPlacement.Auto;
    }

    [JsonConverter(typeof(DesktopPreferenceMediaDockHeightConverter))]
    public int MediaPanelDockHeight { get; set; } = MediaPanelDockHeightDefault;

    public MediaSidebarPlacement ReaderMediaSidebarPlacement
    {
        get => _readerMediaSidebarPlacement;
        set => _readerMediaSidebarPlacement = Enum.IsDefined(value) ? value : MediaSidebarPlacement.Auto;
    }

    [JsonConverter(typeof(DesktopPreferenceMediaDockHeightConverter))]
    public int ReaderMediaSidebarDockHeight { get; set; } = ReaderMediaSidebarDockHeightDefault;

    private void ClampAdaptiveMediaDockSettings()
    {
        MediaPanelDockHeight = Math.Clamp(MediaPanelDockHeight, MediaPanelDockHeightMinimum, MediaPanelDockHeightMaximum);
        ReaderMediaSidebarDockHeight = Math.Clamp(ReaderMediaSidebarDockHeight, ReaderMediaSidebarDockHeightMinimum, ReaderMediaSidebarDockHeightMaximum);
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
    }
}

internal sealed class DesktopPreferenceMediaDockHeightConverter : JsonConverter<int>
{
    public DesktopPreferenceMediaDockHeightConverter() { }
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return Math.Clamp(value, AdaptiveMediaDockRules.BottomHeightMinimum, AdaptiveMediaDockRules.BottomHeightMaximum);
        reader.Skip();
        return AdaptiveMediaDockRules.BottomHeightDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}
