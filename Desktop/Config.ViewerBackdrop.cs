using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    private bool? _disableEffectsOnBatteryOrRdp;
    private string _viewerBackdropMode = ViewerBackdropModeSolid;

    internal const string ViewerBackdropModeSolid = "Solid";
    internal const string ViewerBackdropModeBlurredMedia = "BlurredMedia";
    internal const string ViewerBackdropModeAmbient = "Ambient";

    internal static readonly IReadOnlyList<string> ViewerBackdropModes =
        Array.AsReadOnly(new[] { ViewerBackdropModeSolid, ViewerBackdropModeBlurredMedia, ViewerBackdropModeAmbient });

    internal const int ViewerBackdropIntensityPercentDefault = 40;
    internal const int ViewerBackdropIntensityPercentMinimum = 0;
    internal const int ViewerBackdropIntensityPercentMaximum = 100;

    internal const bool DisableEffectsOnBatteryOrRdpDefault = true;

    internal const int ViewerBackdropCacheEntriesDefault = 64;
    internal const int ViewerBackdropCacheEntriesMinimum = 0;
    internal const int ViewerBackdropCacheEntriesMaximum = 512;

    /// <summary>
    /// FX-05/FX-07: viewer letterbox backdrop effect ("Solid" default in 1.2.0, opt-in "BlurredMedia" or "Ambient").
    /// Viewer and video surfaces remain opaque in every mode.
    /// </summary>
    [JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string ViewerBackdropMode
    {
        get => _viewerBackdropMode;
        set => _viewerBackdropMode = NormalizeViewerBackdropMode(value);
    }

    internal static string NormalizeViewerBackdropMode(string? value)
    {
        string? name = value?.Trim();
        return ViewerBackdropModes.FirstOrDefault(mode => string.Equals(mode, name, StringComparison.OrdinalIgnoreCase))
            ?? ViewerBackdropModeSolid;
    }

    /// <summary>FX-05/FX-07: intensity of the blurred viewer backdrop or ambient glow in percent (default 40 %, range 0–100 %).</summary>
    [JsonConverter(typeof(DesktopPreferenceViewerBackdropIntensityPercentConverter))]
    public int ViewerBackdropIntensityPercent { get; set; } = ViewerBackdropIntensityPercentDefault;

    /// <summary>Section 5: automatically disable visual effects on battery power, power saver, or RDP sessions (default on).</summary>
    [JsonConverter(typeof(DesktopPreferenceTrueBooleanConverter))]
    public bool DisableEffectsOnBatteryOrRdp
    {
        get => _disableEffectsOnBatteryOrRdp ?? DisableEffectsOnBatteryOrRdpDefault;
        set => _disableEffectsOnBatteryOrRdp = value;
    }

    // Read the older window-border setting when the shared setting is absent, in either JSON property order.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal bool? DisableEffectsOnBatteryOrRemoteDesktop
    {
        get => null;
        set => _disableEffectsOnBatteryOrRdp ??= value;
    }

    /// <summary>FX-05/FX-07: maximum in-memory blurred/ambient viewer backdrop entries (default 64, range 0–512; 0 disables caching).</summary>
    [JsonConverter(typeof(DesktopPreferenceViewerBackdropCacheEntriesConverter))]
    public int ViewerBackdropCacheEntries { get; set; } = ViewerBackdropCacheEntriesDefault;

    private void ValidateViewerBackdrop()
    {
        if (ViewerBackdropIntensityPercent is < ViewerBackdropIntensityPercentMinimum or > ViewerBackdropIntensityPercentMaximum)
            throw new ArgumentOutOfRangeException(nameof(ViewerBackdropIntensityPercent),
                "ViewerBackdropIntensityPercent is outside its supported range (" + ViewerBackdropIntensityPercentMinimum + " to " + ViewerBackdropIntensityPercentMaximum + ").");
        if (ViewerBackdropCacheEntries is < ViewerBackdropCacheEntriesMinimum or > ViewerBackdropCacheEntriesMaximum)
            throw new ArgumentOutOfRangeException(nameof(ViewerBackdropCacheEntries),
                "ViewerBackdropCacheEntries is outside its supported range (" + ViewerBackdropCacheEntriesMinimum + " to " + ViewerBackdropCacheEntriesMaximum + ").");
    }
}

internal sealed class DesktopPreferenceViewerBackdropIntensityPercentConverter : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return Math.Clamp(value, Config.ViewerBackdropIntensityPercentMinimum, Config.ViewerBackdropIntensityPercentMaximum);
        reader.Skip();
        return Config.ViewerBackdropIntensityPercentDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

internal sealed class DesktopPreferenceViewerBackdropCacheEntriesConverter : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return Math.Clamp(value, Config.ViewerBackdropCacheEntriesMinimum, Config.ViewerBackdropCacheEntriesMaximum);
        reader.Skip();
        return Config.ViewerBackdropCacheEntriesDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}
