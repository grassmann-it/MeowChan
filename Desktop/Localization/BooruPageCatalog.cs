namespace MeowChan.Desktop.Localization;

/// <summary>Presentation-only Booru navigation labels. The toggle never changes source authorizations or work.</summary>
internal static class BooruPageCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("booru.content.title", "Content rules", "Inhaltsregeln"),
        ("booru.content.prompt", "Choose the highest rating this profile can show and download.", "Wähle die höchste Einstufung, die dieses Profil anzeigen und herunterladen darf."),
        ("booru.content.general", "General only (g)", "Nur allgemein (g)"),
        ("booru.content.sensitive", "General and sensitive (g/s)", "Allgemein und sensibel (g/s)"),
        ("booru.content.questionable", "Up to questionable (g/s/q)", "Bis fragwürdig (g/s/q)"),
        ("booru.content.explicit", "All known ratings (g/s/q/e)", "Alle bekannten Einstufungen (g/s/q/e)"),
        ("booru.content.blacklist", "Tag blacklist, one rule per line", "Tag-Blacklist, eine Regel pro Zeile"),
        ("booru.content.save", "Save content rules", "Inhaltsregeln speichern"),
        ("booru.content.profiles.title", "Content profiles", "Inhaltsprofile"),
        ("booru.content.profiles.default", "Default", "Standard"),
        ("booru.content.profiles.name", "Profile name", "Profilname"),
        ("booru.content.profiles.copy", "Duplicate profile", "Profil duplizieren"),
        ("booru.content.profiles.removeAsk", "Remove “{0}” from this draft?", "„{0}“ aus diesem Entwurf entfernen?"),
        ("booru.content.profiles.save", "Save and use selected profile", "Speichern und ausgewähltes Profil verwenden"),
        ("booru.content.profiles.invalidName", "Use a unique profile name of up to 48 characters.", "Verwende einen eindeutigen Profilnamen mit bis zu 48 Zeichen."),
        ("booru.content.profiles.changed", "The profiles have changed. Reopen this editor to load the latest version.", "Die Profile wurden geändert. Öffne diesen Dialog erneut, um den aktuellen Stand zu laden."),
        ("booru.content.profiles.preview", "Previews of sensitive and higher ratings", "Vorschauen ab der Einstufung „sensibel“"),
        ("booru.content.profiles.show", "Show previews", "Vorschauen anzeigen"),
        ("booru.content.profiles.blur", "Blur previews", "Vorschauen weichzeichnen"),
        ("booru.content.profiles.hide", "Hide previews", "Vorschauen ausblenden"),
        ("booru.content.profiles.editHint", "Save or undo edits to the current rules before managing profiles.", "Speichere oder verwirf deine Änderungen an den Inhaltsregeln, bevor du Profile verwaltest."),
        ("booru.content.readError", "The Booru content rules could not be read. Repair or restore {0} in this profile, then reopen this dialog.", "Die Booru-Inhaltsregeln konnten nicht gelesen werden. Repariere {0} in diesem Profil oder stelle die Datei wieder her. Öffne danach diesen Dialog erneut."),
        ("booru.content.saveError", "The Booru content rules could not be saved.", "Die Booru-Inhaltsregeln konnten nicht gespeichert werden."),
        ("booru.content.conflict", "The rules changed on disk. Review the saved values before retrying.\n{0}\nTag blacklist “{1}”", "Die Inhaltsregeln wurden auf dem Datenträger geändert. Prüfe die gespeicherten Werte, bevor du es erneut versuchst.\n{0}\nTag-Blacklist „{1}“"),
        ("booru.content.invalidRule", "Check blacklist rule on line {0}.", "Prüfe die Blacklist-Regel in Zeile {0}."),
        ("booru.content.hidden", "{0} hidden", "{0} ausgeblendet"),
        ("nav.booru", "Booru", "Booru"),
        ("command.navigation.booru", "Booru", "Booru"),
        ("workview.page.booru", "Booru", "Booru"),
        ("workview.booru.show", "Show Booru", "Booru anzeigen"),
        ("workview.booru.showHint", "Show or hide Booru pages and actions. Sources, watchers and downloads keep running.",
            "Booru-Seite und -Aktionen anzeigen oder ausblenden. Quellen, Suchbeobachtungen und Downloads laufen weiter."),
    };
}
