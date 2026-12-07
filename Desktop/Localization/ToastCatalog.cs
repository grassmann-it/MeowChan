namespace MeowChan.Desktop.Localization;

internal static class ToastCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("toast.settingsHint", "Choose which in-app notifications to show for each category. Important notifications include problems and decisions that need your attention.", "Wähle für jede Kategorie, welche Meldungen im Fenster erscheinen. Wichtige Meldungen weisen auf Probleme und Entscheidungen hin, die deine Aufmerksamkeit brauchen."),
        ("toast.position", "Toast position", "Toast-Position"),
        ("toast.positionHint", "Places the stack inside the workspace. It stays clear of the footer and open right panels.", "Platziert den Stapel im Arbeitsbereich mit Abstand zur Fußleiste und zu geöffneten rechten Panels."),
        ("toast.bottomRight", "Bottom right", "Unten rechts"),
        ("toast.topRight", "Top right", "Oben rechts"),
        ("toast.bottomCenter", "Bottom center", "Unten Mitte"),
        ("toast.downloads", "Downloads", "Downloads"),
        ("toast.library", "Library and imports", "Bibliothek und Importe"),
        ("toast.sources", "Sources and plugins", "Quellen und Plugins"),
        ("toast.application", "Application", "Anwendung"),
        ("toast.important", "Important only", "Nur Wichtiges"),
        ("toast.successes", "Include successes", "Auch Erfolge"),
        ("toast.all", "All", "Alles"),
        ("toast.count", "Maximum visible toasts", "Maximal sichtbare Toasts"),
        ("toast.countHint", "Older toasts are grouped. Default: {0}. Range: {1}–{2}.", "Ältere Toasts werden zusammengefasst. Standard: {0}. Bereich: {1}–{2}."),
        ("toast.minWidth", "Minimum toast width (DIP)", "Minimale Toast-Breite (DIP)"),
        ("toast.minWidthHint", "Default: {0}. Range: {1}–{2}.", "Standard: {0}. Bereich: {1}–{2}."),
        ("toast.maxWidth", "Maximum toast width (DIP)", "Maximale Toast-Breite (DIP)"),
        ("toast.maxWidthHint", "Default: {0}. Range: {1}–{2}.", "Standard: {0}. Bereich: {1}–{2}."),
        ("toast.overflow", "+{0} more", "+{0} weitere"),
        ("toast.moreActions", "More actions", "Weitere Aktionen"),
    };
}
