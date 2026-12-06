using System;
using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    private string _accentColorMode = Desktop.Theming.AccentColorMode.System;

    /// <summary>
    /// FX-06 accent color mode: <c>"System"</c> (default: active theme's standard or saved accent, zero overhead),
    /// <c>"Media"</c> (contrast-clamped accent derived from the image or cached video poster shown in the gallery viewer),
    /// or <c>"Custom"</c> (pinned to the user's saved theme colors without media adaptation).
    /// </summary>
    [JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string AccentColorMode
    {
        get => _accentColorMode;
        set => _accentColorMode = Desktop.Theming.AccentColorMode.Normalize(value);
    }

    /// <summary>
    /// Disable dynamic visual effects (such as FX-06 media accent) while running on battery,
    /// in power-saver mode, or inside a remote desktop session (RDP/VNC/X2Go/SSH-X11). Default on.
    /// </summary>
    [JsonConverter(typeof(DesktopPreferenceTrueBooleanConverter))]
    public bool DisableEffectsOnBatteryOrRdp { get; set; } = true;

    /// <summary>
    /// Transition duration in milliseconds when the media accent changes between media (0 applies immediately).
    /// </summary>
    public int MediaAccentTransitionMs { get; set; } = MediaAccentTransitionMsDefault;
    internal const int MediaAccentTransitionMsDefault = 200;
    internal const int MediaAccentTransitionMsMinimum = 0;
    internal const int MediaAccentTransitionMsMaximum = 1_000;

    /// <summary>
    /// Maximum number of quantized media accent colors kept in memory (LRU cache).
    /// </summary>
    public int MediaAccentCacheEntries { get; set; } = MediaAccentCacheEntriesDefault;
    internal const int MediaAccentCacheEntriesDefault = 256;
    internal const int MediaAccentCacheEntriesMinimum = 16;
    internal const int MediaAccentCacheEntriesMaximum = 2_048;

    private void ClampAccentEffectsOnDeserialized()
    {
        MediaAccentTransitionMs = Math.Clamp(MediaAccentTransitionMs, MediaAccentTransitionMsMinimum, MediaAccentTransitionMsMaximum);
        MediaAccentCacheEntries = Math.Clamp(MediaAccentCacheEntries, MediaAccentCacheEntriesMinimum, MediaAccentCacheEntriesMaximum);
    }

    private void ValidateAccentEffects()
    {
        if (MediaAccentTransitionMs is < MediaAccentTransitionMsMinimum or > MediaAccentTransitionMsMaximum)
            throw new ArgumentOutOfRangeException(nameof(MediaAccentTransitionMs),
                $"MediaAccentTransitionMs is outside its supported range ({MediaAccentTransitionMsMinimum} to {MediaAccentTransitionMsMaximum}).");
        if (MediaAccentCacheEntries is < MediaAccentCacheEntriesMinimum or > MediaAccentCacheEntriesMaximum)
            throw new ArgumentOutOfRangeException(nameof(MediaAccentCacheEntries),
                $"MediaAccentCacheEntries is outside its supported range ({MediaAccentCacheEntriesMinimum} to {MediaAccentCacheEntriesMaximum}).");
    }

    private void CopyAccentEffectsFrom(Config source)
    {
        AccentColorMode = source.AccentColorMode;
        DisableEffectsOnBatteryOrRdp = source.DisableEffectsOnBatteryOrRdp;
        MediaAccentTransitionMs = source.MediaAccentTransitionMs;
        MediaAccentCacheEntries = source.MediaAccentCacheEntries;
    }
}
