using System.Text;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class BooruAndProfileStartupOptimizationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-05T00:00:00Z");

    [Fact]
    public void ProfileUpgradeCompleteReusesOpenInspectionWithoutRereadingBooruCatalogOrDrainingOpenDatabases()
    {
        using TempDirectory temp = new();
        string profileDir = Path.Combine(temp.Path, "profile");
        string downloads = Path.Combine(temp.Path, "downloads");

        // Initial launch creates a Ready native profile with booru-catalog.json (v1) and work-state.sqlite (v1).
        using (ProfileLease initial = ProfileUpgrade.Open(profileDir, downloads))
        {
            WorkStateStore work = new(initial.ProfileDirectory, initial);
            work.CommitIntent(new WorkResource
            {
                Url = "https://stub.test/g/thread/701",
                OutputRoot = downloads,
                Generation = 1,
                Intent = WorkIntent.Watching,
                IsThread = true
            });
            BooruCatalogStore catalog = new(initial.ProfileDirectory, initial);
            catalog.UpsertPost(new BooruPostClaim("danbooru", "1001", BooruPostClaimPresence.None), Now);
            ProfileUpgrade.Complete(initial, [downloads]);
        }

        // Warm launch on an unchanged Ready profile: Open inspects booru-catalog.json once; Complete reuses
        // the captured identities, reads live PRAGMA user_version from open sessions and skips rewriting profile.json.
        using (ProfileLease warm = ProfileUpgrade.Open(profileDir, downloads))
        {
            WorkStateStore work = new(warm.ProfileDirectory, warm);
            Assert.Single(work.LoadResources());

            Assert.Equal(1, warm.BooruCatalogInspections);
            long quiescesBeforeComplete = work.DatabaseSession.Counters.Quiesces;
            RegularProfileFileIdentity? manifestBefore = RegularProfileFile.TryGetIdentity(
                Path.Combine(warm.ProfileDirectory, ProfileManifest.FileName));

            ProfileUpgrade.Complete(warm, [downloads]);

            if (manifestBefore is not null)
            {
                Assert.Equal(1, warm.BooruCatalogInspections);
                Assert.Equal(quiescesBeforeComplete, work.DatabaseSession.Counters.Quiesces);
                Assert.Equal(manifestBefore, RegularProfileFile.TryGetIdentity(
                    Path.Combine(warm.ProfileDirectory, ProfileManifest.FileName)));
            }
            ProfileManifest manifest = Assert.IsType<ProfileManifest>(ProfileManifest.Read(warm.ProfileDirectory));
            Assert.Equal(ProfileManifest.Ready, manifest.State);
            Assert.Equal(1, manifest.Parts[BooruCatalogStore.FileName].Version);
            Assert.Equal(1, manifest.Parts["work-state.sqlite"].Version);
        }

        // Launch where booru-catalog.json upgrades from v1 to v2 during startup: Complete detects the changed file
        // identity, re-inspects booru-catalog.json and updates profile.json to schema version 2.
        using (ProfileLease upgraded = ProfileUpgrade.Open(profileDir, downloads))
        {
            Assert.Equal(1, upgraded.BooruCatalogInspections);
            BooruCatalogStore catalog = new(upgraded.ProfileDirectory, upgraded);
            catalog.UpsertPost(new BooruPostClaim("e621", "2002", BooruPostClaimPresence.None), Now);

            ProfileUpgrade.Complete(upgraded, [downloads]);

            Assert.Equal(2, upgraded.BooruCatalogInspections);
            ProfileManifest manifest = Assert.IsType<ProfileManifest>(ProfileManifest.Read(upgraded.ProfileDirectory));
            Assert.Equal(2, manifest.Parts[BooruCatalogStore.FileName].Version);
        }
    }

    [Fact]
    public void BooruCatalogSinglePassValidationRejectsDuplicatesAndExplicitNullCollections()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        string catalogPath = Path.Combine(temp.Path, BooruCatalogStore.FileName);

        File.WriteAllText(catalogPath, """{"schemaVersion":1,"posts":[],"watchers":[],"\u0070osts":[]}""");
        InvalidDataException dup = Assert.Throws<InvalidDataException>(() => new BooruCatalogStore(temp.Path, lease).Read());
        Assert.Contains("repeats a property", dup.Message, StringComparison.Ordinal);

        File.WriteAllText(catalogPath, """{"schemaVersion":1,"posts":null,"watchers":[]}""");
        InvalidDataException explicitNull = Assert.Throws<InvalidDataException>(() => new BooruCatalogStore(temp.Path, lease).Read());
        Assert.Contains("explicit null collection", explicitNull.Message, StringComparison.Ordinal);

        // Duplicate property takes precedence over explicit null collection in the same document.
        File.WriteAllText(catalogPath, """{"schemaVersion":1,"posts":null,"watchers":[],"x":1,"x":2}""");
        InvalidDataException both = Assert.Throws<InvalidDataException>(() => new BooruCatalogStore(temp.Path, lease).Read());
        Assert.Contains("repeats a property", both.Message, StringComparison.Ordinal);

        // Pooled HashSet reuse in JsonDuplicateProperties preserves scoping across repeated sibling objects.
        StringBuilder many = new("{\"items\":[");
        for (int i = 0; i < 128; i++)
        {
            if (i > 0) many.Append(',');
            many.Append("{\"a\":1,\"b\":2,\"c\":{\"d\":3}}");
        }
        many.Append("]}");
        Assert.False(JsonDuplicateProperties.Any(Encoding.UTF8.GetBytes(many.ToString())));
    }

    [Fact]
    public void BooruWatcherCheckReportStoreCachesByFileIdentityAndInvalidatesOnWrite()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        BooruCatalogStore catalog = new(temp.Path, lease);
        catalog.UpsertWatcher(new("w1", "danbooru", "cat", "Active", Now));

        BooruWatcherCheckReport firstReport = new(Now, DanbooruWatcherCheckKind.Completed,
            [new BooruWatcherCheckPost("100", DanbooruWatcherAdmissionResult.Queued)]);
        BooruWatcherCheckReportStore.Record(catalog, "danbooru", "w1", firstReport, admission: null);
        BooruWatcherCheckReportStore.ReleaseCache(lease); // Verify a cold read after write-through seeding.

        string reportPath = Path.Combine(temp.Path, BooruWatcherCheckReportStore.FileName);
        bool hasFileIdentity = RegularProfileFile.TryGetIdentity(reportPath) is not null;

        BooruCatalogSnapshot first = BooruWatcherCheckReportStore.ReadCatalog(catalog);
        Assert.Equal(1, BooruWatcherCheckReportStore.ReadCountersForTests(lease).DiskReads);
        Assert.Equal("100", Assert.Single(Assert.Single(first.Watchers).LastCheckReport!.Posts).PostId);

        BooruCatalogSnapshot second = BooruWatcherCheckReportStore.ReadCatalog(catalog);
        Assert.NotSame(first, second);
        Assert.Equal("100", Assert.Single(Assert.Single(second.Watchers).LastCheckReport!.Posts).PostId);
        if (hasFileIdentity)
            Assert.Equal(1, BooruWatcherCheckReportStore.ReadCountersForTests(lease).DiskReads);

        BooruWatcherCheckReport updatedReport = new(Now.AddMinutes(5), DanbooruWatcherCheckKind.Completed,
            [new BooruWatcherCheckPost("200", DanbooruWatcherAdmissionResult.Queued)]);
        BooruWatcherCheckReportStore.Record(catalog, "danbooru", "w1", updatedReport, admission: null);

        BooruCatalogSnapshot third = BooruWatcherCheckReportStore.ReadCatalog(catalog);
        Assert.Equal(hasFileIdentity ? 1 : 3, BooruWatcherCheckReportStore.ReadCountersForTests(lease).DiskReads);
        Assert.Equal("200", Assert.Single(Assert.Single(third.Watchers).LastCheckReport!.Posts).PostId);
    }
}
