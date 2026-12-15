namespace MeowChan.Desktop.Localization;

/// <summary>Texts for the shell feedback limits (f-H3): toast durations, tile hover preview pacing and the pixel unit.</summary>
internal static class FeedbackLimitsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("settings.unitPixels", "Pixels", "Pixel"),
        ("budgets.toastActionSeconds", "Toast with action (seconds)", "Toast mit Aktion (Sekunden)"),
        ("budgets.toastActionSecondsHint", "How long a toast that offers an action, such as Undo, stays open before it closes by itself. Raise it if you often miss the action; lower it for a quieter shell. Default: {0} s. Range: {1}–{2} s.", "Wie lange ein Toast mit einer Aktion (wie „Rückgängig“) geöffnet bleibt, bevor er sich selbst schließt. Erhöhen, wenn die Aktion oft zu früh verschwindet; senken für eine ruhigere Oberfläche. Standard: {0} s. Bereich: {1}–{2} s."),
        ("budgets.toastWarningSeconds", "Toast for warnings (seconds)", "Toast für Warnungen (Sekunden)"),
        ("budgets.toastWarningSecondsHint", "How long warning toasts stay open before they close by themselves. Error toasts always stay until dismissed. Default: {0} s. Range: {1}–{2} s.", "Wie lange Warnungs-Toasts geöffnet bleiben, bevor sie sich selbst schließen. Fehler-Toasts bleiben immer offen, bis sie geschlossen werden. Standard: {0} s. Bereich: {1}–{2} s."),
        ("budgets.toastMinimumSeconds", "Toast minimum reading time (seconds)", "Toast-Mindestlesezeit (Sekunden)"),
        ("budgets.toastMinimumSecondsHint", "Shortest time an informational toast stays open; longer texts get extra reading time on top. Default: {0} s. Range: {1}–{2} s.", "Kürzeste Zeit, die ein Hinweis-Toast geöffnet bleibt; längere Texte erhalten zusätzlich mehr Lesezeit. Standard: {0} s. Bereich: {1}–{2} s."),
        ("budgets.toastMaximumSeconds", "Toast maximum reading time (seconds)", "Toast-Höchstlesezeit (Sekunden)"),
        ("budgets.toastMaximumSecondsHint", "Longest time an informational toast stays open, no matter how long its text is. A value below the minimum reading time follows that minimum. Default: {0} s. Range: {1}–{2} s.", "Längste Zeit, die ein Hinweis-Toast geöffnet bleibt, egal wie lang sein Text ist. Ein Wert unter der Mindestlesezeit folgt der Mindestlesezeit. Standard: {0} s. Bereich: {1}–{2} s."),
        ("budgets.tileHoverDelayMilliseconds", "Tile hover preview delay (ms)", "Kachel-Vorschau-Verzögerung (ms)"),
        ("budgets.tileHoverDelayMillisecondsHint", "How long the pointer must rest on a media tile before its hover preview appears. Raise it to avoid previews while moving across the grid; lower it for quicker previews. Default: {0} ms. Range: {1}–{2} ms.", "Wie lange der Zeiger auf einer Medienkachel ruhen muss, bevor ihre Vorschau erscheint. Erhöhen, um Vorschauen beim Überstreifen des Rasters zu vermeiden; senken für schnellere Vorschauen. Standard: {0} ms. Bereich: {1}–{2} ms."),
        ("budgets.tileHoverMaximumEdgePixels", "Tile hover preview maximum edge (pixels)", "Kachel-Vorschau maximale Kantenlänge (Pixel)"),
        ("budgets.tileHoverMaximumEdgePixelsHint", "Largest edge length of the hover preview; larger pictures are scaled down to fit. The preview is never larger than twice the tile itself. Default: {0} px. Range: {1}–{2} px.", "Größte Kantenlänge der Kachel-Vorschau; größere Bilder werden passend verkleinert. Die Vorschau ist nie größer als das Doppelte der Kachel selbst. Standard: {0} px. Bereich: {1}–{2} px."),
        ("budgets.gridArrowDebounceMilliseconds", "Arrow-key stage preview delay (ms)", "Pfeiltasten-Verzögerung für Bühnenvorschau (ms)"),
        ("budgets.gridArrowDebounceMillisecondsHint", "How long focus must rest on a grid tile after an arrow-key move before the stage loads that medium (0 = load immediately). Holding an arrow key skips intermediate tiles and loads only the last focused medium; Enter always loads immediately. Default: {0} ms. Range: {1}–{2} ms.", "Wie lange der Fokus nach einer Pfeiltasten-Bewegung im Raster auf einer Kachel ruhen muss, bevor die Bühne das Medium lädt (0 = sofort laden). Beim Halten einer Pfeiltaste lädt nur das zuletzt fokussierte Medium; Enter zeigt es sofort an. Standard: {0} ms. Bereich: {1}–{2} ms."),
    ];
}
