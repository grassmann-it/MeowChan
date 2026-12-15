using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Persistence;

namespace MeowChan.Tests.Booru;

public sealed class BooruReportAndPendingCacheTests
{
    private static readonly DateTimeOffset Observed = new(2026, 4, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WatcherCheckReportStoreCachesByFileIdentityAndReleasesOnDemandWithoutPinningCatalogOnRecord()
    {
        using TempDirectory directory = new();
        using (ProfileLease seedLease = ProfileLease.Acquire(directory.Path))
        {
            BooruCatalogStore seed = new(directory.Path, seedLease);
            seed.UpsertWatcher(new BooruWatcherRecord("w-cat", "danbooru", "cat", "Active", Observed,
                LastCheckedAtUtc: Observed, HighWaterMark: "100", BaselineEstablished: true));
            seed.UpsertPost(new BooruPostClaim("danbooru", "100", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.General, RawRating: "g"), Observed);
        }

        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore catalog = new(directory.Path, lease);
        catalog.ValidateOnStartup();
        Assert.False(catalog.HasCachedSnapshot);

        // Record reads watchers only and populates the report cache without materializing the full post catalog.
        BooruWatcherCheckReport emptyReport = new(Observed, DanbooruWatcherCheckKind.Completed, []);
        BooruWatcherCheckReportStore.Record(catalog, "danbooru", "w-cat", emptyReport, admission: null);
        Assert.False(catalog.HasCachedSnapshot);

        BooruCatalogSnapshot first = BooruWatcherCheckReportStore.ReadCatalog(catalog);
        BooruCatalogSnapshot second = BooruWatcherCheckReportStore.ReadCatalog(catalog);
        Assert.NotSame(first, second);
        BooruWatcherCheckReport attached1 = Assert.IsType<BooruWatcherCheckReport>(Assert.Single(first.Watchers).LastCheckReport);
        BooruWatcherCheckReport attached2 = Assert.IsType<BooruWatcherCheckReport>(Assert.Single(second.Watchers).LastCheckReport);
        Assert.Same(attached1, attached2);
        Assert.Same(ReadOnlyCollection<BooruWatcherCheckPost>.Empty, attached1.Posts);

        BooruWatcherCheckReportStore.ReportCacheCounters afterWarm = BooruWatcherCheckReportStore.ReadCountersForTests(lease);
        Assert.Equal(0, afterWarm.DiskReads);
        Assert.Equal(2, afterWarm.CacheHits);

        // Releasing the cache forces the next read to reload cleanly from disk.
        BooruWatcherCheckReportStore.ReleaseCache(lease);
        BooruCatalogSnapshot reloaded = BooruWatcherCheckReportStore.ReadCatalog(catalog);
        BooruWatcherCheckReport attached3 = Assert.IsType<BooruWatcherCheckReport>(Assert.Single(reloaded.Watchers).LastCheckReport);
        Assert.Same(ReadOnlyCollection<BooruWatcherCheckPost>.Empty, attached3.Posts);
        BooruWatcherCheckReportStore.ReportCacheCounters afterReload = BooruWatcherCheckReportStore.ReadCountersForTests(lease);
        Assert.Equal(1, afterReload.DiskReads);
        Assert.Equal(2, afterReload.CacheHits);

        // External corruption on disk invalidates the cached report immediately.
        File.WriteAllText(Path.Combine(directory.Path, BooruWatcherCheckReportStore.FileName), "{ corrupt");
        BooruCatalogSnapshot afterCorrupt = BooruWatcherCheckReportStore.ReadCatalog(catalog);
        Assert.Null(Assert.Single(afterCorrupt.Watchers).LastCheckReport);
    }

    [Fact]
    public void PendingContentStoreReleasesHiddenCacheFailClosedAndSupportsUtf8BomReload()
    {
        using TempDirectory directory = new();
        BooruPostKey first = BooruPostKey.FromLegacy("danbooru", "41");
        BooruPostKey second = BooruPostKey.FromLegacy("danbooru", "42");
        BooruPostKey clean = BooruPostKey.FromLegacy("danbooru", "99");

        using (ProfileLease lease = ProfileLease.Acquire(directory.Path))
        {
            BooruPendingContentStore store = new(lease);
            lease.RunExclusive(() =>
            {
                store.Set(first, BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags);
                store.Set(second, BooruPostClaimPresence.Score);
                return true;
            });
            Assert.Equal(BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags, store.For(first));
            Assert.True(store.HasLoadedPendingMap);
            Assert.True(store.IsKnownClear(clean));

            // Releasing the hidden cache drops the non-empty pending map while remaining fail-closed.
            lease.RunExclusive(() =>
            {
                store.ReleaseHiddenCache();
                return true;
            });
            Assert.False(store.HasLoadedPendingMap);
            Assert.False(store.IsKnownClear(clean));
            Assert.False(store.IsKnownClear(first));

            // Subsequent lookup reloads from disk and restores the exact pending fields.
            Assert.Equal(BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags, store.For(first));
            Assert.Equal(BooruPostClaimPresence.Score, store.For(second));
            Assert.Equal(BooruPostClaimPresence.None, store.For(clean));
            Assert.True(store.HasLoadedPendingMap);
        }

        // Prepend a UTF-8 BOM to booru-content-pending.json and verify direct UTF-8 deserialization handles it.
        string pendingPath = Path.Combine(directory.Path, BooruPendingContentStore.FileName);
        byte[] raw = File.ReadAllBytes(pendingPath);
        byte[] withBom = new byte[3 + raw.Length];
        Encoding.UTF8.GetPreamble().CopyTo(withBom, 0);
        raw.CopyTo(withBom, 3);
        File.WriteAllBytes(pendingPath, withBom);

        using ProfileLease reopened = ProfileLease.Acquire(directory.Path);
        BooruPendingContentStore reloaded = new(reopened);
        Assert.Equal(BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags, reloaded.For(first));
        Assert.Equal(BooruPostClaimPresence.Score, reloaded.For(second));

        // Clearing all pending entries switches to the static empty map, which stays loaded with zero heap cost.
        reopened.RunExclusive(() =>
        {
            reloaded.Set(first, BooruPostClaimPresence.None);
            reloaded.Set(second, BooruPostClaimPresence.None);
            reloaded.HasSavedTab(first);
            Assert.True(reloaded.HasCachedSavedTabs);
            reloaded.ReleaseHiddenCache();
            return true;
        });
        Assert.False(reloaded.HasCachedSavedTabs);
        Assert.True(reloaded.HasLoadedPendingMap);
        Assert.True(reloaded.IsKnownClear(clean));
    }
}
