using System;
using System.IO;
using System.Text.Json;
using MeowChan.Persistence;
using MeowChan.Desktop;

namespace MeowChan;

public partial class Config
{
    public int ProfileActivationTimeoutMilliseconds { get; set; } = ProfileActivationTimeoutMillisecondsDefault;

    internal const int ProfileActivationTimeoutMillisecondsDefault = 1500;
    internal const int ProfileActivationTimeoutMillisecondsMinimum = 100;
    // Leave headroom for process startup and exit within the two-second activation target.
    internal const int ProfileActivationTimeoutMillisecondsMaximum = 1500;

    public bool AcceptBrowserLinks { get; set; } = AcceptBrowserLinksDefault;
    internal const bool AcceptBrowserLinksDefault = true;

    public int ProfileUrlCount { get; set; } = ProfileUrlCountDefault;
    public int ProfileUrlLengthKiB { get; set; } = ProfileUrlLengthKiBDefault;
    public int ProfileUrlTimeoutMilliseconds { get; set; } = ProfileUrlTimeoutMillisecondsDefault;

    internal const int ProfileUrlCountDefault = 32;
    internal const int ProfileUrlCountMinimum = 1;
    internal const int ProfileUrlCountMaximum = 64;
    internal const int ProfileUrlLengthKiBDefault = 4;
    internal const int ProfileUrlLengthKiBMinimum = 1;
    internal const int ProfileUrlLengthKiBMaximum = 16;
    internal const int ProfileUrlTimeoutMillisecondsDefault = 15000;
    internal const int ProfileUrlTimeoutMillisecondsMinimum = 500;
    internal const int ProfileUrlTimeoutMillisecondsMaximum = 60000;

    internal UrlCommandLimits GetProfileUrlLimits() => ClampProfileUrlLimits(ProfileUrlCount, ProfileUrlLengthKiB,
        ProfileUrlTimeoutMilliseconds);

    private static UrlCommandLimits ClampProfileUrlLimits(int count, int lengthKiB, int milliseconds) =>
        new(Math.Clamp(count, ProfileUrlCountMinimum, ProfileUrlCountMaximum),
            Math.Clamp(lengthKiB, ProfileUrlLengthKiBMinimum, ProfileUrlLengthKiBMaximum),
            Math.Clamp(milliseconds, ProfileUrlTimeoutMillisecondsMinimum, ProfileUrlTimeoutMillisecondsMaximum));

    private static int ClampProfileActivationTimeout(int milliseconds) => Math.Clamp(milliseconds,
        ProfileActivationTimeoutMillisecondsMinimum, ProfileActivationTimeoutMillisecondsMaximum);

    internal static TimeSpan ReadProfileActivationTimeout(string workingProfile) => TimeSpan.FromMilliseconds(
        ClampProfileActivationTimeout(ReadActivationSetting(workingProfile,
            settings => ReadInt(settings, nameof(ProfileActivationTimeoutMilliseconds), ProfileActivationTimeoutMillisecondsDefault))));

    internal static UrlCommandLimits ReadProfileUrlLimits(string workingProfile) => ReadActivationSetting(workingProfile,
        settings => ClampProfileUrlLimits(ReadInt(settings, nameof(ProfileUrlCount), ProfileUrlCountDefault),
            ReadInt(settings, nameof(ProfileUrlLengthKiB), ProfileUrlLengthKiBDefault),
            ReadInt(settings, nameof(ProfileUrlTimeoutMilliseconds), ProfileUrlTimeoutMillisecondsDefault)));

    private static int ReadInt(JsonElement settings, string key, int fallback) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(key, out JsonElement value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int saved) ? saved : fallback;

    // The second process has no lease and must not load or migrate the full configuration.
    private static T ReadActivationSetting<T>(string workingProfile, Func<JsonElement, T> read)
    {
        try
        {
            string? text = RegularProfileFile.ReadBoundedText(Path.Combine(workingProfile, SettingsFileName), SettingsFileCeilingBytes);
            if (text != null)
            {
                using JsonDocument document = JsonDocument.Parse(text);
                return read(document.RootElement);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { }
        return read(default);
    }
}
