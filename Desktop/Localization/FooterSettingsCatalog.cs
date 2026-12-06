namespace MeowChan.Desktop.Localization;

// Settings › Appearance › Footer, and the activity summary in the footer itself.
internal static class FooterSettingsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("settings.footer.title", "Footer", "Fußleiste"),
        ("settings.footer.displays", "Footer displays", "Fußleistenanzeigen"),
        ("settings.footer.statistics", "Footer statistics", "Statistik in der Fußleiste"),
        ("settings.footer.statistics.hint", "Compact shows current activity as icons and counts. Detailed adds labels where space allows and shows active media limits.", "Kompakt zeigt laufende Vorgänge als Symbole und Zahlen. Ausführlich ergänzt bei Platz die Beschriftungen und zeigt wirksame Medienlimits."),
        ("settings.footer.statistics.off", "Off", "Aus"),
        ("settings.footer.statistics.compact", "Compact", "Kompakt"),
        ("settings.footer.statistics.detailed", "Detailed", "Ausführlich"),
        ("settings.footer.network.hint", "Show download and upload rates in the footer.", "Zeigt Download- und Uploadraten in der Fußleiste an."),
        ("settings.footer.disk.hint", "Show disk read and write rates in the footer.", "Zeigt die Lese- und Schreibraten des Datenträgers in der Fußleiste an."),
        ("settings.footer.iconsOnly", "Footer buttons as icons only", "Fußleistenknöpfe nur als Symbole"),
        ("settings.footer.iconsOnly.hint", "Shows only icons in the bottom band, like a compact tool bar. Names and keyboard shortcuts stay in the tooltips and for screen readers.", "Zeigt im unteren Band nur Symbole, wie in einer schmalen Werkzeugleiste. Namen und Tastenkürzel bleiben in den Kurzinfos und für Bildschirmleser erhalten."),
        ("settings.footer.statusMinWidth", "Minimum width of the status area", "Mindestbreite des Statusbereichs"),
        ("settings.footer.statusMinWidth.hint", "Width kept free for the status text at the left of the bottom band before the buttons shrink to icons. Default 144, from 80 to 480.", "Breite, die im unteren Band links für den Statustext frei bleibt, bevor die Knöpfe zu Symbolen schrumpfen. Standard 144, von 80 bis 480."),
        ("settings.footer.help", "Choose which pages get a footer button and in which order. Hidden pages stay reachable through More.", "Wähle, welche Seiten einen Knopf in der Fußleiste bekommen und in welcher Reihenfolge. Ausgeblendete Seiten bleiben über Mehr erreichbar."),
        ("settings.footer.shortcutsHelp", "Hidden pages also stay reachable through the ⋯ menu and their keyboard shortcuts. {0} to 9 count the footer buttons your work view shows, from the left; pages under More follow. A work view can still move more pages under More.", "Ausgeblendete Seiten bleiben auch über das ⋯-Menü und ihr Tastenkürzel erreichbar. {0} bis 9 zählen die Fußleisten-Knöpfe, die deine Arbeitsansicht zeigt, von links; die Seiten unter Mehr folgen danach. Eine Arbeitsansicht kann weitere Seiten unter Mehr einsortieren."),
        ("settings.footer.booruHint", "Booru is shown by default. A compact work view or narrow window can move it under More. To hide the page from navigation, turn off “Show Booru actions” below.", "Booru wird standardmäßig angezeigt. Eine kompakte Arbeitsansicht oder ein schmales Fenster kann die Seite unter „Mehr“ verschieben. Um die Seite aus der Navigation auszublenden, schalte unten „Booru-Aktionen anzeigen“ aus."),
        ("settings.footer.booruActions", "Show Booru actions", "Booru-Aktionen anzeigen"),
        ("settings.footer.booruActions.hint", "On by default. Turn off to hide the Booru page and its tools. The Booru sources, watchers and downloads keep running.", "Standardmäßig an. Ausschalten blendet die Booru-Seite und ihre Werkzeuge aus. Die Booru-Quellen, Suchbeobachtungen und Downloads laufen weiter."),
        ("settings.footer.show", "show directly in the footer", "direkt in der Fußleiste zeigen"),
        ("settings.footer.always", "Always shown", "Immer sichtbar"),
        ("settings.footer.moveUp", "Move {0} up", "{0} nach oben"),
        ("settings.footer.moveDown", "Move {0} down", "{0} nach unten"),
        ("settings.footer.reset", "Reset footer", "Fußleiste zurücksetzen"),
        ("settings.footer.reset.hint", "Sets the footer buttons and their order back to the default.", "Setzt die Knöpfe der Fußleiste und ihre Reihenfolge auf den Standard zurück."),
        ("settings.footer.position", "{0}: position {1} of {2}", "{0}: Position {1} von {2}"),
        ("settings.footer.shortcut", "{0} shortcut: {1}", "Tastenkürzel für {0}: {1}"),
        ("footer.statistics.open", "Open {0}", "{0} öffnen"),
        ("footer.statistics.storage", "Checking storage", "Speicherprüfung"),
        ("footer.statistics.progress", "{0:N0}/{1:N0}", "{0:N0}/{1:N0}"),
        ("footer.statistics.problems", "Problems", "Probleme"),
        ("footer.statistics.active", "Active downloads", "Aktive Downloads"),
        ("footer.statistics.queued", "Queued", "Wartend"),
        ("footer.statistics.limit", "Media limit", "Medienlimit"),
    };
}
