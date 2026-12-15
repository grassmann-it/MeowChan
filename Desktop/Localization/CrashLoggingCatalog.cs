namespace MeowChan.Desktop.Localization;

/// <summary>Texts for the crash notice at the next start and for the log configuration line in Diagnostics.</summary>
internal static class CrashLoggingCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("crashLog.notice.title", "Previous session ended unexpectedly", "Vorherige Sitzung unerwartet beendet"),
        ("crashLog.notice.message", "MeowChan closed unexpectedly during the previous run. Details were written to the log file.", "MeowChan wurde im vorherigen Lauf unerwartet beendet. Details wurden in die Protokolldatei geschrieben."),
        ("crashLog.action.openFolder", "Open log folder", "Protokollordner öffnen"),
        ("crashLog.retention.restartHint", "Log level ({0}) and retention (size: {1} MiB, files: {2}, days: {3}; limits: 1–128 MiB, 1–100 files, 1–365 days) are set via environment variables and take effect after restart.", "Protokollstufe ({0}) und Aufbewahrung (Größe: {1} MiB, Dateien: {2}, Tage: {3}; Grenzen: 1–128 MiB, 1–100 Dateien, 1–365 Tage) werden über Umgebungsvariablen gesetzt und wirken nach einem Neustart.")
    ];
}
