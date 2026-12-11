namespace MeowChan.Desktop.Localization;

/// <summary>The settings page More action and portable export/import UI. No paths or exception details are displayed.</summary>
internal static class SettingsTransferUiCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("settings.transfer.more", "More settings actions", "Weitere Einstellungsaktionen"),
        ("settings.transfer.export", "Export saved settings…", "Gespeicherte Einstellungen exportieren…"),
        ("settings.transfer.exportThemePacksHint", "Export theme packages separately to include their files.", "Exportiere Theme-Pakete separat, um ihre Dateien mit zu übertragen."),
        ("settings.transfer.exportTitle", "Export saved settings (unsaved changes are not included)", "Gespeicherte Einstellungen exportieren (ohne ungespeicherte Änderungen)"),
        ("settings.transfer.exportFileType", "Settings JSON", "Einstellungen als JSON"),
        ("settings.transfer.exportFailed", "Settings could not be exported. Check the destination and try again. Your settings draft has not been saved or changed.", "Die Einstellungen konnten nicht exportiert werden. Prüfe das Ziel und versuche es erneut. Dein Einstellungsentwurf wurde weder gespeichert noch verändert."),
        ("settings.transfer.exportNeedsSafeTarget", "Choose a new file or a local folder that allows safe replacement.", "Wähle eine neue Datei oder einen lokalen Ordner, in dem vorhandene Dateien sicher ersetzt werden können."),
        ("settings.transfer.import", "Import settings into draft…", "Einstellungen in Entwurf importieren…"),
        ("settings.transfer.importTitle", "Import settings into draft (Save is still required)", "Einstellungen in den Entwurf importieren (Speichern ist weiterhin nötig)"),
        ("settings.transfer.imported", "Settings loaded into the draft. Review paths and shortcuts, then Save to apply them.", "Einstellungen in den Entwurf geladen. Prüfe Pfade und Tastenkürzel und speichere zum Übernehmen."),
        ("settings.transfer.importUnsupported", "This file is not a supported MeowChan settings export (schema version 1). Your draft was not changed.", "Diese Datei ist kein unterstützter MeowChan-Einstellungsexport (Schemaversion 1). Dein Entwurf wurde nicht verändert."),
        ("settings.transfer.importOutOfRange", "This settings file contains values outside the allowed ranges. Your draft was not changed.", "Diese Einstellungsdatei enthält Werte außerhalb der erlaubten Bereiche. Dein Entwurf wurde nicht verändert."),
        ("settings.transfer.importFailed", "Settings could not be imported. Check the file and try again. Your draft was not changed.", "Die Einstellungen konnten nicht importiert werden. Prüfe die Datei und versuche es erneut. Dein Entwurf wurde nicht verändert."),
    ];
}
