using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests.Booru;

public sealed class BooruCatalogLazyLoadTests
{
    private static readonly DateTimeOffset Observed = new(2026, 4, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    [Fact]
    public void StartupSummaryServesWatchersPendingCheckLinkedCheckAndUsageWithoutPinningFullSnapshot()
    {
        using TempDirectory directory = new();
        using (ProfileLease writerLease = ProfileLease.Acquire(directory.Path))
        {
            BooruCatalogStore writer = new(directory.Path, writerLease);
            writer.UpsertWatcher(new BooruWatcherRecord("w-cat", "danbooru", "cat", "Active", Observed));
            writer.RecordObservation(
                new BooruPostClaim("danbooru", "101", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g"),
                Observed, BooruFindingKind.Watcher, "w-cat", "cat");
            writer.RecordObservation(
                new BooruPostClaim("e621", "202", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "s"),
                Observed, BooruFindingKind.Search, null, "fox",
                _ => new BooruOriginalIntentUpdate(BooruOriginalIntent.Requested));
        }

        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);

        store.ValidateOnStartup();
        Assert.False(store.HasCachedSnapshot);
        Assert.Equal(1, store.Counters.FullReads);

        // Watchers, non-matching pending scans, linked checks and unfiltered usage are all served from the summary.
        IReadOnlyList<BooruWatcherRecord> watchers = store.ReadWatchers();
        Assert.Single(watchers);
        Assert.Equal("w-cat", watchers[0].WatcherId);
        Assert.Empty(store.ReadPendingOriginals(key => key.SourceId == "danbooru"));
        Assert.False(store.HasLinkedOriginals());
        BooruCatalogUsage usage = store.GetUsage();
        Assert.Equal(2, usage.PostCount);
        Assert.Equal(1, usage.WatcherCount);
        Assert.True(usage.DocumentBytes > 0);
        Assert.False(store.HasCachedSnapshot);
        Assert.Equal(1, store.Counters.FullReads);
        Assert.Equal(4, store.Counters.CachedReads);

        // Matching pending originals materialize the full snapshot on demand and return the exact pending post.
        IReadOnlyList<BooruPostRecord> pendingE621 = store.ReadPendingOriginals(key => key.SourceId == "e621");
        BooruPostRecord pending = Assert.Single(pendingE621);
        Assert.Equal("e621", pending.SourceId);
        Assert.Equal("202", pending.PostId);
        Assert.True(store.HasCachedSnapshot);
    }

    [Fact]
    public void SummaryInvalidatesAndFailsClosedWhenCatalogIsTamperedExternally()
    {
        using TempDirectory directory = new();
        using (ProfileLease writerLease = ProfileLease.Acquire(directory.Path))
        {
            BooruCatalogStore writer = new(directory.Path, writerLease);
            writer.UpsertWatcher(new BooruWatcherRecord("w-cat", "danbooru", "cat", "Active", Observed));
        }

        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.ValidateOnStartup();
        Assert.False(store.HasCachedSnapshot);
        Assert.Single(store.ReadWatchers());

        // Corrupt the file on disk (different size/identity): the summary must not mask corruption.
        File.WriteAllText(store.FilePath, "{ broken json");
        Assert.Throws<InvalidDataException>(() => store.ReadWatchers());
        Assert.Throws<InvalidDataException>(() => store.HasLinkedOriginals());
        Assert.Throws<InvalidDataException>(() => store.GetUsage());
        Assert.False(store.HasCachedSnapshot);
    }

    [Fact]
    public async Task RegistryStartValidatesCatalogWithoutRetainingFullSnapshotInMemory()
    {
        using TempDirectory profile = new();
        using (ProfileLease seedLease = ProfileLease.Acquire(profile.Path))
        {
            BooruCatalogStore seed = new(profile.Path, seedLease);
            seed.UpsertWatcher(new BooruWatcherRecord("w-cat", "danbooru", "cat", "Active", Observed));
            seed.UpsertPost(new BooruPostClaim("danbooru", "500", BooruPostClaimPresence.Tags,
                Tags: [new BooruPostClaimTag("cat", BooruPostClaimTagCategory.General)]), Observed);
        }

        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using StubImageBoard provider = new();
        await using DownloadQueue queue = new(1, 1024 * 1024);
        await using Registry registry = new([provider], queue,
            profile.Path, TimeSpan.FromHours(1), 3600, persistSession: false);

        await registry.StartAsync(lease).WaitAsync(Deadline);

        Assert.NotNull(registry.BooruCatalog);
        Assert.False(registry.BooruCatalog!.HasCachedSnapshot);
        Assert.Equal(1, registry.BooruCatalog.Counters.FullReads);
        Assert.Single(registry.BooruCatalog.ReadWatchers());
        Assert.False(registry.BooruCatalog.HasCachedSnapshot);

        await registry.StopAsync().WaitAsync(Deadline);
    }
}
