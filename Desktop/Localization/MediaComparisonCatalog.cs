namespace MeowChan.Desktop.Localization;

/// <summary>Texts for the common magnification shown in the image comparison status line.</summary>
internal static class MediaComparisonCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("media.compare.zoomFit", "Fit", "Eingepasst"),
        ("media.compare.zoomRelative", "{0}× of fit", "{0}× gegenüber eingepasst"),
    ];
}
