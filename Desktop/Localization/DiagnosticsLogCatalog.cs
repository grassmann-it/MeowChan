namespace MeowChan.Desktop.Localization;

/// <summary>Texts for the "open log folder" and "open profile folder" actions (Diagnostics, About, startup error window).</summary>
internal static class DiagnosticsLogCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("diagnostics.openLogFolder", "Open log folder", "Protokollordner öffnen"),
        ("diagnostics.openLogFolder.unavailable", "No log folder is active for this session.", "Für diese Sitzung ist kein Protokollordner aktiv."),
        ("startup.openProfileFolder", "Open profile folder", "Profilordner öffnen"),
        ("startup.openFolderFailed", "Could not open the folder.", "Der Ordner konnte nicht geöffnet werden.")
    ];
}
