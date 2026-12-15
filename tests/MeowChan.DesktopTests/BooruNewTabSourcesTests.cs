using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.DesktopTests.DesignLint;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

/// <summary>N1: Booru empty/new tab source tile grid, keyboard navigation, search memory, disabled sources, narrow widths and theming.</summary>
[Collection("Avalonia global state")]
public sealed class BooruNewTabSourcesTests
{
    [Fact]
    public void SourceMonogramDerivesLocalInitialsWithoutNetwork()
    {
        Assert.Equal("DB", BooruNewTabPresentation.SourceMonogram("danbooru", "Danbooru"));
        Assert.Equal("AI", BooruNewTabPresentation.SourceMonogram("aibooru", "AIBooru"));
        Assert.Equal("e6", BooruNewTabPresentation.SourceMonogram("e621", "e621"));
        Assert.Equal("e9", BooruNewTabPresentation.SourceMonogram("e926", "e926"));
        Assert.Equal("KO", BooruNewTabPresentation.SourceMonogram("konachan", "Konachan (konachan.com)"));
        Assert.Equal("YR", BooruNewTabPresentation.SourceMonogram("yandere", "yande.re"));
        Assert.Equal("SB", BooruNewTabPresentation.SourceMonogram("safebooruorg", "Safebooru"));
        Assert.Equal("GB", BooruNewTabPresentation.SourceMonogram("gelbooru", "Gelbooru"));
        Assert.Equal("DP", BooruNewTabPresentation.SourceMonogram("derpibooru", "Derpibooru"));
        Assert.Equal("SZ", BooruNewTabPresentation.SourceMonogram("szurubooru", "Szurubooru"));
        Assert.Equal("MB", BooruNewTabPresentation.SourceMonogram("custom", "My Booru"));
    }

    [Fact]
    public void EnabledSourceGridSelectsSourceFocusesInputAndMakesNoNetworkRequests() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        BooruUiHarness danbooru = new();
        (BooruWorkbenchServices e621Services, FakeBooruSearchPort e621Search) = MakeService(
            danbooru, "e621", "e621", "e621.net", accountAccess: BooruAccountAccess.Optional);
        (BooruWorkbenchServices konachanServices, FakeBooruSearchPort konachanSearch) = MakeService(
            danbooru, "konachan", "Konachan", "konachan.com", maturity: SourceMaturity.Experimental);
        (BooruWorkbenchServices derpiServices, FakeBooruSearchPort derpiSearch) = MakeService(
            danbooru, "derpibooru", "Derpibooru", "derpibooru.org", maturity: SourceMaturity.Experimental);

        using BooruPage page = new(danbooru.Services, [danbooru.Services, e621Services, konachanServices, derpiServices]);
        page.View.ResolveSourceMaturity = (_, source) => source?.SourceId is "konachan" or "derpibooru"
            ? SourceWordingMaturity.Beta : SourceWordingMaturity.Stable;

