namespace MeowChan.Desktop.Localization;

/// <summary>Accessible names and keyboard hints for remembered pane splitters.</summary>
internal static class SplitMemoryCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("diagnostics.split.resizeWidth", "Resize diagnostics details width", "Breite der Diagnose-Details ändern"),
        ("diagnostics.split.resizeHeight", "Resize diagnostics details height", "Höhe der Diagnose-Details ändern"),
        ("plugins.split.resize", "Resize plugins list width", "Breite der Plugin-Liste ändern"),
        ("sources.split.resize", "Resize sources list width", "Breite der Quellenliste ändern"),
        ("split.resizeHorizontalHint", "Drag or use Left/Right arrows, Home/End, Enter or double-click to reset", "Ziehe oder nutze Pfeil links/rechts, Pos1/Ende, Eingabetaste oder Doppelklick zum Zurücksetzen"),
        ("split.resizeVerticalHint", "Drag or use Up/Down arrows, Home/End, Enter or double-click to reset", "Ziehe oder nutze Pfeil hoch/runter, Pos1/Ende, Eingabetaste oder Doppelklick zum Zurücksetzen"),
    };
}
