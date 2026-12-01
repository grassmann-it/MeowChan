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

    [Theory]
    [InlineData(null)]
    [InlineData("0.0.0-missing")]
    public void AboutShowsInstalledNotesOrTheLocalizedFallback(string? versionOverride) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        AboutWindow? window = null;
        try
        {
            Texts.SetLanguage("en");
            window = new AboutWindow(null, informationalVersion: versionOverride);
            window.Show();
            Assembly assembly = typeof(AboutWindow).Assembly;
            string version = versionOverride ?? assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+', 2)[0];
            string? expected = AboutReleaseNotes.ReadBundled(version);
            if (versionOverride == null)
                Assert.False(string.IsNullOrWhiteSpace(expected));
            else
                Assert.Null(expected);
            Assert.Contains(version + " · ", window.FindControl<SelectableTextBlock>("VersionText")!.Text ?? string.Empty);

            TabItem tab = window.FindControl<TabItem>("WhatsNewTab")!;
            SelectableTextBlock notes = window.FindControl<SelectableTextBlock>("WhatsNewText")!;
            Assert.Equal("What's new", tab.Header);
            Assert.True(string.IsNullOrEmpty(notes.Text));
            window.FindControl<TabControl>("AboutTabs")!.SelectedItem = tab;
            await BooruTestSupport.WaitAsync(() => TopLevel.GetTopLevel(notes) == window && notes.IsEffectivelyVisible
                && notes.Bounds.Width > 0 && notes.Bounds.Height > 0, "the What's new tab");
            Assert.Equal(expected ?? "No local notes are available for this version.", notes.Text);

            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => Equals(tab.Header, "Neu in dieser Version"), "the German What's new tab title");
            Assert.Equal(expected ?? "Für diese Version sind keine lokalen Versionshinweise verfügbar.", notes.Text);
        }
        finally
        {
            window?.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });
}
