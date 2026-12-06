namespace MeowChan.Desktop.Localization;

// Texts of the tag field suggestions (reader tag bar, media tag dialog, selection tag dialog): own tags first, Danbooru
// source tags as a labelled group below them. Prefix reserved for this catalog: tags.suggest.*. The es/fr/ru pack entries are machine translations that no human has proofread.
internal static class TagSuggestionCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("tags.promotion.preview", "Preview tag adoption…", "Tag-Übernahme prüfen …"),
        ("tags.promotion.origin", "Source / model", "Quelle / Modell"),
        ("tags.promotion.proposal", "Original proposal", "Ursprünglicher Vorschlag"),
        ("tags.promotion.target", "Private target", "Privates Ziel"),
        ("tags.promotion.noTarget", "No valid private target. Unmark this proposal to continue.", "Kein gültiges privates Ziel. Hebe die Markierung dieses Vorschlags auf."),
        ("tags.promotion.keep", "Uses the existing tag and keeps its kind.", "Verwendet den vorhandenen Tag und behält seine Art bei."),
        ("tags.promotion.add", "Add as private tags", "Als private Tags hinzufügen"),
        ("tags.promotion.reject", "Reject proposal", "Vorschlag ablehnen"),
        ("tags.promotion.undo", "Undo review", "Prüfung rückgängig machen"),
        ("tags.promotion.unavailable", "This review could not continue. Close it and try again.", "Die Prüfung konnte nicht fortgesetzt werden. Schließe sie und versuche es erneut."),
        ("tags.promotion.reviewLimit", "The model suggestion file has reached its size limit. Nothing was changed.", "Die Datei für Modellvorschläge hat ihre Größengrenze erreicht. Es wurde nichts geändert."),
        ("tags.promotion.alternatives", "Choose only one model proposal for each set of matching alternatives.", "Wähle je Gruppe übereinstimmender Alternativen nur einen Modellvorschlag."),
        ("tags.promotion.sourceHint", "Mark source tags and preview their private targets before adding them.", "Markiere Quelltags und prüfe vor der Übernahme ihre privaten Ziele."),
        ("tags.promotion.empty", "No tag adoptions to preview.", "Keine Tag-Übernahmen zum Prüfen."),
        ("tags.suggest.label", "{0} ({1})", "{0} ({1})"),
        ("tags.suggest.used", "{0}, number of uses: {1}", "{0}, Anzahl Verwendungen: {1}"),
        ("tags.suggest.unused", "{0}, not used yet", "{0}, noch nicht verwendet"),
        ("tags.suggest.count", "{0} tag suggestions shown, at most {1}. Up and Down choose, Enter adds, Tab completes, Escape closes the list.",
            "{0} Tagvorschläge sichtbar, höchstens {1}. Pfeil hoch und runter wählen, Enter fügt hinzu, Tab vervollständigt, Escape schließt die Liste."),
        ("tags.suggest.create", "New tag: “{0}”", "Neu anlegen: „{0}“"),
        ("tags.suggest.createName", "Create the new own tag {0}", "Neuen eigenen Tag {0} anlegen"),
        ("tags.suggest.sourceGroup", "Danbooru source tags · choosing one creates an own tag", "Danbooru-Quelltags · Auswahl legt einen eigenen Tag an"),
        ("tags.suggest.sourceLabel", "{0} · Danbooru ({1})", "{0} · Danbooru ({1})"),
        ("tags.suggest.sourceName", "{0}, Danbooru source tag, saved posts with it: {1}. Choosing it creates an own tag with this name.",
            "{0}, Danbooru-Quelltag, gespeicherte Posts damit: {1}. Die Auswahl legt einen eigenen Tag mit diesem Namen an."),
        ("tags.suggest.hint", "Type to see matching own tags. Enter or a comma at the end adds the tag; Tab completes the highlighted suggestion. Several tags at once: separate them with spaces and put a tag with spaces in quotes (\"big cats\" fox), or separate them with commas. Other names of a tag give that tag.",
            "Tippen zeigt passende eigene Tags. Enter oder ein Komma am Ende fügt den Tag hinzu; Tab vervollständigt den markierten Vorschlag. Mehrere Tags auf einmal: mit Leerzeichen trennen und einen Tag mit Leerzeichen in Anführungszeichen setzen (\"big cats\" fox), oder mit Kommas trennen. Weitere Namen eines Tags ergeben diesen Tag."),
    };
}
