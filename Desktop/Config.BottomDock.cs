using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

[JsonConverter(typeof(ThreadPreviewPlacementConverter))]
public enum ThreadPreviewPlacement { Auto, Right, Bottom }

public partial class Config
{
    internal static readonly BottomDockLimits DownloadsPreviewDockLimits = new(300, 160, 70);
    private ThreadPreviewPlacement _threadPreviewPlacement;
    private double _downloadsPreviewDockHeight = DownloadsPreviewDockLimits.DefaultHeight;

    public ThreadPreviewPlacement ThreadPreviewPlacement
    {
        get => _threadPreviewPlacement;
        set => _threadPreviewPlacement = Enum.IsDefined(value) ? value : ThreadPreviewPlacement.Auto;
    }

    [JsonConverter(typeof(DownloadsPreviewDockHeightConverter))]
    public double DownloadsPreviewDockHeight
    {
        get => _downloadsPreviewDockHeight;
        set => _downloadsPreviewDockHeight = BottomDockPlan.NormalizeExtent(value, DownloadsPreviewDockLimits);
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

internal sealed class DownloadsPreviewDockHeightConverter : JsonConverter<double>
{
    public override bool HandleNull => true;

    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out double value)) return value;
        reader.Skip();
        return Config.DownloadsPreviewDockLimits.DefaultHeight;
    }

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}
