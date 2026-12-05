namespace MeowChan.Desktop.Localization;

internal static class MediaSidecarCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("export.sidecar.digikam", "Write digiKam XMP sidecars", "digiKam-XMP-Begleitdateien mitschreiben"),
        ("export.sidecar.rating", "Include stars", "Sterne aufnehmen"),
        ("export.sidecar.label", "Include color label", "Farblabel aufnehmen"),
        ("export.sidecar.xmpHint", "Choose which metadata to include. Each copy gets a new .xmp sidecar.", "Wähle die Metadaten für die neue .xmp-Begleitdatei jeder Kopie."),
        ("export.sidecar.chooseXmpFields", "Select at least one metadata field for the sidecar.", "Wähle mindestens ein Metadatenfeld für die Begleitdatei."),
        ("media.sidecar.import", "Import media sidecar…", "Medien-Begleitdatei importieren…"),
        ("media.sidecar.title", "Import media sidecar", "Medien-Begleitdatei importieren"),
        ("media.sidecar.browse", "Choose sidecar…", "Begleitdatei wählen…"),
        ("media.sidecar.formats", "Hydrus JSON or digiKam XMP", "Hydrus-JSON oder digiKam-XMP"),
        ("media.sidecar.target", "Original {0}\nThread {1}, post {2}\nAttachment version {3}", "Original {0}\nThread {1}, Post {2}\nAnhangsversion {3}"),
        ("media.sidecar.pairing", "Confirm that the chosen sidecar belongs to this original. Its filename and contents cannot prove that association.", "Prüfe, ob die gewählte Begleitdatei zu diesem Original gehört. Dateiname und Inhalt können die Zuordnung nicht belegen."),
        ("media.sidecar.selected", "Selected sidecar · {0} ({1})", "Gewählte Begleitdatei · {0} ({1})"),
        ("media.sidecar.applyTags", "Add as own media tags", "Als eigene Medien-Tags hinzufügen"),
        ("media.sidecar.applyRatings", "Apply selected rating fields", "Gewählte Bewertungsfelder übernehmen"),
        ("media.sidecar.tagsSummary", "Own tags at this attachment version: {0} to add, {1} already assigned, {2} repeated, {3} invalid, {4} matched existing aliases.", "Eigene Tags an dieser Anhangsversion: {0} neu zugeordnet, {1} bereits zugeordnet, {2} doppelt, {3} ungültig, {4} über vorhandene Aliase zugeordnet."),
        ("media.sidecar.noTags", "The tag list is empty. Existing tags are kept.", "Die Tagliste ist leer. Vorhandene Tags bleiben erhalten."),
        ("media.sidecar.tagsMissing", "The sidecar has no tag field. Existing tags are kept.", "Die Begleitdatei enthält kein Tagfeld. Vorhandene Tags bleiben erhalten."),
        ("media.sidecar.rejectedPickLabel", "digiKam’s “Rejected” pick label will be skipped. Stars are a separate field.", "Die digiKam-Auswahlmarkierung „Abgelehnt“ wird übersprungen. Sterne sind ein eigenes Feld."),
        ("media.sidecar.tagOriginLoss", "A sidecar tag list does not identify whether a tag came from a thread, a provider or another attachment of the same original.", "Die Tagliste der Begleitdatei verrät nicht, ob ein Tag vom Thread, vom Anbieter oder von einem anderen Anhang desselben Originals stammt."),
        ("media.sidecar.ratingTarget", "Stars and color label apply to this media version throughout this thread.", "Sterne und Farblabel gelten für diese Medienversion im gesamten Thread."),
        ("media.sidecar.unknownXmp", "Additional XMP properties are skipped, including any hierarchy, pick labels or free-text labels.", "Weitere XMP-Felder werden übersprungen, darunter etwa Hierarchien, Auswahlmarkierungen oder freie Labeltexte."),
        ("media.sidecar.rejectedRating", "The XMP rating −1 (Rejected) will be skipped.", "Die XMP-Bewertung −1 (Abgelehnt) wird übersprungen."),
        ("media.sidecar.unsupportedRating", "This XMP rating cannot be represented and will be skipped.", "Diese XMP-Bewertung lässt sich nicht abbilden und wird übersprungen."),
        ("media.sidecar.unsupportedColor", "This XMP color cannot be represented and will be skipped.", "Diese XMP-Farbe lässt sich nicht abbilden und wird übersprungen."),
        ("media.sidecar.ratingChange", "Stars · {0} → {1}", "Sterne · {0} → {1}"),
        ("media.sidecar.colorChange", "Color label · {0} → {1}", "Farblabel · {0} → {1}"),
        ("media.sidecar.empty", "None", "Keins"),
        ("media.sidecar.noRatingChanges", "The supported rating fields match the existing values.", "Die unterstützten Bewertungsfelder entsprechen den vorhandenen Werten."),
        ("media.sidecar.ratingsUnavailable", "The rating store is unavailable. Stars and labels cannot be reviewed or applied.", "Der Bewertungsspeicher ist nicht verfügbar. Sterne und Farblabels können nicht geprüft oder übernommen werden."),
        ("media.sidecar.conflict", "Local metadata changed. Choose the sidecar again to review the current values.", "Die lokalen Metadaten haben sich geändert. Wähle die Begleitdatei erneut, um die aktuellen Werte zu prüfen."),
        ("media.sidecar.targetChanged", "The selected original changed or is no longer available for sidecar import.", "Das gewählte Original hat sich geändert oder ist für den Begleitdatei-Import nicht mehr verfügbar."),
        ("media.sidecar.readFailed", "The sidecar could not be read for this verified original. Choose a supported local Hydrus JSON or digiKam XMP file.", "Die Begleitdatei konnte für dieses geprüfte Original nicht gelesen werden. Wähle eine unterstützte lokale Hydrus-JSON- oder digiKam-XMP-Datei."),
        ("media.sidecar.tagsFailed", "Own tags could not be saved for this original.", "Eigene Tags konnten für dieses Original nicht gespeichert werden."),
        ("media.sidecar.ratingsFailed", "The selected rating fields could not be saved.", "Die gewählten Bewertungsfelder konnten nicht gespeichert werden."),
        ("media.sidecar.tagsSaved", "Own media tags added: {0}.", "Eigene Medien-Tags hinzugefügt: {0}."),
        ("media.sidecar.ratingsSaved", "Selected rating fields saved.", "Gewählte Bewertungsfelder gespeichert.")
    };
}
