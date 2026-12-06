using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    /// <summary>Keeps the chosen playback speed when the gallery moves to the next video instead of resetting to 1×.</summary>
    [JsonConverter(typeof(DesktopPreferenceBooleanConverter))]
    public bool GalleryKeepVideoSpeed { get; set; }
}
