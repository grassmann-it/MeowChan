using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class AboutReleaseNotesTests
{
    private static string? RenderedNotesText(SelectableTextBlock notes) =>
        notes.Inlines is { Count: > 0 } inlines
            ? string.Concat(inlines.OfType<Run>().Select(run => run.Text))
            : notes.Text;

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
    public void ParseSectionJoinsWrappedBulletLinesAndFormatsBoldAndCodeWithoutRawMarkers()
    {
        const string markdown = """
            # Changelog

            ## 1.2.0

            ### Highlights

            - Open **Settings → Downloads** to configure
              **Parallel downloads** and reply quotes such as `>>123`.
            - Unpaired ** and ` markers stay literal.

            ## 1.1.3
            - Older change
            """;

        using StringReader sectionReader = new(markdown);
        string? plain = AboutReleaseNotes.ReadSection(sectionReader, "1.2.0");
        Assert.NotNull(plain);
        Assert.DoesNotContain("\n  ", plain, StringComparison.Ordinal);
        Assert.Contains("Highlights\n\n• Open Settings → Downloads to configure Parallel downloads and reply quotes such as >>123.", plain, StringComparison.Ordinal);
        Assert.Contains("\n• Unpaired ** and ` markers stay literal.", plain, StringComparison.Ordinal);

        using StringReader spanReader = new(markdown);
        IReadOnlyList<AboutReleaseNoteSpan>? spans = AboutReleaseNotes.ParseSection(spanReader, "1.2.0");
        Assert.NotNull(spans);
        Assert.Equal(plain, string.Concat(spans.Select(span => span.Text)));
        Assert.Equal(new AboutReleaseNoteSpan("Highlights", AboutReleaseNoteStyle.Bold), spans[0]);
        Assert.Contains(spans, span => span == new AboutReleaseNoteSpan("Settings → Downloads", AboutReleaseNoteStyle.Bold));
        Assert.Contains(spans, span => span == new AboutReleaseNoteSpan("Parallel downloads", AboutReleaseNoteStyle.Bold));
        Assert.Contains(spans, span => span == new AboutReleaseNoteSpan(">>123", AboutReleaseNoteStyle.Code));

        // Verify the bundled changelog also parses cleanly without raw markers or wrapped hard line breaks.
        string currentVersion = Config.CurrentInstalledVersion();
        IReadOnlyList<AboutReleaseNoteSpan>? bundled = AboutReleaseNotes.ParseBundled(currentVersion);
        Assert.NotNull(bundled);
        string bundledText = string.Concat(bundled.Select(span => span.Text));
        Assert.DoesNotContain("**", bundledText, StringComparison.Ordinal);
        Assert.DoesNotContain("`", bundledText, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  ", bundledText, StringComparison.Ordinal);
        Assert.Contains(bundled, span => span.Style == AboutReleaseNoteStyle.Bold);
        Assert.Contains(bundled, span => span.Style == AboutReleaseNoteStyle.Code);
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
            Assert.True(string.IsNullOrEmpty(RenderedNotesText(notes)));
            window.FindControl<TabControl>("AboutTabs")!.SelectedItem = tab;
            await BooruTestSupport.WaitAsync(() => TopLevel.GetTopLevel(notes) == window && notes.IsEffectivelyVisible
                && notes.Bounds.Width > 0 && notes.Bounds.Height > 0, "the What's new tab");
            Assert.Equal(expected ?? "No local notes are available for this version.", RenderedNotesText(notes));

            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => Equals(tab.Header, "Neu in dieser Version"), "the German What's new tab title");
            Assert.Equal(expected ?? "Für diese Version sind keine lokalen Versionshinweise verfügbar.", RenderedNotesText(notes));
        }
        finally
        {
            window?.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void WhatsNewTabShowsEnglishOnlyNoteInNonEnglishLocalesAndOpensDirectly() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        AboutWindow? window = null;
        AboutWindow? missingWindow = null;
        try
        {
            Texts.SetLanguage("en");
            window = new AboutWindow(null);
            window.SelectWhatsNewTab();
            window.Show();

            TabControl tabs = window.FindControl<TabControl>("AboutTabs")!;
            TabItem whatsNew = window.FindControl<TabItem>("WhatsNewTab")!;
            SelectableTextBlock notes = window.FindControl<SelectableTextBlock>("WhatsNewText")!;
            TextBlock languageNote = window.FindControl<TextBlock>("WhatsNewLanguageNote")!;

            await BooruTestSupport.WaitAsync(() => TopLevel.GetTopLevel(notes) == window && notes.IsEffectivelyVisible
                && notes.Bounds.Width > 0 && notes.Bounds.Height > 0, "the direct What's new tab");
            Assert.Same(whatsNew, tabs.SelectedItem);
            Assert.NotNull(notes.Inlines);
            Assert.Contains(notes.Inlines.OfType<Run>(), run => run.FontWeight == FontWeight.SemiBold);
            Assert.True(Avalonia.Application.Current!.TryGetResource(ReaderFonts.MonoFamilyResource, Avalonia.Application.Current.ActualThemeVariant, out object? monoResource),
                "The Workspace.Font.Mono resource is missing.");
            FontFamily mono = Assert.IsType<FontFamily>(monoResource);
            Assert.Contains(notes.Inlines.OfType<Run>(), run => run.FontFamily.Name == mono.Name);
            Assert.False(languageNote.IsVisible);

            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => languageNote.IsVisible
                && languageNote.Text == Texts.T("about.whatsNewEnglishOnly"), "the German English-only release notes hint");

            Texts.SetLanguage("en");
            await BooruTestSupport.WaitAsync(() => !languageNote.IsVisible, "hiding the English-only hint in English");

            // Unavailable release notes stay silent about the English-only note even in non-English locales.
            Texts.SetLanguage("de");
            missingWindow = new AboutWindow(null, informationalVersion: "0.0.0-missing");
            missingWindow.SelectWhatsNewTab();
            missingWindow.Show();
            TextBlock missingNote = missingWindow.FindControl<TextBlock>("WhatsNewLanguageNote")!;
            SelectableTextBlock missingNotes = missingWindow.FindControl<SelectableTextBlock>("WhatsNewText")!;
            await BooruTestSupport.WaitAsync(() => TopLevel.GetTopLevel(missingNotes) == missingWindow
                && missingNotes.IsEffectivelyVisible && missingNotes.Bounds.Height > 0, "the unavailable What's new fallback");
            Assert.False(missingNote.IsVisible);
        }
        finally
        {
            missingWindow?.Close();
            window?.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void UpgradeNoticeFiresOnceForUpgradedProfileAndStaysSilentOnFreshProfile()
    {
        string currentVersion = Config.CurrentInstalledVersion();
        Assert.False(string.IsNullOrWhiteSpace(currentVersion));

        // A freshly created profile defaults to the installed version and stays silent.
        Config fresh = new();
        Assert.Equal(currentVersion, fresh.WhatsNewSeenVersion);
        Assert.False(MainWindow.ShouldOfferWhatsNewAfterUpgrade(fresh.WhatsNewSeenVersion, currentVersion, hasBundledNotes: true));

        // A pre-upgrade 1.1.3 settings.json without WhatsNewSeenVersion loads as "" and offers the notice once.
        using TempDirectory legacyDir = new();
        File.WriteAllText(Path.Combine(legacyDir.Path, "settings.json"), "{\"RecheckTimer\":120}");
        Config legacyLoaded = Config.LoadConfig(legacyDir.Path);
        Assert.Null(legacyLoaded.LoadWarning);
        Assert.Equal(string.Empty, legacyLoaded.WhatsNewSeenVersion);
        Assert.True(MainWindow.ShouldOfferWhatsNewAfterUpgrade(legacyLoaded.WhatsNewSeenVersion, currentVersion, hasBundledNotes: true));
        Assert.False(MainWindow.ShouldOfferWhatsNewAfterUpgrade(legacyLoaded.WhatsNewSeenVersion, currentVersion, hasBundledNotes: false));

        // An upgraded profile with an older stored version also offers the notice once, then stays silent after saving.
        using TempDirectory upgradedDir = new();
        File.WriteAllText(Path.Combine(upgradedDir.Path, "settings.json"), "{\"RecheckTimer\":120,\"WhatsNewSeenVersion\":\"1.1.3\"}");
        Config upgradedLoaded = Config.LoadConfig(upgradedDir.Path);
        Assert.Null(upgradedLoaded.LoadWarning);
        Assert.Equal("1.1.3", upgradedLoaded.WhatsNewSeenVersion);
        Assert.True(MainWindow.ShouldOfferWhatsNewAfterUpgrade(upgradedLoaded.WhatsNewSeenVersion, currentVersion, hasBundledNotes: true));

        upgradedLoaded.WhatsNewSeenVersion = currentVersion;
        upgradedLoaded.SaveConfig(upgradedDir.Path);
        Config reloaded = Config.LoadConfig(upgradedDir.Path);
        Assert.Equal(currentVersion, reloaded.WhatsNewSeenVersion);
        Assert.False(MainWindow.ShouldOfferWhatsNewAfterUpgrade(reloaded.WhatsNewSeenVersion, currentVersion, hasBundledNotes: true));

        // Clone, CopyFrom, CopySettingsFieldsFrom and Validate cover WhatsNewSeenVersion.
        Config source = new() { WhatsNewSeenVersion = "1.1.3" };
        Config cloned = source.Clone();
        Assert.Equal("1.1.3", cloned.WhatsNewSeenVersion);
        Config copied = new();
        copied.CopyFrom(cloned);
        Assert.Equal("1.1.3", copied.WhatsNewSeenVersion);
        Config settingsCopied = new();
        settingsCopied.CopySettingsFieldsFrom(cloned);
        Assert.Equal("1.1.3", settingsCopied.WhatsNewSeenVersion);

        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { WhatsNewSeenVersion = null! }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { WhatsNewSeenVersion = new string('x', Config.WhatsNewSeenVersionMaxLength + 1) }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { WhatsNewSeenVersion = "1.2.0\n" }.Validate());

        // The command exists in the catalog and stands in the macOS Help menu.
        CommandDefinition command = CommandCatalog.Get("about.whats-new");
        Assert.True(command.IsImplemented);
        Assert.Equal("about.whatsNew.open", command.LabelKey);
        MacTopMenu help = MacMenuModel.Build().Single(menu => menu.Id == "help");
        Assert.Contains(help.Items, node => node.Kind == MacMenuKind.Command && node.CommandId == "about.whats-new");
    }
}
