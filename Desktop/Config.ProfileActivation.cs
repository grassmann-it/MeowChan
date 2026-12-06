using System;
using System.IO;
using System.Text.Json;
using MeowChan.Persistence;

namespace MeowChan;

public partial class Config
{
    public int ProfileActivationTimeoutMilliseconds { get; set; } = ProfileActivationTimeoutMillisecondsDefault;

    internal const int ProfileActivationTimeoutMillisecondsDefault = 1500;
    internal const int ProfileActivationTimeoutMillisecondsMinimum = 100;
    // Leave headroom for process startup and exit within the two-second activation target.
    internal const int ProfileActivationTimeoutMillisecondsMaximum = 1500;

    private static int ClampProfileActivationTimeout(int milliseconds) => Math.Clamp(milliseconds,
        ProfileActivationTimeoutMillisecondsMinimum, ProfileActivationTimeoutMillisecondsMaximum);

    // The second process has no lease and must not load/migrate the full configuration.
    internal static TimeSpan ReadProfileActivationTimeout(string workingProfile)
    {
        int milliseconds = ProfileActivationTimeoutMillisecondsDefault;
        try
        {
            string? text = RegularProfileFile.ReadBoundedText(Path.Combine(workingProfile, SettingsFileName), SettingsFileCeilingBytes);
            if (text != null)
            {
                using JsonDocument document = JsonDocument.Parse(text);
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty(nameof(ProfileActivationTimeoutMilliseconds), out JsonElement value) &&
                    value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int saved))
                    milliseconds = saved;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { }
        return TimeSpan.FromMilliseconds(ClampProfileActivationTimeout(milliseconds));
    }
}
