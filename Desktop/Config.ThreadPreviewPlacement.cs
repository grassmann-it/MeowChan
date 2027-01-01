using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeowChan;

[JsonConverter(typeof(ThreadPreviewPlacementConverter))]
public enum ThreadPreviewPlacement { Auto, Right, Bottom, Left, Top }

public partial class Config
{
    private ThreadPreviewPlacement _threadPreviewPlacement;

    public bool DownloadsLayoutLocked { get; set; }
    public bool DownloadsPanelDrag { get; set; } = true;

    public ThreadPreviewPlacement ThreadPreviewPlacement
    {
        get => _threadPreviewPlacement;
        set => EditDock(ref _threadPreviewPlacement, Enum.IsDefined(value) ? value : ThreadPreviewPlacement.Auto);
    }
}

internal sealed class ThreadPreviewPlacementConverter : JsonConverter<ThreadPreviewPlacement>
{
    public override bool HandleNull => true;

    public override ThreadPreviewPlacement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse(reader.GetString(), ignoreCase: true, out ThreadPreviewPlacement placement)
            && Enum.IsDefined(placement)) return placement;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)
            && Enum.IsDefined((ThreadPreviewPlacement)value)) return (ThreadPreviewPlacement)value;
        reader.Skip();
        return ThreadPreviewPlacement.Auto;
    }

    public override void Write(Utf8JsonWriter writer, ThreadPreviewPlacement value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
