using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Legal;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class AboutActionErrorLocalizationTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public AboutActionErrorLocalizationTests() => Texts.Initialize();
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage(_language); }

    [Fact]
    public void LicensesLoadOnDemandAndAnEmptySearchIsExplained() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        AboutWindow window = new();
        window.Show();
        try
        {
            ListBox licenses = window.FindControl<ListBox>("LicenseList")!;
            Assert.Empty(licenses.Items);
            window.FindControl<TabControl>("AboutTabs")!.SelectedIndex = 2;
            await BooruTestSupport.WaitAsync(() => licenses.Items.OfType<OfflineLegalCatalog.Entry>().Any(entry => entry.Name == "Feather Icons"),
                "the local license catalog");
            BooruReviewTestPlatform.Resize(window, 550);
            Assert.Equal(1, Grid.GetRow(window.FindControl<Grid>("LicenseDetail")!));
            window.FindControl<TextBox>("LicenseSearchBox")!.Text = "synth-no-matching-license-921c";
            TextBlock hint = window.FindControl<TextBlock>("LicenseHintText")!;
            await BooruTestSupport.WaitAsync(() => hint.Text == Texts.T("about.licenseEmpty"), "the empty licenses message");
            Assert.Empty(licenses.Items);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(null)]
    [InlineData("https://synthetic.invalid/project")]
    public void ErrorWrapperRerendersWithoutTranslatingPlatformDetails(string? link)
    {
        const string details = "unchanged synthetic platform detail ü";
        AboutActionError error = new(link, details);
        foreach (string language in new[] { "en", "de", "es", "fr", "ru", "en" })
        {
            Texts.SetLanguage(language);
            Assert.Equal(link is null ? Texts.T("about.copyFailed", details)
                : Texts.T("about.linkFailed", link, details), error.Render());
            Assert.Contains(details, error.Render());
            Assert.Equal(link, error.Link);
            Assert.Equal(details, error.Details);
        }
    }

    [Fact]
    public void ReplacingLinkErrorWithCopyErrorCannotResurrectThePreviousLink()
    {
        AboutActionError? current = new("https://synthetic.invalid/old", "old link detail");
        current = new(null, "latest copy detail");
        Texts.SetLanguage("fr");
        Assert.Equal(Texts.T("about.copyFailed", "latest copy detail"), current.Render());
        Assert.DoesNotContain("old link detail", current.Render());
        current = null;
        Assert.Equal(string.Empty, current?.Render() ?? string.Empty);
    }
}
