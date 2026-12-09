namespace MeowChan.Desktop.Localization;

internal static class MediaTrashCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("mediaTrash.moveHint", "Move the selected originals to the trash.", "Die ausgewählten Originale in den Papierkorb verschieben."),
        ("mediaTrash.moveReview", "Move the selected files to the trash ({0}, {1})?", "Die ausgewählten Dateien in den Papierkorb verschieben ({0}, {1})?"),
        ("mediaTrash.moveFailed", "The selected files could not all be moved. Check the trash for the files already moved.", "Die ausgewählten Dateien konnten nicht alle verschoben werden. Bereits verschobene Dateien stehen im Papierkorb."),
        ("mediaTrash.shared", "At least one file is used by multiple recorded occurrences. Select files with a unique occurrence.", "Mindestens eine Datei gehört zu mehreren erfassten Fundstellen. Wähle Dateien mit eindeutiger Fundstelle."),
        ("mediaTrash.moved", "Moved to trash ({0}). You can undo this now or restore the files from the trash.", "In den Papierkorb verschoben ({0}). Du kannst das jetzt rückgängig machen oder die Dateien aus dem Papierkorb wiederherstellen."),
        ("mediaTrash.undo", "Undo", "Rückgängig"),
        ("mediaTrash.restoreFailed", "Some files could not be restored. Check the trash for the remaining files.", "Einige Dateien konnten nicht wiederhergestellt werden. Die übrigen Dateien stehen im Papierkorb."),
        ("mediaTrash.capacity", "The trash size limit would be exceeded. Free some space in the trash or raise the limit in Settings.", "Die maximale Papierkorbgröße würde überschritten. Schaffe Platz im Papierkorb oder erhöhe die Grenze in den Einstellungen."),
        ("mediaTrash.warning", "Trash usage has reached the warning threshold ({0} of {1}).", "Die Papierkorbgröße hat die Warnschwelle erreicht ({0} von {1})."),
        ("mediaTrash.usage", "Files in trash ({0}) · {1}", "Dateien im Papierkorb ({0}) · {1}"),
        ("mediaTrash.size", "Size", "Größe"),
        ("mediaTrash.purgeReview", "Review the files to delete permanently ({0}, {1}).", "Prüfe die endgültig zu löschenden Dateien ({0}, {1})."),
        ("mediaTrash.purgeConsent", "I understand that these files cannot be restored.", "Ich habe verstanden, dass diese Dateien nicht wiederhergestellt werden können."),
        ("mediaTrash.continue", "Continue", "Weiter"),
        ("mediaTrash.inTrash", "In trash", "Im Papierkorb"),
        ("mediaTrash.deleteKey", "Delete", "Entf"),
        ("mediaTrash.pending", "Previous entries to review", "Frühere Einträge zur Prüfung"),
        ("mediaTrash.pendingHint", "These entries came from an earlier version. Review the file before moving it, or keep it in place and remove this entry.", "Diese Einträge stammen aus einer früheren Version. Prüfe die Datei vor dem Verschieben oder behalte sie am bisherigen Ort und entferne den Eintrag."),
        ("mediaTrash.pendingRow", "{0} · {1} /{2}/ {3}", "{0} · {1} /{2}/ {3}"),
        ("mediaTrash.keepOriginal", "Keep original", "Original behalten"),
        ("mediaTrash.migrationReadFailed", "Previous trash entries could not be read.", "Frühere Papierkorbeinträge konnten nicht gelesen werden."),
        ("mediaTrash.days", "Permanently delete from trash after (days)", "Aus dem Papierkorb endgültig löschen nach (Tagen)"),
        ("mediaTrash.daysHint", "Available on Windows. Set 0 to turn off automatic deletion. Retention in days: default {0}, range {1}–{2}.", "Unter Windows verfügbar. Mit 0 wird das automatische Löschen ausgeschaltet. Aufbewahrung in Tagen: Standard {0}, Bereich {1}–{2}."),
        ("mediaTrash.gib", "Maximum trash size (GiB)", "Maximale Papierkorbgröße (GiB)"),
        ("mediaTrash.gibHint", "Further moves stop at this limit. Default {0}, range {1}–{2} GiB.", "An dieser Grenze stoppt das Verschieben weiterer Dateien. Standard {0}, Bereich {1}–{2} GiB."),
        ("mediaTrash.threshold", "Trash size warning (%)", "Warnschwelle für Papierkorbgröße (%)"),
        ("mediaTrash.thresholdHint", "Warn when trash usage reaches this percentage of the maximum. Default {0}, range {1}–{2}%.", "Warnt, wenn die Papierkorbgröße diesen Prozentsatz des Maximums erreicht. Standard {0}, Bereich {1}–{2} %.")
    ];
}
