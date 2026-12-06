namespace MeowChan.Desktop.Localization;

/// <summary>Texts for dropped link files (.url, .webloc, .desktop, .txt) and their size limit setting.</summary>
internal static class DownloadsDropLinkFilesCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("budgets.droppedLinkFileMaxKiB", "Dropped link file size limit (KiB)", "Größenlimit abgelegter Linkdateien (KiB)"),
        ("budgets.droppedLinkFileMaxKiBHint",
            "Maximum size of a dropped link file (.url, .webloc, .desktop, .txt) read as URLs. Default: {0} KiB (range: {1}–{2} KiB).",
            "Maximale Größe einer abgelegten Linkdatei (.url, .webloc, .desktop, .txt), die als URLs gelesen wird. Standard: {0} KiB (Bereich: {1}–{2} KiB)."),
        ("drop.linkFile.title", "Dropped link file", "Abgelegte Linkdatei"),
        ("drop.linkFile.tooLarge",
            "A dropped link file exceeds the {0} limit ({1}). Increase the limit in Settings or drop a smaller file.",
            "Eine abgelegte Linkdatei überschreitet das Limit von {0} ({1}). Erhöhe das Limit in den Einstellungen oder lege eine kleinere Datei ab."),
        ("drop.linkFile.empty",
            "No URLs were found in the dropped link file.",
            "In der abgelegten Linkdatei wurden keine URLs gefunden."),
        ("drop.linkFile.unreadable",
            "The dropped link file could not be read.",
            "Die abgelegte Linkdatei konnte nicht gelesen werden.")
    ];
}
