using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Tests.Booru;

public sealed class BooruDiskReadMeteringTests
{
    private static readonly DateTimeOffset Observed = new(2026, 4, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task BooruCatalogReportsContentPendingMemoryAndTabReadsCountDiskReads()
    {
        using TempDirectory directory = new();
        BooruSearchMemoryScope scope = new(DanbooruPostReference.ProviderId, "fixture");
        BooruPostKey pendingKey = BooruPostKey.FromLegacy("danbooru", "100");

        using (ProfileLease seedLease = ProfileLease.Acquire(directory.Path))
        {
            BooruCatalogStore seedCatalog = new(directory.Path, seedLease);
            seedCatalog.UpsertWatcher(new BooruWatcherRecord("w-cat", "danbooru", "cat", "Active", Observed,
                LastCheckedAtUtc: Observed, HighWaterMark: "100", BaselineEstablished: true));
            seedCatalog.UpsertPost(new BooruPostClaim("danbooru", "100", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.General, RawRating: "g"), Observed);

            BooruWatcherCheckReport report = new(Observed, DanbooruWatcherCheckKind.Completed, []);
            BooruWatcherCheckReportStore.Record(seedCatalog, "danbooru", "w-cat", report, admission: null);

            BooruPendingContentStore seedPending = new(seedLease);
            seedLease.RunExclusive(() =>
            {
                seedPending.Set(pendingKey, BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags);
                return true;
            });

            BooruSearchMemoryStore seedMemory = new(seedLease);
            await seedMemory.RememberAsync(scope, "red_fox");
        }

        string contentJson = """
            {"schemaVersion":1,"revision":7,"settings":{"maximumRating":"general","globalBlacklist":"cat",
              "sourceBlacklists":[{"sourceId":"danbooru","instanceId":"default","blacklist":"dog"}]}}
            """;
        string contentPath = Path.Combine(directory.Path, BooruContentProfileStore.FileName);
        File.WriteAllText(contentPath, contentJson);

        string tabsJson = """
            {"version":3,"state":{"activeIndex":0,"tabs":[{"sourceId":"danbooru","instanceId":"default","postId":null,"query":"fox","page":1,"mode":0,"isEnd":true,"empty":false,"rows":[{"post":{"id":{"sourceId":"danbooru","postId":"100"},"fields":1,"rating":2},"preview":null}]}]}}
            """;
        string tabsPath = Path.Combine(directory.Path, BooruTabDocument.FileName);
        File.WriteAllText(tabsPath, tabsJson);

        string titlesJson = $$"""
            {"version":1,"stateSha256":"{{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tabsJson)))}}","tabs":[{"customTitle":"Foxes","isSafebooru":false}]}
            """;
        string titlesPath = Path.Combine(directory.Path, BooruTabDocument.TitlesFileName);
        File.WriteAllText(titlesPath, titlesJson);

        long catalogBytes = new FileInfo(Path.Combine(directory.Path, BooruCatalogStore.FileName)).Length;
        long reportBytes = new FileInfo(Path.Combine(directory.Path, BooruWatcherCheckReportStore.FileName)).Length;
        long pendingBytes = new FileInfo(Path.Combine(directory.Path, BooruPendingContentStore.FileName)).Length;
        long historyBytes = new FileInfo(Path.Combine(directory.Path, BooruSearchMemoryStore.HistoryFileName)).Length;
        long contentBytes = new FileInfo(contentPath).Length;
        long tabsBytes = new FileInfo(tabsPath).Length;
        long titlesBytes = new FileInfo(titlesPath).Length;

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);

        using ProfileLease lease = ProfileLease.Acquire(directory.Path);

        long before = Volatile.Read(ref local.DiskRead);
        BooruCatalogStore catalog = new(directory.Path, lease);
        Assert.Single(catalog.Read().Posts);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= catalogBytes);

        BooruWatcherCheckReportStore.ReleaseCache(lease);
        before = Volatile.Read(ref local.DiskRead);
        BooruCatalogSnapshot withReports = BooruWatcherCheckReportStore.ReadCatalog(catalog);
        Assert.NotNull(Assert.Single(withReports.Watchers).LastCheckReport);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= reportBytes);

        before = Volatile.Read(ref local.DiskRead);
        BooruContentProfileSnapshot content = new BooruContentProfileStore(lease).Load();
        Assert.Equal(BooruContentProfileState.Ready, content.State);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= contentBytes);

        before = Volatile.Read(ref local.DiskRead);
        BooruPendingContentStore pending = new(lease);
        Assert.Equal(BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags, pending.For(pendingKey));
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= pendingBytes);

        before = Volatile.Read(ref local.DiskRead);
        BooruSearchMemoryStore memory = new(lease);
        Assert.Equal(["red_fox"], await memory.ReadAsync(scope, pins: false));
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= historyBytes);

        before = Volatile.Read(ref local.DiskRead);
        Assert.Single(BooruTabDocument.CachedContent(directory.Path).ToArray());
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= tabsBytes);

        before = Volatile.Read(ref local.DiskRead);
        lease.RunExclusive(() =>
        {
            BooruTabSnapshot.RedactPublished(lease, content.Filter, CancellationToken.None);
            return true;
        });
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= tabsBytes + titlesBytes);
    }
}
