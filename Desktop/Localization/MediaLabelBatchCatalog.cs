namespace MeowChan.Desktop.Localization;

/// <summary>
/// Status line texts reported after applying or clearing a colour label on a multi-selection on the Media page.
/// </summary>
internal static class MediaLabelBatchCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("media.label.batch.applied", "{0} applied to {1} items.", "{0} auf {1} Medien angewendet."),
        ("media.label.batch.applied.one", "{0} applied to {1} item.", "{0} auf {1} Medium angewendet."),
        ("media.label.batch.cleared", "{0} items: label removed", "{0} Medien: Farblabel entfernt"),
        ("media.label.batch.cleared.one", "{0} item: label removed", "{0} Medium: Farblabel entfernt"),
        ("media.label.batch.partial", "Label applied to {0} of {1} items; {2} could not be saved.", "Label bei {0} von {1} Medien angewendet; {2} konnten nicht gespeichert werden.")
    };
}
