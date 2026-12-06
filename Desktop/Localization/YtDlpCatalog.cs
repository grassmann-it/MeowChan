namespace MeowChan.Desktop.Localization;

internal static class YtDlpCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("ytdlp.menu", "Import video link…", "Videolink importieren…"),
        ("ytdlp.title", "Import video link", "Videolink importieren"),
        ("ytdlp.scope", "Import one public video from YouTube or X (Twitter) with yt-dlp installed on this computer.", "Ein öffentliches Einzelvideo von YouTube oder X (Twitter) mit dem lokal installierten yt-dlp importieren."),
        ("ytdlp.url", "Video URL", "Video-URL"),
        ("ytdlp.target", "Import folder: {0}", "Importordner: {0}"),
        ("ytdlp.start", "Download and import", "Laden und importieren"),
        ("ytdlp.resolving", "Looking up the video…", "Video wird gesucht…"),
        ("ytdlp.downloading", "Downloading video data…", "Videodaten werden geladen…"),
        ("ytdlp.downloading.percent", "Downloading video data · {0} of the current stream", "Videodaten werden geladen · {0} des aktuellen Streams"),
        ("ytdlp.processing", "Finishing the video file…", "Videodatei wird fertiggestellt…"),
        ("ytdlp.checking", "Checking the finished file…", "Fertige Datei wird geprüft…"),
        ("ytdlp.importing", "Saving the video and import record…", "Video und Importbeleg werden gespeichert…"),
        ("ytdlp.cancelling", "Stopping the video import…", "Videoimport wird abgebrochen…"),
        ("ytdlp.cancelled", "Video import cancelled.", "Videoimport abgebrochen."),
        ("ytdlp.imported", "Video saved to Media: {0}", "Video in Medien gespeichert: {0}"),
        ("ytdlp.openSource", "Open video source page", "Quellseite des Videos öffnen"),
        ("ytdlp.error.url", "Enter one YouTube video or X (Twitter) status URL. Playlist and channel links are excluded.", "Gib einen einzelnen YouTube-Videolink oder X-Statuslink ein. Playlist- und Kanallinks sind ausgeschlossen."),
        ("ytdlp.error.missing", "yt-dlp was not found. Install yt-dlp separately and make it available on the PATH used by MeowChan.", "yt-dlp wurde nicht gefunden. Installiere yt-dlp separat und stelle es im PATH von MeowChan bereit."),
        ("ytdlp.error.start", "MeowChan could not start yt-dlp. Check the program and its execute permissions.", "MeowChan konnte yt-dlp nicht starten. Prüfe das Programm und seine Ausführungsrechte."),
        ("ytdlp.error.version", "The installed yt-dlp does not recognize a required option. Update yt-dlp separately and try again.", "Das installierte yt-dlp kennt eine benötigte Option nicht. Aktualisiere yt-dlp separat und versuche es erneut."),
        ("ytdlp.error.ffmpeg", "This video needs FFmpeg. Install FFmpeg separately, make it available to yt-dlp and retry.", "Dieses Video benötigt FFmpeg. Installiere FFmpeg separat, stelle es für yt-dlp bereit und versuche es erneut."),
        ("ytdlp.error.download", "yt-dlp could not download the video. Check whether it is public and plays without signing in.", "yt-dlp konnte das Video nicht laden. Prüfe, ob es öffentlich ist und sich ohne Anmeldung abspielen lässt."),
        ("ytdlp.error.output", "yt-dlp did not produce exactly one finished, supported video file.", "yt-dlp hat keine einzelne fertige und unterstützte Videodatei geliefert."),
        ("ytdlp.error.destination", "The import folder changed. Reopen this dialog to confirm the new destination.", "Der Importordner hat sich geändert. Öffne diesen Dialog erneut, um das neue Ziel zu bestätigen."),
        ("ytdlp.error.size", "The video exceeds the configured import size limit.", "Das Video überschreitet das eingestellte Größenlimit für Importe."),
        ("ytdlp.error.storage", "MeowChan could not access the working or import folder.", "MeowChan konnte auf den Arbeits- oder Importordner nicht zugreifen."),
        ("ytdlp.error.import", "MeowChan could not confirm that the video was saved to Media.", "MeowChan konnte nicht bestätigen, dass das Video in Medien gespeichert wurde."),
        ("ytdlp.chooseTool", "Choose yt-dlp…", "yt-dlp wählen…"),
        ("ytdlp.chooseTool.title", "Select yt-dlp executable", "Programm yt-dlp auswählen"),
        ("ytdlp.missingBanner", "yt-dlp was not found. Select the yt-dlp program or make it available on PATH.", "yt-dlp wurde nicht gefunden. Wähle das Programm yt-dlp aus oder stelle es im PATH bereit."),
        ("ytdlp.error.invalidPath", "Select a local executable yt-dlp file.", "Wähle eine lokale, ausführbare yt-dlp-Datei aus."),
        ("ytdlp.settings.path", "yt-dlp executable path", "Pfad zu yt-dlp"),
        ("ytdlp.settings.path.hint", "Optional full path to yt-dlp. Leave blank to search PATH.", "Optionaler vollständiger Pfad zu yt-dlp. Leer lassen, um im PATH zu suchen."),
        ("ytdlp.settings.path.placeholder", "Search PATH (default)", "Im PATH suchen (Standard)"),
        ("ytdlp.settings.path.invalid", "Enter a full path without control characters, or leave the field blank.", "Gib einen vollständigen Pfad ohne Steuerzeichen ein oder lass das Feld leer."),
        ("ytdlp.settings.socketTimeout", "yt-dlp socket timeout", "yt-dlp-Netzwerkfrist"),
        ("ytdlp.settings.socketTimeout.hint", "Maximum wait per socket operation in seconds. Default: {0} (range: {1}–{2}).", "Maximale Wartezeit je Netzwerkoperation in Sekunden. Standard: {0} (Bereich: {1}–{2}).")
    ];
}
