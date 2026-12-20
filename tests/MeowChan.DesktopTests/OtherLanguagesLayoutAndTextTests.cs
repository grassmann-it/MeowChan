using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Shortcuts;
using MeowChan.DesktopSmoke;
using MeowChan.Favorites;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// P11 (B20): layout fit, dialog gallery cells across all ten bundled packs, localized thread-URL export title,
// archive search placeholders, media variant words, and the shared control text-fit guard across all twelve languages.
[Collection("Avalonia global state")]
public sealed class OtherLanguagesLayoutAndTextTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public OtherLanguagesLayoutAndTextTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    private static string[] AllTwelveLanguages()
    {
        string[] languages = ["en", "de", .. Texts.BundledPackCodes()];
        Assert.Equal(12, languages.Length);
        return languages;
    }

    private static void SwitchLanguage(string language)
    {
        Texts.SetLanguage(language);
        Assert.Equal(language, Texts.Language);
    }

    private static string FormatFindings(string context, IReadOnlyList<ControlTextFitFinding> findings) =>
        context + ":\n" + string.Join("\n", findings.Select(finding =>
            $"  [{finding.HostKind}] {finding.HostName} \"{finding.Text}\" -> {finding.Reason}"));

    private static TagManagerSession CreateTagSession(PrivateTagStore store) => new(
        () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
        (id, name, revision, token) => Task.FromResult(store.Rename(id, name, revision, token)),
        (id, revision, token) => Task.FromResult(store.Delete(id, revision, token)),
        merge: new TagMergeCommands(
            (target, merged, revision, token) => Task.FromResult(store.Merge(target, merged, revision, token)),
            (undo, token) => Task.FromResult(store.UndoMerge(undo, token)),
            (tag, name, revision, token) => Task.FromResult(store.AddAlias(tag, name, revision, token)),
            (name, revision, token) => Task.FromResult(store.RemoveAlias(name, revision, token))),
        deleteMany: (ids, revision, token) => Task.FromResult(store.DeleteMany(ids, revision, token)));

    [Fact]
    public void DialogGalleryCells_ExpandsAllTenBundledPacksAndExplicitLists()
    {
        IReadOnlyList<string> packs = Texts.BundledPackCodes();
        Assert.Equal(10, packs.Count);

        Assert.Equal(DialogGalleryCells.DefaultCells, DialogGalleryCells.Parse(null));
        Assert.Equal(DialogGalleryCells.DefaultCells, DialogGalleryCells.Parse("   "));

        (string Language, string Theme)[] darkPacks = DialogGalleryCells.Parse("packs");
        Assert.Equal(packs.Select(code => (code, "Dark")), darkPacks);

        (string Language, string Theme)[] lightPacks = DialogGalleryCells.Parse("packs:Light");
        Assert.Equal(packs.Select(code => (code, "Light")), lightPacks);

        (string Language, string Theme)[] allTwelve = DialogGalleryCells.Parse("all:Dark");
        Assert.Equal(AllTwelveLanguages().Select(code => (code, "Dark")), allTwelve);

        string explicitTenPacks = DialogGalleryCells.AllTenPacksSpec("Dark");
        Assert.Equal(darkPacks, DialogGalleryCells.Parse(explicitTenPacks));

        Assert.Equal([("ru", "Dark"), ("ja", "Light")], DialogGalleryCells.Parse("ru:Dark, RU:dark, ja:Light"));
    }

    [Fact]
    public void ControlTextFitCheck_DetectsTruncatedButtonsTabsAndComboBoxesAndPassesWhenWide() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();

        Button narrowButton = new()
        {
            Name = "TestNarrowButton",
            Width = 52,
            Content = new TextBlock { Text = "Very long localized button caption", TextTrimming = TextTrimming.CharacterEllipsis }
        };
        Button intentionalEllipsis = new()
        {
            Name = "TestIntentionalEllipsis",
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = "Discard interrupted import…"
        };
        TabItem narrowTab = new()
        {
            Name = "TestNarrowTab",
            Width = 44,
            Header = new TextBlock { Text = "Appearance and layout", TextTrimming = TextTrimming.CharacterEllipsis }
        };
        TabControl tabControl = new() { Items = { narrowTab } };
        ToggleButton narrowSegment = new()
        {
            Name = "TestNarrowSegment",
            Classes = { "segment" },
            Width = 44,
            Content = new TextBlock { Text = "Playback options", TextTrimming = TextTrimming.CharacterEllipsis }
        };
        ComboBox narrowCombo = new()
        {
            Name = "TestNarrowCombo",
            Width = 64,
            ItemsSource = new[] { "Never collapse long choices" },
            SelectedIndex = 0
        };
        SearchBox narrowSearch = new()
        {
            Name = "TestNarrowSearch",
            Width = 96,
            PlaceholderText = "Search across every archived post and title…"
        };

        StackPanel panel = new()
        {
            Spacing = 8,
            Margin = new Thickness(16),
            Children = { narrowButton, intentionalEllipsis, tabControl, narrowSegment, narrowCombo, narrowSearch }
        };
        Window window = new() { Content = panel, Width = 520, Height = 420 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);

            IReadOnlyList<ControlTextFitFinding> withoutSearch = ControlTextFitCheck.Inspect(window);
            Assert.Contains(withoutSearch, f => f.HostKind == "Button" && f.HostName == "TestNarrowButton");
            Assert.Contains(withoutSearch, f => f.HostKind == "Tab" && f.HostName == "TestNarrowTab");
            Assert.Contains(withoutSearch, f => f.HostKind == "Tab" && f.HostName == "TestNarrowSegment");
            Assert.Contains(withoutSearch, f => f.HostKind == "ComboBox" && f.HostName == "TestNarrowCombo");
            Assert.DoesNotContain(withoutSearch, f => f.HostName == "TestIntentionalEllipsis");
            Assert.DoesNotContain(withoutSearch, f => f.HostKind == "SearchPlaceholder");

            IReadOnlyList<ControlTextFitFinding> withSearch = ControlTextFitCheck.Inspect(window, includeSearchPlaceholders: true);
            Assert.Contains(withSearch, f => f.HostKind == "SearchPlaceholder" && f.HostName == "TestNarrowSearch");

            narrowButton.Width = double.NaN;
            narrowTab.Width = double.NaN;
            narrowSegment.Width = double.NaN;
            narrowCombo.Width = 320;
            narrowSearch.Width = 440;
            ContextGestures.Settle(window);

            IReadOnlyList<ControlTextFitFinding> afterFix = ControlTextFitCheck.Inspect(window, includeSearchPlaceholders: true);
            Assert.True(afterFix.Count == 0, FormatFindings("Widened controls still reported truncation", afterFix));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    public void QuickSettingsPopover_TabsAndChoiceEditorsFitWithoutTruncationInAllTwelveLanguages(int textPercent) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Config config = new()
        {
            UiTextPercent = textPercent,
            ReaderMediaSidebar = true,
            ReaderTextlessLargeImages = true,
            ReaderFocusedMediaEnlarge = true,
            ReaderHoverEnlarge = true
        };
        QuickSettingsHost host = new()
        {
            CurrentConfig = () => config,
            SaveAsync = change => { change(config); return Task.CompletedTask; },
            Debounce = TimeSpan.Zero
        };
        using QuickSettingsSurface surface = new(QuickSettingsSurfaces.Get(QuickSettingsSurfaces.Reader), host, "TestQuickSettings");
        Window window = new() { Content = surface, Width = 420, Height = 960 };
        if (textPercent != 100)
            DesignTokenRuntime.WriteResources(Assert.IsType<ResourceDictionary>(window.Resources),
                ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark, config.PersonalDesignTokens).Tokens!);
        try
        {
            window.Show();
            ContextGestures.Settle(window);

            foreach (string language in AllTwelveLanguages())
            {
                SwitchLanguage(language);
                ContextGestures.Settle(window);
                Assert.Equal(QuickSettingsSurface.PreferredWidth, surface.Width);

                foreach ((string tabId, ToggleButton _) in surface.TabButtons)
                {
                    Assert.True(surface.SelectTab(tabId));
                    ContextGestures.Settle(window);

                    IReadOnlyList<ControlTextFitFinding> findings = ControlTextFitCheck.Inspect(surface);
                    Assert.True(findings.Count == 0, FormatFindings($"QuickSettingsSurface ({language}, tab={tabId})", findings));

                    foreach ((QuickSettingField field, Control editor) in surface.Editors)
                    {
                        if (editor is not ComboBox combo || !combo.IsEffectivelyVisible) continue;
                        if (combo.Parent is Grid rowGrid && rowGrid.ColumnDefinitions.Count == 2)
                        {
                            double maxAllowed = rowGrid.Bounds.Width * 0.60 + 2;
                            Assert.True(combo.Bounds.Width <= maxAllowed,
                                $"Side-by-side ComboBox {field.Id} ({language}) width {combo.Bounds.Width:0.#} exceeded 60 % of {rowGrid.Bounds.Width:0.#}.");
                        }

                        QuickSettingsSurface.ChoiceItem[] items = ((IEnumerable<QuickSettingsSurface.ChoiceItem>)combo.ItemsSource!).ToArray();
                        object? initial = combo.SelectedItem;
                        foreach (QuickSettingsSurface.ChoiceItem item in items)
                        {
                            combo.SelectedItem = item;
                            ContextGestures.Settle(window);
                            TextBlock selected = Assert.Single(combo.GetVisualDescendants().OfType<TextBlock>(),
                                text => text.IsEffectivelyVisible && text.Text == item.Label);
                            Assert.True(selected.Bounds.Width > 0 && selected.Bounds.Height > 0);
                            Assert.Equal(TextWrapping.Wrap, selected.TextWrapping);
                            if (textPercent > 100) Assert.True(selected.FontSize > 13, $"Unscaled choice {field.Id}: {selected.FontSize}");
                            IReadOnlyList<ControlTextFitFinding> choiceFindings = ControlTextFitCheck.Inspect(combo);
                            Assert.True(choiceFindings.Count == 0,
                                FormatFindings($"QuickSettingsSurface {field.Id} option '{item.Label}' ({language})", choiceFindings));
                        }
                        combo.SelectedItem = initial;
                        ContextGestures.Settle(window);
                    }
                }
            }

            // Escape closes an open choice drop-down first, and only the next Escape requests closing the popover.
            Assert.True(surface.SelectTab("display"));
            ContextGestures.Settle(window);
            int closeRequests = 0;
            surface.CloseRequested += () => closeRequests++;
            ComboBox activeCombo = surface.Editors.Select(pair => pair.Editor).OfType<ComboBox>().First(box => box.IsEffectivelyVisible);
            Assert.True(activeCombo.Focus());
            activeCombo.IsDropDownOpen = true;
            ContextGestures.Settle(window);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            ContextGestures.Settle(window);
            Assert.Equal(0, closeRequests);
            Assert.False(activeCombo.IsDropDownOpen);

            ContextGestures.KeyStroke(activeCombo, Key.Escape, PhysicalKey.Escape);
            Assert.Equal(1, closeRequests);
            await surface.FlushAsync();
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TagManagerDialog_SearchAndSortFitWithoutTruncationInAllTwelveLanguages() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        store.Define("cat");
        store.Define("dog");

        TagManagerDialog dialog = new(CreateTagSession(store)) { Width = 760, Height = 640 };
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(dialog);

            Grid filterRow = Assert.IsType<Grid>(dialog.SearchInput.Parent);
            Assert.Equal(["1*", "Auto"], filterRow.ColumnDefinitions.Select(column => column.Width.ToString()).ToArray());
            Assert.Equal(0, Grid.GetColumn(dialog.SearchInput));
            Assert.Equal(1, Grid.GetColumn(dialog.SortChoice));

            foreach (string language in AllTwelveLanguages())
            {
                SwitchLanguage(language);
                foreach ((double width, double height) in new[] { (760d, 640d), (dialog.MinWidth, dialog.MinHeight) })
                {
                    dialog.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
                    ContextGestures.Settle(dialog);
                    IReadOnlyList<ControlTextFitFinding> findings = ControlTextFitCheck.Inspect(dialog, includeSearchPlaceholders: true);
                    Assert.True(findings.Count == 0,
                        FormatFindings($"TagManagerDialog ({language}, {width:0}x{height:0})", findings));
                }
            }

            // Escape clears search text first while keeping the dialog open; a second Escape closes the dialog.
            dialog.SearchInput.Text = "cat";
            ContextGestures.Settle(dialog);
            ContextGestures.KeyStroke(dialog.SearchInput, Key.Escape, PhysicalKey.Escape);
            Assert.True(string.IsNullOrEmpty(dialog.SearchInput.Text));
            Assert.True(dialog.IsVisible);

            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(dialog.IsVisible);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });

    [Fact]
    public void ShortcutBindingsEditor_SearchAndAreaFitWithoutTruncationInAllTwelveLanguages() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using ShortcutBindingsEditor editor = new();
        editor.ApplyContext(ShortcutHelpContext.Settings);

        Window window = new() { Content = editor, Width = 760, Height = 640 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);

            Grid findRow = Assert.IsType<Grid>(editor.SearchInput.Parent);
            Assert.Equal(["1*", "Auto"], findRow.ColumnDefinitions.Select(column => column.Width.ToString()).ToArray());

            foreach (string language in AllTwelveLanguages())
            {
                SwitchLanguage(language);
                ContextGestures.Settle(window);
                IReadOnlyList<ControlTextFitFinding> findings = ControlTextFitCheck.Inspect(window, includeSearchPlaceholders: true);
                Assert.True(findings.Count == 0, FormatFindings($"ShortcutBindingsEditor ({language})", findings));
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ReaderGroupsDialog_StatusBadgesFitWithoutTruncationInAllTwelveLanguages() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderGroupsDialog.MemberRow[] rows =
        [
            new(new ReaderGroupCandidate(new("4chan", "g", "1"), "Local thread", HasLocalPosts: true, Watched: false)),
            new(new ReaderGroupCandidate(new("4chan", "g", "2"), "Watched thread", HasLocalPosts: false, Watched: true)),
            new(new ReaderGroupCandidate(new("4chan", "g", "3"), "Unavailable thread", HasLocalPosts: false, Watched: false))
        ];

        StackPanel host = new() { Spacing = 8, Margin = new Thickness(12), Width = 360 };
        List<Border> pills = [];
        foreach (ReaderGroupsDialog.MemberRow row in rows)
        {
            Border pill = ReaderGroupsDialog.MemberStatus(row);
            Assert.Equal(180, pill.MaxWidth);
            pills.Add(pill);

            Grid memberRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
            memberRow.Children.Add(ReaderGroupsDialog.ThreadLabel(row));
            memberRow.Children.Add(pill);
            Grid.SetColumn(pill, 1);
            TextBlock trailing = new() { Text = "•••", VerticalAlignment = VerticalAlignment.Center };
            memberRow.Children.Add(trailing);
            Grid.SetColumn(trailing, 2);
            host.Children.Add(memberRow);
        }

        Window window = new() { Content = host, Width = 420, Height = 260 };
        try
        {
            window.Show();
            foreach (string language in AllTwelveLanguages())
            {
                SwitchLanguage(language);
                foreach (ReaderGroupsDialog.MemberRow row in rows) row.Refresh();
                ContextGestures.Settle(window);

                for (int i = 0; i < pills.Count; i++)
                {
                    TextBlock label = Assert.IsType<TextBlock>(pills[i].Child);
                    Assert.Equal(rows[i].Status, label.Text);
                    Assert.Equal(rows[i].Status, ToolTip.GetTip(pills[i]));
                    Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                    Assert.True(label.TextLayout.WidthIncludingTrailingWhitespace <= label.Bounds.Width + 1,
                        $"ReaderGroups status badge ({language}) '{label.Text}' needed {label.TextLayout.WidthIncludingTrailingWhitespace:0.#} DIP in {label.Bounds.Width:0.#} DIP.");
                }
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void UrlTextExportDialog_TitleAndButtonsFitAtMinimumWidthInAllTwelveLanguages() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ResourceId id = new("4chan", "g", "123");
        ArchiveThreadSummary summary = new(id, "https://boards.4chan.org/g/thread/123", "Fixture thread",
            "", ThreadSourceState.Archived, false, DateTimeOffset.UnixEpoch, null, 1, 1);
        ArchiveUrlTextExportPlan plan = ArchiveUrlTextExportPlan.TryCreate(id, summary, out _)
            ?? throw new InvalidOperationException("URL text fixture plan was rejected.");

        await using UrlTextExportDialog dialog = new(plan, () => Task.FromResult<string?>(null),
            (_, _, _) => Task.FromResult(new UrlTextExportFileWriteResult(UrlTextExportFileWriteStatus.Saved, UrlTextExportFileWriteError.None)),
            CancellationToken.None);
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            BooruReviewTestPlatform.Resize(dialog, dialog.MinWidth);

            foreach (string language in AllTwelveLanguages())
            {
                SwitchLanguage(language);
                ContextGestures.Settle(dialog);

                if (language == "en") Assert.Equal("Export thread URL", dialog.Title);
                else if (language == "de") Assert.Equal("Thread-URL exportieren", dialog.Title);
                else Assert.NotEqual("Export thread URL", dialog.Title);

                TextBlock caption = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "WindowCaptionTitle");
                Assert.Equal(dialog.Title, caption.Text);
                Assert.DoesNotContain(caption.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.True(caption.TextLayout.WidthIncludingTrailingWhitespace <= caption.Bounds.Width + 1,
                    $"UrlTextExportDialog title ({language}) '{caption.Text}' needed {caption.TextLayout.WidthIncludingTrailingWhitespace:0.#} DIP in {caption.Bounds.Width:0.#} DIP at width {dialog.ClientSize.Width:0.#}.");

                IReadOnlyList<ControlTextFitFinding> findings = ControlTextFitCheck.Inspect(dialog);
                Assert.True(findings.Count == 0, FormatFindings($"UrlTextExportDialog ({language})", findings));
            }

            Button closeButton = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => button.Name == "UrlTextExportClose");
            Assert.True(closeButton.Focus(NavigationMethod.Tab));
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(dialog.IsVisible);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });

    [Fact]
    public void ArchiveSearchPlaceholder_FitsAtDefaultSplitWidthInAllTwelveLanguages() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        Window window = new() { Content = page, Width = 1380, Height = 850 };
        try
        {
            window.Show();
            page.IsReadable = true;
            page.ArchiveLayoutPreference = "List";
            page.ArchiveSplitPreference = Config.ArchiveSplitWidthDefault;
            page.ArchiveThreadListHiddenPreference = false;
            ContextGestures.Settle(window);

            SearchBox search = Assert.IsType<SearchBox>(page.FindControl<Control>("ArchiveSearchText"));
            Grid searchRow = Assert.IsType<Grid>(page.FindControl<Control>("ArchiveSearchRow"));
            Grid listPane = Assert.IsType<Grid>(page.FindControl<Control>("ArchiveListPane"));
            Assert.InRange(listPane.Bounds.Width, Config.ArchiveSplitWidthDefault - 1, Config.ArchiveSplitWidthDefault + 1);
            Assert.Equal(["1*", "Auto"], searchRow.ColumnDefinitions.Select(column => column.Width.ToString()).ToArray());

            foreach (string language in AllTwelveLanguages())
            {
                SwitchLanguage(language);
                ContextGestures.Settle(window);
                if (language == "en")
                    Assert.Equal("Search archive…", search.PlaceholderText);

                IReadOnlyList<ControlTextFitFinding> findings = ControlTextFitCheck.Inspect(searchRow, includeSearchPlaceholders: true);
                Assert.True(findings.Count == 0, FormatFindings($"ArchiveSearchRow ({language})", findings));
            }
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    [Fact]
    public void MediaVariantWords_LocalizedInFavoritesAndFilenameSearchAcrossAllTwelveLanguages()
    {
        ResourceId thread = new("4chan", "g", "42");
        string sha = new('a', 64);

        foreach (string language in AllTwelveLanguages())
        {
            SwitchLanguage(language);
            string expectedOriginal = Texts.T("booru.mediaRole.Original");
            string expectedPreview = Texts.T("booru.mediaRole.Preview");

            Assert.Equal(expectedOriginal, MediaVariantText.Label("original"));
            Assert.Equal(expectedOriginal, MediaVariantText.Label("ORIGINAL"));
            Assert.Equal(expectedPreview, MediaVariantText.Label("preview"));
            Assert.Equal(expectedPreview, MediaVariantText.Label("Preview"));
            Assert.Equal("thumbnail", MediaVariantText.Label("thumbnail"));

            string favOriginal = ArchivePage.FavoriteIdentity(new FavoriteAssetKey(thread, "media-1", "original", sha));
            string favPreview = ArchivePage.FavoriteIdentity(new FavoriteAssetKey(thread, "media-1", "preview", sha));
            Assert.Contains(" · " + expectedOriginal + " · ", favOriginal, StringComparison.Ordinal);
            Assert.Contains(" · " + expectedPreview + " · ", favPreview, StringComparison.Ordinal);
            if (language != "en")
            {
                if (!string.Equals(expectedOriginal, "original", StringComparison.OrdinalIgnoreCase))
                    Assert.DoesNotContain(" · original · ", favOriginal, StringComparison.Ordinal);
                if (!string.Equals(expectedPreview, "preview", StringComparison.OrdinalIgnoreCase))
                    Assert.DoesNotContain(" · preview · ", favPreview, StringComparison.Ordinal);
            }

            ArchiveFilenameHit hitOriginal = new(thread, "100", 0, "rev-1", "original", "sample.png", false, false, 7);
            ArchiveFilenameHit hitPreview = hitOriginal with { Variant = "preview" };
            ArchiveFilenameHit hitCustom = hitOriginal with { Variant = "custom-variant" };

            string rowOriginal = FilenameSearchDialog.DescribeHit(hitOriginal, (key, args) => FilenameSearchCatalog.T(key, args));
            string rowPreview = FilenameSearchDialog.DescribeHit(hitPreview, (key, args) => FilenameSearchCatalog.T(key, args));
            string rowCustom = FilenameSearchDialog.DescribeHit(hitCustom, (key, args) => FilenameSearchCatalog.T(key, args));
            Assert.Contains(expectedOriginal, rowOriginal, StringComparison.Ordinal);
            Assert.Contains(expectedPreview, rowPreview, StringComparison.Ordinal);
            Assert.Contains("custom-variant", rowCustom, StringComparison.Ordinal);
        }

        // Pure standalone resolver (without Texts): falls back to the raw variant token instead of emitting a key.
        ArchiveFilenameHit fallbackHit = new(thread, "100", 0, "rev-1", "original", "sample.png", false, false, 7);
        string standalone = FilenameSearchDialog.DescribeHit(fallbackHit, (key, args) => FilenameSearchCatalog.Resolve(key, "en", args));
        Assert.Contains("original", standalone, StringComparison.Ordinal);
        Assert.DoesNotContain("booru.mediaRole.Original", standalone, StringComparison.Ordinal);
    }
}
