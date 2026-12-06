using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class EmptyStateLocalizationTests : IDisposable
{
    public EmptyStateLocalizationTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage("en");

    [Fact]
    public void EveryThemedEmptyStateTextExistsInEveryShippedLanguage()
    {
        Assert.NotEmpty(EmptyStateCatalog.Entries);
        foreach (var entry in EmptyStateCatalog.Entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.English), entry.Key);
            Assert.False(string.IsNullOrWhiteSpace(entry.German), entry.Key);
            foreach (var language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                string text = Texts.Own(entry.Key);
                Assert.False(string.IsNullOrWhiteSpace(text), $"{language.Code}: {entry.Key}");
                Assert.NotEqual(entry.Key, text);
                if (language.Code != "en") Assert.NotEqual(entry.English, text, $"{language.Code}: {entry.Key} fell back to English");
            }
        }
    }
}
