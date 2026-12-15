using System.Text.Json.Serialization;

namespace MeowChan;

public partial class Config
{
    internal const bool UseSystemAccentDefault = false;
    internal const bool UseSystemFontDefault = false;

    /// <summary>UIX-16: opt-in OS accent color from Windows, macOS or Linux desktop portal (default off).</summary>
    [JsonConverter(typeof(DesktopPreferenceBooleanConverter))]
    public bool UseSystemAccent { get => FollowSystemAccent; set => FollowSystemAccent = value; }

    /// <summary>UIX-16: opt-in system UI font instead of bundled Inter, keeping Inter and regional CJK as fallbacks (default off).</summary>
    [JsonConverter(typeof(DesktopPreferenceBooleanConverter))]
    public bool UseSystemFont { get; set; } = UseSystemFontDefault;
}
