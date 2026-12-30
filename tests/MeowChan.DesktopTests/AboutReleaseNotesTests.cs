using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class AboutReleaseNotesTests
{
    private static string? RenderedNotesText(TextBlock notes) => notes.Inlines is { Count: > 0 } inlines
        ? string.Concat(inlines.Select(inline => inline switch
        {
            Run run => run.Text,
            InlineUIContainer { Child: HyperlinkButton { Content: TextBlock label } } => label.Text,
            _ => throw new InvalidOperationException("Unexpected release note inline.")
        }))
        : notes.Text;

    private static string SpanText(IEnumerable<AboutReleaseNoteSpan> spans) => string.Concat(spans.Select(span => span.Text));
    private static StackPanel CardContent(Control card) => Assert.IsType<StackPanel>(Assert.IsType<Border>(card).Child);
    private static TextBlock Heading(Control card) => Assert.IsType<TextBlock>(CardContent(card).Children[0]);
    private static Panel Rows(Control card) => Assert.IsAssignableFrom<Panel>(CardContent(card).Children[^1]);
    private static DisclosureButton Toggle(Border row) => Assert.IsType<DisclosureButton>(Assert.IsType<StackPanel>(row.Child).Children[0]);
    private static Border Details(Border row) => Assert.IsType<Border>(Assert.IsType<StackPanel>(row.Child).Children[1]);

    [Theory]
    [InlineData("1.2.0", "- Installed version")]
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
            AboutReleaseNoteSection section = Assert.Single(sections!);
            Assert.True(section.IsPlainText);
            Assert.Equal(expected, SpanText(Assert.Single(section.Entries).Summary));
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

              See the [release notes](./docs/releases/v1.2.0.md#downloads).

              A second detail paragraph.

            - Unpaired ** and ` markers stay literal.

            ## 1.1.3
            - Older change
            """);

        AboutReleaseNoteSection section = Assert.Single(AboutReleaseNotes.ReadSection(markdown, "1.2.0")!);
        Assert.Equal("Highlights", section.Heading);
        Assert.False(section.IsPlainText);
        Assert.Equal(2, section.Entries.Count);
        AboutReleaseNoteEntry titled = section.Entries[0];
        Assert.Equal("Download checks", titled.Title);
        Assert.Equal("Open Settings → Downloads to configure Parallel downloads and reply quotes such as >>123.", SpanText(titled.Summary));
        Assert.Contains(new AboutReleaseNoteSpan("Settings → Downloads", AboutReleaseNoteStyle.Bold), titled.Summary);
        Assert.Contains(new AboutReleaseNoteSpan("Parallel downloads", AboutReleaseNoteStyle.Bold), titled.Summary);
        Assert.Contains(new AboutReleaseNoteSpan(">>123", AboutReleaseNoteStyle.Code), titled.Summary);
        Assert.Equal(["See the release notes.", "A second detail paragraph."], titled.Details.Select(SpanText));
        AboutReleaseNoteSpan link = Assert.Single(titled.Details[0], span => span.Link != null);
        Assert.Equal("release notes", link.Text);
        Assert.Equal("https://github.com/grassmann-it/MeowChan/blob/v1.2.0/docs/releases/v1.2.0.md#downloads", link.Link!.AbsoluteUri);

        AboutReleaseNoteEntry legacy = section.Entries[1];
        Assert.Null(legacy.Title);
        Assert.True(legacy.IsListItem);
        Assert.Empty(legacy.Details);
        Assert.Equal("Unpaired ** and ` markers stay literal.", SpanText(legacy.Summary));

        IReadOnlyList<AboutReleaseNoteSection>? bundled = AboutReleaseNotes.ReadBundled(Config.CurrentInstalledVersion());
        Assert.Equal("1.2.2", Config.CurrentInstalledVersion());
        Assert.NotNull(bundled);
        Assert.Equal(["Highlights", "Improved", "Fixed", "Known limits", "Platforms"], bundled.Select(item => item.Heading));
        var entries = bundled.SelectMany(item => item.Entries).ToArray();
        Assert.All(bundled[0].Entries, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Title)));
        Assert.Contains(entries, entry => entry.IsListItem && entry.Title == null && entry.Summary.Count > 0);
        var spans = entries.SelectMany(entry => entry.Summary.Concat(entry.Details.SelectMany(detail => detail))).ToArray();
        string bundledText = SpanText(spans);
        Assert.DoesNotContain("**", bundledText, StringComparison.Ordinal);
        Assert.DoesNotContain("`", bundledText, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  ", bundledText, StringComparison.Ordinal);
        Assert.Contains(spans, span => span.Style == AboutReleaseNoteStyle.Bold);
        Assert.Contains(spans, span => span.Style == AboutReleaseNoteStyle.Code);
        Assert.Contains(spans, span => span.Text == "1.2.2 release notes" && span.Link?.AbsoluteUri ==
            "https://github.com/grassmann-it/MeowChan/blob/v1.2.2/docs/releases/v1.2.2.md");
    }

    [Fact]
    public void SingleParagraphHighlightKeepsFormattedDetailsBehindItsSummary()
    {
        using StringReader markdown = new("""
            ## 1.2.0
            ### Highlights
            - **Downloads**
              Read replies inline in **Posts**. **Media** opens a grid. Use `Esc` to close it.
            """);
        var entry = Assert.Single(Assert.Single(AboutReleaseNotes.ReadSection(markdown, "1.2.0")!).Entries);
        Assert.Equal("Read replies inline in Posts.", SpanText(entry.Summary));
        var details = Assert.Single(entry.Details);
        Assert.Equal("Media opens a grid. Use Esc to close it.", SpanText(details));
        Assert.Contains(new AboutReleaseNoteSpan("Media", AboutReleaseNoteStyle.Bold), details);
        Assert.Contains(new AboutReleaseNoteSpan("Esc", AboutReleaseNoteStyle.Code), details);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0.0.0-missing")]
    public void AboutShowsInstalledNotesOrTheLocalizedFallback(string? versionOverride) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        AboutWindow window = new(null, informationalVersion: versionOverride);
        try
        {
            Texts.SetLanguage("en");
            window.Show();
            Assembly assembly = typeof(AboutWindow).Assembly;
            string version = versionOverride ?? assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+', 2)[0];
            IReadOnlyList<AboutReleaseNoteSection>? expected = AboutReleaseNotes.ReadBundled(version);
            if (versionOverride == null) Assert.NotNull(expected);
            else Assert.Null(expected);
            Assert.Contains(version + " · ", window.FindControl<SelectableTextBlock>("VersionText")!.Text ?? string.Empty);

            TabItem tab = window.FindControl<TabItem>("WhatsNewTab")!;
            StackPanel sections = window.FindControl<StackPanel>("WhatsNewSections")!;
            SelectableTextBlock fallback = window.FindControl<SelectableTextBlock>("WhatsNewUnavailable")!;
            WrapPanel navigation = window.FindControl<WrapPanel>("WhatsNewNavigation")!;
            TextBlock languageNote = window.FindControl<TextBlock>("WhatsNewLanguageNote")!;
            Assert.Equal("What's new", tab.Header);
            Assert.Empty(sections.Children);
            window.FindControl<TabControl>("AboutTabs")!.SelectedItem = tab;
            await BooruTestSupport.WaitAsync(() => TopLevel.GetTopLevel(sections) == window && sections.Bounds.Width > 0
                && (navigation.IsEffectivelyVisible || fallback.IsEffectivelyVisible), "the loaded What's new tab");
            Assert.False(languageNote.IsVisible);

            if (expected != null)
            {
                Assert.False(fallback.IsVisible);
                AssertNavigation(["Highlights", "New", "Improved", "Fixed", "Platforms"], expected);
                Assert.Equal(expected.Count, sections.Children.Count);
                for (int i = 0; i < expected.Count; i++)
                {
                    Border card = Assert.IsType<Border>(sections.Children[i]);
                    Assert.Contains("dialog-section-card", card.Classes);
                    Assert.Equal(new Thickness(12), card.Padding);
                    Panel rows = Rows(card);
                    Assert.Equal(expected[i].Entries.Count, rows.Children.Count);
                    foreach (var (item, control) in expected[i].Entries.Zip(rows.Children))
                    {
                        Border row = Assert.IsType<Border>(control);
                        Grid header = item.Details.Count == 0 ? Assert.IsType<Grid>(row.Child) : Assert.IsType<Grid>(Toggle(row).Content);
                        StackPanel text = Assert.IsType<StackPanel>(header.Children[^1]);
                        if (item.Title is { } title)
                            Assert.Equal(title, Assert.IsType<TextBlock>(text.Children[0]).Text);
                        Assert.Equal((item.Title != null ? 1 : 0) + (item.Summary.Count > 0 ? 1 : 0), text.Children.Count);
                        if (item.Summary.Count > 0)
                        {
                            string prefix = item.IsListItem && item.Title == null ? "• " : string.Empty;
                            Assert.Equal(prefix + SpanText(item.Summary), RenderedNotesText(Assert.IsAssignableFrom<TextBlock>(text.Children[^1])));
                        }
                        if (item.Details.Count == 0) continue;

                        DisclosureButton toggle = Toggle(row);
                        Border details = Details(row);
                        Assert.False(toggle.IsChecked);
                        Assert.False(details.IsVisible);
                        Assert.Equal(item.Title ?? SpanText(item.Summary), ControlAutomationPeer.CreatePeerForElement(toggle).GetName());
                        toggle.IsChecked = true;
                        StackPanel paragraphs = Assert.IsType<StackPanel>(details.Child);
                        Assert.Equal(item.Details.Select(SpanText), paragraphs.Children.Cast<TextBlock>().Select(RenderedNotesText));
                        toggle.IsChecked = false;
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
            {
                AssertNavigation(["Das Wichtigste", "Neu", "Verbessert", "Behoben", "Plattformen"], expected);
                Assert.True(languageNote.IsVisible);
                Assert.Equal(Texts.T("about.whatsNewEnglishOnly"), languageNote.Text);
                Texts.SetLanguage("en");
                await BooruTestSupport.WaitAsync(() => !languageNote.IsVisible, "the English-only hint to disappear in English");
            }
            else
            {
                Assert.Equal("Für diese Version sind keine lokalen Versionshinweise verfügbar.", fallback.Text);
                Assert.True(fallback.IsEffectivelyVisible);
                Assert.False(languageNote.IsEffectivelyVisible);
                Assert.False(navigation.IsEffectivelyVisible);
                Assert.Empty(navigation.Children);
            }

            void AssertNavigation(string[] labels, IReadOnlyList<AboutReleaseNoteSection> notes)
            {
                Assert.True(navigation.IsEffectivelyVisible);
                Assert.Equal(labels, navigation.Children.Cast<ToggleButton>().Select(button => Assert.IsType<TextBlock>(button.Content).Text));
                Assert.Equal(labels.Zip(notes, (label, section) => $"{label} · {section.Entries.Count}"),
                    sections.Children.Select(card => Heading(card).Text));
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void DisclosureUsesTheWholeHeaderAndIndependentDetailLinksWithTextFallback() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string revision = "0123456789abcdef0123456789abcdef01234567";
        const string markdown = """
            ## 1.2.0
            ### Future section

            Intro before a fenced example.
            ~~~
            ## This heading belongs to the example
            ~~~

            ### Added

            - **Configurable checks**
              Choose when to check.

              Read the [setup guide](docs/guide.md#setup) and **options** such as `auto`.

            - **Simple entry**
              This needs no disclosure.

            ### Highlights

            - **Fast action**
              Start the action from the toolbar.

            ### Improved

            > An unusual note stays visible.
            """;
        List<string> opened = [];
        AboutWindow window = new(null, openBrowser: url => { opened.Add(url); return Task.CompletedTask; }, readReleaseNotes: () =>
        {
            Assert.False(Dispatcher.UIThread.CheckAccess());
            using StringReader reader = new(markdown);
            return AboutReleaseNotes.ReadSection(reader, "1.2.0", revision);
        });
        string previousLanguage = Texts.Language;
        try
        {
            Texts.SetLanguage("en");
            window.SelectWhatsNewTab();
            window.Show();
            window.Activate();
            BooruReviewTestPlatform.Resize(window, window.MinWidth);
            WrapPanel navigation = window.FindControl<WrapPanel>("WhatsNewNavigation")!;
            StackPanel sections = window.FindControl<StackPanel>("WhatsNewSections")!;
            await BooruTestSupport.WaitAsync(() => navigation.IsEffectivelyVisible && sections.Children[^1].Bounds.Height > 0,
                "the release notes fixture");
            Assert.Equal(["Highlights · 1", "Future section", "New · 2", "Improved"], sections.Children.Select(card => Heading(card).Text));
            Assert.Contains("## This heading belongs to the example", RenderedNotesText(Assert.IsType<SelectableTextBlock>(
                Assert.Single(Rows(sections.Children[1]).Children))));
            Assert.Equal("> An unusual note stays visible.", RenderedNotesText(Assert.IsType<SelectableTextBlock>(
                Assert.Single(Rows(sections.Children[3]).Children))));

            Panel added = Rows(sections.Children[2]);
            Border expandable = Assert.IsType<Border>(added.Children[0]);
            Border simple = Assert.IsType<Border>(added.Children[1]);
            DisclosureButton toggle = Toggle(expandable);
            Border details = Details(expandable);
            Grid header = Assert.IsType<Grid>(toggle.Content);
            Grid simpleHeader = Assert.IsType<Grid>(simple.Child);
            IconGlyph arrow = Assert.IsType<IconGlyph>(header.Children[0]);
            Assert.Equal(16, arrow.Width);
            Assert.Equal(WorkspaceIcons.ChevronRight, arrow.Role);
            Assert.Equal(simpleHeader.Children[0].Bounds.X, header.Children[1].Bounds.X, precision: 1);
            Assert.True(navigation.Children[^1].Focus());
            for (int attempt = 0; attempt < 3 && !toggle.IsFocused; attempt++) Press(Key.Tab, PhysicalKey.Tab);
            Assert.True(toggle.IsFocused);
            var peer = ControlAutomationPeer.CreatePeerForElement(toggle);
            Assert.Equal("Configurable checks", peer.GetName());
            IExpandCollapseProvider state = Assert.IsAssignableFrom<IExpandCollapseProvider>(peer);
            Assert.Equal(ExpandCollapseState.Collapsed, state.ExpandCollapseState);

            double rowTop = expandable.Bounds.Y;
            double simpleTop = simple.Bounds.Y;
            Press(Key.Space, PhysicalKey.Space);
            await BooruTestSupport.WaitAsync(() => details.IsEffectivelyVisible && details.Bounds.Height > 0, "opening with Space");
            Assert.Equal(ExpandCollapseState.Expanded, state.ExpandCollapseState);
            Assert.Equal(WorkspaceIcons.ChevronDown, arrow.Role);
            Assert.Equal(rowTop, expandable.Bounds.Y);
            Assert.True(simple.Bounds.Y > simpleTop);
            Assert.Equal(new Thickness(2, 0, 0, 0), details.BorderThickness);
            TextBlock paragraph = Assert.IsType<SelectableTextBlock>(Assert.Single(Assert.IsType<StackPanel>(details.Child).Children));
            Assert.Equal("Read the setup guide and options such as auto.", RenderedNotesText(paragraph));
            Assert.Contains(paragraph.Inlines!.OfType<Run>(), run => run.FontWeight == FontWeight.SemiBold);
            Assert.True(Application.Current!.TryGetResource(ReaderFonts.MonoFamilyResource, Application.Current.ActualThemeVariant, out object? resource));
            FontFamily mono = Assert.IsType<FontFamily>(resource);
            Assert.Contains(paragraph.Inlines!.OfType<Run>(), run => run.FontFamily.Name == mono.Name);
            HyperlinkButton link = Assert.IsType<HyperlinkButton>(Assert.Single(paragraph.Inlines!.OfType<InlineUIContainer>()).Child);
            Point click = link.TranslatePoint(new Point(link.Bounds.Width / 2, link.Bounds.Height / 2), window)!.Value;
            window.MouseDown(click, MouseButton.Left);
            window.MouseUp(click, MouseButton.Left);
            await BooruTestSupport.WaitAsync(() => opened.Count == 1, "opening the detail link");
            Assert.Equal($"https://github.com/grassmann-it/MeowChan/blob/{revision}/docs/guide.md#setup", opened[0]);
            Assert.True(details.IsEffectivelyVisible);
            Assert.True(toggle.Focus());
            Press(Key.Enter, PhysicalKey.Enter);
            await BooruTestSupport.WaitAsync(() => !details.IsEffectivelyVisible && simple.Bounds.Y == simpleTop, "closing with Enter");
            Assert.Equal(ExpandCollapseState.Collapsed, state.ExpandCollapseState);
            Assert.Equal(rowTop, expandable.Bounds.Y);

            // The empty space to the right of the title belongs to the same switch.
            Point headerClick = toggle.TranslatePoint(new Point(toggle.Bounds.Width - 4, toggle.Bounds.Height / 2), window)!.Value;
            window.MouseDown(headerClick, MouseButton.Left);
            window.MouseUp(headerClick, MouseButton.Left);
            Assert.True(toggle.IsChecked);

            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void StickyNavigationTracksScrollAndWrapsAcrossTheTwelveLanguages() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        AboutWindow window = new(null);
        try
        {
            window.SelectWhatsNewTab();
            window.Show();
            TabControl tabs = window.FindControl<TabControl>("AboutTabs")!;
            TabItem whatsNew = window.FindControl<TabItem>("WhatsNewTab")!;
            ScrollViewer scroll = window.FindControl<ScrollViewer>("WhatsNewScroll")!;
            StackPanel sections = window.FindControl<StackPanel>("WhatsNewSections")!;
            WrapPanel navigation = window.FindControl<WrapPanel>("WhatsNewNavigation")!;
            await BooruTestSupport.WaitAsync(() => navigation.IsEffectivelyVisible && sections.Children[^1].Bounds.Height > 0,
                "the direct What's new tab");
            Assert.Same(whatsNew, tabs.SelectedItem);
            Assert.Equal(0, scroll.Offset.Y);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            ToggleButton[] buttons = navigation.Children.Cast<ToggleButton>().ToArray();
            Assert.Same(buttons[0], Assert.Single(buttons, button => button.IsChecked == true));

            Point navPosition = navigation.TranslatePoint(default, window)!.Value;
            double Offset(int i) => Heading(sections.Children[i]).TranslatePoint(default, Assert.IsAssignableFrom<Control>(scroll.Content))!.Value.Y;
            scroll.Offset = new Vector(0, Offset(1) + 60);
            await BooruTestSupport.WaitAsync(() => buttons[1].IsChecked == true, "tracking the active section during scrolling");
            Assert.Same(buttons[1], Assert.Single(buttons, button => button.IsChecked == true));
            Assert.Equal(navPosition, navigation.TranslatePoint(default, window)!.Value);
            foreach (int i in new[] { 2, buttons.Length - 1 })
            {
                buttons[i].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => Math.Abs(scroll.Offset.Y - Offset(i)) < 1 && buttons[i].IsChecked == true,
                    "jumping exactly to a section heading");
            }
            tabs.SelectedIndex = 0;
            tabs.SelectedItem = whatsNew;
            await BooruTestSupport.WaitAsync(() => scroll.Offset.Y == 0 && buttons[0].IsChecked == true, "reopening at the top");

            Panel highlights = Rows(sections.Children[0]);
            BooruReviewTestPlatform.Resize(window, 1100);
            Assert.True(highlights.Children[1].Bounds.X > highlights.Children[0].Bounds.X);
            Assert.Equal(highlights.Children[0].Bounds.Y, highlights.Children[1].Bounds.Y);
            Border wideEntry = Assert.IsType<Border>(Rows(sections.Children[1]).Children[0]);
            Grid wideHeader = Assert.IsType<Grid>(wideEntry.Child);
            TextBlock wideText = Assert.IsType<SelectableTextBlock>(Assert.Single(Assert.IsType<StackPanel>(wideHeader.Children[^1]).Children));
            Assert.InRange(wideText.Bounds.Width, 1, 520);
            BooruReviewTestPlatform.Resize(window, window.MinWidth);
            Assert.Equal(highlights.Children[0].Bounds.X, highlights.Children[1].Bounds.X);
            Assert.True(highlights.Children[1].Bounds.Y > highlights.Children[0].Bounds.Y);

            string[] keys = ["highlights", "added", "improved", "fixed", "platforms"];
            Assert.Equal(12, Texts.Languages.Count);
            foreach (var language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                BooruComponentDispatcher.DrainJobs();
                window.UpdateLayout();
                Assert.Equal(Texts.T("about.tab.whatsNew"), whatsNew.Header);
                for (int i = 0; i < keys.Length; i++)
                {
                    TextBlock label = Assert.IsType<TextBlock>(buttons[i].Content);
                    string key = "about.whatsNew." + keys[i];
                    Assert.NotNull(Texts.Own(key));
                    Assert.Equal(Texts.T(key), label.Text);
                    Assert.True(double.IsNaN(buttons[i].Width));
                    Assert.True(buttons[i].Bounds.Right <= navigation.Bounds.Width + 1);
                    Assert.InRange(label.TextLayout.Width, 1, label.Bounds.Width + 1);
                    Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                }
            }
        }
        finally
        {
            window.Close();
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
