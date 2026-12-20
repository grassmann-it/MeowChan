using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.PluginHost.Contracts;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SourcesPluginsMergeTests
{
    [Theory]
    [InlineData(false, 6)]
    [InlineData(true, 3)]
    public void LiveSourceRefreshKeepsMatchingCardsAndRefreshesTheAccountAndWatchDetails(bool booruOnly, int count) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        var page = new SourcesPage();
        var window = new Window { Content = page, Width = 1400, Height = 820 };
        window.Show();
        try
        {
            SourceDescription description = Source("one", "One") with
            {
                Capabilities = SourceCapabilities.PostSearch,
                Account = new(BooruAccountAccess.Optional, BooruAccountScheme.Basic, [], BooruAccountOperations.Search)
            };
            var provider = new ProviderDescriptor("one", "One", new Uri("https://example.test"),
                booruOnly ? ProviderCapabilities.None : ProviderCapabilities.ThreadWatch, [], null, false);
            var view = new DesktopSessionView([], [], [], DesktopSessionState.Ready, null);
            SetCatalog(description);
            int? watchers = null;
            page.GetBooruWatcherCount = id => id == "one" ? watchers : null;
            page.Refresh([provider], view, true);
            var overview = page.FindControl<DataGrid>("SourceOverviewTable")!;
            Assert.True(overview.Columns[4].IsVisible);
            Assert.Equal("—", Assert.Single(overview.ItemsSource!.OfType<SourceOverviewRow>()).Watchers);
            watchers = 2;
            page.RefreshWatcherCounts();
            Assert.Equal("2", Assert.Single(overview.ItemsSource!.OfType<SourceOverviewRow>()).Watchers);
            page.SelectSource("one");
            Dispatcher.UIThread.RunJobs();
            var cards = page.FindControl<UniformGrid>("CapabilityCards")!;
            Assert.Equal(Avalonia.Layout.HorizontalAlignment.Left, cards.HorizontalAlignment);
            var heading = page.FindControl<TextBlock>("SourceWatchesHeading")!;
            string prefix = booruOnly ? "" : Texts.T("sources.watches") + " · ";
            Assert.Equal(prefix + Texts.Count("downloads.watcher.tabCount", 2), heading.Text);
            Assert.False(page.FindControl<TextBlock>("SourceWatchSummary")!.IsVisible);
            watchers = 3;
            page.RefreshWatcherCounts();
            Assert.Equal(prefix + Texts.Count("downloads.watcher.tabCount", 3), heading.Text);
            Control[] initial = cards.Children.ToArray();
            Assert.Equal(count, initial.Length);
            var account = page.FindControl<TextBlock>("SourceAccountHint")!;
            Assert.Contains(Texts.T("booru.accounts.optional", "One"), account.Text);

            SetCatalog(description with { Account = description.Account! with { Access = BooruAccountAccess.Required } });
            var thread = new DesktopThreadEntry(42, new ThreadSnapshot(new ResourceId("one", "g", "123"),
                "https://example.test/g/thread/123", "Fixture", "/media", ThreadActivity.Error, ThreadSourceState.Active,
                null, 0, 0, new Dictionary<string, FailureInfo>(), null, new DownloadCounts(2, 0)), "One", "g");
            page.Refresh([provider], view with { Threads = [thread] }, true);
            Assert.Equal(initial, cards.Children.ToArray());
            Assert.Contains(Texts.T("booru.accounts.required", "One"), account.Text);
            Assert.Equal(42, Assert.Single(page.FindControl<ListBox>("SourceWatchesList")!.Items.OfType<SourceWatchRow>()).Target.WatchId);

            Texts.SetLanguage("de");
            page.Refresh([provider], view, true);
            Assert.Equal(count, cards.Children.Count);
            Assert.All(cards.Children, card => Assert.DoesNotContain(card, initial));
            Assert.Contains(Texts.T("sources.originals"), CardTexts(cards));

            cards.Children.Clear();
            page.Refresh([provider], view, true);
            Assert.Equal(count, cards.Children.Count);

            using TempDirectory packs = new();
            string pack = Path.Combine(packs.Path, "fr.json");
            ReloadPack("Originaux (A)");
            Texts.SetLanguage("fr");
            page.Refresh([provider], view, true);
            Control[] beforePackReplacement = cards.Children.ToArray();
            Assert.Contains("Originaux (A)", CardTexts(cards));
            ReloadPack("Originaux (B)");
            Assert.Equal("fr", Texts.Language);
            page.Refresh([provider], view, true);
            Assert.All(cards.Children, card => Assert.DoesNotContain(card, beforePackReplacement));
            Assert.Contains("Originaux (B)", CardTexts(cards));

            page.Refresh([provider with { Capabilities = null }], view, true);
            Assert.Equal(6, cards.Children.Count);
            Assert.Contains(Texts.T("sources.unspecified"), CardTexts(cards));

            void ReloadPack(string originals)
            {
                var strings = new Dictionary<string, string> { ["sources.originals"] = originals };
                File.WriteAllText(pack, JsonSerializer.Serialize(new { schemaVersion = 1, code = "fr", nativeName = "Français", strings }));
                Texts.Initialize(packs.Path);
            }
        }
        finally
        {
            page.EndLifetime();
            window.Close();
            Texts.Initialize();
            Texts.SetLanguage("en");
        }

        void SetCatalog(SourceDescription description)
        {
            var catalog = new PluginCatalogSnapshot(new(0, [], []), [Plugin("owner", "candidate", description)], []);
            typeof(PluginsPage).GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(page.PluginManagement, catalog);
        }

        static IEnumerable<string?> CardTexts(UniformGrid cards) =>
            cards.Children.OfType<Border>().SelectMany(card => Assert.IsType<StackPanel>(card.Child).Children.OfType<TextBlock>())
                .Select(text => text.Text);
    });

    [Fact]
    public void DescribedInactiveSourcesFollowRegisteredOnesAndHaveNoConsentOrCaptureAuthority()
    {
        SourceRow registered = Registered("z-active", "Z active");
        PluginCatalogEntry plugin = Plugin("owner", "candidate", Source("a-inactive", "A inactive"));
        SourceListRow[] rows = SourceListRows.Merge([registered], [plugin]).ToArray();
        Assert.Equal(["z-active", "a-inactive"], rows.Select(row => row.Id));
        Assert.True(rows[0].IsActive);
        Assert.False(rows[1].IsActive);
        Assert.Same(plugin, rows[1].Plugin);
        Assert.Null(rows[1].MediaIntegrityPolicy);
        Assert.False(rows[1].Descriptor.CaptureAvailable);
        Assert.Empty(rows[1].Watches);
        Assert.Contains(rows[1].Badges, badge => badge.Kind == SourceBadgeKind.Status && badge.Deviates);
        Assert.Equal(ProviderCapabilities.ThreadWatch | ProviderCapabilities.OriginalMedia, rows[1].Descriptor.Capabilities);
    }

    [Fact]
    public void DanbooruReflectsTheLiveCompositionWithoutRequiringASiteSwitch()
    {
        PluginCatalogEntry plugin = Plugin("owner", "candidate",
            Source("danbooru", "Danbooru") with { Capabilities = SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia });
        var release = new PluginReleaseSnapshot("candidate", new PluginArtifact("build", "revision", "/fixture/source.dll",
            "sha256", "sdk", "compiler", []), plugin.Description!, new PluginConfiguration("settings", new("1", []),
                new Dictionary<string, SettingsSnapshot>()));
        var activation = new PluginActivationSnapshot("owner", true, 1, "candidate", release, null, null, null, [], null);
        plugin = plugin with { Activation = activation };

        SourceListRow row = Assert.Single(SourceListRows.Merge([], [plugin], (owner, source) =>
        {
            Assert.Equal("owner", owner);
            Assert.Equal("danbooru", source);
            return true;
        }));
        Assert.True(row.IsActive);
        Assert.True(row.IsBooruOnly);
        Assert.Equal(Texts.T("sources.booruWatchHint"), row.Summary);
        Assert.False(Assert.Single(SourceListRows.Merge([], [plugin], (_, _) => false)).IsActive);
        Assert.False(Assert.Single(SourceListRows.Merge([], [plugin with { Activation = activation with { Enabled = false } }],
            (_, _) => true)).IsActive);
    }

    [Fact]
    public void AccountFilterFactsFollowTheDeclaredAccessForEachSite()
    {
        var optional = Source("optional", "Optional") with { Capabilities = SourceCapabilities.PostSearch, Account = new(BooruAccountAccess.Optional, BooruAccountScheme.Basic, [], BooruAccountOperations.Search) };
        var required = Source("required", "Required") with { Capabilities = SourceCapabilities.PostSearch, Account = new(BooruAccountAccess.Required, BooruAccountScheme.Basic, [], BooruAccountOperations.Search) };
        var rows = SourceListRows.Merge([], [Plugin("owner", "a", optional, required)]);
        Assert.Equal(BooruAccountAccess.Optional, rows.Single(row => row.Id == "optional").AccountAccess);
        Assert.Equal(BooruAccountAccess.Required, rows.Single(row => row.Id == "required").AccountAccess);
        Assert.All(rows, row => Assert.True(row.SupportsPostSearch));
    }

    [Fact]
    public void APluginWithSeveralSourcesGetsOneRowPerSourceButNeverOnePerFile()
    {
        PluginCatalogEntry first = Plugin("owner", "candidate-a", Source("one", "One"), Source("two", "Two"));
        PluginCatalogEntry second = first with { Key = "candidate-b", CandidateId = "candidate-b" };
        var rows = SourceListRows.Merge([], [second, first]);
        Assert.Equal(["one", "two"], rows.Select(row => row.Id));
        Assert.All(rows, row => Assert.Equal("candidate-a", row.Plugin!.Key));
    }

    [Fact]
    public void ASelectedBuildSuppliesTheMetadataAndActionTargetInsteadOfTheFirstFile()
    {
        PluginCatalogEntry old = Plugin("owner", "a", Source("old", "Old"));
        PluginCatalogEntry selected = Plugin("owner", "b", Source("new", "New"));
        var activation = new PluginActivationSnapshot("owner", false, 1, "b", null, null, null, null, [], null);
        old = old with { Activation = activation };
        selected = selected with { Activation = activation };
        SourceListRow row = Assert.Single(SourceListRows.Merge([], [old, selected]));
        Assert.Equal("new", row.Id);
        Assert.Same(selected, row.Plugin);
        Assert.False(row.IsActive); // enabled/selected next start is not a provider registered in this session
    }

    [Fact]
    public void RunningActiveBuildOverridesRetainedSelectedCandidateAnchorInSourceRows()
    {
        SourceDescription danbooru = Source("danbooru", "Danbooru") with { Capabilities = SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia };
        SourceDescription aibooru = Source("aibooru", "AIBooru") with { Capabilities = SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia };
        PluginCatalogEntry oldSelected = Plugin("meowchan.official.danbooru", "old-install", danbooru);
        PluginCatalogEntry activeNew = Plugin("meowchan.official.danbooru", "new-install", danbooru, aibooru);
        var activeRelease = new PluginReleaseSnapshot("new-install", new PluginArtifact("build-new", "rev-new", "/new/danbooru.dll",
            "sha-new", "sdk", "compiler", []), activeNew.Description!, new PluginConfiguration("cfg", new("1", []),
                new Dictionary<string, SettingsSnapshot>()));
        // Confirmed repair at a new path intentionally retains old-install as SelectedCandidateId.
        var activation = new PluginActivationSnapshot("meowchan.official.danbooru", true, 2, "old-install", activeRelease, null, null, null, [], null);
        oldSelected = oldSelected with { Activation = activation };
        activeNew = activeNew with { Activation = activation };

        SourceListRow[] rows = SourceListRows.Merge([], [oldSelected, activeNew], (_, sourceId) => sourceId == "danbooru").ToArray();
        Assert.Equal(["danbooru", "aibooru"], rows.Select(row => row.Id));
        Assert.All(rows, row => Assert.Same(activeNew, row.Plugin));
        Assert.True(rows[0].IsActive);
        Assert.False(rows[1].IsActive);

        // Registered chan source added by the repaired family (such as Dobrochan) receives the running plugin entry.
        PluginCatalogEntry oldVichan = Plugin("meowchan.source.vichan", "old-vichan", Source("lainchan", "Lainchan"));
        PluginCatalogEntry activeVichan = Plugin("meowchan.source.vichan", "new-vichan", Source("lainchan", "Lainchan"), Source("dobrochan", "Dobrochan"));
        var vichanRelease = new PluginReleaseSnapshot("new-vichan", new PluginArtifact("build-v", "rev-v", "/new/vichan.dll",
            "sha-v", "sdk", "compiler", []), activeVichan.Description!, new PluginConfiguration("cfg", new("1", []),
                new Dictionary<string, SettingsSnapshot>()));
        var vichanActivation = new PluginActivationSnapshot("meowchan.source.vichan", true, 2, "old-vichan", vichanRelease, null, null, null, [], null);
        oldVichan = oldVichan with { Activation = vichanActivation };
        activeVichan = activeVichan with { Activation = vichanActivation };

        SourceListRow[] chanRows = SourceListRows.Merge([Registered("lainchan", "Lainchan"), Registered("dobrochan", "Dobrochan")],
            [oldVichan, activeVichan]).ToArray();
        SourceListRow dobrochan = Assert.Single(chanRows, row => row.Id == "dobrochan");
        Assert.Same(activeVichan, dobrochan.Plugin);
        Assert.NotNull(dobrochan.Description);
    }

    [Fact]
    public void RunningActiveDescriptionIsUsedEvenWhenSameCandidateEntryHasDifferentDiskDescription()
    {
        SourceDescription pinnedSource = Source("lainchan", "Lainchan");
        SourceDescription newerUnapprovedSource = Source("dobrochan", "Dobrochan");
        PluginCatalogEntry onDisk = Plugin("meowchan.source.vichan", "same-path", pinnedSource, newerUnapprovedSource);
        PluginDescription runningDescription = onDisk.Description! with { Sources = [pinnedSource], PluginVersion = "1.0.0" };
        var pinnedRelease = new PluginReleaseSnapshot("same-path", new PluginArtifact("build-1", "rev-1", "/vichan.dll",
            "sha-1", "sdk", "compiler", []), runningDescription, new PluginConfiguration("cfg", new("1", []),
                new Dictionary<string, SettingsSnapshot>()));
        var activation = new PluginActivationSnapshot("meowchan.source.vichan", true, 3, "same-path", pinnedRelease, null, pinnedRelease, pinnedRelease, [], null);
        onDisk = onDisk with { Activation = activation };

        SourceListRow row = Assert.Single(SourceListRows.Merge([], [onDisk]));
        Assert.Equal("lainchan", row.Id);
        Assert.Equal("1.0.0", row.Descriptor.AdapterVersion);
        Assert.Same(onDisk, row.Plugin);
    }

    [Fact]
    public void RegisteredObservationsAreRetainedAndAnUnrelatedDescriptionCannotReplaceThem()
    {
        SourceRow registered = Registered("source", "Host name");
        var rows = SourceListRows.Merge([registered], [Plugin("one", "a", Source("source", "Self description"))]);
        SourceListRow row = Assert.Single(rows);
        Assert.Same(registered, row.Source);
        Assert.Equal("Host name", row.Name);
        Assert.Equal("Host observation", row.Summary);
    }

    [Fact]
    public void CollidingOwnersNeverAcquireAnArbitraryActionOrConsentTarget()
    {
        SourceRow registered = Registered("shared", "Registered");
        var rows = SourceListRows.Merge([registered], [Plugin("one", "a", Source("shared", "One")), Plugin("two", "b", Source("shared", "Two"))]);
        SourceListRow row = Assert.Single(rows);
        Assert.Null(row.Plugin);
        Assert.Null(row.MediaIntegrityPolicy);
        Assert.Same(registered, row.Source);
    }

    [Fact]
    public void AmbiguousInactiveDeclarationsRemainVisibleWithoutAnArbitraryOwner()
    {
        var entries = new[] { Plugin("one", "a", Source("shared", "One")), Plugin("two", "b", Source("shared", "Two")) };
        var row = Assert.Single(SourceListRows.Merge([], entries));
        var reversed = Assert.Single(SourceListRows.Merge([], entries.Reverse().ToArray()));
        Assert.Equal(row.Name, reversed.Name);
        Assert.Null(row.Plugin); Assert.Null(row.MediaIntegrityPolicy); Assert.False(row.IsActive);
        Assert.Contains(row.Badges, badge => badge.Kind == SourceBadgeKind.Status && badge.Deviates);
    }

    [Fact]
    public void ExperimentalInactiveSourcesSortAfterUnclassifiedOnes()
    {
        var experimental = Source("experimental", "A experimental") with { Maturity = SourceMaturity.Experimental };
        var rows = SourceListRows.Merge([], [Plugin("owner", "a", experimental, Source("ordinary", "Z ordinary"))]);
        Assert.Equal(["ordinary", "experimental"], rows.Select(row => row.Id));
    }

    [Fact]
    public void AnUnknownNewFileDoesNotInventASourceRow()
    {
        PluginCatalogEntry unknown = new("new", null, "new", "/fixture/new.cs", null, null, null, []);
        Assert.Empty(SourceListRows.Merge([], [unknown]));
        Assert.Equal(2, (int)SourcesPluginsFilter.AllPlugins);
    }

    [Fact]
    public void TheDropdownIncludesHybridPluginsAndKeepsUnknownFilesInAllPlugins()
    {
        PluginCatalogEntry source = Plugin("owner", "a", Source("one", "One"));
        PluginCatalogEntry unknown = new("new", null, "new", null, null, null, null, []);
        Assert.True(SourcesPluginsFilterPolicy.Includes(source, SourcesPluginsFilter.Sources));
        Assert.False(SourcesPluginsFilterPolicy.Includes(source, SourcesPluginsFilter.ImageFilters));
        Assert.True(SourcesPluginsFilterPolicy.Includes(source, SourcesPluginsFilter.AllPlugins));
        Assert.False(SourcesPluginsFilterPolicy.Includes(unknown, SourcesPluginsFilter.Sources));
        Assert.False(SourcesPluginsFilterPolicy.Includes(unknown, SourcesPluginsFilter.ImageFilters));
        Assert.True(SourcesPluginsFilterPolicy.Includes(unknown, SourcesPluginsFilter.AllPlugins));
        var hybrid = source with { Description = source.Description! with
        { Filters = [new("image", "Image filter", "Fixture", FilterDataAccess.CandidateMetadata, new("1", []), ["image/png"])] } };
        Assert.True(SourcesPluginsFilterPolicy.Includes(hybrid, SourcesPluginsFilter.Sources));
        Assert.True(SourcesPluginsFilterPolicy.Includes(hybrid, SourcesPluginsFilter.ImageFilters));
        Assert.True(SourcesPluginsFilterPolicy.Includes(hybrid, SourcesPluginsFilter.AllPlugins));
    }

    [Fact]
    public void TheShellHasOneMergedDestinationAndTheCompatibilityRouteHasNoFooterOrDefaultDigit()
    {
        Assert.DoesNotContain("navigation.plugins", MainPageOrder.CommandIds);
        Assert.Equal(MainWindow.WorkspacePage.Sources, MainWindow.PageFor("navigation.plugins"));
        Assert.Null(CommandCatalog.Get("navigation.plugins").Shortcut);
        Assert.DoesNotContain("footer", CommandCatalog.Get("navigation.plugins").Contexts);
        Assert.Null(MainPageOrder.Digit("navigation.plugins"));
        Assert.Equal("navigation.status", MainPageOrder.DefaultNumbering[7]);
        Assert.Null(CommandCatalog.Get("navigation.status").Shortcut); // the digit follows the footer (F1), the catalog holds none
        string shell = Read("Desktop/Shell/MainWindow.axaml");
        Assert.DoesNotContain("PluginsNavigationButton", shell);
        Assert.DoesNotContain("PluginsPageHost", shell);
        Assert.DoesNotContain("PluginsMenuItem", shell);
    }

    [Fact]
    public void TheMergedSurfaceHasOneHeaderDropdownARealSourceListAndNoSectionsNavigator()
    {
        string source = Read("Desktop/Views/Sources/SourcesPage.axaml");
        string plugins = Read("Desktop/Views/Plugins/PluginsPage.axaml");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var sourceXml = XDocument.Parse(source);
        var pluginXml = XDocument.Parse(plugins);
        Assert.Contains(sourceXml.Descendants(), element => element.Name.LocalName == "PluginSelectionList" && (string?)element.Attribute(x + "Name") == "SourceCards");
        Assert.Contains(sourceXml.Descendants(), element => element.Name.LocalName == "PluginsPage.SourceContent");
        Assert.Single(pluginXml.Descendants().Where(element => (string?)element.Attribute(x + "Name") == "PluginCategory"));
        Assert.DoesNotContain("PluginSections", plugins);
        Assert.DoesNotContain("PluginNoSelection", plugins);
        Assert.DoesNotContain("PluginListActions", plugins);
        Assert.DoesNotContain("PluginDirectoryExpander", plugins);
        Assert.Contains("SourcePluginBlock", source);
        Assert.Contains("SourcePluginSdk", source);
        Assert.Contains("PluginApproveSdkTransition", plugins);
        Assert.Contains("PluginDraftFooter", plugins);
    }

    [Fact]
    public void SafetyRowsBelongToSourcesWithoutChangingTheirPresence()
    {
        foreach (string id in new[] { "plugins.header.review-repairs", "plugins.header.inventory-problems", "plugins.header.error",
            "plugins.detail.sdk-transition", "plugins.detail.draft-footer", "sources.detail.media-integrity", "sources.detail.watches", "sources.detail.error" })
        {
            WorkViewEntry entry = WorkViewPolicy.Get(id);
            Assert.Equal(WorkViewPage.Sources, entry.Page);
            Assert.True(entry.Safety);
            Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Required, entry.For(view)));
        }
        WorkViewEntry pluginDetails = WorkViewPolicy.Get("sources.detail.plugin");
        Assert.Equal(WorkViewPage.Sources, pluginDetails.Page);
        Assert.Equal("plugins.details", pluginDetails.CommandId);
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Overflow, WorkViewPolicy.Resolve(pluginDetails.Id, view)));
    }

    [Fact]
    public void TheParentCatalogHookContainsUniqueBalancedEnglishGermanEntries()
    {
        Assert.Equal(SourcesPluginsCatalog.Entries.Length, SourcesPluginsCatalog.Entries.Select(entry => entry.Key).Distinct().Count());
        foreach (var entry in SourcesPluginsCatalog.Entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.English)); Assert.False(string.IsNullOrWhiteSpace(entry.German));
            Assert.Equal(entry.English.Count(c => c == '{'), entry.German.Count(c => c == '{'));
        }
        Assert.Contains(SourcesPluginsCatalog.Entries, entry => entry.Key == "nav.sources" && entry.English == "Plugins" && entry.German == "Plugins");
    }

    private static SourceDescription Source(string id, string name) => new(id, name, new Uri("https://fixture.invalid/"),
        SourceCapabilities.ThreadRead | SourceCapabilities.OriginalMedia, [], [], new("1", []));
    private static PluginCatalogEntry Plugin(string owner, string key, params SourceDescription[] sources) => new(key, owner, key, "/fixture/plugin.cs",
        new(owner, "Fixture plugin", "1.0", SdkContract.Version, "Description", sources, [], new("1", []), []), null, null, []);
    private static SourceRow Registered(string id, string name) => new(new(id, name, new Uri("https://registered.invalid/"),
        ProviderCapabilities.ThreadWatch, [], "1", true), "Host observation", []);
    private static string Read(string relative, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", relative)));
}
