namespace MeowChan;

public partial class Config
{
    private string _readerColorScheme = Desktop.Theming.ReaderPalette.AppTheme;

    [System.Text.Json.Serialization.JsonConverter(typeof(DesktopPreferenceStringConverter))]
    public string ReaderColorScheme
    {
        get => _readerColorScheme;
        set => _readerColorScheme = Desktop.Theming.ReaderPalette.Normalize(value);
    }
}
