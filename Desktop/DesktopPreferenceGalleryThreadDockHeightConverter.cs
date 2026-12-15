using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

// Like the other gallery preference converters: repair an invalid height without losing the rest of the profile.
internal sealed class DesktopPreferenceGalleryThreadDockHeightConverter : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return Math.Clamp(value, Config.GalleryThreadDockHeightMinimum, Config.GalleryThreadDockHeightMaximum);
        reader.Skip();
        return Config.GalleryThreadDockHeightDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}
