namespace MeowChan.Desktop.Localization;

// Texts of the footer group on the settings page (F1, Settings › Appearance › Footer): the heading, the explanation, the Booru hint, the check
// box of a page, the move buttons, "Reset to default" and the announcements. Prefix reserved for this catalog: settings.footer.*. Counts and page
// names stand in placeholders, so no language needs plural variants.
internal static class FooterSettingsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("settings.footer.title", "Footer", "Fußleiste"),
        ("settings.footer.displays", "Footer displays", "Fußleistenanzeigen"),
        ("settings.footer.statusLines", "Status lines", "Statuszeilen"),
        ("settings.footer.network.hint", "Show download and upload rates in the footer.", "Zeigt Download- und Uploadraten in der Fußleiste an."),
        ("settings.footer.disk.hint", "Show disk read and write rates in the footer.", "Zeigt die Lese- und Schreibraten des Datenträgers in der Fußleiste an."),
        ("settings.footer.statusLines.hint", "Show the current download status and activity counts in the footer.", "Zeigt den aktuellen Downloadstatus und die Aktivitätszähler in der Fußleiste an."),
        ("settings.footer.iconsOnly", "Footer buttons as icons only", "Fußleistenknöpfe nur als Symbole"),
        ("settings.footer.iconsOnly.hint", "Shows only icons in the bottom band, like a compact tool bar. Names and keyboard shortcuts stay in the tooltips and for screen readers.", "Zeigt im unteren Band nur Symbole, wie in einer schmalen Werkzeugleiste. Namen und Tastenkürzel bleiben in den Kurzinfos und für Bildschirmleser erhalten."),
        ("settings.footer.statusMinWidth", "Minimum width of the status area", "Mindestbreite des Statusbereichs"),
        ("settings.footer.statusMinWidth.hint", "Width kept free for the status text at the left of the bottom band before the buttons shrink to icons. Default 144, from 80 to 480.", "Breite, die im unteren Band links für den Statustext frei bleibt, bevor die Knöpfe zu Symbolen schrumpfen. Standard 144, von 80 bis 480."),
        ("settings.footer.help", "Choose which pages get a footer button and in which order. Hidden pages stay reachable through More.", "Wähle, welche Seiten einen Knopf in der Fußleiste bekommen und in welcher Reihenfolge. Ausgeblendete Seiten bleiben über Mehr erreichbar."),
        ("settings.footer.shortcutsHelp", "Hidden pages also stay reachable through the ⋯ menu and their keyboard shortcuts. {0} to 9 count the footer buttons your work view shows, from the left; pages under More follow. A work view can still move more pages under More.", "Ausgeblendete Seiten bleiben auch über das ⋯-Menü und ihr Tastenkürzel erreichbar. {0} bis 9 zählen die Fußleisten-Knöpfe, die deine Arbeitsansicht zeigt, von links; die Seiten unter Mehr folgen danach. Eine Arbeitsansicht kann weitere Seiten unter Mehr einsortieren."),
        ("settings.footer.booruHint", "Booru is shown by default. A compact work view or narrow window can move it under More. To hide the page from navigation, turn off “Show Booru actions” below.", "Booru wird standardmäßig angezeigt. Eine kompakte Arbeitsansicht oder ein schmales Fenster kann die Seite unter „Mehr“ verschieben. Um die Seite aus der Navigation auszublenden, schalte unten „Booru-Aktionen anzeigen“ aus."),
        ("settings.footer.booruActions", "Show Booru actions", "Booru-Aktionen anzeigen"),
        ("settings.footer.booruActions.hint", "On by default. Turn off to hide the Booru page and Danbooru tools. The Danbooru source, watchers and downloads keep running.", "Standardmäßig an. Ausschalten blendet die Booru-Seite und die Danbooru-Werkzeuge aus. Die Danbooru-Quelle, Suchbeobachtungen und Downloads laufen weiter."),
        ("settings.footer.show", "show directly in the footer", "direkt in der Fußleiste zeigen"),
        ("settings.footer.always", "Always shown", "Immer sichtbar"),
        ("settings.footer.moveUp", "Move {0} up", "{0} nach oben"),
        ("settings.footer.moveDown", "Move {0} down", "{0} nach unten"),
        ("settings.footer.reset", "Reset footer", "Fußleiste zurücksetzen"),
        ("settings.footer.reset.hint", "Sets the footer buttons and their order back to the default.", "Setzt die Knöpfe der Fußleiste und ihre Reihenfolge auf den Standard zurück."),
        ("settings.footer.position", "{0}: position {1} of {2}", "{0}: Position {1} von {2}"),
        ("settings.footer.shortcut", "{0} shortcut: {1}", "Tastenkürzel für {0}: {1}"),
    };
}