        Window window = new() { Width = 1280, Height = 860, Content = page };
        window.Show();
        try
        {
            Settle(window);
            Assert.Equal(["danbooru", "e621", "konachan", "derpibooru"], page.View.NewTabEnabledSourceIdsForTests);
            Assert.Equal(0, danbooru.ProviderRequests);
            Assert.Equal(0, danbooru.Previews.Requests);
            Assert.Equal(0, e621Search.Requests);
            Assert.Equal(0, konachanSearch.Requests);
            Assert.Equal(0, derpiSearch.Requests);

            Button danbooruTile = ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "danbooru");
            Button e621Tile = ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "e621");
            Button konachanTile = ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "konachan");
            Button derpiTile = ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "derpibooru");

            Assert.Contains("selected", danbooruTile.Classes);
            Assert.DoesNotContain("selected", e621Tile.Classes);
            Assert.Contains(Texts.T("booru.empty.newTab.accountOptional"), AllText(e621Tile));
            Assert.Contains(Texts.T("sources.maturity.beta"), AllText(konachanTile));
            Assert.Contains(Texts.T("booru.empty.newTab.searchTags"), AllText(danbooruTile));

            // Keep an unsent draft when switching source via tile click, focus search input, zero network.
            SearchBox input = ByName<SearchBox>(page, BooruWorkbenchView.InputName);
            input.Text = "blue_sky";
            Settle(window);

            Click(e621Tile);
            Settle(window);
            Assert.Equal("e621", page.Model.Search.View.ProviderId);
            Assert.Equal("blue_sky", page.Model.Search.View.Input);
            Assert.Contains("selected", e621Tile.Classes);
            Assert.DoesNotContain("selected", danbooruTile.Classes);
            Assert.True(input.IsKeyboardFocusWithin);
            Assert.Equal(Texts.T("booru.empty.newTab.title", "e621"), ByName<WorkspaceEmptyState>(page, "BooruNewTabState").Title);

            // Clicking Derpibooru updates example syntax to Philomena's comma-separated tags.
            Click(derpiTile);
            Settle(window);
            Assert.Equal("derpibooru", page.Model.Search.View.ProviderId);
            Assert.Equal(Texts.T("booru.empty.newTab.example", "safe, pony"),
                ByName<WorkspaceEmptyState>(page, "BooruNewTabState").Sentence!.Text);
            Assert.True(input.IsKeyboardFocusWithin);

            Assert.Equal(0, danbooru.ProviderRequests);
            Assert.Equal(0, e621Search.Requests);
            Assert.Equal(0, konachanSearch.Requests);
            Assert.Equal(0, derpiSearch.Requests);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TypingWithoutClickingSearchesWithLastUsedSource() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        BooruUiHarness danbooru = new();
        (BooruWorkbenchServices e621Services, FakeBooruSearchPort e621Search) = MakeService(
            danbooru, "e621", "e621", "e621.net");
        e621Search.OnSearch = (query, pageNumber, _) => Task.FromResult(
            BooruCallResult<BooruResultPage>.Ok(new BooruResultPage(query, pageNumber, [], true)));

        using BooruPage page = new(danbooru.Services, [danbooru.Services, e621Services]);
        Window window = new() { Width = 1280, Height = 860, Content = page };
        window.Show();
        try
        {
            Settle(window);
            Click(ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "e621"));
            Settle(window);

            // Opening a new tab inherits the last-used source (e621) and focuses the search box.
            page.View.OpenNewSearchTab();
            Settle(window);
            Assert.Equal("e621", page.Model.Search.View.ProviderId);
            Assert.Contains("selected", ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "e621").Classes);

            SearchBox input = ByName<SearchBox>(page, BooruWorkbenchView.InputName);
            input.Text = "fox";
            await page.View.SubmitSearchAsync();
            Settle(window);

            Assert.Equal(("fox", 1), Assert.Single(e621Search.Searches));
            Assert.Empty(danbooru.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void PinnedSourcesAppearFirstAlongsideRecentAndPinnedSearches() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruSearchMemoryStore store = new(lease);

        BooruUiHarness danbooru = new();
        (BooruWorkbenchServices e621Services, _) = MakeService(danbooru, "e621", "e621", "e621.net");

        BooruSearchMemoryScope danbooruScope = new("danbooru", BooruPostKey.DefaultInstance);
        BooruSearchMemoryScope e621Scope = new("e621", BooruPostKey.DefaultInstance);
        await store.RememberAsync(danbooruScope, "cat blue_eyes");
        await store.PinAsync(e621Scope, "wolf");
        await store.RememberAsync(e621Scope, "forest");

        using BooruPage page = new(danbooru.Services, [danbooru.Services, e621Services]);
        bool isPrivate = false;
        page.Model.Search.SearchMemoryIsPrivate = () => isPrivate;
        page.View.AttachSearchMemory(store);

        Window window = new() { Width = 1280, Height = 860, Content = page };
        window.Show();
        try
        {
            await BooruTestSupport.WaitAsync(
                () => page.View.NewTabEnabledSourceIdsForTests.SequenceEqual(["e621", "danbooru"])
                    && page.View.NewTabChipsForTests.SequenceEqual(["cat blue_eyes"]),
                "pinned source ordering and danbooru history chip");

            Control memorySection = ByName<Control>(page, BooruWorkbenchView.NewTabMemorySectionName);
            Assert.True(memorySection.IsVisible);

            // Switching to e621 refreshes the new-tab search memory chips to e621's pinned + recent entries.
            Click(ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "e621"));
            await BooruTestSupport.WaitAsync(
                () => page.View.NewTabChipsForTests.SequenceEqual(["wolf", "forest"]),
                "e621 pinned and recent chips");

            // In private mode, only pinned tags remain visible.
            isPrivate = true;
            page.View.RefreshTabTitles();
            await BooruTestSupport.WaitAsync(
                () => page.View.NewTabChipsForTests.SequenceEqual(["wolf"]),
                "private mode keeps only pinned chips");

            Assert.Equal(0, danbooru.ProviderRequests);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DisabledSourcesShowAsSeparateGroupAndEnableInline() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        BooruUiHarness danbooru = new();
        SourceDescription konachan = MakeBooruSource("konachan", "Konachan", "konachan.com", maturity: SourceMaturity.Experimental);
        SourceDescription gelbooru = MakeBooruSource("gelbooru", "Gelbooru", "gelbooru.com",
            maturity: SourceMaturity.Experimental, accountAccess: BooruAccountAccess.Required);
        BooruDisabledSourceInfo disabledKonachan = new(konachan, "meowchan.official.moebooru");
        BooruDisabledSourceInfo disabledGelbooru = new(gelbooru, "meowchan.official.gelbooru02", RequiresAccount: true);

        using BooruPage page = new(danbooru.Services, [danbooru.Services], installedSources: [disabledKonachan, disabledGelbooru]);
        List<(string SourceId, BooruInputMode Mode, string Input, bool AutoSubmit)> enableCalls = new();
        page.View.EnableDisabledSource = (info, mode, input, autoSubmit) =>
        {
            enableCalls.Add((info.Source.SourceId, mode, input, autoSubmit));
            return Task.FromResult(new SourceToggleResult(true));
        };
        page.View.ResolveSourceMaturity = (_, _) => SourceWordingMaturity.Beta;

        Window window = new() { Width = 1280, Height = 860, Content = page };
        window.Show();
        try
        {
            Settle(window);
            Control disabledSection = ByName<Control>(page, BooruWorkbenchView.NewTabDisabledSectionName);
            Assert.True(disabledSection.IsEffectivelyVisible);
            Assert.Equal(["konachan", "gelbooru"], page.View.NewTabDisabledSourceIdsForTests);

            Border gelbooruCard = ByName<Border>(page, BooruWorkbenchView.NewTabDisabledSourcePrefix + "gelbooru");
            Assert.Contains(Texts.T("booru.empty.newTab.accountRequired"), AllText(gelbooruCard));
            Assert.Contains(Texts.T("sources.maturity.beta"), AllText(gelbooruCard));

            Button enableKonachan = ByName<Button>(page, BooruWorkbenchView.NewTabEnableSourcePrefix + "konachan");
            Assert.True(enableKonachan.IsEnabled);
            Assert.Equal(Texts.T("booru.disabledSource.enable"), enableKonachan.Content);

            Click(enableKonachan);
            await BooruTestSupport.WaitAsync(() => enableCalls.Count == 1, "inline enable from new tab disabled group");
            Assert.Equal(("konachan", BooruInputMode.Tags, string.Empty, false), enableCalls[0]);
            Assert.Equal(0, danbooru.ProviderRequests);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ArrowKeysAndEnterNavigateSourceGridInLtrAndRtl() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        BooruUiHarness danbooru = new();
        (BooruWorkbenchServices e621, _) = MakeService(danbooru, "e621", "e621", "e621.net");
        (BooruWorkbenchServices konachan, _) = MakeService(danbooru, "konachan", "Konachan", "konachan.com");
        (BooruWorkbenchServices derpi, _) = MakeService(danbooru, "derpibooru", "Derpibooru", "derpibooru.org");

        using BooruPage page = new(danbooru.Services, [danbooru.Services, e621, konachan, derpi]);
        // 560 DIP fits 2 columns -> 2x2 grid for testing row-edge wrap and vertical row steps.
        Window window = new() { Width = 560, Height = 860, Content = page };
        window.Show();
        try
        {
            Settle(window);
            BooruSourceTileGrid grid = ByName<BooruSourceTileGrid>(page, BooruWorkbenchView.NewTabSourcesGridName);
            Assert.Equal(2, grid.MeasuredColumns);

            Button t0 = ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "danbooru");
            Button t1 = ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "e621");
            Button t2 = ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "konachan");
            Button t3 = ByName<Button>(page, BooruWorkbenchView.NewTabSourcePrefix + "derpibooru");

            Assert.True(t0.Focus(NavigationMethod.Tab));
            // Left at index 0 does not wrap.
            ContextGestures.KeyStroke(t0, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Same(t0, window.FocusManager!.GetFocusedElement());

            // Right moves across tiles and across the row edge (t0 -> t1 -> t2).
            ContextGestures.KeyStroke(t0, Key.Right, PhysicalKey.ArrowRight);
            Assert.Same(t1, window.FocusManager.GetFocusedElement());
            ContextGestures.KeyStroke(t1, Key.Right, PhysicalKey.ArrowRight);
            Assert.Same(t2, window.FocusManager.GetFocusedElement());

            // Up moves to same column in previous row (t2 -> t0); Down moves back (t0 -> t2).
            ContextGestures.KeyStroke(t2, Key.Up, PhysicalKey.ArrowUp);
            Assert.Same(t0, window.FocusManager.GetFocusedElement());
            ContextGestures.KeyStroke(t0, Key.Down, PhysicalKey.ArrowDown);
            Assert.Same(t2, window.FocusManager.GetFocusedElement());

            // End jumps to last tile; Right at end does not wrap; Home returns to first tile.
            ContextGestures.KeyStroke(t2, Key.End, PhysicalKey.End);
            Assert.Same(t3, window.FocusManager.GetFocusedElement());
            ContextGestures.KeyStroke(t3, Key.Right, PhysicalKey.ArrowRight);
            Assert.Same(t3, window.FocusManager.GetFocusedElement());
            ContextGestures.KeyStroke(t3, Key.Home, PhysicalKey.Home);
            Assert.Same(t0, window.FocusManager.GetFocusedElement());

            // RTL: Left moves forward (t0 -> t1), Right moves backward (t1 -> t0).
            grid.FlowDirection = FlowDirection.RightToLeft;
            ContextGestures.KeyStroke(t0, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Same(t1, window.FocusManager.GetFocusedElement());
            ContextGestures.KeyStroke(t1, Key.Right, PhysicalKey.ArrowRight);
            Assert.Same(t0, window.FocusManager.GetFocusedElement());
            grid.FlowDirection = FlowDirection.LeftToRight;

            // Enter on a focused tile selects that source and focuses the search input.
            Assert.True(t2.Focus(NavigationMethod.Directional));
            ContextGestures.KeyStroke(t2, Key.Enter, PhysicalKey.Enter);
            Settle(window);
            Assert.Equal("konachan", page.Model.Search.View.ProviderId);
            Assert.True(ByName<SearchBox>(page, BooruWorkbenchView.InputName).IsKeyboardFocusWithin);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void NewTabGridFitsNarrowWindowsSupportsLightDarkAndAllLanguages() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        BooruUiHarness danbooru = new();
        (BooruWorkbenchServices e621, _) = MakeService(danbooru, "e621", "e621", "e621.net", accountAccess: BooruAccountAccess.Optional);
        SourceDescription gelbooru = MakeBooruSource("gelbooru", "Gelbooru", "gelbooru.com", accountAccess: BooruAccountAccess.Required);
        BooruDisabledSourceInfo disabledGelbooru = new(gelbooru, "meowchan.official.gelbooru02", RequiresAccount: true);

        using BooruPage page = new(danbooru.Services, [danbooru.Services, e621], installedSources: [disabledGelbooru]);
        Window window = new() { Width = 380, Height = 520, Content = page };
        window.Show();
        try
        {
            foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = variant;
                foreach (string language in new[] { "en", "de", "ru", "ko" })
                {
                    Texts.SetLanguage(language);
                    Settle(window);

                    BooruSourceTileGrid grid = ByName<BooruSourceTileGrid>(page, BooruWorkbenchView.NewTabSourcesGridName);
                    Assert.Equal(1, grid.MeasuredColumns);
                    Assert.True(grid.Bounds.Width <= window.ClientSize.Width + 1,
                        $"{variant}/{language}: grid width {grid.Bounds.Width} exceeded window width {window.ClientSize.Width}.");

                    WorkspaceEmptyState state = ByName<WorkspaceEmptyState>(page, "BooruNewTabState");
                    Assert.True(state.IsEffectivelyVisible);
                    string pageText = AllText(state);
                    Assert.Contains(Texts.T("booru.empty.newTab.sources"), pageText);
                    Assert.Contains(Texts.T("booru.empty.newTab.searchTags"), pageText);
                    Assert.Contains(Texts.T("booru.empty.newTab.accountOptional"), pageText);
                    Assert.Contains(Texts.T("booru.empty.newTab.disabledSources"), pageText);
                    Assert.Contains(Texts.T("booru.empty.newTab.accountRequired"), pageText);
                    Assert.Contains(Texts.T("booru.disabledSource.enable"), pageText);
                }
            }

            // State scroll hides once search results take over so it never blocks result scrolling.
            danbooru.Serve(pages: 1, perPage: 2);
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
            Settle(window);
            Assert.False(ByName<ScrollViewer>(page, "BooruStateScroll").IsVisible);
        }
        finally
        {
            Texts.SetLanguage("en");
            window.Close();
        }
    });

    [Fact]
    public void NewTabSourceFilesHaveZeroDesignLintViolations()
    {
        string[] forbidden =
        [
            DesignRules.ColorHex,
            DesignRules.ColorCode,
            DesignRules.RadiusLiteral,
            DesignRules.SpacingOffGrid,
            DesignRules.ControlHeightLiteral,
            DesignRules.FontSizeLiteral,
            DesignRules.FontSizeOffScale,
            DesignRules.GlyphIcon,
        ];
        string[] files =
        [
            "Desktop/Views/Booru/BooruWorkbenchView.NewTab.cs",
            "Desktop/Views/Booru/BooruWorkbenchView.SearchMemory.cs",
        ];

        foreach (string relative in files)
        {
            string content = File.ReadAllText(RepoPath(relative));
            DesignViolation[] violations = DesignLintScanner.ScanFile(relative, content)
                .Where(violation => forbidden.Contains(violation.Rule, StringComparer.Ordinal))
                .ToArray();
            Assert.True(violations.Length == 0,
                $"{relative} has design-lint violations:\n"
                + string.Join("\n", violations.Select(v => $"  {v.Rule} L{v.Line}: {v.Snippet}")));
        }
    }

    private static (BooruWorkbenchServices Services, FakeBooruSearchPort Search) MakeService(
        BooruUiHarness template, string id, string name, string host,
        SourceMaturity maturity = SourceMaturity.Unspecified,
        BooruAccountAccess accountAccess = BooruAccountAccess.None)
    {
        FakeBooruSearchPort search = new() { ProviderId = id, ProviderName = name };
        SourceDescription description = MakeBooruSource(id, name, host, maturity, accountAccess);
        BooruWorkbenchServices services = new(search, template.Queue, template.Watchers, template.Previews, template.Clock, template.Links.Actions)
        {
            Source = description,
            PluginId = "test." + id
        };
        return (services, search);
    }

    private static SourceDescription MakeBooruSource(string id, string name, string host,
        SourceMaturity maturity = SourceMaturity.Unspecified,
        BooruAccountAccess accountAccess = BooruAccountAccess.None) => new(
        id, name, new Uri("https://" + host + "/"),
        SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia,
        [], [new(host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
        new SettingsSchema("1", []), PostOrderKind.DecimalPostId)
    {
        Maturity = maturity,
        Account = accountAccess == BooruAccountAccess.None
            ? null
            : new BooruAccountDescriptor(accountAccess, BooruAccountScheme.Query, [], BooruAccountOperations.Search | BooruAccountOperations.ReadPost)
    };

    private static T ByName<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static string AllText(Control root) =>
        string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? string.Empty));

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static string RepoPath(string relative, [CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", relative));
}
