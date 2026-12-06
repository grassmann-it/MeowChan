using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    // Older profiles with no WindowMaterial key inherit the default. A stored Off
    // must be preserved since older versions serialized it for explicit choices too.
    private string _windowMaterial = nameof(Desktop.WindowMaterialMode.Automatic);
    private int _windowMaterialOpacity = Desktop.WindowMaterialPreferences.OpacityDefault;
    private Desktop.WindowMaterialZones _windowMaterialZones = Desktop.WindowMaterialPreferences.DefaultZones;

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
    public bool DisableEffectsOnBatteryOrRdp { get; set; } = Desktop.WindowMaterialPreferences.DisableOnBatteryOrRdpDefault;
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
