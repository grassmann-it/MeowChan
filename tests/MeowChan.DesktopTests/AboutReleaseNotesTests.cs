using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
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

    private static string SpanText(IEnumerable<AboutReleaseNoteSpan> spans) =>
        string.Concat(spans.Select(span => span.Text));

    [Theory]
    [InlineData("1.2.0", "Installed version")]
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

        IReadOnlyList<AboutReleaseNoteSection>? sections = AboutReleaseNotes.ReadSection(changelog, version);
        if (expected == null)
        {
            Assert.Null(sections);
        }
        else
        {
            AboutReleaseNoteEntry entry = Assert.Single(Assert.Single(sections!).Entries);
            Assert.True(entry.IsListItem);
            Assert.Equal(expected, SpanText(entry.Summary));
        }
    }

    [Fact]
    public void ReadsHeadingsTitledEntriesAndDetailParagraphsAlongsideLegacyBullets()
    {
        using StringReader markdown = new("""
            # Changelog

            ## 1.2.0

            ### Highlights

            - **Download checks**
              Open **Settings → Downloads** to configure
              **Parallel downloads** and reply quotes such as `>>123`.

              See the [release notes](docs/releases/v1.2.0.md).

              A second detail paragraph.

            - Unpaired ** and ` markers stay literal.

            ## 1.1.3
            - Older change
            """);

        AboutReleaseNoteSection section = Assert.Single(AboutReleaseNotes.ReadSection(markdown, "1.2.0")!);
        Assert.Equal("Highlights", section.Heading);
        Assert.Equal(2, section.Entries.Count);
        AboutReleaseNoteEntry titled = section.Entries[0];
        Assert.Equal("Download checks", titled.Title);
        Assert.Equal("Open Settings → Downloads to configure Parallel downloads and reply quotes such as >>123.", SpanText(titled.Summary));
        Assert.Contains(new AboutReleaseNoteSpan("Settings → Downloads", AboutReleaseNoteStyle.Bold), titled.Summary);
        Assert.Contains(new AboutReleaseNoteSpan("Parallel downloads", AboutReleaseNoteStyle.Bold), titled.Summary);
        Assert.Contains(new AboutReleaseNoteSpan(">>123", AboutReleaseNoteStyle.Code), titled.Summary);
        Assert.Equal(["See the release notes (docs/releases/v1.2.0.md).", "A second detail paragraph."], titled.Details.Select(SpanText));

        AboutReleaseNoteEntry legacy = section.Entries[1];
        Assert.Null(legacy.Title);
        Assert.True(legacy.IsListItem);
        Assert.Empty(legacy.Details);
        Assert.Equal("Unpaired ** and ` markers stay literal.", SpanText(legacy.Summary));

        IReadOnlyList<AboutReleaseNoteSection>? bundled = AboutReleaseNotes.ReadBundled(Config.CurrentInstalledVersion());
        Assert.NotNull(bundled);
        Assert.Equal(["Highlights", "Added", "Improved", "Fixed", "Platforms"], bundled.Select(item => item.Heading));
        var entries = bundled.SelectMany(item => item.Entries).ToArray();
        Assert.All(entries, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Title)));
        var spans = entries.SelectMany(entry => entry.Summary.Concat(entry.Details.SelectMany(detail => detail))).ToArray();
        string bundledText = SpanText(spans);
        Assert.DoesNotContain("**", bundledText, StringComparison.Ordinal);
        Assert.DoesNotContain("`", bundledText, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  ", bundledText, StringComparison.Ordinal);
        Assert.Contains(spans, span => span.Style == AboutReleaseNoteStyle.Bold);
        Assert.Contains(spans, span => span.Style == AboutReleaseNoteStyle.Code);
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
            IReadOnlyList<AboutReleaseNoteSection>? expected = AboutReleaseNotes.ReadBundled(version);
            if (versionOverride == null)
                Assert.NotNull(expected);
            else
                Assert.Null(expected);
            Assert.Contains(version + " · ", window.FindControl<SelectableTextBlock>("VersionText")!.Text ?? string.Empty);

            TabItem tab = window.FindControl<TabItem>("WhatsNewTab")!;
            StackPanel sections = window.FindControl<StackPanel>("WhatsNewSections")!;
            SelectableTextBlock fallback = window.FindControl<SelectableTextBlock>("WhatsNewUnavailable")!;
            WrapPanel navigation = window.FindControl<WrapPanel>("WhatsNewNavigation")!;
            Assert.Equal("What's new", tab.Header);
            Assert.Empty(sections.Children);
            window.FindControl<TabControl>("AboutTabs")!.SelectedItem = tab;
            await BooruTestSupport.WaitAsync(() => TopLevel.GetTopLevel(sections) == window && sections.IsEffectivelyVisible
                && sections.Bounds.Width > 0, "the What's new tab");

            if (expected != null)
            {
                Assert.False(fallback.IsVisible);
                AssertNavigation(["Highlights", "New", "Improved", "Fixed", "Platforms"]);
                Assert.Equal(expected.Count, sections.Children.Count);
                for (int i = 0; i < expected.Count; i++)
                {
                    StackPanel section = Assert.IsType<StackPanel>(sections.Children[i]);
                    Assert.Equal(expected[i].Entries.Count + 1, section.Children.Count);
                    foreach (var (item, control) in expected[i].Entries.Zip(section.Children.Skip(1)))
                    {
                        StackPanel entry = Assert.IsType<StackPanel>(control);
                        Assert.Equal(item.Title, Assert.IsType<SelectableTextBlock>(entry.Children[0]).Text);
                        Assert.Equal(SpanText(item.Summary), RenderedNotesText(Assert.IsType<SelectableTextBlock>(entry.Children[1])));
                        if (item.Details.Count == 0)
                        {
                            Assert.Equal(2, entry.Children.Count);
                            continue;
                        }
                        Expander expander = Assert.IsType<Expander>(entry.Children[2]);
                        Assert.False(expander.IsExpanded);
                        StackPanel details = Assert.IsType<StackPanel>(expander.Content);
                        Assert.Equal(item.Details.Select(SpanText), details.Children.Cast<SelectableTextBlock>().Select(RenderedNotesText));
                    }
                }
            }
            else
            {
                Assert.True(fallback.IsVisible);
                Assert.Equal("No local notes are available for this version.", fallback.Text);
                Assert.False(navigation.IsVisible);
                Assert.Empty(navigation.Children);
            }

            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => Equals(tab.Header, "Neu in dieser Version"), "the German What's new tab title");
            if (expected != null)
                AssertNavigation(["Das Wichtigste", "Neu", "Verbessert", "Behoben", "Plattformen"]);
            else
            {
                Assert.Equal("Für diese Version sind keine lokalen Versionshinweise verfügbar.", fallback.Text);
                Assert.True(fallback.IsEffectivelyVisible);
                Assert.False(navigation.IsEffectivelyVisible);
                Assert.Empty(navigation.Children);
            }

            void AssertNavigation(string[] labels)
            {
                Assert.True(navigation.IsEffectivelyVisible);
                Assert.Equal(labels, navigation.Children.Cast<Button>().Select(button => button.Content as string));
                Assert.Equal(labels, sections.Children.Cast<StackPanel>()
                    .Select(section => Assert.IsType<TextBlock>(section.Children[0]).Text));
            }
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
            ScrollViewer scroll = window.FindControl<ScrollViewer>("WhatsNewScroll")!;
            StackPanel sections = window.FindControl<StackPanel>("WhatsNewSections")!;
            WrapPanel navigation = window.FindControl<WrapPanel>("WhatsNewNavigation")!;
            TextBlock languageNote = window.FindControl<TextBlock>("WhatsNewLanguageNote")!;

            await BooruTestSupport.WaitAsync(() => TopLevel.GetTopLevel(sections) == window && sections.IsEffectivelyVisible
                && sections.Bounds.Width > 0 && sections.Bounds.Height > 0, "the direct What's new tab");
            Assert.Same(whatsNew, tabs.SelectedItem);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Button improved = navigation.Children.Cast<Button>().Single(button => Equals(button.Content, "Improved"));
            TextBlock improvedHeading = Assert.Single(sections.Children.Cast<StackPanel>()
                .Select(section => Assert.IsType<TextBlock>(section.Children[0])), heading => heading.Text == "Improved");
            improved.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            double headingOffset = improvedHeading.TranslatePoint(default, Assert.IsAssignableFrom<Control>(scroll.Content))!.Value.Y;
            await BooruTestSupport.WaitAsync(() => Math.Abs(scroll.Offset.Y - headingOffset) < 1, "aligning the next section with the viewport top");
            Button platforms = navigation.Children.Cast<Button>().Single(button => Equals(button.Content, "Platforms"));
            platforms.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => scroll.Offset.Y > headingOffset + scroll.Viewport.Height, "jumping to Platforms");

            StackPanel added = Assert.Single(sections.Children.Cast<StackPanel>(),
                section => Assert.IsType<TextBlock>(section.Children[0]).Text == "New");
            StackPanel themes = added.Children.OfType<StackPanel>()
                .Single(entry => Equals((entry.Children[0] as SelectableTextBlock)?.Text, "Theme Studio and theme packs"));
            Expander detail = Assert.Single(themes.Children.OfType<Expander>());
            detail.IsExpanded = true;
            StackPanel paragraphs = Assert.IsType<StackPanel>(detail.Content);
            SelectableTextBlock notes = Assert.IsType<SelectableTextBlock>(Assert.Single(paragraphs.Children));
            await BooruTestSupport.WaitAsync(() => notes.IsEffectivelyVisible && notes.Bounds.Height > 0, "expanded release note details");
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

            Assert.Equal("Das Wichtigste", Assert.IsType<Button>(navigation.Children[0]).Content);
            Assert.Equal("Das Wichtigste", Assert.IsType<TextBlock>(((StackPanel)sections.Children[0]).Children[0]).Text);
            Assert.True(detail.IsExpanded);
            Assert.Equal(Texts.T("action.details"), detail.Header);

            Texts.SetLanguage("en");
            await BooruTestSupport.WaitAsync(() => !languageNote.IsVisible, "hiding the English-only hint in English");

            // Unavailable release notes stay silent about the English-only note even in non-English locales.
            Texts.SetLanguage("de");
            missingWindow = new AboutWindow(null, informationalVersion: "0.0.0-missing");
            missingWindow.SelectWhatsNewTab();
            missingWindow.Show();
            TextBlock missingNote = missingWindow.FindControl<TextBlock>("WhatsNewLanguageNote")!;
            SelectableTextBlock missingNotes = missingWindow.FindControl<SelectableTextBlock>("WhatsNewUnavailable")!;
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
