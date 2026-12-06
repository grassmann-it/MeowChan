namespace MeowChan.Desktop.Localization;

/// <summary>Texts for media selection inversion and contact sheet tile limit settings.</summary>
internal static class MediaSelectionCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("command.media.select-invert", "Invert selection", "Auswahl umkehren"),
        ("media.selection.invert.hint", "Select every currently shown item that is not selected", "Alle derzeit gezeigten, nicht ausgewählten Elemente auswählen"),
        ("budgets.contactSheetMaxTiles", "Contact sheet: maximum tiles", "Kontaktbogen: maximale Kachelzahl"),
        ("budgets.contactSheetMaxTilesHint", "Maximum number of selected tiles allowed in a single contact sheet PNG export. Higher values increase memory use during rendering. Default: {0}. Range: {1}–{2}.", "Höchstzahl ausgewählter Kacheln für einen einzelnen Kontaktbogen-PNG-Export. Höhere Werte erhöhen den Speicherbedarf beim Erzeugen. Standard: {0}. Bereich: {1}–{2}."),
    ];
}
