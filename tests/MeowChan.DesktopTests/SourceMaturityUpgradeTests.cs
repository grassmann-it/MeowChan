using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Plugins;
using MeowChan.Downloader;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Ratings;
using MeowChan.Secrets;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

/// <summary>
/// Package 6 upgrade &amp; grandfathering verification for source maturity promotion and demotion.
/// Proves across real offline <see cref="DesktopSessionHost"/> restarts and synthetic bundled transitions
/// that existing user choices, effective switches, strict media-integrity locks, family/site overrides,
/// upgrade opt-in keys, unreadable switch files, pinned/local builds, Booru account/watcher boundaries,
/// and all local media/archive/favorite/rating/tag data remain intact without unexpected profile writes.
/// </summary>
[Collection("Delivered plugin hosts")]
public sealed class SourceMaturityUpgradeTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const string DanbooruPluginId = "meowchan.official.danbooru";
    private const string E621PluginId = "meowchan.official.e621";
    private const string GelbooruPluginId = "meowchan.official.gelbooru02";
    private const string MoebooruPluginId = "meowchan.official.moebooru";
    private const string PhilomenaPluginId = "meowchan.official.philomena";
    private const string EndchanPluginId = "meowchan.source.endchan";
    private const string KohlchanPluginId = "meowchan.source.kohlchan";
    private const string BbwChanPluginId = "meowchan.source.bbwchan";
    private const string CapybaraChanPluginId = "meowchan.source.capybarachan";
    private const string SevenChanPluginId = "meowchan.source.sevenchan";
    private const string DvachPluginId = "meowchan.source.2ch";

    private static readonly string[] ExistingProfileDefaultOnSources =
    [
        "4chan", "8kun", "lainchan", "danbooru", "e926"
    ];

    private static readonly string[] AllBundledSources =
    [
        // Stable (4 newly promoted Boorus + 3 already unlabeled Chans)
        "danbooru", "aibooru", "e621", "e926", "4chan", "8kun", "lainchan",
        // Beta (5 Boorus + 6 Chans)
        "konachan", "yandere", "safebooruorg", "gelbooru", "derpibooru",
        "sushichan", "uboachan", "dobrochan", "zzzchan", "bbwchan", "capybarachan",
        // Experimental (39 Chans)
        "2ch", "kohlchan", "leftypol", "wizchan", "endchan", "magrathea",
        "sevenchan", "eightchanmoe", "fchan", .. ChanSourceFamilies.NewProfileOnlySources
    ];

    private static readonly (string Owner, string SourceId, string Url)[] StrictSources =
    [
        (ChanSourceFamilies.Vichan, "sushichan", "https://sushigirl.cafe/demo/res/123.html"),
        (ChanSourceFamilies.Vichan, "uboachan", "https://uboachan.net/demo/res/123.html"),
        (ChanSourceFamilies.Vichan, "dobrochan", "https://rf.dobrochan.net/vichan/demo/res/123.html"),
        (ChanSourceFamilies.Jschan, "zzzchan", "https://zzzchan.xyz/demo/thread/123.html"),
        (ChanSourceFamilies.ExperimentalImageboards, "kissu", "https://original.kissu.moe/demo/res/123.html"),
        (ChanSourceFamilies.ExperimentalImageboards, "tvchan", "https://tvch.moe/demo/res/123.html"),
        (DvachPluginId, "2ch", "https://2ch.su/demo/res/123.html")
    ];

    private static readonly ResourceId SeededChanThreadId = new("4chan", "g", "901");
    private const string SeededChanThreadUrl = "https://boards.4chan.org/g/thread/901";

    private static readonly BooruPostKey DanbooruPost42 = BooruPostKey.FromLegacy("danbooru", "42");
    private static readonly BooruPostKey AIBooruPost42 = BooruPostKey.FromLegacy("aibooru", "42");
    private static readonly BooruPostKey KonachanPost42 = BooruPostKey.FromLegacy("konachan", "42");

    // -------------------------------------------------------------------------
    // 1. Existing profile without chan-sources.json: display promotion keeps
    //    exact effective switches, writes nothing across two restarts, keeps
    //    URL entry points accurate and all local data readable.
    // -------------------------------------------------------------------------
    [Fact]
    public async Task DisplayPromotionPreservesExistingProfileSwitchesZeroProfileWritesAndLocalDataAcrossTwoRestarts()
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;

        WriteExistingProfileSettings(profile, downloads);
        SeededLocalData local = await SeedLocalDataAsync(profile, downloads);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);

        string settingsPath = Path.Combine(profile, "settings.json");
        string switchPath = Path.Combine(profile, ChanSiteSwitches.FileName);
        string pluginStatePath = new PluginProfileStore(profile).StorePath;
        string catalogPath = Path.Combine(profile, BooruCatalogStore.FileName);
        string tabsPath = Path.Combine(profile, BooruTabDocument.FileName);
        string favoritesPath = Path.Combine(profile, "media-favorites.json");
        string ratingsPath = Path.Combine(profile, "media-ratings.json");
        string tagsPath = Path.Combine(profile, PrivateTagStore.FileName);

        byte[] settingsBefore = await File.ReadAllBytesAsync(settingsPath);
        byte[] catalogBefore = await File.ReadAllBytesAsync(catalogPath);
        byte[] tabsBefore = await File.ReadAllBytesAsync(tabsPath);
        byte[] favoritesBefore = await File.ReadAllBytesAsync(favoritesPath);
        byte[] ratingsBefore = await File.ReadAllBytesAsync(ratingsPath);
        byte[] tagsBefore = await File.ReadAllBytesAsync(tagsPath);

        // Start #1: settle initial plugin profile state for the existing profile.
        byte[] settledPluginState;
        long settledRevision;
        Dictionary<string, string> settledBindings;
        using (DesktopPluginFixtures offline = new() { RejectAll = true })
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);
            AssertExistingProfileDefaults(host);
            Assert.False(File.Exists(switchPath));
            Assert.False(host.Plugins!.SiteSwitches.UsesBundledDefaults);

            PluginProfileSnapshot state = await host.Plugins.ProfileStore.ReadAsync();
            settledRevision = state.Revision;
            settledBindings = CaptureActiveBindings(state);
            Assert.Empty((await host.Plugins.ProfileStore.PreviewBundledRepairsAsync()).Rows);
            Assert.Empty((await host.Plugins.ProfileStore.PreviewBundledReselectionsAsync()).Rows);

            await BooruTestSupport.WaitAsync(() =>
                host.ActiveBooruServices.Select(service => service.Search.ProviderId).Order(StringComparer.Ordinal)
                    .SequenceEqual(["danbooru", "e926"]),
                "initial existing-profile default Boorus active");

            await AssertLocalDataReadableAsync(host, local);
            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }
        settledPluginState = await File.ReadAllBytesAsync(pluginStatePath);
        Assert.Equal(settingsBefore, await File.ReadAllBytesAsync(settingsPath));
        Assert.False(File.Exists(switchPath));

        // Starts #2 and #3: zero profile writes, identical bindings, identical effective switches,
        // consistent URL entry points, and readable local data across both restarts.
        using DesktopPluginFixtures restartTransport = new() { RejectAll = true };
        for (int restart = 0; restart < 2; restart++)
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, restartTransport);

            AssertExistingProfileDefaults(host);
            Assert.False(host.Plugins!.SiteSwitches.UsesBundledDefaults);
            Assert.False(File.Exists(switchPath));

            PluginProfileSnapshot state = await host.Plugins.ProfileStore.ReadAsync();
            Assert.Equal(settledRevision, state.Revision);
            Assert.Equal(settledBindings, CaptureActiveBindings(state));
            Assert.Empty((await host.Plugins.ProfileStore.PreviewBundledRepairsAsync()).Rows);
            Assert.Empty((await host.Plugins.ProfileStore.PreviewBundledReselectionsAsync()).Rows);

            // Normal URL entry points reflect effective enabled state without network traffic.
            Assert.Null(host.FindDisabledSourceForUrl(SeededChanThreadUrl));
            Assert.Null(host.FindDisabledSourceForUrl("https://lainchan.org/demo/res/123.html"));
            Assert.Null(host.FindDisabledSourceForUrl("https://danbooru.donmai.us/posts/42"));

            Assert.Equal("kohlchan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://kohlchan.net/demo/res/123.html")).SourceId);
            Assert.Equal("dobrochan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://rf.dobrochan.net/vichan/demo/res/123.html")).SourceId);
            Assert.Equal("bbwchan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://bbw-chan.link/demo/res/123.html")).SourceId);
            Assert.Equal("aibooru", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://aibooru.online/posts/42")).SourceId);
            Assert.Equal("konachan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://konachan.com/post/show/42")).SourceId);
            Assert.Equal("gelbooru", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://gelbooru.com/index.php?page=post&s=view&id=103")).SourceId);

            Assert.Equal("danbooru", host.TryParseInstalledBooruAddress("https://danbooru.donmai.us/posts/42")?.SourceId);
            Assert.Equal("aibooru", host.TryParseInstalledBooruAddress("https://aibooru.online/posts/42")?.SourceId);
            Assert.Equal("konachan", host.TryParseInstalledBooruAddress("https://konachan.com/post/show/42")?.SourceId);
            Assert.Equal("gelbooru", host.TryParseInstalledBooruAddress("https://gelbooru.com/index.php?page=post&s=view&id=103")?.SourceId);

            DownloadLinkResolution?[] links = await host.ReadDownloadLinkTargetsAsync(
                [SeededChanThreadUrl, "https://lainchan.org/demo/res/123.html"], CancellationToken.None);
            Assert.All(links, link => Assert.Equal(DownloadLinkState.Ready, link!.State));
            AssertChanAdapter(host.Plugins!, "kohlchan", enabled: false, PluginSourceUnavailableReason.PluginDisabled);
            AssertChanAdapter(host.Plugins!, "bbwchan", enabled: false, PluginSourceUnavailableReason.PluginDisabled);

            var bbwProjection = await host.ProjectExperimentalSourceActivationAsync("https://bbw-chan.link/demo/res/123.html");
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, bbwProjection.Status);
            Assert.True(bbwProjection.Target!.RequestsMismatchPermission);
            var dobroProjection = await host.ProjectExperimentalSourceActivationAsync("https://rf.dobrochan.net/vichan/demo/res/123.html");
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, dobroProjection.Status);
            Assert.False(dobroProjection.Target!.RequestsMismatchPermission);

            await BooruTestSupport.WaitAsync(() =>
                host.ActiveBooruServices.Select(service => service.Search.ProviderId).Order(StringComparer.Ordinal)
                    .SequenceEqual(["danbooru", "e926"]),
                "only existing-profile default Boorus active");

            await AssertLocalDataReadableAsync(host, local);
            Assert.Empty(restartTransport.Requests);
            await StopAndDisposeAsync(host);

            // Byte-for-byte zero profile writes across settled restarts.
            Assert.False(File.Exists(switchPath));
            Assert.Equal(settingsBefore, await File.ReadAllBytesAsync(settingsPath));
            Assert.Equal(settledPluginState, await File.ReadAllBytesAsync(pluginStatePath));
            Assert.Equal(catalogBefore, await File.ReadAllBytesAsync(catalogPath));
            Assert.Equal(tabsBefore, await File.ReadAllBytesAsync(tabsPath));
            Assert.Equal(favoritesBefore, await File.ReadAllBytesAsync(favoritesPath));
            Assert.Equal(ratingsBefore, await File.ReadAllBytesAsync(ratingsPath));
            Assert.Equal(tagsBefore, await File.ReadAllBytesAsync(tagsPath));
        }
    }

    // -------------------------------------------------------------------------
    // 2. Fresh bundled profile: bundled defaults on, Gelbooru explicitly off,
    //    opt-outs persisted across two restarts with zero subsequent writes.
    // -------------------------------------------------------------------------
    [Fact]
    public async Task FreshBundledProfileKeepsBundledDefaultsAndGelbooruOffAcrossTwoRestarts()
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "fresh-profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "fresh-downloads")).FullName;

        string[] optedOut = ["aibooru", "konachan", "dobrochan", "bbwchan", "kohlchan"];

        using (DesktopPluginFixtures offline = new() { RejectAll = true })
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);
            Assert.True(host.Config.FirstRunSetupPending);
            Assert.True(host.Plugins!.SiteSwitches.UsesBundledDefaults);

            IReadOnlyList<BundledSourceInfo> sources = host.GetBundledSources();
            Assert.Equal(AllBundledSources.Order(StringComparer.Ordinal),
                sources.Select(item => item.SourceId).Order(StringComparer.Ordinal));
            Assert.False(Assert.Single(sources, item => item.SourceId == "gelbooru").IsEnabledNow);
            Assert.All(sources.Where(item => item.SourceId != "gelbooru"),
                item => Assert.True(item.IsEnabledNow, item.SourceId));

            BundledSourceInfo SourceOf(string id) => Assert.Single(sources, item => item.SourceId == id);
            FirstRunSourceChoice[] choices = optedOut
                .Select(id => new FirstRunSourceChoice(SourceOf(id).PluginId, id, false))
                .ToArray();
            FirstRunSetupCommitResult completed = await host.CompleteFirstRunSetupAsync(new FirstRunSetupValues(
                downloads, host.Config.BandwidthLimiter, host.Config.MaxParallelDownloads, choices));
            Assert.True(completed.Persisted, completed.ActivationWarning);
            Assert.False(host.Config.FirstRunSetupPending);
            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }

        string switchPath = Path.Combine(profile, ChanSiteSwitches.FileName);
        string pluginStatePath = new PluginProfileStore(profile).StorePath;
        byte[] switchBytesAfterSetup = await File.ReadAllBytesAsync(switchPath);
        byte[] pluginStateAfterSetup = await File.ReadAllBytesAsync(pluginStatePath);

        using DesktopPluginFixtures restartTransport = new() { RejectAll = true };
        for (int restart = 0; restart < 2; restart++)
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, restartTransport);
            Assert.False(host.Config.FirstRunSetupPending);
            Assert.True(host.Plugins!.SiteSwitches.UsesBundledDefaults);

            IReadOnlyList<BundledSourceInfo> sources = host.GetBundledSources();
            Assert.Equal(AllBundledSources.Length, sources.Count);
            foreach (BundledSourceInfo source in sources)
            {
                bool expected = source.SourceId != "gelbooru" && !optedOut.Contains(source.SourceId, StringComparer.Ordinal);
                Assert.True(expected == source.IsEnabledNow,
                    $"Fresh profile restart #{restart + 1}: source '{source.SourceId}' expected {expected}, got {source.IsEnabledNow}.");
            }

            Assert.Equal("gelbooru", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://gelbooru.com/index.php?page=post&s=view&id=103")).SourceId);
            Assert.Equal("aibooru", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://aibooru.online/posts/42")).SourceId);
            Assert.Equal("dobrochan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://rf.dobrochan.net/vichan/demo/res/123.html")).SourceId);
            Assert.Null(host.FindDisabledSourceForUrl("https://e621.net/posts/42"));
            Assert.Null(host.FindDisabledSourceForUrl("https://sushigirl.cafe/demo/res/123.html"));

            Assert.Empty(restartTransport.Requests);
            await StopAndDisposeAsync(host);

            Assert.Equal(switchBytesAfterSetup, await File.ReadAllBytesAsync(switchPath));
            Assert.Equal(pluginStateAfterSetup, await File.ReadAllBytesAsync(pluginStatePath));
        }
    }

    // -------------------------------------------------------------------------
    // 3. Active with/without grant, disabled despite saved grant, and Endchan /
    //    Magrathea shared-master grant isolation across restarts, Promotion and Demotion.
    // -------------------------------------------------------------------------
    [Fact]
    public async Task ActiveWithAndWithoutGrantDisabledWithGrantAndEndchanMagratheaIsolationHoldAcrossRestartsAndMaturityTransitions()
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;

        WriteExistingProfileSettings(profile, downloads,
            new SourceMediaIntegrityPermission(CapybaraChanPluginId, "capybarachan", true, 1),
            new SourceMediaIntegrityPermission(KohlchanPluginId, "kohlchan", true, 1),
            new SourceMediaIntegrityPermission(EndchanPluginId, "endchan", true, 1),
            new SourceMediaIntegrityPermission(ChanSourceFamilies.Vichan, "wizchan", true, 1),
            new SourceMediaIntegrityPermission(SevenChanPluginId, "sevenchan", true, 1));
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);

        // Configure starting switches on Start #1:
        // - Active WITHOUT grant: bbwchan (Beta candidate), magrathea (shares Endchan master)
        // - Active WITH grant: capybarachan (Beta candidate), kohlchan (Experimental), endchan (Experimental)
        // - Disabled DESPITE saved grant: wizchan (vichan site off), sevenchan (plugin off)
        Dictionary<string, PluginDescription> shippedDescriptions;
        using (DesktopPluginFixtures offline = new() { RejectAll = true })
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);
            Assert.True((await host.SetSourceEnabledAsync(BbwChanPluginId, "bbwchan", true)).Succeeded);
            Assert.True((await host.SetSourceEnabledAsync(CapybaraChanPluginId, "capybarachan", true)).Succeeded);
            Assert.True((await host.SetSourceEnabledAsync(KohlchanPluginId, "kohlchan", true)).Succeeded);
            Assert.True((await host.SetSourceEnabledAsync(EndchanPluginId, "endchan", true)).Succeeded);
            Assert.True(await host.SetChanSiteEnabledAsync("wizchan", false));

            PluginProfileSnapshot state = await host.Plugins!.ProfileStore.ReadAsync();
            shippedDescriptions = state.Plugins
                .Where(plugin => plugin.Active is not null)
                .ToDictionary(plugin => plugin.PluginId, plugin => plugin.Active!.Description, StringComparer.Ordinal);
            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }

        // Two clean restarts prove grant isolation and that grants never imply Enabled.
        for (int restart = 0; restart < 2; restart++)
        {
            using DesktopPluginFixtures offline = new() { RejectAll = true };
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);

            AssertPolicyState(host, BbwChanPluginId, "bbwchan", isActive: true, isGranted: false, effectiveMismatch: false);
            AssertPolicyState(host, CapybaraChanPluginId, "capybarachan", isActive: true, isGranted: true, effectiveMismatch: true);
            AssertPolicyState(host, KohlchanPluginId, "kohlchan", isActive: true, isGranted: true, effectiveMismatch: true);
            AssertPolicyState(host, EndchanPluginId, "endchan", isActive: true, isGranted: true, effectiveMismatch: true);
            // Magrathea shares Endchan's master plugin switch, NEVER Endchan's source-scoped mismatch grant.
            AssertPolicyState(host, EndchanPluginId, "magrathea", isActive: true, isGranted: false, effectiveMismatch: false);
            // Saved grants on disabled sources stay saved, NEVER activate or imply Enabled.
            AssertPolicyState(host, ChanSourceFamilies.Vichan, "wizchan", isActive: false, isGranted: true, effectiveMismatch: false);
            AssertPolicyState(host, SevenChanPluginId, "sevenchan", isActive: false, isGranted: true, effectiveMismatch: false);

            // Active-without-grant URLs never re-prompt or silently grant.
            var bbwProjection = await host.ProjectExperimentalSourceActivationAsync("https://bbw-chan.link/demo/res/123.html");
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.NotRequired, bbwProjection.Status);
            Assert.True(bbwProjection.Target!.IsEnabled);
            Assert.False(bbwProjection.Target.IsGranted);

            var magratheaProjection = await host.ProjectExperimentalSourceActivationAsync("https://magrathea.endchan.net/demo/thread/123.html");
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.NotRequired, magratheaProjection.Status);
            Assert.True(magratheaProjection.Target!.IsEnabled);
            Assert.False(magratheaProjection.Target.IsGranted);

            // Disabled-despite-grant URLs remain disabled until explicitly enabled.
            Assert.Equal("wizchan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://wizchan.org/demo/res/123.html")).SourceId);
            Assert.Equal("sevenchan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://7chan.org/demo/res/123.html")).SourceId);
            var wizProjection = await host.ProjectExperimentalSourceActivationAsync("https://wizchan.org/demo/res/123.html");
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, wizProjection.Status);
            Assert.False(wizProjection.Target!.IsEnabled);
            Assert.True(wizProjection.Target.IsGranted);

            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }

        // Synthetic same-path Promotion (Experimental -> Unspecified) -> 2nd start -> Demotion (Unspecified -> Experimental) -> 2nd start.
        using TempDirectory transitionDir = new();
        string transitionProfile = Directory.CreateDirectory(Path.Combine(transitionDir.Path, "transition-profile")).FullName;
        string installDir = Directory.CreateDirectory(Path.Combine(transitionDir.Path, "install")).FullName;
        using SemaphoreSlim permissionGate = new(1, 1);
        string[] restricted = ["capybarachan", "kohlchan", "endchan", "wizchan", "sevenchan"];
        PluginProfileStore store = new(transitionProfile, ExperimentalSourceActivationPolicy.InitiallyEnabled,
            () => restricted, permissionGate);

        (string PluginId, string Manifest, bool Enabled)[] cohort =
        [
            (BbwChanPluginId, "MeowChan.Plugin.BbwChan.plugin.json", true),
            (CapybaraChanPluginId, "MeowChan.Plugin.CapybaraChan.plugin.json", true),
            (KohlchanPluginId, "MeowChan.Plugin.Kohlchan.plugin.json", true),
            (EndchanPluginId, "MeowChan.Plugin.Endchan.plugin.json", true),
            (ChanSourceFamilies.Vichan, "MeowChan.Plugin.VichanFamily.plugin.json", true),
            (SevenChanPluginId, "MeowChan.Plugin.SevenChan.plugin.json", false)
        ];

        // Seed initial experimental builds.
        var initial = await StageCohortAsync(installDir, cohort, shippedDescriptions, SourceMaturity.Experimental, "1.0.0");
        PluginProfileSnapshot snapshot = await store.ApplyBundledStartupAsync(initial.Observations, initial.Proofs, restricted, 0);
        foreach (var entry in cohort)
            snapshot = await store.SetEnabledAsync(entry.PluginId, entry.Enabled, snapshot.Revision);

        // Promotion -> 2nd start -> Demotion -> 2nd start.
        foreach (var (maturity, version) in new[]
        {
            (SourceMaturity.Unspecified, "1.0.1"),
            (SourceMaturity.Experimental, "1.0.2")
        })
        {
            var next = await StageCohortAsync(installDir, cohort, shippedDescriptions, maturity, version);
            snapshot = await store.ApplyBundledStartupAsync(next.Observations, next.Proofs, restricted, snapshot.Revision);
            foreach (var entry in cohort)
            {
                PluginActivationSnapshot plugin = UpgradeProfileFixtureSupport.Plugin(snapshot, entry.PluginId);
                Assert.Equal(entry.Enabled, plugin.Enabled);
                Assert.NotNull(plugin.Active);
                Assert.Null(plugin.Problem);
                Assert.Equal(next.Proofs.Single(proof => proof.PluginId == entry.PluginId).ExecutionRevision,
                    plugin.Active!.ExecutionRevision);
                Assert.All(plugin.Active.Description.Sources, source =>
                    Assert.Equal(source.SourceId == "lainchan" ? SourceMaturity.Unspecified : maturity, source.Maturity));
            }

            // Second start at the same build is a no-op with zero profile revision change.
            long revisionAfterTransition = snapshot.Revision;
            snapshot = await store.ApplyBundledStartupAsync(next.Observations, next.Proofs, restricted, snapshot.Revision);
            Assert.Equal(revisionAfterTransition, snapshot.Revision);
            Assert.Empty((await store.PreviewBundledRepairsAsync()).Rows);
        }
    }

    // -------------------------------------------------------------------------
    // 4. All 7 strict sources ignore stale saved grants and refuse new grants
    //    across restarts, Promotion and Demotion.
    // -------------------------------------------------------------------------
    [Fact]
    public async Task StrictSourcesIgnoreStaleSavedGrantsAndRefuseNewGrantsAcrossRestartsPromotionAndDemotion()
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;

        // Seed hand-edited/stale mismatch grants for all 7 strict sources.
        SourceMediaIntegrityPermission[] stalePermissions = StrictSources
            .Select(item => new SourceMediaIntegrityPermission(item.Owner, item.SourceId, true, 1))
            .ToArray();
        WriteExistingProfileSettings(profile, downloads, stalePermissions);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);

        Dictionary<string, PluginDescription> shippedDescriptions;
        using (DesktopPluginFixtures offline = new() { RejectAll = true })
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);
            PluginSession plugins = host.Plugins!;
            // Enable sushichan, zzzchan, and 2ch; leave uboachan and dobrochan off initially.
            Assert.True(await host.SetChanSiteEnabledAsync("sushichan", true));
            Assert.True(await host.SetChanSiteEnabledAsync("zzzchan", true));
            Assert.True((await host.SetSourceEnabledAsync(DvachPluginId, "2ch", true)).Succeeded);

            // Every strict source must ignore its stale saved grant and reject any attempt to grant.
            foreach (var (owner, sourceId, _) in StrictSources)
            {
                bool expectedActive = sourceId is "sushichan" or "zzzchan" or "2ch";
                AssertPolicyState(host, owner, sourceId, isActive: expectedActive, isGranted: false, effectiveMismatch: false);
                SourceMediaIntegrityPolicyView view = Assert.Single(host.GetSourceMediaIntegrityPolicies(),
                    row => row.Snapshot.PluginOwnerId == owner && row.Snapshot.SourceId == sourceId);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    host.SetSourceMediaIntegrityPermissionAsync(owner, sourceId, true, view.Snapshot.Revision));
            }

            // Explicit activation of disabled strict source (uboachan) enables without granting mismatch permission.
            var uboProjection = await host.ProjectExperimentalSourceActivationAsync("https://uboachan.net/demo/res/123.html");
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, uboProjection.Status);
            Assert.False(uboProjection.Target!.RequestsMismatchPermission);
            ExperimentalSourceActivationResult activated = await host.ActivateAndAllowExperimentalSourceAsync(uboProjection.Target)
                .WaitAsync(Deadline);
            Assert.Equal(ExperimentalSourceActivationStatus.Succeeded, activated.Status);
            Assert.True(activated.ActualState!.IsEnabled);
            Assert.True(activated.ActualState.IsActive);
            Assert.False(activated.ActualState.IsGranted);
            Assert.False(activated.ActualState.IsEffective);

            shippedDescriptions = (await plugins.ProfileStore.ReadAsync()).Plugins
                .Where(plugin => plugin.Active is not null)
                .ToDictionary(plugin => plugin.PluginId, plugin => plugin.Active!.Description, StringComparer.Ordinal);

            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }

        // Two restarts verify strict sources keep exact enable/disable states and stay strict.
        for (int restart = 0; restart < 2; restart++)
        {
            using DesktopPluginFixtures offline = new() { RejectAll = true };
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);

            foreach (var (owner, sourceId, _) in StrictSources)
            {
                bool expectedActive = sourceId is not ("dobrochan" or "kissu" or "tvchan");
                AssertPolicyState(host, owner, sourceId, isActive: expectedActive, isGranted: false, effectiveMismatch: false);
                Assert.True(ExperimentalSourceActivationPolicy.IsStrictExperimentalSource(owner, sourceId));
                Assert.False(ExperimentalSourceActivationPolicy.RequestsMismatchPermission(owner, sourceId));
                SourceMediaIntegrityPolicyView view = Assert.Single(host.GetSourceMediaIntegrityPolicies(),
                    row => row.Snapshot.PluginOwnerId == owner && row.Snapshot.SourceId == sourceId);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    host.SetSourceMediaIntegrityPermissionAsync(owner, sourceId, true, view.Snapshot.Revision));
            }

            Assert.Equal("dobrochan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://rf.dobrochan.net/vichan/demo/res/123.html")).SourceId);
            Assert.Null(host.FindDisabledSourceForUrl("https://uboachan.net/demo/res/123.html"));
            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }

        // Promotion -> 2nd start -> Demotion -> 2nd start on vichan, jschan, and 2ch never relaxes strictness.
        using TempDirectory transitionDir = new();
        string transitionProfile = Directory.CreateDirectory(Path.Combine(transitionDir.Path, "strict-transition")).FullName;
        string installDir = Directory.CreateDirectory(Path.Combine(transitionDir.Path, "install")).FullName;
        using SemaphoreSlim gate = new(1, 1);
        PluginProfileStore store = new(transitionProfile, ExperimentalSourceActivationPolicy.InitiallyEnabled,
            static () => Array.Empty<string>(), gate);

        (string PluginId, string Manifest, bool Enabled)[] cohort =
        [
            (ChanSourceFamilies.Vichan, "MeowChan.Plugin.VichanFamily.plugin.json", true),
            (ChanSourceFamilies.Jschan, "MeowChan.Plugin.JschanFamily.plugin.json", true),
            (ChanSourceFamilies.ExperimentalImageboards, "MeowChan.Plugin.ExperimentalImageboards.plugin.json", true),
            (DvachPluginId, "MeowChan.Plugin.Dvach.plugin.json", true)
        ];

        var initial = await StageCohortAsync(installDir, cohort, shippedDescriptions, SourceMaturity.Experimental, "1.0.0");
        PluginProfileSnapshot stateAfter = await store.ApplyBundledStartupAsync(initial.Observations, initial.Proofs, [], 0);
        stateAfter = await store.SetEnabledAsync(DvachPluginId, true, stateAfter.Revision);

        foreach (var (maturity, version) in new[]
        {
            (SourceMaturity.Unspecified, "1.0.1"),
            (SourceMaturity.Experimental, "1.0.2")
        })
        {
            var staged = await StageCohortAsync(installDir, cohort, shippedDescriptions, maturity, version);
            stateAfter = await store.ApplyBundledStartupAsync(staged.Observations, staged.Proofs, [], stateAfter.Revision);
            foreach (var entry in cohort)
            {
                PluginActivationSnapshot plugin = UpgradeProfileFixtureSupport.Plugin(stateAfter, entry.PluginId);
                Assert.True(plugin.Enabled);
                Assert.NotNull(plugin.Active);
                Assert.Null(plugin.Problem);
            }
            long revision = stateAfter.Revision;
            stateAfter = await store.ApplyBundledStartupAsync(staged.Observations, staged.Proofs, [], stateAfter.Revision);
            Assert.Equal(revision, stateAfter.Revision);
            foreach (var (owner, sourceId, _) in StrictSources)
                Assert.True(ExperimentalSourceActivationPolicy.IsStrictExperimentalSource(owner, sourceId));
        }
    }

    // -------------------------------------------------------------------------
    // 5. Family enabled / site disabled AND family disabled / site enabled for
    //    both Chan and Booru families + legacy 1.0.x single-site owner retirement.
    // -------------------------------------------------------------------------
    [Fact]
    public async Task FamilyEnabledSiteDisabledAndFamilyDisabledSiteEnabledHoldForChanAndBooruAcrossRestartsAndTransitions()
    {
        // Part A: Mixed family master & per-site switches from checked-in chan-switches-family-matrix.json.
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "matrix-profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "matrix-downloads")).FullName;

        WriteExistingProfileSettings(profile, downloads);
        SeededLocalData local = await SeedLocalDataAsync(profile, downloads);
        string switchPath = Path.Combine(profile, ChanSiteSwitches.FileName);
        byte[] matrixSwitchBytes = ReadFixtureBytes("chan-switches-family-matrix.json");
        await File.WriteAllBytesAsync(switchPath, matrixSwitchBytes);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);

        // Start #1: disable jschan (while zzzchan site=true) and e621 (while e621=true, e926=true);
        // keep vichan, danbooru, moebooru, gelbooru02 masters enabled.
        using (DesktopPluginFixtures offline = new() { RejectAll = true })
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);
            PluginProfileSnapshot state = await host.Plugins!.ProfileStore.ReadAsync();
            state = await host.Plugins.SetPluginEnabledAsync(ChanSourceFamilies.Jschan, false, state.Revision, CancellationToken.None);
            state = await host.Plugins.SetPluginEnabledAsync(E621PluginId, false, state.Revision, CancellationToken.None);
            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }

        string pluginStatePath = new PluginProfileStore(profile).StorePath;
        byte[] settledPluginState = await File.ReadAllBytesAsync(pluginStatePath);

        for (int restart = 0; restart < 2; restart++)
        {
            using DesktopPluginFixtures offline = new() { RejectAll = true };
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);
            PluginSession plugins = host.Plugins!;

            // Vichan master ON: sushichan & dobrochan ON; lainchan, uboachan, wizchan, leftypol OFF (SiteDisabled).
            AssertChanAdapter(plugins, "sushichan", enabled: true, PluginSourceUnavailableReason.None);
            AssertChanAdapter(plugins, "dobrochan", enabled: true, PluginSourceUnavailableReason.None);
            AssertChanAdapter(plugins, "lainchan", enabled: false, PluginSourceUnavailableReason.SiteDisabled);
            AssertChanAdapter(plugins, "uboachan", enabled: false, PluginSourceUnavailableReason.SiteDisabled);
            AssertChanAdapter(plugins, "wizchan", enabled: false, PluginSourceUnavailableReason.SiteDisabled);
            AssertChanAdapter(plugins, "leftypol", enabled: false, PluginSourceUnavailableReason.SiteDisabled);

            // Jschan master OFF while zzzchan site switch is ON -> effective OFF (PluginDisabled).
            Assert.True(plugins.SiteSwitches.IsEnabled(ChanSourceFamilies.Jschan, "zzzchan"));
            AssertChanAdapter(plugins, "zzzchan", enabled: false, PluginSourceUnavailableReason.PluginDisabled);

            // Booru families:
            // - danbooru master ON: danbooru ON, aibooru OFF
            // - e621 master OFF: e621 site ON & e926 site ON -> BOTH effectively OFF
            // - moebooru master ON: konachan ON, yandere OFF
            // - gelbooru02 master ON: safebooruorg ON, gelbooru OFF
            Assert.True(plugins.BooruSources["danbooru"].IsSourceEnabled);
            Assert.False(plugins.BooruSources["aibooru"].IsSourceEnabled);
            Assert.True(plugins.SiteSwitches.IsBooruEnabled("e621"));
            Assert.True(plugins.SiteSwitches.IsBooruEnabled("e926"));
            Assert.False(plugins.BooruSources["e621"].IsSourceEnabled);
            Assert.False(plugins.BooruSources["e926"].IsSourceEnabled);
            Assert.True(plugins.BooruSources["konachan"].IsSourceEnabled);
            Assert.False(plugins.BooruSources["yandere"].IsSourceEnabled);
            Assert.True(plugins.BooruSources["safebooruorg"].IsSourceEnabled);
            Assert.False(plugins.BooruSources["gelbooru"].IsSourceEnabled);

            await BooruTestSupport.WaitAsync(() =>
                host.ActiveBooruServices.Select(service => service.Search.ProviderId).Order(StringComparer.Ordinal)
                    .SequenceEqual(["danbooru", "konachan", "safebooruorg"]),
                "expected active Booru family subset");

            // URL routing reflects exact effective state.
            Assert.Null(host.FindDisabledSourceForUrl("https://sushigirl.cafe/demo/res/123.html"));
            Assert.Equal("lainchan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://lainchan.org/demo/res/123.html")).SourceId);
            Assert.Equal("zzzchan", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://zzzchan.xyz/demo/thread/123.html")).SourceId);
            Assert.Equal("aibooru", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://aibooru.online/posts/42")).SourceId);
            Assert.Equal("e926", Assert.IsType<DisabledSourceMatch>(
                host.FindDisabledSourceForUrl("https://e926.net/posts/42")).SourceId);

            // Local data (including disabled aibooru post #42!) stays readable.
            await AssertLocalDataReadableAsync(host, local);
            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);

            Assert.Equal(matrixSwitchBytes, await File.ReadAllBytesAsync(switchPath));
            Assert.Equal(settledPluginState, await File.ReadAllBytesAsync(pluginStatePath));
        }

        // Part B: Legacy 1.0.x single-site owner retirement into vichan/jschan families across two restarts.
        using TempDirectory legacyRoot = new();
        string legacyProfile = Directory.CreateDirectory(Path.Combine(legacyRoot.Path, "legacy-profile")).FullName;
        string legacyDownloads = Directory.CreateDirectory(Path.Combine(legacyRoot.Path, "legacy-downloads")).FullName;
        WriteExistingProfileSettings(legacyProfile, legacyDownloads);
        await ChanFamilyUpgradeTests.SeedLegacyAsync(legacyProfile,
            ("meowchan.source.sushichan", "sushichan", true),
            ("meowchan.source.lainchan", "lainchan", false),
            ("meowchan.source.zzzchan", "zzzchan", true));

        byte[]? retiredSwitchBytes = null;
        using DesktopPluginFixtures restartTransport = new() { RejectAll = true };
        for (int start = 0; start < 2; start++)
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(legacyProfile, restartTransport);
            PluginSession plugins = host.Plugins!;
            PluginProfileSnapshot state = await plugins.ProfileStore.ReadAsync();

            Assert.DoesNotContain(state.Plugins, plugin => ChanSourceFamilies.Replaced.ContainsKey(plugin.PluginId));
            AssertChanAdapter(plugins, "sushichan", enabled: true, PluginSourceUnavailableReason.None);
            AssertChanAdapter(plugins, "lainchan", enabled: false, PluginSourceUnavailableReason.SiteDisabled);
            AssertChanAdapter(plugins, "zzzchan", enabled: true, PluginSourceUnavailableReason.None);
            Assert.Equal(plugins.Sources.Count, plugins.Sources.Select(s => s.Name).Distinct(StringComparer.Ordinal).Count());

            Assert.Empty(restartTransport.Requests);
            await StopAndDisposeAsync(host);

            string legacySwitchPath = Path.Combine(legacyProfile, ChanSiteSwitches.FileName);
            if (start == 0) retiredSwitchBytes = await File.ReadAllBytesAsync(legacySwitchPath);
            else Assert.Equal(retiredSwitchBytes, await File.ReadAllBytesAsync(legacySwitchPath));
        }
    }

    // -------------------------------------------------------------------------
    // 6. Additional site via upgrade opt-in key (`bundled-opt-in:<owner>:<source>`)
    //    for both Chan (dobrochan) and Booru (aibooru) across restarts, Promotion & Demotion.
    // -------------------------------------------------------------------------
    [Fact]
    public async Task AdditionalSiteViaUpgradeKeyPreservesScopedOptInAcrossRestartsPromotionAndDemotion()
    {
        Dictionary<string, PluginDescription> shipped = await CaptureShippedDescriptionsAsync();
        PluginDescription targetVichan = shipped[ChanSourceFamilies.Vichan];
        PluginDescription targetDanbooru = shipped[DanbooruPluginId];

        PluginDescription predecessorVichan = targetVichan with
        {
            Sources = targetVichan.Sources.Where(source => source.SourceId != "dobrochan").ToArray(),
            Information = targetVichan.Information.Where(entry => entry.SourceId != "dobrochan").ToArray()
        };
        PluginDescription predecessorDanbooru = targetDanbooru with
        {
            Sources = targetDanbooru.Sources.Where(source => source.SourceId != "aibooru").ToArray(),
            Information = targetDanbooru.Information.Where(entry => entry.SourceId != "aibooru").ToArray()
        };

        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "optin-profile")).FullName;
        string install = Directory.CreateDirectory(Path.Combine(root.Path, "install")).FullName;
        string switchPath = Path.Combine(profile, ChanSiteSwitches.FileName);

        using ProfileLease lease = ProfileLease.Acquire(profile);
        using SemaphoreSlim permissionGate = new(1, 1);
        using DesktopPluginFixtures offline = new() { RejectAll = true };
        Config config = new() { DownloadPath = Path.Combine(root.Path, "media"), DownloadsPaused = true, AutomaticUpdateChecks = false };
        await using DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(profile, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: offline.Client, sourcePermissionCommitGate: permissionGate);
            PluginProfileStore store = session.ProfileStore;
            ChanSiteSwitches switches = session.SiteSwitches;

            // Unscoped "true" entries must NEVER auto-enable newly added family sites while BundledSourceOptIn is set.
            Assert.True(switches.SetEnabled(ChanSourceFamilies.Vichan, "lainchan", true));
            Assert.True(switches.SetEnabled(ChanSourceFamilies.Vichan, "dobrochan", true));
            Assert.True(switches.SetBooruEnabled("danbooru", true));
            Assert.True(switches.SetBooruEnabled("aibooru", true));

            var oldVichan = await StageSyntheticBundleAsync(install, "MeowChan.Plugin.VichanFamily.plugin.json", predecessorVichan);
            var oldDanbooru = await StageSyntheticBundleAsync(install, "MeowChan.Plugin.Danbooru.plugin.json", predecessorDanbooru);
            PluginProfileSnapshot prior = await store.ApplyBundledStartupAsync(
                [oldVichan.Observation, oldDanbooru.Observation], [oldVichan.Proof, oldDanbooru.Proof], [], 0);
            Assert.All(prior.Plugins, plugin => Assert.NotNull(plugin.Active));

            // Expand both families at their shipped manifest paths.
            var expandedVichan = await StageSyntheticBundleAsync(install, "MeowChan.Plugin.VichanFamily.plugin.json", targetVichan);
            var expandedDanbooru = await StageSyntheticBundleAsync(install, "MeowChan.Plugin.Danbooru.plugin.json", targetDanbooru);
            PluginProfileSnapshot afterExpansion = await store.ApplyBundledStartupAsync(
                [expandedVichan.Observation, expandedDanbooru.Observation],
                [expandedVichan.Proof, expandedDanbooru.Proof], [], prior.Revision);

            // Danbooru expands automatically via BundledBooruStartup and records BundledSourceOptIn = "aibooru".
            PluginActivationSnapshot danbooruExpanded = UpgradeProfileFixtureSupport.Plugin(afterExpansion, DanbooruPluginId);
            Assert.NotNull(danbooruExpanded.Active);
            Assert.Equal("aibooru", danbooruExpanded.BundledSourceOptIn);

            // Vichan requires explicit change review; confirming records BundledSourceOptIn = "dobrochan".
            BundledCandidateRepair vichanRow = Assert.Single(
                (await store.PreviewBundledRepairsAsync()).Rows, row => row.PluginId == ChanSourceFamilies.Vichan);
            Assert.True(PluginsPage.TryReadBundledChangeReview(vichanRow, out BundledPluginChangeReview review));
            Assert.Equal("dobrochan", review.AddedSourceId);
            PluginConfiguration reviewedConfig = new BundledPluginChangeDraft(review).Configuration(out var configErrors);
            Assert.Empty(configErrors);
            PluginProfileSnapshot pendingVichan = await store.ConfirmBundledChangeAsync(
                vichanRow, reviewedConfig, acknowledgeChanges: true, authorizePermissions: false, afterExpansion.Revision);
            PluginProfileSnapshot activeBoth = await store.ApplyBundledStartupAsync(
                [expandedVichan.Observation, expandedDanbooru.Observation],
                [expandedVichan.Proof, expandedDanbooru.Proof], [], pendingVichan.Revision);

            PluginActivationSnapshot vichanActive = UpgradeProfileFixtureSupport.Plugin(activeBoth, ChanSourceFamilies.Vichan);
            Assert.NotNull(vichanActive.Active);
            Assert.Equal("dobrochan", vichanActive.BundledSourceOptIn);

            // Before explicit scoped opt-in: both added sites stay OFF despite unscoped "true" entries!
            Assert.False(switches.IsEnabled(ChanSourceFamilies.Vichan, "dobrochan", requiresOptIn: true));
            Assert.Equal(PluginSourceUnavailableReason.SiteDisabled, session.AdapterState(vichanActive, true, "dobrochan", out _));
            Assert.False(switches.IsBooruEnabled("aibooru", upgradeOwner: DanbooruPluginId));
            Assert.True(switches.IsEnabled(ChanSourceFamilies.Vichan, "lainchan"));
            Assert.True(switches.IsBooruEnabled("danbooru"));

            // Explicit scoped opt-in writes bundled-opt-in:<owner>:<source> keys.
            Assert.True(switches.SetEnabled(ChanSourceFamilies.Vichan, "dobrochan", true, requiresOptIn: true));
            Assert.True(switches.SetBooruEnabled("aibooru", true, upgradeOwner: DanbooruPluginId));

            using (JsonDocument doc = JsonDocument.Parse(await File.ReadAllBytesAsync(switchPath)))
            {
                JsonElement enabledNode = doc.RootElement.GetProperty("Enabled");
                Assert.True(enabledNode.GetProperty("bundled-opt-in:meowchan.source.vichan:dobrochan").GetBoolean());
                Assert.True(enabledNode.GetProperty("bundled-opt-in:meowchan.official.danbooru:aibooru").GetBoolean());
            }

            // Promotion (Unspecified) -> 2nd start -> Demotion (Experimental) -> 2nd start:
            // BundledSourceOptIn and scoped opt-in values survive every step.
            PluginProfileSnapshot current = activeBoth;
            foreach (var (maturity, patchOffset) in new[]
            {
                (SourceMaturity.Unspecified, 1),
                (SourceMaturity.Experimental, 2)
            })
            {
                var nextVichan = await StageSyntheticBundleAsync(install, "MeowChan.Plugin.VichanFamily.plugin.json",
                    WithMaturity(targetVichan, maturity, BumpVersion(targetVichan.PluginVersion, patchOffset)));
                var nextDanbooru = await StageSyntheticBundleAsync(install, "MeowChan.Plugin.Danbooru.plugin.json",
                    WithMaturity(targetDanbooru, maturity, BumpVersion(targetDanbooru.PluginVersion, patchOffset)));
                current = await store.ApplyBundledStartupAsync(
                    [nextVichan.Observation, nextDanbooru.Observation],
                    [nextVichan.Proof, nextDanbooru.Proof], [], current.Revision);

                PluginActivationSnapshot vichanNow = UpgradeProfileFixtureSupport.Plugin(current, ChanSourceFamilies.Vichan);
                PluginActivationSnapshot danbooruNow = UpgradeProfileFixtureSupport.Plugin(current, DanbooruPluginId);
                Assert.NotNull(vichanNow.Active);
                Assert.NotNull(danbooruNow.Active);
                Assert.Equal("dobrochan", vichanNow.BundledSourceOptIn);
                Assert.Equal("aibooru", danbooruNow.BundledSourceOptIn);

                // Second start is an exact no-op.
                long rev = current.Revision;
                current = await store.ApplyBundledStartupAsync(
                    [nextVichan.Observation, nextDanbooru.Observation],
                    [nextVichan.Proof, nextDanbooru.Proof], [], current.Revision);
                Assert.Equal(rev, current.Revision);

                ChanSiteSwitches reopened = new(profile);
                Assert.True(reopened.IsEnabled(ChanSourceFamilies.Vichan, "dobrochan", requiresOptIn: true));
                Assert.True(reopened.IsBooruEnabled("aibooru", upgradeOwner: DanbooruPluginId));
            }

            // Explicitly opting back out of aibooru keeps it off across a fresh switch read even though unscoped aibooru=true exists.
            Assert.True(switches.SetBooruEnabled("aibooru", false, upgradeOwner: DanbooruPluginId));
            Assert.False(new ChanSiteSwitches(profile).IsBooruEnabled("aibooru", upgradeOwner: DanbooruPluginId));
            Assert.True(new ChanSiteSwitches(profile).IsBooruEnabled("danbooru"));
            Assert.Empty(offline.Requests);
        }
        finally { await queue.StopAllAsync(); }
    }

    // -------------------------------------------------------------------------
    // 7. Unreadable chan-sources.json fails closed for every switched Chan &
    //    Booru source without overwriting the file, while keeping local data readable.
    // -------------------------------------------------------------------------
    [Fact]
    public async Task UnreadableSiteSwitchesFailClosedWithoutOverwritingAcrossTwoRestarts()
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "corrupt-switch-profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "corrupt-switch-downloads")).FullName;

        WriteExistingProfileSettings(profile, downloads);
        SeededLocalData local = await SeedLocalDataAsync(profile, downloads);
        string switchPath = Path.Combine(profile, ChanSiteSwitches.FileName);
        byte[] corruptBytes = ReadFixtureBytes("chan-switches-unreadable.json.txt");
        await File.WriteAllBytesAsync(switchPath, corruptBytes);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);

        string[] familyChanSites = ["lainchan", "leftypol", "sushichan", "uboachan", "wizchan", "dobrochan", "zzzchan"];
        string[] switchedBoorus = ["danbooru", "aibooru", "e621", "e926", "konachan", "yandere", "safebooruorg", "gelbooru", "derpibooru"];

        using DesktopPluginFixtures restartTransport = new() { RejectAll = true };
        for (int restart = 0; restart < 2; restart++)
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, restartTransport);
            PluginSession plugins = host.Plugins!;

            Assert.True(plugins.SiteSwitches.IsUnreadable);
            Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(switchPath));

            // Every Chan family site fails closed (including default-on lainchan).
            foreach (string site in familyChanSites)
                AssertChanAdapter(plugins, site, enabled: false, PluginSourceUnavailableReason.SiteDisabled);

            // Every switched Booru source fails closed (including default-on danbooru & e926).
            foreach (string booru in switchedBoorus)
                Assert.False(plugins.BooruSources[booru].IsSourceEnabled, booru);
            Assert.Empty(host.ActiveBooruServices);

            // Single-site plugins without a site switch keep their own plugin-level defaults.
            AssertChanAdapter(plugins, "4chan", enabled: true, PluginSourceUnavailableReason.None);
            AssertChanAdapter(plugins, "8kun", enabled: true, PluginSourceUnavailableReason.None);
            AssertChanAdapter(plugins, "kohlchan", enabled: false, PluginSourceUnavailableReason.PluginDisabled);

            // Switch mutations are refused and never overwrite the damaged file.
            Assert.False(await host.SetChanSiteEnabledAsync("lainchan", true));
            Assert.False(await host.SetSourceSiteEnabledAsync("danbooru", true));
            Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(switchPath));

            // All local data remain readable even while switches are unreadable.
            await AssertLocalDataReadableAsync(host, local);
            Assert.Empty(restartTransport.Requests);
            await StopAndDisposeAsync(host);
            Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(switchPath));
        }
    }

    // -------------------------------------------------------------------------
    // 8. Pinned release, locally edited candidate, and moved bundle with rights
    //    resist silent Promotion/Demotion and resist --accept-bundled-plugins.
    // -------------------------------------------------------------------------
    [Fact]
    public async Task PinnedAndLocallyEditedCandidatesResistSilentPromotionDemotionAndAutoAccept()
    {
        Dictionary<string, PluginDescription> shipped = await CaptureShippedDescriptionsAsync();

        // Part A: Pinned bundled Booru (danbooru) and Chan (bbwchan) stay pinned across both
        // pure same-version Promotion (Experimental -> Unspecified) and Demotion (Unspecified -> Experimental).
        foreach (var (pinnedMaturity, targetMaturity) in new[]
        {
            (SourceMaturity.Experimental, SourceMaturity.Unspecified),
            (SourceMaturity.Unspecified, SourceMaturity.Experimental)
        })
        {
            using TempDirectory pinRoot = new();
            string pinProfile = Directory.CreateDirectory(Path.Combine(pinRoot.Path, "pin-profile")).FullName;
            string pinInstall = Directory.CreateDirectory(Path.Combine(pinRoot.Path, "install")).FullName;
            using ProfileLease lease = ProfileLease.Acquire(pinProfile);
            using SemaphoreSlim gate = new(1, 1);
            using DesktopPluginFixtures offline = new() { RejectAll = true };
            Config config = new() { DownloadPath = Path.Combine(pinRoot.Path, "media"), DownloadsPaused = true, AutomaticUpdateChecks = false };
            await using DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
            try
            {
                await using PluginSession session = new(pinProfile, lease, config, queue, Serilog.Core.Logger.None,
                    transportFactory: offline.Client, sourcePermissionCommitGate: gate);
                PluginProfileStore store = session.ProfileStore;

                (string PluginId, string Manifest, bool Enabled)[] pinnedCohort =
                [
                    (DanbooruPluginId, "MeowChan.Plugin.Danbooru.plugin.json", true),
                    (BbwChanPluginId, "MeowChan.Plugin.BbwChan.plugin.json", true)
                ];

                var initial = await StageCohortAsync(pinInstall, pinnedCohort, shipped, pinnedMaturity, "1.0.0");
                PluginProfileSnapshot state = await store.ApplyBundledStartupAsync(initial.Observations, initial.Proofs, [], 0);
                state = await store.SetEnabledAsync(BbwChanPluginId, true, state.Revision);
                // Pin both plugins to their established v1.0.0 build.
                state = await store.SelectRollbackAsync(DanbooruPluginId, state.Revision);
                state = await store.SelectRollbackAsync(BbwChanPluginId, state.Revision);
                state = await store.ApplyBundledStartupAsync(initial.Observations, initial.Proofs, [], state.Revision);

                string pinnedDanbooruExec = UpgradeProfileFixtureSupport.Plugin(state, DanbooruPluginId).Pinned!.ExecutionRevision;
                string pinnedBbwExec = UpgradeProfileFixtureSupport.Plugin(state, BbwChanPluginId).Pinned!.ExecutionRevision;

                // Same-version maturity flip (pure Promotion or Demotion) -> AutoAccept -> 2nd start.
                var rebuilt = await StageCohortAsync(pinInstall, pinnedCohort, shipped, targetMaturity, "1.0.0");
                state = await store.ApplyBundledStartupAsync(rebuilt.Observations, rebuilt.Proofs, [], state.Revision);
                AssertPinnedStayed(state, pinnedDanbooruExec, pinnedBbwExec);

                var repairs = await store.PreviewBundledRepairsAsync();
                foreach (string id in new[] { DanbooruPluginId, BbwChanPluginId })
                {
                    BundledCandidateRepair row = Assert.Single(repairs.Rows, item => item.PluginId == id);
                    Assert.Equal("pinned", row.BlockedReason);
                    Assert.False(row.CanConfirm);
                    Assert.False(row.CanReauthorize);
                    Assert.False(row.CanReviewChanges);
                }

                // Even --accept-bundled-plugins must NOT unpin a maturity-changed build.
                PluginProfileSnapshot afterAutoAccept = await session.AutoAcceptBundledPluginsAsync(
                    rebuilt.Observations, rebuilt.Proofs, state, CancellationToken.None);
                AssertPinnedStayed(afterAutoAccept, pinnedDanbooruExec, pinnedBbwExec);

                // Second start stays on the exact same pinned builds.
                state = await store.ApplyBundledStartupAsync(rebuilt.Observations, rebuilt.Proofs, [], afterAutoAccept.Revision);
                AssertPinnedStayed(state, pinnedDanbooruExec, pinnedBbwExec);
                Assert.Empty(offline.Requests);
            }
            finally { await queue.StopAllAsync(); }
        }

        // Part B: Locally compiled & edited fork from local-fork-plugin.cs.txt keeps its own
        // Experimental/Unknown classification and blocks with InstalledBuildChanged on in-place edit.
        using (TempDirectory forkRoot = new())
        {
            string forkProfile = Directory.CreateDirectory(Path.Combine(forkRoot.Path, "fork-profile")).FullName;
            string forkDownloads = Directory.CreateDirectory(Path.Combine(forkRoot.Path, "fork-downloads")).FullName;
            WriteExistingProfileSettings(forkProfile, forkDownloads);
            UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(forkProfile, forkDownloads);

            string pluginsDir = Directory.CreateDirectory(Path.Combine(forkProfile, "plugins")).FullName;
            string forkFile = Path.Combine(pluginsDir, "MaturityFork.cs");
            string template = ReadFixtureText("local-fork-plugin.cs.txt");
            await File.WriteAllTextAsync(forkFile, template.Replace("__REVISION_NOTE__", "v1", StringComparison.Ordinal), Utf8NoBom);

            string v1ExecutionRevision = string.Empty;
            for (int start = 0; start < 2; start++)
            {
                using DesktopPluginFixtures offline = new() { RejectAll = true };
                await using DesktopSessionHost host = await StartOfflineHostAsync(forkProfile, offline);
                PluginProfileSnapshot state = await host.Plugins!.ProfileStore.ReadAsync();
                PluginActivationSnapshot fork = UpgradeProfileFixtureSupport.Plugin(state, "fixture.local.maturityfork");
                Assert.True(fork.Enabled);
                Assert.NotNull(fork.Active);
                Assert.Null(fork.Problem);
                if (start == 0) v1ExecutionRevision = fork.Active!.ExecutionRevision;
                else Assert.Equal(v1ExecutionRevision, fork.Active!.ExecutionRevision);

                SourceMediaIntegrityPolicyView policy = Assert.Single(host.GetSourceMediaIntegrityPolicies(),
                    row => row.Snapshot.PluginOwnerId == "fixture.local.maturityfork" && row.Snapshot.SourceId == "maturityfork");
                Assert.Equal(SourceMaturity.Experimental, policy.Maturity);
                Assert.Equal(SourceWordingMaintenance.Unknown, policy.Classification?.Maintenance);
                Assert.Equal(SourceWordingMaturity.Experimental, policy.Classification?.Maturity);

                DownloadLinkResolution?[] links = await host.ReadDownloadLinkTargetsAsync(
                    ["https://maturityfork.invalid/demo/res/123.html"], CancellationToken.None);
                Assert.Equal(DownloadLinkState.Ready, links[0]!.State);
                Assert.Empty(offline.Requests);
                await StopAndDisposeAsync(host);
            }

            // Edit the local fork in place: even with acceptBundledPlugins=true it must stop with InstalledBuildChanged.
            await File.WriteAllTextAsync(forkFile, template.Replace("__REVISION_NOTE__", "v2", StringComparison.Ordinal), Utf8NoBom);
            using DesktopPluginFixtures restartTransport = new() { RejectAll = true };
            foreach (bool acceptBundled in new[] { true, false })
            {
                await using DesktopSessionHost host = await StartOfflineHostAsync(forkProfile, restartTransport, acceptBundledPlugins: acceptBundled);
                PluginProfileSnapshot state = await host.Plugins!.ProfileStore.ReadAsync();
                PluginActivationSnapshot fork = UpgradeProfileFixtureSupport.Plugin(state, "fixture.local.maturityfork");
                Assert.Null(fork.Active);
                Assert.Equal(v1ExecutionRevision, fork.LastGood?.ExecutionRevision);
                Assert.Equal(PluginActivationProblems.InstalledBuildChanged, fork.Problem);

                AssertChanAdapter(host.Plugins!, "maturityfork", enabled: false, PluginSourceUnavailableReason.NotActive);
                Assert.Empty(restartTransport.Requests);
                await StopAndDisposeAsync(host);
            }
        }

        // Part C: Relocated delivered bundle carrying an existing size/MD5 exception requires explicit reauthorization.
        using (TempDirectory moveRoot = new())
        {
            string moveProfile = Directory.CreateDirectory(Path.Combine(moveRoot.Path, "move-profile")).FullName;
            string installA = Directory.CreateDirectory(Path.Combine(moveRoot.Path, "install-a")).FullName;
            string installB = Directory.CreateDirectory(Path.Combine(moveRoot.Path, "install-b")).FullName;
            using SemaphoreSlim gate = new(1, 1);
            string[] restricted = ["capybarachan"];
            PluginProfileStore store = new(moveProfile, ExperimentalSourceActivationPolicy.InitiallyEnabled,
                () => restricted, gate);

            PluginDescription capy = shipped[CapybaraChanPluginId];
            var stagedA = await StageSyntheticBundleAsync(installA, "MeowChan.Plugin.CapybaraChan.plugin.json", capy);
            PluginProfileSnapshot state = await store.ApplyBundledStartupAsync([stagedA.Observation], [stagedA.Proof], restricted, 0);
            state = await store.SetEnabledAsync(CapybaraChanPluginId, true, state.Revision);

            // Move the manifest to a new install root with changed build: must NOT auto-follow while carrying rights.
            var stagedB = await StageSyntheticBundleAsync(installB, "MeowChan.Plugin.CapybaraChan.plugin.json",
                capy with { PluginVersion = "1.0.0" }, extraTag: "moved-build");
            PluginProfileSnapshot blocked = await store.ApplyBundledStartupAsync([stagedB.Observation], [stagedB.Proof], restricted, state.Revision);
            PluginActivationSnapshot capyBlocked = UpgradeProfileFixtureSupport.Plugin(blocked, CapybaraChanPluginId);
            Assert.Null(capyBlocked.Active);
            Assert.True(capyBlocked.Enabled);
            BundledCandidateRepair row = Assert.Single((await store.PreviewBundledRepairsAsync()).Rows,
                item => item.PluginId == CapybaraChanPluginId);
            Assert.True(row.CanReauthorize);
            Assert.False(row.CanConfirm);
            Assert.Equal("inherited-grants", row.BlockedReason);
        }

        static void AssertPinnedStayed(PluginProfileSnapshot snapshot, string danbooruExec, string bbwExec)
        {
            PluginActivationSnapshot dan = UpgradeProfileFixtureSupport.Plugin(snapshot, DanbooruPluginId);
            PluginActivationSnapshot bbw = UpgradeProfileFixtureSupport.Plugin(snapshot, BbwChanPluginId);
            Assert.Equal(danbooruExec, dan.Pinned?.ExecutionRevision);
            Assert.Equal(danbooruExec, dan.Active?.ExecutionRevision);
            Assert.Equal(bbwExec, bbw.Pinned?.ExecutionRevision);
            Assert.Equal(bbwExec, bbw.Active?.ExecutionRevision);
        }
    }

    // -------------------------------------------------------------------------
    // 9. Booru accounts keep Foreground & Watcher grants separate, Gelbooru
    //    watchers stay withheld, and same post ID ("42") stays isolated across
    //    danbooru / aibooru / konachan (catalog, tabs, favorites, ratings, labels, tags).
    // -------------------------------------------------------------------------
    [Fact]
    public async Task BooruAccountsKeepForegroundAndWatcherGrantsSeparateGelbooruWatchersWithheldAndSamePostIdIsolatedAcrossRestarts()
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "booru-profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "booru-downloads")).FullName;

        WriteExistingProfileSettings(profile, downloads);
        SeededLocalData local = await SeedLocalDataAsync(profile, downloads);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);

        InMemoryBooruSecretStore secretStore = new();

        // Start #1: enable aibooru, konachan, and gelbooru alongside danbooru; configure distinct account grants.
        using (DesktopPluginFixtures offline = new() { RejectAll = true })
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline, secretStore: secretStore);
            Assert.True(await host.SetSourceSiteEnabledAsync("aibooru", true));
            Assert.True(await host.SetSourceSiteEnabledAsync("konachan", true));
            Assert.True(await host.SetSourceSiteEnabledAsync("gelbooru", true));

            IReadOnlyList<BooruAccountManagement> accounts = host.Plugins!.GetBooruAccounts();
            BooruAccountManagement danAccount = Assert.Single(accounts, item => item.Source.SourceId == "danbooru");
            BooruAccountManagement aiAccount = Assert.Single(accounts, item => item.Source.SourceId == "aibooru");
            BooruAccountManagement gelAccount = Assert.Single(accounts, item => item.Source.SourceId == "gelbooru");

            // Danbooru: Foreground-only grant.
            Assert.Equal(BooruAccountState.Saved, (await danAccount.SaveAsync(
                new Dictionary<string, string> { ["login"] = "dan-user", ["api-key"] = "dan-fixture-key" }, CancellationToken.None)).State);
            BooruAccountChange danGrant = await danAccount.GrantAsync(BooruAccountGrant.Foreground, CancellationToken.None);
            Assert.Equal(BooruAccountState.Ready, danGrant.State);
            Assert.Equal(BooruAccountGrant.Foreground, danGrant.Grants);

            // AIBooru: both Foreground and Watcher grants (granted separately).
            Assert.Equal(BooruAccountState.Saved, (await aiAccount.SaveAsync(
                new Dictionary<string, string> { ["login"] = "ai-user", ["api-key"] = "ai-fixture-key" }, CancellationToken.None)).State);
            Assert.Equal(BooruAccountGrant.Foreground, (await aiAccount.GrantAsync(BooruAccountGrant.Foreground, CancellationToken.None)).Grants);
            BooruAccountChange aiGrant = await aiAccount.GrantAsync(BooruAccountGrant.Watcher, CancellationToken.None);
            Assert.Equal(BooruAccountState.Ready, aiGrant.State);
            Assert.Equal(BooruAccountGrant.Foreground | BooruAccountGrant.Watcher, aiGrant.Grants);

            // Gelbooru: Foreground grant succeeds, Watcher grant is refused (withheld).
            Assert.Equal(BooruAccountState.Saved, (await gelAccount.SaveAsync(
                new Dictionary<string, string> { ["api_key"] = "gel-fixture-key", ["user_id"] = "987654321" }, CancellationToken.None)).State);
            BooruAccountChange gelFg = await gelAccount.GrantAsync(BooruAccountGrant.Foreground, CancellationToken.None);
            Assert.Equal(BooruAccountState.Ready, gelFg.State);
            Assert.Equal(BooruAccountGrant.Foreground, gelFg.Grants);
            BooruAccountChange gelWatcherAttempt = await gelAccount.GrantAsync(BooruAccountGrant.Watcher, CancellationToken.None);
            Assert.Equal(BooruAccountState.ConfirmationRequired, gelWatcherAttempt.State);
            Assert.Equal(BooruAccountGrant.Foreground, (await gelAccount.StatusAsync(CancellationToken.None)).Grants);

            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }

        // Starts #2 and #3: verify account/watcher separation, Gelbooru watcher withholding,
        // changed ExecutionRevision confirmation fence, and same-post-ID ("42") isolation.
        using DesktopPluginFixtures restartTransport = new() { RejectAll = true };
        for (int restart = 0; restart < 2; restart++)
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, restartTransport, secretStore: secretStore);
            PluginSession plugins = host.Plugins!;

            await BooruTestSupport.WaitAsync(() =>
                new[] { "danbooru", "aibooru", "konachan", "gelbooru" }
                    .All(id => host.ActiveBooruServices.Any(service => service.Search.ProviderId == id)),
                "enabled Booru workbench services");

            // 1. Account states and Foreground vs Watcher separation (restartTransport via BindOperation).
            IReadOnlyList<BooruAccountManagement> accounts = plugins.GetBooruAccounts();
            BooruAccountManagement danAccount = Assert.Single(accounts, item => item.Source.SourceId == "danbooru");
            BooruAccountManagement aiAccount = Assert.Single(accounts, item => item.Source.SourceId == "aibooru");
            BooruAccountManagement gelAccount = Assert.Single(accounts, item => item.Source.SourceId == "gelbooru");

            BooruAccountStatus danStatus = await danAccount.StatusAsync(CancellationToken.None);
            Assert.Equal(BooruAccountState.Ready, danStatus.State);
            Assert.Equal(BooruAccountGrant.Foreground, danStatus.Grants);

            BooruAccountStatus aiStatus = await aiAccount.StatusAsync(CancellationToken.None);
            Assert.Equal(BooruAccountState.Ready, aiStatus.State);
            Assert.Equal(BooruAccountGrant.Foreground | BooruAccountGrant.Watcher, aiStatus.Grants);

            BooruAccountStatus gelStatus = await gelAccount.StatusAsync(CancellationToken.None);
            Assert.Equal(BooruAccountState.Ready, gelStatus.State);
            Assert.Equal(BooruAccountGrant.Foreground, gelStatus.Grants);

            AssertAccountOperationAttempt(plugins.BooruSources["danbooru"], isWatcher: false, expectedCanAttempt: true);
            AssertAccountOperationAttempt(plugins.BooruSources["danbooru"], isWatcher: true, expectedCanAttempt: false);
            AssertAccountOperationAttempt(plugins.BooruSources["aibooru"], isWatcher: false, expectedCanAttempt: true);
            AssertAccountOperationAttempt(plugins.BooruSources["aibooru"], isWatcher: true, expectedCanAttempt: true);
            AssertAccountOperationAttempt(plugins.BooruSources["gelbooru"], isWatcher: false, expectedCanAttempt: true);
            AssertGelbooruWatcherBindRefused(plugins.BooruSources["gelbooru"]);

            // A rebuilt plugin build (different ExecutionRevision) requires fresh confirmation rather than reusing old consent.
            BooruAccountScope rebuiltDanScope = Assert.IsType<BooruAccountScope>(
                PluginSession.CreateBooruAccountScope(DanbooruPluginId, "rebuilt-exec-rev", danAccount.Source));
            Assert.Equal(BooruAccountState.ConfirmationRequired,
                (await plugins.LocalBooruAccounts!.GetStatusAsync(rebuiltDanScope, danAccount.Descriptor, CancellationToken.None)).State);

            // 2. Gelbooru watchers remain withheld (even if Maturity flips between Experimental and Unspecified).
            BooruProviderBinding gelBinding = plugins.BooruSources["gelbooru"];
            Assert.True(gelBinding.SupportsWatchers);
            Assert.True(gelBinding.WatchersWithheld);
            Assert.False(gelBinding.RunsWatchers);
            BooruProviderBinding promotedGelBinding = new(
                gelBinding.Source with { Maturity = SourceMaturity.Unspecified },
                gelBinding.Services, gelBinding.Transport, new RequestPolicyState(),
                gelBinding.GetWorkerAsync, gelBinding.IsEnabled);
            Assert.True(promotedGelBinding.WatchersWithheld);
            Assert.False(promotedGelBinding.RunsWatchers);

            BooruWorkbenchServices gelServices = Assert.Single(host.ActiveBooruServices, item => item.Search.ProviderId == "gelbooru");
            Assert.True(gelServices.WatchersWithheld);
            Assert.False(gelServices.CanCreateWatchers);
            Assert.True(gelServices.Watchers.IsWithheld);
            IReadOnlyList<BooruWatcherView> gelWatchers = await gelServices.Watchers.ListAsync(CancellationToken.None);
            BooruWatcherView parkedGel = Assert.Single(gelWatchers);
            Assert.Equal("watcher-gelbooru", parkedGel.WatcherId);
            Assert.Equal("scenery", parkedGel.Query);
            BooruWatcherCommandResult createRejected = await gelServices.Watchers.CreateAsync("scenery", CancellationToken.None);
            Assert.Equal((BooruWatcherCommandStatus.Rejected, BooruCodes.SourceWithheld), (createRejected.Status, createRejected.Code));
            BooruWatcherCommandResult checkRejected = await gelServices.Watchers.CheckNowAsync(parkedGel.WatcherId, CancellationToken.None);
            Assert.Equal((BooruWatcherCommandStatus.Rejected, BooruCodes.SourceWithheld), (checkRejected.Status, checkRejected.Code));

            // 3. Same post ID "42" under danbooru, aibooru, and konachan stays strictly isolated in
            //    catalog, saved tabs, verified originals, favorites, ratings, labels, and private tags.
            await AssertLocalDataReadableAsync(host, local);
            Assert.Empty(restartTransport.Requests);
            await StopAndDisposeAsync(host);
        }

        static void AssertAccountOperationAttempt(BooruProviderBinding binding, bool isWatcher, bool expectedCanAttempt)
        {
            using BooruJob job = binding.Services.OpenJob();
            try
            {
                PluginOperationContext context = binding.Services.BindOperation(job.Operation,
                    new BooruSearchRequest(binding.Source.SourceId, "cat", 1, 10), binding.Source, CancellationToken.None, isWatcher: isWatcher);
                BooruAccountBinding.Operation op = Assert.IsType<BooruAccountBinding.Operation>(context.BooruCall!.Account);
                Assert.Equal(expectedCanAttempt, op.CanAttempt);
            }
            finally { binding.Services.CloseJob(job); }
        }

        static void AssertGelbooruWatcherBindRefused(BooruProviderBinding binding)
        {
            using BooruJob job = binding.Services.OpenJob();
            try
            {
                Assert.Throws<BooruAccountRequiredException>(() => binding.Services.BindOperation(job.Operation,
                    new BooruSearchRequest(binding.Source.SourceId, "scenery", 1, 10), binding.Source, CancellationToken.None, isWatcher: true));
            }
            finally { binding.Services.CloseJob(job); }
        }
    }

    // -------------------------------------------------------------------------
    // 10. Failed grant save leaves durable enabled-without-grant state across
    //     process restart and supports explicit retry & explicit later grant.
    // -------------------------------------------------------------------------
    [Theory]
    [InlineData(BbwChanPluginId, "bbwchan", "https://bbw-chan.link/demo/res/123.html")]
    [InlineData(KohlchanPluginId, "kohlchan", "https://kohlchan.net/demo/res/123.html")]
    public async Task FailedGrantSaveRetainsDurableEnableWithoutGrantAcrossRestartAndSupportsExplicitRetry(
        string pluginId, string sourceId, string threadUrl)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "grant-fail-profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "grant-fail-downloads")).FullName;

        WriteExistingProfileSettings(profile, downloads);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);

        string settingsPath = Path.Combine(profile, "settings.json");
        string retainedSettings = settingsPath + ".retained";
        ExperimentalSourceActivationTarget staleRetryFromSessionOne;

        // Session #1: block settings.json persistence during ActivateAndAllowExperimentalSourceAsync -> GrantFailed.
        using (DesktopPluginFixtures offline = new() { RejectAll = true })
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);

            ExperimentalSourceActivationProjection projection = await host.ProjectExperimentalSourceActivationAsync(threadUrl);
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, projection.Status);
            ExperimentalSourceActivationTarget target = Assert.IsType<ExperimentalSourceActivationTarget>(projection.Target);
            Assert.Equal((pluginId, sourceId, true, false, false),
                (target.PluginOwnerId, target.SourceId, target.RequestsMismatchPermission, target.IsEnabled, target.IsGranted));

            File.Move(settingsPath, retainedSettings);
            Directory.CreateDirectory(settingsPath);
            ExperimentalSourceActivationResult failed;
            try
            {
                failed = await host.ActivateAndAllowExperimentalSourceAsync(target).WaitAsync(Deadline);
            }
            finally
            {
                Directory.Delete(settingsPath);
                File.Move(retainedSettings, settingsPath);
            }

            Assert.Equal(ExperimentalSourceActivationStatus.GrantFailed, failed.Status);
            Assert.True(failed.ActualState!.IsEnabled);
            Assert.True(failed.ActualState.IsActive);
            Assert.False(failed.ActualState.IsGranted);
            Assert.False(failed.ActualState.IsEffective);
            staleRetryFromSessionOne = Assert.IsType<ExperimentalSourceActivationTarget>(failed.RetryTarget);
            Assert.True(staleRetryFromSessionOne.IsEnabled);
            Assert.False(staleRetryFromSessionOne.IsGranted);

            // Also verify in-session explicit retry succeeds on a second source (capybarachan).
            ExperimentalSourceActivationTarget capyTarget = Assert.IsType<ExperimentalSourceActivationTarget>(
                (await host.ProjectExperimentalSourceActivationAsync("https://capybarachan.org/demo/res/123.html")).Target);
            File.Move(settingsPath, retainedSettings);
            Directory.CreateDirectory(settingsPath);
            ExperimentalSourceActivationResult capyFailed;
            try
            {
                capyFailed = await host.ActivateAndAllowExperimentalSourceAsync(capyTarget).WaitAsync(Deadline);
            }
            finally
            {
                Directory.Delete(settingsPath);
                File.Move(retainedSettings, settingsPath);
            }
            Assert.Equal(ExperimentalSourceActivationStatus.GrantFailed, capyFailed.Status);
            ExperimentalSourceActivationResult capyRetried = await host.ActivateAndAllowExperimentalSourceAsync(capyFailed.RetryTarget!)
                .WaitAsync(Deadline);
            Assert.Equal(ExperimentalSourceActivationStatus.Succeeded, capyRetried.Status);
            Assert.True(capyRetried.ActualState!.IsEffective);

            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }

        // Session #2: durable partial state survived restart (enabled without grant, no silent re-grant).
        using (DesktopPluginFixtures offline = new() { RejectAll = true })
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);

            AssertPolicyState(host, pluginId, sourceId, isActive: true, isGranted: false, effectiveMismatch: false);
            AssertPolicyState(host, CapybaraChanPluginId, "capybarachan", isActive: true, isGranted: true, effectiveMismatch: true);

            // Stale RetryTarget from the closed session is rejected.
            Assert.Equal(ExperimentalSourceActivationStatus.StaleTarget,
                (await host.ActivateAndAllowExperimentalSourceAsync(staleRetryFromSessionOne)).Status);

            // URL projection observes active-strict state (NotRequired, IsGranted=false) and never silently grants.
            ExperimentalSourceActivationProjection activeStrict = await host.ProjectExperimentalSourceActivationAsync(threadUrl);
            Assert.Equal(ExperimentalSourceActivationProjectionStatus.NotRequired, activeStrict.Status);
            Assert.True(activeStrict.Target!.IsEnabled);
            Assert.False(activeStrict.Target.IsGranted);

            // Explicit grant in the restarted session succeeds and persists cleanly.
            SourceMediaIntegrityPolicyView view = Assert.Single(host.GetSourceMediaIntegrityPolicies(),
                row => row.Snapshot.PluginOwnerId == pluginId && row.Snapshot.SourceId == sourceId);
            await host.SetSourceMediaIntegrityPermissionAsync(pluginId, sourceId, true, view.Snapshot.Revision);
            AssertPolicyState(host, pluginId, sourceId, isActive: true, isGranted: true, effectiveMismatch: true);

            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }

        // Session #3: explicit grant persists across another restart.
        using (DesktopPluginFixtures offline = new() { RejectAll = true })
        {
            await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);
            AssertPolicyState(host, pluginId, sourceId, isActive: true, isGranted: true, effectiveMismatch: true);
            AssertPolicyState(host, CapybaraChanPluginId, "capybarachan", isActive: true, isGranted: true, effectiveMismatch: true);
            Assert.Empty(offline.Requests);
            await StopAndDisposeAsync(host);
        }
    }

    // -------------------------------------------------------------------------
    // 11. Raw SourceMaturity SDK serialization contract & full Booru family
    //     Promotion -> 2nd start -> Demotion -> 2nd start lifecycle (enabled & disabled).
    // -------------------------------------------------------------------------
    [Fact]
    public async Task RawDeclarationMaturityAndFullPromotionDemotionLifecycleRoundTripCleanly()
    {
        // Wire contract: raw enum values stay stable while shipped binaries stay unchanged.
        Assert.Equal(0, (int)SourceMaturity.Unspecified);
        Assert.Equal(1, (int)SourceMaturity.Experimental);

        Dictionary<string, PluginDescription> shipped = await CaptureShippedDescriptionsAsync();

        // SdkJson round-trip preserves explicit Maturity string tokens for both values.
        SourceDescription danbooruSource = shipped[DanbooruPluginId].Sources.Single(source => source.SourceId == "danbooru");
        foreach (SourceMaturity maturity in new[] { SourceMaturity.Unspecified, SourceMaturity.Experimental })
        {
            SourceDescription copy = danbooruSource with { Maturity = maturity };
            byte[] json = SdkJson.Serialize(copy);
            Assert.Contains($"\"maturity\":\"{maturity}\"", Encoding.UTF8.GetString(json), StringComparison.Ordinal);
            SourceDescription restored = SdkJson.Deserialize<SourceDescription>(json);
            Assert.Equal(maturity, restored.Maturity);
        }

        // Non-widening declaration check accepts Promotion & Demotion, rejects any widening.
        PluginDescription danExp = WithMaturity(shipped[DanbooruPluginId], SourceMaturity.Experimental, "1.0.0");
        PluginDescription danStable = WithMaturity(shipped[DanbooruPluginId], SourceMaturity.Unspecified, "1.0.1");
        Assert.True(BundledCandidateMigration.IsNonWideningDescriptionChange(danExp, danStable));
        Assert.True(BundledCandidateMigration.IsNonWideningDescriptionChange(danStable, danExp));

        PluginDescription widenedHost = danStable with
        {
            Sources = danStable.Sources.Select(source => source.SourceId == "danbooru"
                ? source with { HttpHosts = [.. source.HttpHosts, new HttpHostDeclaration("extra.invalid", HttpHostPurpose.OriginalMedia)] }
                : source).ToArray()
        };
        Assert.False(BundledCandidateMigration.IsNonWideningDescriptionChange(danExp, widenedHost));

        PluginDescription bbwExp = WithMaturity(shipped[BbwChanPluginId], SourceMaturity.Experimental, "1.0.0");
        PluginDescription bbwStable = WithMaturity(shipped[BbwChanPluginId], SourceMaturity.Unspecified, "1.0.1");
        Assert.True(BundledCandidateMigration.IsNonWideningDescriptionChange(bbwExp, bbwStable));
        Assert.True(BundledCandidateMigration.IsNonWideningDescriptionChange(bbwStable, bbwExp));
        PluginDescription widenedCapability = bbwStable with
        {
            Sources = [bbwStable.Sources[0] with { Capabilities = bbwStable.Sources[0].Capabilities | SourceCapabilities.Previews }]
        };
        Assert.False(BundledCandidateMigration.IsNonWideningDescriptionChange(bbwExp, widenedCapability));

        // Full Booru family lifecycle: Initial -> Promotion -> 2nd start -> Demotion -> 2nd start.
        // Enabled families (danbooru, e621, gelbooru02, philomena) transition cleanly in both directions;
        // a disabled family (moebooru) is NEVER silently enabled and stays inactive with LastGood retained.
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "booru-lifecycle")).FullName;
        string install = Directory.CreateDirectory(Path.Combine(root.Path, "install")).FullName;
        using SemaphoreSlim gate = new(1, 1);
        PluginProfileStore store = new(profile, ExperimentalSourceActivationPolicy.InitiallyEnabled,
            static () => Array.Empty<string>(), gate);

        (string PluginId, string Manifest, bool Enabled)[] booruCohort =
        [
            (DanbooruPluginId, "MeowChan.Plugin.Danbooru.plugin.json", true),
            (E621PluginId, "MeowChan.Plugin.E621.plugin.json", true),
            (GelbooruPluginId, "MeowChan.Plugin.Gelbooru02.plugin.json", true),
            (PhilomenaPluginId, "MeowChan.Plugin.Philomena.plugin.json", true),
            (MoebooruPluginId, "MeowChan.Plugin.Moebooru.plugin.json", false)
        ];

        var initial = await StageCohortBumpedAsync(install, booruCohort, shipped, SourceMaturity.Experimental, patchOffset: 0);
        PluginProfileSnapshot state = await store.ApplyBundledStartupAsync(initial.Observations, initial.Proofs, [], 0);
        state = await store.SetEnabledAsync(MoebooruPluginId, false, state.Revision);
        string disabledMoebooruInitialExec = UpgradeProfileFixtureSupport.Plugin(state, MoebooruPluginId).Active!.ExecutionRevision;

        foreach (var (maturity, patchOffset) in new[]
        {
            (SourceMaturity.Unspecified, 1),
            (SourceMaturity.Experimental, 2)
        })
        {
            var staged = await StageCohortBumpedAsync(install, booruCohort, shipped, maturity, patchOffset);
            state = await store.ApplyBundledStartupAsync(staged.Observations, staged.Proofs, [], state.Revision);

            foreach (var entry in booruCohort.Where(item => item.Enabled))
            {
                PluginActivationSnapshot plugin = UpgradeProfileFixtureSupport.Plugin(state, entry.PluginId);
                Assert.True(plugin.Enabled, entry.PluginId);
                Assert.NotNull(plugin.Active);
                Assert.Null(plugin.Problem);
                Assert.Equal(staged.Proofs.Single(proof => proof.PluginId == entry.PluginId).ExecutionRevision,
                    plugin.Active!.ExecutionRevision);
                Assert.All(plugin.Active.Description.Sources, source => Assert.Equal(maturity, source.Maturity));
            }

            // Disabled Moebooru must NEVER silently activate or flip Enabled=true.
            PluginActivationSnapshot moebooru = UpgradeProfileFixtureSupport.Plugin(state, MoebooruPluginId);
            Assert.False(moebooru.Enabled);
            Assert.Null(moebooru.Active);
            Assert.Equal(disabledMoebooruInitialExec, moebooru.LastGood?.ExecutionRevision);
            Assert.Equal(PluginActivationProblems.ExecutableChanged, moebooru.Problem);

            // Second start at the same build is a no-op with zero revision bump.
            long revision = state.Revision;
            state = await store.ApplyBundledStartupAsync(staged.Observations, staged.Proofs, [], state.Revision);
            Assert.Equal(revision, state.Revision);
        }
    }

    // -------------------------------------------------------------------------
    // Helpers & Fixture Materialization
    // -------------------------------------------------------------------------

    private sealed record SeededLocalData(
        string ChanThreadDirectory,
        byte[] ChanOriginalBytes,
        FavoriteAssetKey ChanFavoriteKey,
        FavoriteAssetKey Danbooru42FavoriteKey,
        FavoriteAssetKey AIBooru42FavoriteKey,
        FavoriteAssetKey Konachan42FavoriteKey,
        byte[] Danbooru42Bytes,
        byte[] AIBooru42Bytes,
        byte[] Konachan42Bytes);

    private static string FixtureDirectory([CallerFilePath] string sourcePath = "")
    {
        if (!string.IsNullOrEmpty(sourcePath))
        {
            string candidate = Path.Combine(Path.GetDirectoryName(sourcePath)!, "Fixtures", "SourceMaturityUpgrade");
            if (Directory.Exists(candidate)) return candidate;
        }
        string? directory = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(directory))
        {
            string direct = Path.Combine(directory, "Fixtures", "SourceMaturityUpgrade");
            if (Directory.Exists(direct)) return direct;
            string nested = Path.Combine(directory, "tests", "MeowChan.DesktopTests", "Fixtures", "SourceMaturityUpgrade");
            if (Directory.Exists(nested)) return nested;
            directory = Path.GetDirectoryName(directory);
        }
        throw new DirectoryNotFoundException("Could not locate SourceMaturityUpgrade fixture directory.");
    }

    private static string ReadFixtureText(string fileName) =>
        File.ReadAllText(Path.Combine(FixtureDirectory(), fileName), Encoding.UTF8);

    private static byte[] ReadFixtureBytes(string fileName) =>
        File.ReadAllBytes(Path.Combine(FixtureDirectory(), fileName));

    private static void WriteExistingProfileSettings(string profile, string downloadPath,
        params SourceMediaIntegrityPermission[] permissions)
    {
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(downloadPath);
        string json = ReadFixtureText("settings-existing-profile.json")
            .Replace("\"__DOWNLOAD_PATH__\"", JsonSerializer.Serialize(Path.GetFullPath(downloadPath)), StringComparison.Ordinal);
        if (permissions.Length > 0)
        {
            JsonObject root = JsonNode.Parse(json)!.AsObject();
            JsonObject map = new();
            foreach (SourceMediaIntegrityPermission permission in permissions)
            {
                string key = SourceMediaIntegrityPermission.CreateKey(permission.PluginOwnerId, permission.SourceId);
                map[key] = JsonSerializer.SerializeToNode(permission);
            }
            root["SourceMediaIntegrityPermissions"] = map;
            json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        File.WriteAllText(Path.Combine(profile, "settings.json"), json, Utf8NoBom);
    }

    private static async Task<SeededLocalData> SeedLocalDataAsync(string profile, string downloads)
    {
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(downloads);

        // 1. Ready Booru content profile so local Booru posts/favorites stay visible offline.
        await File.WriteAllTextAsync(Path.Combine(profile, BooruContentProfileStore.FileName),
            ReadFixtureText("booru-content-ready.json"), Utf8NoBom);

        // 2. Chan archived thread (4chan /g/ 901) + verified original manifest.
        byte[] chanBytes = ReadFixtureBytes("sample-chan-original.png");
        string chanDir = StorageLayout.GetThreadDirectory(Path.GetFullPath(downloads),
            SeededChanThreadId.Source, SeededChanThreadId.Board, SeededChanThreadId.Thread!);
        MediaAssetReference chanAsset = await WriteMediaOriginalManifestAsync(
            chanDir, "chan-901-0", "sample-chan-original.png",
            "https://i.4cdn.org/g/sample-chan-original.png", chanBytes);

        // 3. Three distinct Booru originals sharing post ID "42" under danbooru, aibooru, and konachan.
        byte[] danBytes = ReadFixtureBytes("sample-danbooru-42.png");
        byte[] aiBytes = ReadFixtureBytes("sample-aibooru-42.png");
        byte[] konaBytes = ReadFixtureBytes("sample-konachan-42.png");

        string danDir = Path.Combine(Path.GetFullPath(downloads), "booru", "danbooru", "42");
        string aiDir = Path.Combine(Path.GetFullPath(downloads), "booru", "aibooru", "42");
        string konaDir = Path.Combine(Path.GetFullPath(downloads), "booru", "konachan", "42");

        MediaAssetReference danAsset = await WriteMediaOriginalManifestAsync(
            danDir, BooruMediaKey.Original(DanbooruPost42).StorageId, "danbooru-42.png",
            "https://cdn.donmai.us/original/cc/a3/danbooru-42.png", danBytes);
        MediaAssetReference aiAsset = await WriteMediaOriginalManifestAsync(
            aiDir, BooruMediaKey.Original(AIBooruPost42).StorageId, "aibooru-42.png",
            "https://cdn.aibooru.download/original/37/2b/aibooru-42.png", aiBytes);
        MediaAssetReference konaAsset = await WriteMediaOriginalManifestAsync(
            konaDir, BooruMediaKey.Original(KonachanPost42).StorageId, "konachan-42.png",
            "https://konachan.com/image/konachan-42.png", konaBytes);

        // 4. Schema 2 Booru catalog linking all three post-"42" assets + parked Danbooru & Gelbooru watchers.
        string catalogJson = ReadFixtureText("booru-catalog-same-id-and-gelbooru.json")
            .Replace("__DANBOORU_42_ASSET_ID__", danAsset.AssetId, StringComparison.Ordinal)
            .Replace("\"__DANBOORU_42_PATH__\"", JsonSerializer.Serialize(Path.Combine(danDir, "danbooru-42.png")), StringComparison.Ordinal)
            .Replace("__AIBOORU_42_ASSET_ID__", aiAsset.AssetId, StringComparison.Ordinal)
            .Replace("\"__AIBOORU_42_PATH__\"", JsonSerializer.Serialize(Path.Combine(aiDir, "aibooru-42.png")), StringComparison.Ordinal)
            .Replace("__KONACHAN_42_ASSET_ID__", konaAsset.AssetId, StringComparison.Ordinal)
            .Replace("\"__KONACHAN_42_PATH__\"", JsonSerializer.Serialize(Path.Combine(konaDir, "konachan-42.png")), StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(profile, BooruCatalogStore.FileName), catalogJson, Utf8NoBom);

        // 5. Saved Booru search tabs (version 3) with separate tabs for danbooru#42, aibooru#42, konachan, gelbooru#103.
        await File.WriteAllTextAsync(Path.Combine(profile, BooruTabDocument.FileName),
            ReadFixtureText("booru-search-tabs-same-id.json"), Utf8NoBom);

        // 6. Archive catalog + Favorites + Ratings & Colour Labels + Private Tags under ProfileLease.
        FavoriteAssetKey chanFavKey = FavoriteAssetKey.From(SeededChanThreadId, chanAsset);
        FavoriteAssetKey danFavKey = FavoriteAssetKey.From(BooruMediaIdentity.Thread(DanbooruPost42), danAsset);
        FavoriteAssetKey aiFavKey = FavoriteAssetKey.From(BooruMediaIdentity.Thread(AIBooruPost42), aiAsset);
        FavoriteAssetKey konaFavKey = FavoriteAssetKey.From(BooruMediaIdentity.Thread(KonachanPost42), konaAsset);

        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            await using (ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile, lease))
            {
                await archive.RegisterThreadAsync(new ArchiveThreadRegistration(
                    SeededChanThreadId, SeededChanThreadUrl, "Maturity Upgrade Chan Thread",
                    chanDir, CaptureEnabled: true, ThreadSourceState.Active));
                CapturedAttachment attachment = new(
                    Position: 0, MediaId: "chan-901-0", Variant: "original",
                    Url: "https://i.4cdn.org/g/sample-chan-original.png",
                    OriginalFileName: "sample-chan-original.png",
                    PlannedPath: Path.Combine(chanDir, "sample-chan-original.png"),
                    ExpectedSize: chanBytes.LongLength,
                    ExpectedMd5: Convert.ToBase64String(MD5.HashData(chanBytes)))
                { Width = 7, Height = 4 };
                CapturedPost post = new(
                    PostId: "901", Ordinal: 0,
                    Fields: PostFieldPresence.PostedAt | PostFieldPresence.Subject | PostFieldPresence.Html | PostFieldPresence.Attachments,
                    PostedAt: new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.Zero),
                    Subject: "Maturity Upgrade Chan Thread",
                    Html: "<p>Archived offline fixture</p>",
                    Attachments: [attachment]);
                await archive.CaptureAsync(new CapturedThreadSnapshot(
                    SeededChanThreadId, SeededChanThreadUrl, "Maturity Upgrade Chan Thread",
                    ThreadSourceState.Active, new DateTimeOffset(2026, 11, 15, 9, 5, 0, TimeSpan.Zero),
                    chanDir, [post]));
            }

            FavoriteStore favorites = new(profile, lease);
            Assert.True(favorites.SetFavorite(FavoriteStore.From(SeededChanThreadId, chanAsset), true));
            Assert.True(favorites.SetFavorite(FavoriteStore.From(BooruMediaIdentity.Thread(DanbooruPost42), danAsset), true));
            Assert.True(favorites.SetFavorite(FavoriteStore.From(BooruMediaIdentity.Thread(AIBooruPost42), aiAsset), true));
            Assert.True(favorites.SetFavorite(FavoriteStore.From(BooruMediaIdentity.Thread(KonachanPost42), konaAsset), true));

            MediaRatingStore ratings = new(profile, lease);
            Assert.True(ratings.Set(chanFavKey, 2).Changed);
            Assert.True(ratings.Set(danFavKey, 5).Changed);
            Assert.True(ratings.Set(aiFavKey, 4).Changed);
            Assert.True(ratings.Set(konaFavKey, 3).Changed);
            Assert.True(ratings.SetLabel(chanFavKey, MediaLabelColors.Yellow).Changed);
            Assert.True(ratings.SetLabel(danFavKey, MediaLabelColors.Red).Changed);
            Assert.True(ratings.SetLabel(aiFavKey, MediaLabelColors.Blue).Changed);
            Assert.True(ratings.SetLabel(konaFavKey, MediaLabelColors.Green).Changed);

            PrivateTagStore tags = new(profile, lease);
            TagId chanTag = tags.Define("chan-archive").Tag;
            TagId danTag = tags.Define("dan-only").Tag;
            TagId aiTag = tags.Define("ai-only").Tag;
            TagId konaTag = tags.Define("kona-only").Tag;
            tags.SetThread(chanTag, SeededChanThreadId, true);
            tags.SetThread(danTag, BooruMediaIdentity.Thread(DanbooruPost42), true);
            tags.SetThread(aiTag, BooruMediaIdentity.Thread(AIBooruPost42), true);
            tags.SetThread(konaTag, BooruMediaIdentity.Thread(KonachanPost42), true);
        }

        return new SeededLocalData(chanDir, chanBytes, chanFavKey, danFavKey, aiFavKey, konaFavKey,
            danBytes, aiBytes, konaBytes);
    }

    private static async Task<MediaAssetReference> WriteMediaOriginalManifestAsync(
        string directory, string mediaIdentifier, string fileName, string sourceUrl, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, fileName), bytes);
        string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        string md5 = Convert.ToBase64String(MD5.HashData(bytes));
        await File.WriteAllTextAsync(Path.Combine(directory, MediaStore.ManifestFileName), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object>
            {
                [fileName] = new
                {
                    MediaIdentifier = mediaIdentifier,
                    Variant = "original",
                    SourceUrl = sourceUrl,
                    FileName = fileName,
                    OriginalFileName = fileName,
                    Length = bytes.Length,
                    Sha256 = sha256,
                    Md5 = md5
                }
            }
        }), Utf8NoBom);
        return (await MediaAssetReader.OpenAsync(directory)).GetPage().Single();
    }

    private static async Task AssertLocalDataReadableAsync(DesktopSessionHost host, SeededLocalData local)
    {
        // Archive & verified Chan original bytes.
        await using (ArchiveReader reader = await host.OpenArchiveReaderAsync())
        {
            ArchivedThreadView archived = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(SeededChanThreadId));
            Assert.Equal("Maturity Upgrade Chan Thread", archived.Summary.Title);
            Assert.Single(archived.GetPosts());
        }
        MediaAssetSnapshot chanManifest = await MediaAssetReader.OpenAsync(local.ChanThreadDirectory);
        MediaAssetReference chanAsset = Assert.Single(chanManifest.GetPage());
        await using (Stream verified = await chanManifest.OpenVerifiedReadAsync(chanAsset.AssetId))
        {
            using MemoryStream copy = new();
            await verified.CopyToAsync(copy);
            Assert.Equal(local.ChanOriginalBytes, copy.ToArray());
        }

        // Booru catalog: post #42 isolated across danbooru, aibooru, konachan + both paused watchers.
        BooruCatalogSnapshot catalog = Assert.IsType<BooruCatalogSnapshot>(host.ReadBooruCatalog());
        BooruPostRecord danRecord = Assert.IsType<BooruPostRecord>(catalog.VisiblePost(DanbooruPost42));
        BooruPostRecord aiRecord = Assert.IsType<BooruPostRecord>(catalog.VisiblePost(AIBooruPost42));
        BooruPostRecord konaRecord = Assert.IsType<BooruPostRecord>(catalog.VisiblePost(KonachanPost42));
        Assert.Equal("cat_ears", Assert.Single(danRecord.Post.Tags).Name);
        Assert.Equal("blue_sky", Assert.Single(aiRecord.Post.Tags).Name);
        Assert.Equal("forest", Assert.Single(konaRecord.Post.Tags).Name);
        Assert.Equal(3, new[] { danRecord.LocalAssetId, aiRecord.LocalAssetId, konaRecord.LocalAssetId }
            .Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(new[] { "watcher-danbooru", "watcher-gelbooru" },
            catalog.Watchers.Select(watcher => watcher.WatcherId).Order(StringComparer.Ordinal));

        // Saved Booru search tabs restore without collapsing same post ID "42".
        BooruSearchTabStore tabStore = new(host.ProfileLeaseForTests);
        BooruSearchTabState tabs = Assert.IsType<BooruSearchTabState>(tabStore.Read(migrateLegacy: false));
        Assert.Equal(1, tabs.ActiveIndex);
        Assert.Equal(4, tabs.Tabs.Length);
        Assert.Equal(("danbooru", "42"), (tabs.Tabs[0]!.Source, tabs.Tabs[0]!.PostId));
        Assert.Equal(("aibooru", "42"), (tabs.Tabs[1]!.Source, tabs.Tabs[1]!.PostId));
        Assert.Equal(("konachan", "forest"), (tabs.Tabs[2]!.Source, tabs.Tabs[2]!.Query));
        Assert.Equal(("gelbooru", "103"), (tabs.Tabs[3]!.Source, tabs.Tabs[3]!.PostId));

        // Favorites resolve all 4 distinct verified originals (including disabled Booru sources).
        Assert.Equal(4, host.GetFavorites().Count);
        FavoriteResolutionSnapshot resolved = await host.ResolveFavoriteAssetsAsync();
        Assert.Equal(4, resolved.Available.Count);
        Assert.Empty(resolved.Missing);
        Assert.Contains(resolved.Available, item => item.Key == local.ChanFavoriteKey);
        await AssertVerifiedFavoriteBytesAsync(resolved, local.Danbooru42FavoriteKey, local.Danbooru42Bytes);
        await AssertVerifiedFavoriteBytesAsync(resolved, local.AIBooru42FavoriteKey, local.AIBooru42Bytes);
        await AssertVerifiedFavoriteBytesAsync(resolved, local.Konachan42FavoriteKey, local.Konachan42Bytes);

        // Ratings and colour labels stay isolated per source even for identical post ID "42".
        Assert.Equal(2, host.GetMediaRating(local.ChanFavoriteKey));
        Assert.Equal(5, host.GetMediaRating(local.Danbooru42FavoriteKey));
        Assert.Equal(4, host.GetMediaRating(local.AIBooru42FavoriteKey));
        Assert.Equal(3, host.GetMediaRating(local.Konachan42FavoriteKey));
        Assert.Equal(MediaLabelColors.Yellow, host.GetMediaLabel(local.ChanFavoriteKey));
        Assert.Equal(MediaLabelColors.Red, host.GetMediaLabel(local.Danbooru42FavoriteKey));
        Assert.Equal(MediaLabelColors.Blue, host.GetMediaLabel(local.AIBooru42FavoriteKey));
        Assert.Equal(MediaLabelColors.Green, host.GetMediaLabel(local.Konachan42FavoriteKey));

        // Private tags stay isolated across Chan and the three post-"42" Booru threads.
        PrivateTagLoadSnapshot tagLoad = host.GetPrivateTagSnapshot();
        Assert.Equal(PrivateTagLoadState.Ready, tagLoad.State);
        PrivateTagStoreSnapshot tagSnapshot = Assert.IsType<PrivateTagStoreSnapshot>(tagLoad.Snapshot);
        AssertThreadHasOnlyTag(tagSnapshot, SeededChanThreadId, "chan-archive");
        AssertThreadHasOnlyTag(tagSnapshot, BooruMediaIdentity.Thread(DanbooruPost42), "dan-only");
        AssertThreadHasOnlyTag(tagSnapshot, BooruMediaIdentity.Thread(AIBooruPost42), "ai-only");
        AssertThreadHasOnlyTag(tagSnapshot, BooruMediaIdentity.Thread(KonachanPost42), "kona-only");
    }

    private static async Task AssertVerifiedFavoriteBytesAsync(FavoriteResolutionSnapshot resolved, FavoriteAssetKey key, byte[] expectedBytes)
    {
        FavoriteExportAsset asset = Assert.Single(resolved.Available, item => item.Key == key);
        await using Stream verified = await asset.Manifest.OpenVerifiedReadAsync(asset.AssetId);
        using MemoryStream copy = new();
        await verified.CopyToAsync(copy);
        Assert.Equal(expectedBytes, copy.ToArray());
    }

    private static string BumpVersion(string version, int patchOffset)
    {
        Version parsed = Version.Parse(version);
        int build = parsed.Build >= 0 ? parsed.Build + patchOffset : patchOffset;
        return $"{parsed.Major}.{parsed.Minor}.{build}";
    }

    private static void AssertThreadHasOnlyTag(PrivateTagStoreSnapshot snapshot, ResourceId thread, string expectedDisplay)
    {
        PrivateTagDefinition tag = Assert.Single(snapshot.Tags, item => item.Name.Display == expectedDisplay);
        PrivateThreadTagAssignment[] assigned = snapshot.ThreadAssignments.Where(item => item.Thread == thread).ToArray();
        PrivateThreadTagAssignment single = Assert.Single(assigned);
        Assert.Equal(tag.Id, (TagId)single.TagId);
    }

    private static void AssertExistingProfileDefaults(DesktopSessionHost host)
    {
        IReadOnlyList<BundledSourceInfo> sources = host.GetBundledSources();
        Assert.Equal(AllBundledSources.Order(StringComparer.Ordinal),
            sources.Select(item => item.SourceId).Order(StringComparer.Ordinal));
        foreach (BundledSourceInfo source in sources)
        {
            bool expected = ExistingProfileDefaultOnSources.Contains(source.SourceId, StringComparer.Ordinal);
            Assert.True(expected == source.IsEnabledNow,
                $"Existing profile default mismatch for '{source.SourceId}' ({source.PluginId}): expected {expected}, got {source.IsEnabledNow}.");
        }
    }

    private static void AssertPolicyState(DesktopSessionHost host, string pluginOwnerId, string sourceId,
        bool isActive, bool isGranted, bool effectiveMismatch)
    {
        SourceMediaIntegrityPolicyView view = Assert.Single(host.GetSourceMediaIntegrityPolicies(),
            row => row.Snapshot.PluginOwnerId == pluginOwnerId && row.Snapshot.SourceId == sourceId);
        Assert.Equal(isActive, view.IsActive);
        Assert.Equal(isGranted, view.IsGranted);
        Assert.Equal(effectiveMismatch, view.Snapshot.AllowProviderSizeMd5Mismatch);
    }

    private static void AssertChanAdapter(PluginSession plugins, string sourceId, bool enabled, PluginSourceUnavailableReason reason)
    {
        PluginSourceImageBoard adapter = Assert.Single(plugins.Sources, source => source.Name == sourceId);
        Assert.True(enabled == adapter.Enabled, $"Chan adapter '{sourceId}' expected Enabled={enabled}, got {adapter.Enabled}.");
        Assert.Equal(reason, adapter.UnavailableReason);
    }

    private static Dictionary<string, string> CaptureActiveBindings(PluginProfileSnapshot state) =>
        state.Plugins
            .Where(plugin => plugin.Active is not null)
            .OrderBy(plugin => plugin.PluginId, StringComparer.Ordinal)
            .ToDictionary(plugin => plugin.PluginId,
                plugin => plugin.SelectedCandidateId + "|" + plugin.Active!.ExecutionRevision + "|" + plugin.Enabled,
                StringComparer.Ordinal);

    private static async Task<DesktopSessionHost> StartOfflineHostAsync(string profile, DesktopPluginFixtures offline,
        bool acceptBundledPlugins = false, IBooruSecretStore? secretStore = null)
    {
        DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
            profile, offline, providers: null, admitProfileUpgrade: false, acceptBundledPlugins: acceptBundledPlugins);
        try
        {
            if (secretStore is not null)
                host.Plugins!.ConfigureBooruAccounts(host.ProfileLeaseForTests, () => secretStore);
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task StopAndDisposeAsync(DesktopSessionHost host)
    {
        await host.StopAsync().WaitAsync(Deadline);
        await host.DisposeAsync().AsTask().WaitAsync(Deadline);
    }

    private static async Task<Dictionary<string, PluginDescription>> CaptureShippedDescriptionsAsync()
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        WriteExistingProfileSettings(profile, downloads);
        using DesktopPluginFixtures offline = new() { RejectAll = true };
        await using DesktopSessionHost host = await StartOfflineHostAsync(profile, offline);
        PluginProfileSnapshot state = await host.Plugins!.ProfileStore.ReadAsync();
        Dictionary<string, PluginDescription> descriptions = state.Plugins
            .Where(plugin => plugin.Active is not null)
            .ToDictionary(plugin => plugin.PluginId, plugin => plugin.Active!.Description, StringComparer.Ordinal);
        Assert.Empty(offline.Requests);
        await StopAndDisposeAsync(host);
        return descriptions;
    }

    private static PluginDescription WithMaturity(PluginDescription description, SourceMaturity maturity, string pluginVersion) =>
        description with
        {
            PluginVersion = pluginVersion,
            Sources = description.Sources.Select(source =>
                source.SourceId == "lainchan" ? source : source with { Maturity = maturity }).ToArray()
        };

    private static async Task<(PluginCandidateObservation[] Observations, DeliveredCandidateProvenance[] Proofs)> StageCohortAsync(
        string installDir, (string PluginId, string Manifest, bool Enabled)[] cohort,
        IReadOnlyDictionary<string, PluginDescription> shipped, SourceMaturity maturity, string version)
    {
        List<PluginCandidateObservation> observations = new(cohort.Length);
        List<DeliveredCandidateProvenance> proofs = new(cohort.Length);
        foreach (var (pluginId, manifest, _) in cohort)
        {
            PluginDescription mutated = WithMaturity(shipped[pluginId], maturity, version);
            var staged = await StageSyntheticBundleAsync(installDir, manifest, mutated);
            observations.Add(staged.Observation);
            proofs.Add(staged.Proof);
        }
        return (observations.ToArray(), proofs.ToArray());
    }

    private static async Task<(PluginCandidateObservation[] Observations, DeliveredCandidateProvenance[] Proofs)> StageCohortBumpedAsync(
        string installDir, (string PluginId, string Manifest, bool Enabled)[] cohort,
        IReadOnlyDictionary<string, PluginDescription> shipped, SourceMaturity maturity, int patchOffset)
    {
        List<PluginCandidateObservation> observations = new(cohort.Length);
        List<DeliveredCandidateProvenance> proofs = new(cohort.Length);
        foreach (var (pluginId, manifest, _) in cohort)
        {
            string version = BumpVersion(shipped[pluginId].PluginVersion, patchOffset);
            PluginDescription mutated = WithMaturity(shipped[pluginId], maturity, version);
            var staged = await StageSyntheticBundleAsync(installDir, manifest, mutated);
            observations.Add(staged.Observation);
            proofs.Add(staged.Proof);
        }
        return (observations.ToArray(), proofs.ToArray());
    }

    private static async Task<(PluginCandidateObservation Observation, DeliveredCandidateProvenance Proof)> StageSyntheticBundleAsync(
        string installDir, string manifestName, PluginDescription description, string? extraTag = null)
    {
        Directory.CreateDirectory(installDir);
        string assemblyName = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(manifestName)) + ".dll";
        byte[] payload = SdkJson.Serialize(description);
        if (!string.IsNullOrEmpty(extraTag))
            payload = [.. payload, .. Encoding.UTF8.GetBytes("|" + extraTag)];
        string sha = CompilerWire.Hash(payload);
        string sdk = new('b', 64);
        string compiler = new('c', 64);
        string compilation = CompilerWire.HashParts("prebuilt-v1", sha, sdk, compiler);
        string execution = CompilerWire.HashParts("artifact-v1", compilation);
        string cacheDir = Directory.CreateDirectory(Path.Combine(installDir, "cache", execution)).FullName;
        string cachedAssembly = Path.Combine(cacheDir, assemblyName);
        await File.WriteAllBytesAsync(cachedAssembly, payload);
        await File.WriteAllBytesAsync(Path.Combine(installDir, assemblyName), payload);
        string manifestPath = Path.Combine(installDir, manifestName);
        await File.WriteAllBytesAsync(manifestPath,
            JsonSerializer.SerializeToUtf8Bytes(new PluginBundleManifest(1, assemblyName, sha, sdk, compiler, [])));
        PluginInstallationCandidate candidate = Assert.Single(
            (await new PluginInstallationInventory().ScanAsync(installDir)).Candidates,
            item => item.Kind == PluginCandidateKind.PrebuiltManifest && item.Path == manifestPath);
        PluginArtifact artifact = new(compilation, execution, cachedAssembly, sha, sdk, compiler, [], cacheDir);
        DeliveredCandidateProvenance proof = await PluginInstallationInventory.RecordDeliveredAsync(
            installDir, candidate, artifact, description);
        PluginCandidateObservation observation = new(candidate.CandidateId, description.PluginId, artifact, description,
            CandidatePath: candidate.Path);
        return (observation, proof);
    }

    private sealed class InMemoryBooruSecretStore : IBooruSecretStore
    {
        private readonly ConcurrentDictionary<string, byte[]> _secrets = new(StringComparer.Ordinal);

        public SecretStoreStatus Write(string target, byte[] secret, CancellationToken cancellationToken)
        {
            _secrets[target] = secret.ToArray();
            return SecretStoreStatus.Available;
        }

        public SecretStoreRead Read(string target, CancellationToken cancellationToken) =>
            _secrets.TryGetValue(target, out byte[]? secret)
                ? new(SecretStoreStatus.Available, secret.ToArray())
                : new(SecretStoreStatus.Missing);

        public SecretStoreStatus Delete(string target, CancellationToken cancellationToken) =>
            _secrets.TryRemove(target, out _) ? SecretStoreStatus.Available : SecretStoreStatus.Missing;
    }
}
