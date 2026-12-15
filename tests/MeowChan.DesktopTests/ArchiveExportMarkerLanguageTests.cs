using MeowChan.Archive;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveExportMarkerLanguageTests
{
    [Theory]
    [InlineData(ArchiveExportMetadataFile.MarkerSizeError, "export.markerTooLarge")]
    [InlineData(ArchiveExportMetadataFile.InventoryPathError, "export.unsupportedPath")]
    public void MarkerFailureFollowsTheSelectedLanguage(string detail, string key)
    {
        Texts.Initialize();
        string previous = Texts.Language;
        try
        {
            var failure = ArchivePage.ArchiveExportStatusText.Failed(detail);
            HashSet<string> translations = new();
            foreach (string language in new[] { "en", "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
            {
                Texts.SetLanguage(language);
                Assert.Equal(language, Texts.Language);
                Assert.True(translations.Add(Texts.T(key)));
                Assert.Equal(Texts.T("export.failed") + "\n" + Texts.T(key), failure.Render());
            }
        }
        finally { Texts.SetLanguage(previous); }
    }
}
