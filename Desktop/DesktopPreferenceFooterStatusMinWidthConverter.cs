using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

// Repair an invalid or out-of-range footer status minimum width without losing the rest of the profile.
internal sealed class DesktopPreferenceFooterStatusMinWidthConverter : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return Math.Clamp(value, Config.FooterStatusMinWidthMinimum, Config.FooterStatusMinWidthMaximum);
        reader.Skip();
        return Config.FooterStatusMinWidthDefault;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}
