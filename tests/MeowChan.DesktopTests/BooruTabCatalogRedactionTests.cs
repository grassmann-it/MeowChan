using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

// M9 (review R4 Neon): only the active tab followed a catalog change. Inactive or deferred tabs, tabs of a disabled
// source and profile snapshots kept the cached claim and thumbnail of a post whose stored rating was upgraded or whose
// observation is still unconfirmed.
[Collection("Localization")]
public sealed class BooruTabCatalogRedactionTests
{
    private static SourceDescription Source => DanbooruTestPlugin.Plugin.Describe().Sources.Single(source => source.SourceId == "danbooru");

    [Fact]
    public void ACatalogRatingUpgradeRedactsInactiveAndDisabledSourceTabsOnDisk() => BooruComponentDispatcher.Run(() =>
    {
        using TempDirectory profile = new();
        string path = Path.Combine(profile.Path, BooruSearchTabStore.FileName);
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, "", []);
        BooruContentProfileSnapshot ready = new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules));
        SaveRules(lease, rules);
        BooruCatalogStore catalog = new(profile.Path, lease);
        catalog.UpsertPost(Claim("danbooru", "41", BooruPostClaimRating.General, "g"), DateTimeOffset.UnixEpoch);
        catalog.UpsertPost(Claim("e621", "51", BooruPostClaimRating.General, "s"), DateTimeOffset.UnixEpoch);

        BooruSearchTabStore store = new(lease);
        BooruPost inactive = BooruUiFixtures.Post("41", rawRating: "g").Post;
        BooruPost disabled = new(new("e621", "51"), BooruFieldPresence.Rating, new("https://e621.net/posts/51"),
            Rating: BooruRating.General, RawRating: "s");
        store.Write(new(1,
        [
            new("danbooru", null, null, "cat", Rows: [new(inactive, [11, 12, 13]), new(BooruUiFixtures.Post("42", rawRating: "g").Post, [21, 22, 23])]),
            new("danbooru", null, null, "dog"),
            new("e621", null, null, "fox", Rows: [new(disabled, [31, 32, 33])])
        ]));
        Assert.Contains(Convert.ToBase64String([11, 12, 13]), File.ReadAllText(path));

        BooruUiHarness offline = new();
        using BooruPage page = new(new BooruWorkbenchServices(offline.Search, offline.Queue, offline.Watchers, offline.Previews,
            offline.Clock, offline.Links.Actions) { Source = Source, Content = new(ready) });
        Config config = new() { BooruSearchTabs = 3, BooruSavedTabs = 3, BooruSavedResultsPerTab = 2 };
        BooruComponentDispatcher.Wait(page.RestoreSearchTabs(store, config));
        Assert.True(BooruComponentDispatcher.Wait(store.PendingSave));
        Assert.Equal("dog", page.Model.Search.View.ExecutedQuery);

        // The stored claims are upgraded by a watcher check; no tab of these posts is active and e621 is not even bound.
        Task<bool> before = store.PendingSave;
        catalog.UpsertPost(Claim("danbooru", "41", BooruPostClaimRating.Explicit, "e"), DateTimeOffset.UnixEpoch.AddSeconds(1));
        catalog.UpsertPost(Claim("e621", "51", BooruPostClaimRating.Explicit, "e"), DateTimeOffset.UnixEpoch.AddSeconds(1));
        BooruComponentDispatcher.WaitUntil(() => store.PendingSave != before, "the catalog-driven tab save");
        Assert.True(BooruComponentDispatcher.Wait(store.PendingSave));

        string saved = File.ReadAllText(path);
        Assert.DoesNotContain(Convert.ToBase64String([11, 12, 13]), saved);
        Assert.DoesNotContain(Convert.ToBase64String([31, 32, 33]), saved);
        Assert.Contains(Convert.ToBase64String([21, 22, 23]), saved);
        BooruSearchTabState state = Assert.IsType<BooruSearchTabState>(store.Read());
        Assert.True(state.Tabs[0]!.Rows![0].IsKeyOnly);
        Assert.False(state.Tabs[0]!.Rows![1].IsKeyOnly);
        Assert.True(Assert.Single(state.Tabs[2]!.Rows!).IsKeyOnly);
        Assert.Equal(0, offline.ProviderRequests);
        Assert.Equal(0, offline.Previews.Requests);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ProfileSnapshotsRedactRowsWithAHigherRatingInEitherStoreOrUnderFence(bool fenced, bool cachedHigher)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();
        BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, "", []);
        SaveRules(lease, rules);
        BooruCatalogStore catalog = new(profile, lease);
        bool catalogHigher = !fenced && !cachedHigher;
        catalog.UpsertPost(Claim("danbooru", "41", catalogHigher ? BooruPostClaimRating.Explicit : BooruPostClaimRating.General,
            catalogHigher ? "e" : "g"), DateTimeOffset.UnixEpoch);
        BooruSearchTabState state = new(0, [new("danbooru", BooruPostKey.DefaultInstance, null, "cat",
            Rows: [new(BooruUiFixtures.Post("41", rating: cachedHigher ? BooruRating.Explicit : BooruRating.General).Post, [11, 12, 13]),
                new(BooruUiFixtures.Post("42", rawRating: "g").Post, [21, 22, 23])])]);
        // An older writer or an interrupted save left the cached claim without the catalog check.
        File.WriteAllBytes(Path.Combine(profile, BooruTabDocument.FileName),
            JsonSerializer.SerializeToUtf8Bytes(new { version = BooruTabDocument.Version, state }, BooruTabDocument.Json));
        if (fenced)
            File.WriteAllText(Path.Combine(profile, BooruPendingContentStore.FileName),
                """[{"Post":{"SourceId":"danbooru","InstanceId":"default","PostId":"41"},"Fields":2}]""");

        foreach (bool upgrade in new[] { false, true })
        {
            string backup = Directory.CreateDirectory(Path.Combine(root.Path, "backups", upgrade ? "upgrade" : "manual")).FullName;
            ProfileSnapshot snapshot = BooruTestSupport.CaptureProfileBackup(lease, backup, root.Path, upgrade);
            string restored = Path.Combine(root.Path, upgrade ? "restored-upgrade" : "restored-manual");
            snapshot.Restore(backup, restored, default);
            string text = File.ReadAllText(Path.Combine(restored, BooruTabDocument.FileName));
            Assert.DoesNotContain(Convert.ToBase64String([11, 12, 13]), text);
            Assert.Contains(Convert.ToBase64String([21, 22, 23]), text);
        }

        if (!fenced)
        {
            BooruSearchTabStore store = new(lease);
            store.Write(state);
            BooruSearchTabState saved = Assert.IsType<BooruSearchTabState>(store.Read());
            Assert.True(saved.Tabs[0]!.Rows![0].IsKeyOnly);
            Assert.False(saved.Tabs[0]!.Rows![1].IsKeyOnly);
        }
    }

    [Theory]
    [InlineData("write")]
    [InlineData("manual")]
    [InlineData("upgrade")]
    [InlineData("reopen")]
    public async Task UndatedCacheAndCatalogMustBothAllowTheThumbnail(string path)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();
        BooruContentSettings rules = new(BooruPostClaimRating.General, "excluded_tag", []);
        SaveRules(lease, rules);
        BooruCatalogStore catalog = new(profile, lease);
        Store("41", unknown: true);
        Store("42");
        Store("43");
        Store("44", blockedTag: true);
        Store("45");
        BooruSearchTabState state = new(0, [new("danbooru", BooruPostKey.DefaultInstance, null, "cat",
            Rows:
            [
                new(Cached("41"), [11, 12, 13]),
                new(Cached("42", unknown: true), [21, 22, 23]),
                new(Cached("43", blockedTag: true), [31, 32, 33]),
                new(Cached("44"), [41, 42, 43]),
                new(Cached("45"), [51, 52, 53])
            ])]);

        if (path == "reopen")
        {
            BooruContentFilter filter = new(1, rules);
            await using DownloadQueue downloads = new(1, 1L << 30);
            BooruOriginalQueue originals = new(downloads, catalog, profile, allowsContent: claim => filter.Evaluate(claim).IsAllowed);
            using BooruOriginalQueuePort port = new(originals, catalog, "danbooru");
            var resolve = port.ResolveSavedContent();
            BooruSearchTabRow[] rows = state.Tabs[0]!.Rows!;
            Assert.All(rows.Take(4), row => Assert.Null(resolve(BooruPostView.From(row.Post, BooruPostKey.DefaultInstance, cached: true))));
            Assert.NotNull(resolve(BooruPostView.From(rows[4].Post, BooruPostKey.DefaultInstance, cached: true)));
            return;
        }

        string tabFile = Path.Combine(profile, BooruTabDocument.FileName);
        if (path == "write")
            new BooruSearchTabStore(lease).Write(state);
        else
        {
            // Seed independently of the current writer so the copy must do the redaction itself.
            File.WriteAllBytes(tabFile,
                JsonSerializer.SerializeToUtf8Bytes(new { version = BooruTabDocument.Version, state }, BooruTabDocument.Json));
            string backup = Directory.CreateDirectory(Path.Combine(root.Path, "backups", "fixture")).FullName;
            ProfileSnapshot snapshot = BooruTestSupport.CaptureProfileBackup(lease, backup, root.Path, path == "upgrade");
            string restored = Path.Combine(root.Path, "restored");
            snapshot.Restore(backup, restored, default);
            tabFile = Path.Combine(restored, BooruTabDocument.FileName);
        }

        string text = File.ReadAllText(tabFile);
        Assert.DoesNotContain(Convert.ToBase64String([11, 12, 13]), text); // Catalog Unknown.
        Assert.DoesNotContain(Convert.ToBase64String([21, 22, 23]), text); // Cached Unknown.
        Assert.DoesNotContain(Convert.ToBase64String([31, 32, 33]), text); // Cached blacklist hit.
        Assert.DoesNotContain(Convert.ToBase64String([41, 42, 43]), text); // Catalog blacklist hit.
        Assert.Contains(Convert.ToBase64String([51, 52, 53]), text);

        void Store(string id, bool unknown = false, bool blockedTag = false) =>
            catalog.UpsertPost(new("danbooru", id, BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
                Rating: unknown ? BooruPostClaimRating.Unknown : BooruPostClaimRating.General, RawRating: unknown ? "u" : "g",
                Tags: blockedTag ? [new("excluded_tag", BooruPostClaimTagCategory.General)] : []), DateTimeOffset.UnixEpoch);

        static BooruPost Cached(string id, bool unknown = false, bool blockedTag = false) =>
            BooruUiFixtures.Post(id, rating: unknown ? BooruRating.Unknown : BooruRating.General,
                tags: blockedTag ? ["excluded_tag"] : [], rawRating: unknown ? "u" : "g").Post;
    }

    [Theory]
    [InlineData("cache_only")]
    [InlineData("score:<5")]
    public async Task ReopenedTabRetainsUndatedEvidenceUntilLaterBlacklistChange(string blacklist)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruCatalogStore catalog = new(profile.Path, lease);
        foreach (string id in new[] { "43", "45" })
            catalog.UpsertPost(Claim("danbooru", id, BooruPostClaimRating.General, "g") with
                { Fields = BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags | BooruPostClaimPresence.Score, Score = 20 },
                DateTimeOffset.UnixEpoch);

        BooruContentSettings rules = new(BooruPostClaimRating.General, "", []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new(1, rules)));
        await using DownloadQueue downloads = new(1, 1L << 30);
        BooruOriginalQueue originals = new(downloads, catalog, profile.Path, allowsContent: content.Allows);
        using BooruOriginalQueuePort port = new(originals, catalog, "danbooru");
        BooruUiHarness offline = new();
        using BooruSearchModel search = new([new(offline.Search, port, offline.Previews, Source, content)], offline.Clock);
        BooruSearchTabs tabs = new(search);
        tabs.RestoreTargets(new(0, [new("danbooru", BooruPostKey.DefaultInstance, null, "cat", Rows:
        [
            new(BooruUiFixtures.Post("43", tags: ["cache_only"], score: 1, rawRating: "g").Post, [31, 32, 33]),
            new(BooruUiFixtures.Post("45", tags: [], rawRating: "g").Post, [51, 52, 53])
        ])]));
        Assert.Equal(2, search.View.Rows.Length);
        Assert.NotEmpty(search.View.Rows.Single(row => row.Post.PostId == "43").PreviewBytes!);

        var tightened = rules with { GlobalBlacklist = blacklist };
        content.Publish(new(BooruContentProfileState.Ready, tightened, new(2, tightened)));

        var remaining = Assert.Single(search.View.Rows);
        Assert.Equal("45", remaining.Post.PostId);
        Assert.Equal(new byte[] { 51, 52, 53 }, remaining.PreviewBytes);
        Assert.Equal("43", Assert.Single(search.View.HiddenPosts).PostId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartupRedactionAndTabRestoreScrubRowsTheCatalogUpgradedOrTheFenceHolds(bool fenced)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        BooruSearchTabState state = new(0, [new("danbooru", BooruPostKey.DefaultInstance, null, "cat",
            Rows: [new(BooruUiFixtures.Post("41", rawRating: "g").Post, [11, 12, 13]),
                new(BooruUiFixtures.Post("42", rawRating: "g").Post, [21, 22, 23])])]);
        string tabsPath = Path.Combine(profile, BooruTabDocument.FileName);
        byte[] rawV3 = JsonSerializer.SerializeToUtf8Bytes(new { version = BooruTabDocument.Version, state }, BooruTabDocument.Json);
        byte[] rawV2 = JsonSerializer.SerializeToUtf8Bytes(new { version = 2, state }, BooruTabDocument.Json);
        using (ProfileLease seed = ProfileLease.Acquire(profile))
        {
            seed.Admission.CompleteStartup();
            SaveRules(seed, new(BooruPostClaimRating.Sensitive, "", []));
            BooruCatalogStore catalog = new(profile, seed);
            catalog.UpsertPost(Claim("danbooru", "41", fenced ? BooruPostClaimRating.General : BooruPostClaimRating.Explicit,
                fenced ? "g" : "e"), DateTimeOffset.UnixEpoch);
        }
        if (fenced)
            File.WriteAllText(Path.Combine(profile, BooruPendingContentStore.FileName),
                """[{"Post":{"SourceId":"danbooru","InstanceId":"default","PostId":"41"},"Fields":2}]""");

        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();

        // 1. Startup / rule-save published redaction must check the catalog and pending fence, not only cached row claims.
        File.WriteAllBytes(tabsPath, rawV3);
        using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
            Assert.True(new BooruContentProfileStore(lease).TryRedactSavedTabsAdmitted(writer, CancellationToken.None));
        string afterStartup = File.ReadAllText(tabsPath);
        Assert.DoesNotContain(Convert.ToBase64String([11, 12, 13]), afterStartup);
        Assert.Contains(Convert.ToBase64String([21, 22, 23]), afterStartup);

        // 2. Restoring tabs (including legacy v2 migration) must redact against the catalog/fence before rewriting disk.
        File.WriteAllBytes(tabsPath, rawV2);
        BooruSearchTabState migrated = Assert.IsType<BooruSearchTabState>(new BooruSearchTabStore(lease).Read());
        Assert.True(migrated.Tabs[0]!.Rows![0].IsKeyOnly);
        Assert.False(migrated.Tabs[0]!.Rows![1].IsKeyOnly);
        string afterMigration = File.ReadAllText(tabsPath);
        Assert.DoesNotContain(Convert.ToBase64String([11, 12, 13]), afterMigration);
        Assert.Contains(Convert.ToBase64String([21, 22, 23]), afterMigration);
    }

    [Fact]
    public void SavingRulesDuringARequestRedactsHeldEvidenceButKeepsAllowedNeighbors()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        SaveRules(lease, new(BooruPostClaimRating.Explicit, "", []));
        BooruCatalogStore catalog = new(profile.Path, lease);
        foreach (string id in new[] { "41", "42" })
            catalog.UpsertPost(Claim("danbooru", id, BooruPostClaimRating.General, "g"), DateTimeOffset.UnixEpoch);
        BooruSearchTabStore tabs = new(lease);
        tabs.Write(new(0, [new("danbooru", null, null, "cat",
            Rows: [new(BooruUiFixtures.Post("41", rawRating: "g").Post, [11, 12, 13]),
                new(BooruUiFixtures.Post("42", rawRating: "g").Post, [21, 22, 23])])]));

        using (catalog.BeginContentRequest("danbooru"))
        using (catalog.HoldObservedPage([Claim("danbooru", "41", BooruPostClaimRating.Explicit, "e")]))
            SaveRules(lease, new(BooruPostClaimRating.General, "", []));

        string saved = File.ReadAllText(Path.Combine(profile.Path, BooruTabDocument.FileName));
        Assert.DoesNotContain(Convert.ToBase64String([11, 12, 13]), saved);
        Assert.Contains(Convert.ToBase64String([21, 22, 23]), saved);
    }

    private static BooruPostClaim Claim(string source, string id, BooruPostClaimRating rating, string raw) =>
        new(source, id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: raw);

    private static void SaveRules(ProfileLease lease, BooruContentSettings rules)
    {
        BooruContentProfileStore store = new(lease);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        store.SaveAdmitted(rules, store.Load().Revision, writer);
    }
}
