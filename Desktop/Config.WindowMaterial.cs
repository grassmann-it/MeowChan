using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    // Older profiles with no WindowMaterial key inherit Off. The setter keeps stored choices.
    private string _windowMaterial = nameof(Desktop.WindowMaterialMode.Off);
    private int _windowMaterialOpacity = Desktop.WindowMaterialPreferences.OpacityDefault;
    private Desktop.WindowMaterialZones _windowMaterialZones = Desktop.WindowMaterialPreferences.DefaultZones;
    private int _windowMaterialRestoreDelayMs = Desktop.WindowMaterialPreferences.RestoreDelayDefault;

    [JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string WindowMaterial
    {
        get => _windowMaterial;
        set => _windowMaterial = Desktop.WindowMaterialPreferences.Parse(value).ToString();
    }

    [JsonConverter(typeof(WindowMaterialOpacityConverter))]
    public int WindowMaterialOpacity
    {
        get => _windowMaterialOpacity;
        set => _windowMaterialOpacity = Math.Clamp(value, Desktop.WindowMaterialPreferences.OpacityMinimum, Desktop.WindowMaterialPreferences.OpacityMaximum);
    }

    [JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string WindowMaterialZones
    {
        get => _windowMaterialZones.ToString();
        set => _windowMaterialZones = Desktop.WindowMaterialPreferences.ParseZones(value);
    }

    internal Desktop.WindowMaterialZones WindowMaterialZoneMask => _windowMaterialZones;

    // The pre-release WindowMaterialTint key mixed in the accent. It is no longer read;
    // WindowMaterialOpacity remains the persisted tint strength so existing choices survive.
    public bool WindowMaterialGrain { get; set; } = Desktop.WindowMaterialPreferences.GrainDefault;
    public bool WindowMaterialPauseDuringActivity { get; set; } = true;

    [JsonConverter(typeof(WindowMaterialRestoreDelayConverter))]
    public int WindowMaterialRestoreDelayMs
    {
        get => _windowMaterialRestoreDelayMs;
        set => _windowMaterialRestoreDelayMs = Math.Clamp(value, Desktop.WindowMaterialPreferences.RestoreDelayMinimum,
            Desktop.WindowMaterialPreferences.RestoreDelayMaximum);
    }
}

internal sealed class WindowMaterialOpacityConverter : JsonConverter<int>
{
    public override bool HandleNull => true;
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)) return value;
        reader.Skip();
        return Desktop.WindowMaterialPreferences.OpacityDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

internal sealed class WindowMaterialRestoreDelayConverter : JsonConverter<int>
{
    public override bool HandleNull => true;
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)) return value;
        reader.Skip();
        return Desktop.WindowMaterialPreferences.RestoreDelayDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}
