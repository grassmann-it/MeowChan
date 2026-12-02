namespace MeowChan;

public partial class Config
{
    private string _readerColorScheme = Desktop.Theming.ReaderPalette.AppTheme;

    // An unchanged Settings draft must preserve a newer palette saved from the Reader gear.
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? SettingsBaselineReaderColorScheme { get; set; }

    [System.Text.Json.Serialization.JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string ReaderColorScheme
    {
        get => _readerColorScheme;
        set => _readerColorScheme = Desktop.Theming.ReaderPalette.Normalize(value);
    }
}
