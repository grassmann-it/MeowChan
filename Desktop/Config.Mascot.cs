using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    private string _mascotMode = MascotModeBuiltin;

    internal const string MascotModeBuiltin = "Builtin";
    internal const string MascotModeCustom = "Custom";
    internal const string MascotModeHidden = "Hidden";

    internal static readonly IReadOnlyList<string> MascotModes =
        Array.AsReadOnly(new[] { MascotModeBuiltin, MascotModeCustom, MascotModeHidden });

    /// <summary>Size ceiling of one own mascot source image in KiB (default 1 MiB, 128 KiB to 8 MiB; 8 MiB is the fixed technical ceiling).</summary>
    internal const int MascotFileLimitKiBDefault = 1024;
    internal const int MascotFileLimitKiBMinimum = 128;
    internal const int MascotFileLimitKiBMaximum = 8192;

    /// <summary>Longest edge an own mascot source image may have in pixels (default 1024, 128 to 4096; 4096 is the fixed technical ceiling).</summary>
    internal const int MascotSourceEdgePxDefault = 1024;
    internal const int MascotSourceEdgePxMinimum = 128;
    internal const int MascotSourceEdgePxMaximum = 4096;

    /// <summary>
    /// Which mascot the header, empty states, window icons and tray show. "Builtin" keeps the orange and grey cats,
    /// "Custom" uses the own mascot set (a slot that is not filled falls back to the built-in cat of that variant) and "Hidden"
    /// hides the mascot in the header and empty states. Windows and the tray keep the built-in cat, because a window without an icon would
    /// show the platform's executable icon. Independent of the colour theme; the executable and package icons never follow it.
    /// </summary>
    [JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string MascotMode
    {
        get => _mascotMode;
        set => _mascotMode = NormalizeMascotMode(value);
    }

    internal static string NormalizeMascotMode(string? value)
    {
        string? name = value?.Trim();
        return MascotModes.FirstOrDefault(mode => string.Equals(mode, name, StringComparison.OrdinalIgnoreCase))
            ?? MascotModeBuiltin;
    }

    /// <summary>TS-30: size ceiling of one own mascot source image in KiB; a larger file is refused and named as too large.</summary>
    [JsonConverter(typeof(DesktopPreferenceMascotFileLimitKiBConverter))]
    public int MascotFileLimitKiB { get; set; } = MascotFileLimitKiBDefault;

    /// <summary>TS-30: longest edge an own mascot source image may have in pixels; a larger image is refused and named as too large.</summary>
    [JsonConverter(typeof(DesktopPreferenceMascotSourceEdgePxConverter))]
    public int MascotSourceEdgePx { get; set; } = MascotSourceEdgePxDefault;

    /// <summary>Longest license text an own mascot package may carry; the manifest field itself is mandatory and never empty.</summary>
    internal const int MascotLicenseMaximumLength = 200;

    /// <summary>
    /// TS-30: the license the own mascot package carries. A package without a license is refused, because a shared mascot
    /// package must name the rights of its images; an empty value only blocks a new import and never touches a stored one.
    /// </summary>
    [JsonConverter(typeof(DesktopPreferenceMascotLicenseConverter))]
    public string MascotLicense
    {
        get => _mascotLicense;
        set => _mascotLicense = value?.Trim() ?? string.Empty;
    }

    private string _mascotLicense = string.Empty;

    private void ValidateMascot()
    {
        if (MascotFileLimitKiB is < MascotFileLimitKiBMinimum or > MascotFileLimitKiBMaximum)
            throw new ArgumentOutOfRangeException(nameof(MascotFileLimitKiB),
                "MascotFileLimitKiB is outside its supported range (" + MascotFileLimitKiBMinimum + " to " + MascotFileLimitKiBMaximum + ").");
        if (MascotSourceEdgePx is < MascotSourceEdgePxMinimum or > MascotSourceEdgePxMaximum)
            throw new ArgumentOutOfRangeException(nameof(MascotSourceEdgePx),
                "MascotSourceEdgePx is outside its supported range (" + MascotSourceEdgePxMinimum + " to " + MascotSourceEdgePxMaximum + ").");
        if (MascotLicense.Length > MascotLicenseMaximumLength || MascotLicense.Any(char.IsControl))
            throw new ArgumentOutOfRangeException(nameof(MascotLicense),
                "MascotLicense is longer than " + MascotLicenseMaximumLength + " characters or carries control characters.");
    }
}

/// <summary>A hand-edited or damaged license text is cleaned on read; an edited candidate still has to pass Validate.</summary>
internal sealed class DesktopPreferenceMascotLicenseConverter : JsonConverter<string>
{
    public DesktopPreferenceMascotLicenseConverter() { }

    public override bool HandleNull => true;

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || reader.GetString() is not { } text) { reader.Skip(); return string.Empty; }
        string normalized = text.Trim();
        if (normalized.Length > Config.MascotLicenseMaximumLength) normalized = normalized[..Config.MascotLicenseMaximumLength];
        return normalized.Any(char.IsControl) ? string.Empty : normalized;
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

internal sealed class DesktopPreferenceMascotFileLimitKiBConverter : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return Math.Clamp(value, Config.MascotFileLimitKiBMinimum, Config.MascotFileLimitKiBMaximum);
        reader.Skip();
        return Config.MascotFileLimitKiBDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

internal sealed class DesktopPreferenceMascotSourceEdgePxConverter : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return Math.Clamp(value, Config.MascotSourceEdgePxMinimum, Config.MascotSourceEdgePxMaximum);
        reader.Skip();
        return Config.MascotSourceEdgePxDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}
