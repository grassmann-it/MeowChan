using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    private string _windowMaterial = nameof(Desktop.WindowMaterialMode.Off);
    private int _windowMaterialOpacity = Desktop.WindowMaterialPreferences.OpacityDefault;
    private int _windowMaterialTint = Desktop.WindowMaterialPreferences.TintDefault;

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

    [JsonConverter(typeof(WindowMaterialTintConverter))]
    public int WindowMaterialTint
    {
        get => _windowMaterialTint;
        set => _windowMaterialTint = Math.Clamp(value, Desktop.WindowMaterialPreferences.TintMinimum, Desktop.WindowMaterialPreferences.TintMaximum);
    }
}

internal abstract class WindowMaterialPercentConverter(int fallback) : JsonConverter<int>
{
    public override bool HandleNull => true;
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)) return value;
        reader.Skip();
        return fallback;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

internal sealed class WindowMaterialOpacityConverter() : WindowMaterialPercentConverter(Desktop.WindowMaterialPreferences.OpacityDefault) { }
internal sealed class WindowMaterialTintConverter() : WindowMaterialPercentConverter(Desktop.WindowMaterialPreferences.TintDefault) { }
