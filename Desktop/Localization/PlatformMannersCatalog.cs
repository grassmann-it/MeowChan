namespace MeowChan.Desktop.Localization;

/// <summary>Texts for UIX-16 platform manners: the opt-in system accent color and system font switches.</summary>
internal static class PlatformMannersCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("settings.platform.systemAccent", "Use system accent color", "Systemakzentfarbe verwenden"),
        ("settings.platform.systemAccent.hint",
            "Takes the accent color from {0} instead of the theme. It is lightened or darkened where needed so text stays readable (4.5:1). High contrast always switches it off.",
            "Übernimmt die Akzentfarbe aus {0} statt aus dem Theme. Sie wird bei Bedarf aufgehellt oder abgedunkelt, damit Text lesbar bleibt (4,5:1). Hoher Kontrast schaltet sie immer ab."),
        ("settings.platform.systemAccent.source.windows", "the Windows settings", "den Windows-Einstellungen"),
        ("settings.platform.systemAccent.source.macos", "the macOS system settings", "den macOS-Systemeinstellungen"),
        ("settings.platform.systemAccent.source.portal", "the desktop settings (portal)", "den Desktop-Einstellungen (Portal)"),
        ("settings.platform.systemFont", "Use system font", "Systemschrift verwenden"),
        ("settings.platform.systemFont.hint",
            "Uses the interface font of your system instead of the bundled Inter. Inter stays as a fallback for missing characters; reading text keeps Noto Sans.",
            "Nutzt die Oberflächenschrift deines Systems statt der mitgelieferten Inter. Inter bleibt als Ersatz für fehlende Zeichen; Lesetext bleibt in Noto Sans."),
    ];
}
