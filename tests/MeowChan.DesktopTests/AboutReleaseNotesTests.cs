using System.Reflection;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class AboutReleaseNotesTests
{
    [Theory]
    [InlineData("1.2.0", "• Installed version")]
    [InlineData("1.2", null)]
    [InlineData("1.2.1", null)]
    [InlineData("9.0.0", null)]
    public void ReadsOnlyTheExactNonemptyVersionSection(string version, string? expected)
    {
        using StringReader changelog = new("""
            # Changelog

            ## 1.2.10
            - Other version

            ## [v1.2.0] — 2026-12-01
            - Installed version

            ## 1.2.1

            ## 1.1.3
            - Previous version
            """);

        Assert.Equal(expected, AboutReleaseNotes.ReadSection(changelog, version));
    }

    [Fact]
    public void MissingBundledVersionHasEnglishAndGermanFallbacks()
    {
        Assert.Null(AboutReleaseNotes.ReadBundled("0.0.0-missing"));
        Assert.Equal("No local notes are available for this version.", BuiltInCatalog.English["about.whatsNewUnavailable"]);
        Assert.Equal("Für diese Version sind keine lokalen Versionshinweise verfügbar.", BuiltInCatalog.German["about.whatsNewUnavailable"]);
    }

    [Fact]
    public void AboutShowsInstalledNotesFromTheAssemblyAndRefreshesTheTabInGerman() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        AboutWindow? window = null;
        try
        {
            Texts.SetLanguage("en");
            window = new AboutWindow();
            window.Show();
            Assembly assembly = typeof(AboutWindow).Assembly;
            string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+', 2)[0];
            string? expected = AboutReleaseNotes.ReadBundled(version);
            Assert.False(string.IsNullOrWhiteSpace(expected));
            Assert.Contains(version + " · ", window.FindControl<SelectableTextBlock>("VersionText")!.Text ?? string.Empty);

            TabItem tab = window.FindControl<TabItem>("WhatsNewTab")!;
            SelectableTextBlock notes = window.FindControl<SelectableTextBlock>("WhatsNewText")!;
            Assert.Equal("What's new", tab.Header);
            Assert.True(string.IsNullOrEmpty(notes.Text));
            window.FindControl<TabControl>("AboutTabs")!.SelectedItem = tab;
            await BooruTestSupport.WaitAsync(() => notes.IsEffectivelyVisible && notes.Bounds.Height > 0, "the What's new tab");
            Assert.Equal(expected, notes.Text);

            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => Equals(tab.Header, "Neu in dieser Version"), "the German What's new tab title");
            Assert.Equal(expected, notes.Text);
        }
        finally
        {
            window?.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });
}
