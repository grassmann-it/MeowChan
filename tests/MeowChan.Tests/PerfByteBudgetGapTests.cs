using System.Globalization;
using System.Security.Cryptography;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

[Collection("PerformanceDiagnostics")]
public sealed class PerfByteBudgetGapTests
{
    private const string ThreadUrl = "https://stub.test/g/thread/301";
    private static readonly byte[] SmallPayload = [1, 2, 3, 4];
    private static readonly string SmallMd5 = Convert.ToBase64String(MD5.HashData(SmallPayload));

    [Fact]
    public async Task JournalStartupCacheValidatesBoundsChargesAttachmentReferencesAndResetsBetweenScopes()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = new(profile.Path, lease);
        store.CommitIntent(new WorkResource
        {
            Url = ThreadUrl, OutputRoot = profile.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Watching
        });

        Assert.Throws<ArgumentOutOfRangeException>(() => store.ShareValidatedPayloads(WorkStateStore.JournalStartupCacheMinMiB - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.ShareValidatedPayloads(WorkStateStore.JournalStartupCacheMaxMiB + 1));

        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry defaultRegistry = new([], queue, profile.Path, TimeSpan.FromHours(1), 3600, workStore: store);
        Assert.Equal(WorkStateStore.JournalStartupCacheDefaultMiB, defaultRegistry.JournalStartupCacheMiB);
        await using Registry minRegistry = new([], queue, profile.Path, TimeSpan.FromHours(1), 3600, workStore: store)
        {
            JournalStartupCacheMiB = WorkStateStore.JournalStartupCacheMinMiB
        };
        Assert.Equal(WorkStateStore.JournalStartupCacheMinMiB, minRegistry.JournalStartupCacheMiB);
        await using Registry maxRegistry = new([], queue, profile.Path, TimeSpan.FromHours(1), 3600, workStore: store)
        {
            JournalStartupCacheMiB = WorkStateStore.JournalStartupCacheMaxMiB
        };
        Assert.Equal(WorkStateStore.JournalStartupCacheMaxMiB, maxRegistry.JournalStartupCacheMiB);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
        {
            await using Registry _ = new([], queue, profile.Path, TimeSpan.FromHours(1), 3600, workStore: store)
            {
                JournalStartupCacheMiB = WorkStateStore.JournalStartupCacheMinMiB - 1
            };
        });
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
        {
            await using Registry _ = new([], queue, profile.Path, TimeSpan.FromHours(1), 3600, workStore: store)
            {
                JournalStartupCacheMiB = WorkStateStore.JournalStartupCacheMaxMiB + 1
            };
        });

        ResourceId resource = new("stub", "g", "301");
        MediaProviderMetadata provider = new("m-refs", "original", "https://stub.test/m-refs.bin", null, 4, SmallMd5, null);
        AttachmentRevisionReference[] refs = Enumerable.Range(0, 20)
            .Select(pos => new AttachmentRevisionReference(resource, "p1", pos,
                MediaRevisionKeys.CreateAttachmentKey(resource, "p1", pos, provider)))
            .ToArray();
        Assert.True(store.CommitMedia(new MediaWork
        {
            ResourceUrl = ThreadUrl,
            Generation = 1,
            MediaIdentifier = "m-refs",
            DestinationPath = Path.Combine(profile.Path, "m-refs.bin"),
            DownloadUrl = provider.Url,
            ExpectedSize = provider.ExpectedSize,
            ExpectedMd5 = provider.ExpectedMd5,
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(resource, provider),
            AttachmentReferences = refs,
            Status = MediaWorkStatus.Waiting
        }));

        long firstScopeBytes;
        MediaWork firstLoaded;
        using (store.ShareValidatedPayloads(WorkStateStore.JournalStartupCacheMinMiB))
        {
            firstLoaded = Assert.Single(store.LoadMedia(ThreadUrl, 1));
            firstScopeBytes = store.SharedPayloadBytes;
            // Charge includes 1024 + 4 * payload.Length + 256 * 20 attachment references (> 5120 bytes for refs alone).
            Assert.True(firstScopeBytes >= 1024L + 20L * 256L);
            Assert.Same(firstLoaded, Assert.Single(store.LoadMedia(ThreadUrl, 1)));
        }
        Assert.Equal(0, store.SharedPayloadBytes);

        // A new scope starts with a fresh cache identity and reparses instead of reusing the disposed scope.
        long parsesBeforeSecondScope = store.PayloadParses;
        using (store.ShareValidatedPayloads(WorkStateStore.JournalStartupCacheMinMiB))
        {
            MediaWork secondLoaded = Assert.Single(store.LoadMedia(ThreadUrl, 1));
            Assert.NotSame(firstLoaded, secondLoaded);
            Assert.Equal(1, store.PayloadParses - parsesBeforeSecondScope);
            Assert.Equal(firstScopeBytes, store.SharedPayloadBytes);
        }
        Assert.Equal(0, store.SharedPayloadBytes);
    }

    [Fact]
    public async Task WriterManifestCacheEnforcesBoundsLruEvictionDynamicShrinkAndOversizedNonRetention()
    {
        using TempDirectory root = new();
        using StubImageBoard board = new();
        string dirA = Directory.CreateDirectory(Path.Combine(root.Path, "dirA")).FullName;
        string dirB = Directory.CreateDirectory(Path.Combine(root.Path, "dirB")).FullName;
        string dirC = Directory.CreateDirectory(Path.Combine(root.Path, "dirC")).FullName;

        DownloadItem itemA = CreateItem(board, dirA, "a");
        DownloadItem itemB = CreateItem(board, dirB, "b");
        DownloadItem itemC = CreateItem(board, dirC, "c");

        MediaStore writer = new();
        MediaCommitResult savedA = await CommitAndPadManifestAsync(writer, itemA, 600 * 1024);
        MediaCommitResult savedB = await CommitAndPadManifestAsync(writer, itemB, 600 * 1024);
        MediaCommitResult savedC = await CommitAndPadManifestAsync(writer, itemC, 1_100 * 1024);

        MediaStore reader = new();
        reader.SetWriterManifestCacheMiB(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.SetWriterManifestCacheMiB(MediaStore.WriterManifestCacheMinMiB - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.SetWriterManifestCacheMiB(MediaStore.WriterManifestCacheMaxMiB + 1));

        using var run = PerformanceDiagnostics.BeginRun("writer-manifest-byte-budget", board.Name, root.Path, countEveryEvent: true);
        int Parses() => run.Snapshot().Events.Count(e => e.Phase == "media.manifest.parse");

        // 1 MiB budget holds one 600 KiB manifest at a time; loading B evicts A.
        Assert.Equal(savedA.AssetId, (await reader.TryRestoreAsync(itemA, default))?.AssetId);
        Assert.Equal(1, Parses());
        Assert.Equal(savedA.AssetId, (await reader.TryRestoreAsync(itemA, default))?.AssetId);
        Assert.Equal(1, Parses());

        // Rejected out-of-range budget updates must not drop existing cached entries.
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.SetWriterManifestCacheMiB(-1));
        Assert.Equal(savedA.AssetId, (await reader.TryRestoreAsync(itemA, default))?.AssetId);
        Assert.Equal(1, Parses());

        Assert.Equal(savedB.AssetId, (await reader.TryRestoreAsync(itemB, default))?.AssetId);
        Assert.Equal(2, Parses());
        Assert.Equal(savedB.AssetId, (await reader.TryRestoreAsync(itemB, default))?.AssetId);
        Assert.Equal(2, Parses());

        // A was evicted when B exceeded 1 MiB; re-reading A parses A and evicts B.
        Assert.Equal(savedA.AssetId, (await reader.TryRestoreAsync(itemA, default))?.AssetId);
        Assert.Equal(3, Parses());

        // Oversized manifest C (> 1 MiB) restores cleanly without being retained and without displacing cached A.
        Assert.Equal(savedC.AssetId, (await reader.TryRestoreAsync(itemC, default))?.AssetId);
        Assert.Equal(4, Parses());
        Assert.Equal(savedC.AssetId, (await reader.TryRestoreAsync(itemC, default))?.AssetId);
        Assert.Equal(5, Parses());
        Assert.Equal(savedA.AssetId, (await reader.TryRestoreAsync(itemA, default))?.AssetId);
        Assert.Equal(5, Parses());

        // Expanding to 2 MiB holds both A and B (1200 KiB); touching A promotes it to MRU before shrinking to 1 MiB.
        reader.SetWriterManifestCacheMiB(2);
        Assert.Equal(savedB.AssetId, (await reader.TryRestoreAsync(itemB, default))?.AssetId);
        Assert.Equal(6, Parses()); // cache order: [A (LRU), B (MRU)]
        Assert.Equal(savedA.AssetId, (await reader.TryRestoreAsync(itemA, default))?.AssetId);
        Assert.Equal(6, Parses()); // cache order: [B (LRU), A (MRU)]

        reader.SetWriterManifestCacheMiB(1); // evicts LRU B immediately, keeps MRU A
        Assert.Equal(savedA.AssetId, (await reader.TryRestoreAsync(itemA, default))?.AssetId);
        Assert.Equal(6, Parses());
        Assert.Equal(savedB.AssetId, (await reader.TryRestoreAsync(itemB, default))?.AssetId);
        Assert.Equal(7, Parses());
    }

    [Fact]
    public async Task MediaManifestCacheOversizedReadPreservesCachedViewsAndClearAndNewRoundResetState()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        long smallBytes = SmallSnapshot("a").EstimatedBytes;
        MediaAssetSnapshot hugeSnapshot = HugeSnapshot("huge", 40);
        Assert.True(hugeSnapshot.EstimatedBytes > 2 * smallBytes);

        MediaManifestCache cache = new((directory, _) =>
        {
            lock (opens) opens[directory] = opens.GetValueOrDefault(directory) + 1;
            return Task.FromResult(directory == "huge" ? hugeSnapshot : SmallSnapshot(directory));
        }, budget: new MediaManifestBudget(10, 2 * smallBytes));

        await cache.OpenAsync("a");
        await cache.OpenAsync("b");
        Assert.Equal((2, 2 * smallBytes, 0L), cache.KeptForTests);

        // Opening an oversized view returns it to the caller, increments evictions, and leaves both a and b retained.
        MediaAssetSnapshot returnedHuge = await cache.OpenAsync("huge");
        Assert.Equal(hugeSnapshot.Generation, returnedHuge.Generation);
        Assert.Equal((2, 2 * smallBytes, 1L), cache.KeptForTests);
        await cache.OpenAsync("a");
        await cache.OpenAsync("b");
        Assert.Equal(1, opens["a"]);
        Assert.Equal(1, opens["b"]);

        // Clear drops all views and resets kept bytes to zero so the next access rereads.
        cache.Clear();
        Assert.Equal((0, 0L, 1L), cache.KeptForTests);
        await cache.OpenAsync("a");
        Assert.Equal(2, opens["a"]);
        Assert.Equal((1, smallBytes, 1L), cache.KeptForTests);

        // NewRound starts empty and inherits the exact byte budget.
        MediaManifestCache nextRound = cache.NewRound();
        Assert.Equal((0, 0L, 0L), nextRound.KeptForTests);
        await nextRound.OpenAsync("a");
        await nextRound.OpenAsync("b");
        await nextRound.OpenAsync("c");
        Assert.Equal((2, 2 * smallBytes, 1L), nextRound.KeptForTests);

        // MediaManifestBudget.FromMebibytes boundary coverage.
        Assert.Equal(new MediaManifestBudget(1, 1L * 1024 * 1024), MediaManifestBudget.FromMebibytes(1, views: 1));
        Assert.Equal(new MediaManifestBudget(100_000, 4096L * 1024 * 1024), MediaManifestBudget.FromMebibytes(4096, views: 100_000));
        Assert.Equal(new MediaManifestBudget(MediaManifestBudget.DefaultViews, 8L * 1024 * 1024), MediaManifestBudget.FromMebibytes(8, views: 0));
        Assert.Equal(new MediaManifestBudget(MediaManifestBudget.DefaultViews, 8L * 1024 * 1024), MediaManifestBudget.FromMebibytes(8, views: 100_001));
        Assert.Equal(MediaManifestBudget.Default, MediaManifestBudget.FromMebibytes(-1));
        Assert.Equal(MediaManifestBudget.Default, MediaManifestBudget.FromMebibytes(4097));
    }

    private static DownloadItem CreateItem(StubImageBoard board, string directory, string id)
    {
        var thread = board.GetThread(new Uri(ThreadUrl));
        Uri url = new($"https://stub.test/media/{id}.bin");
        string path = Path.Combine(directory, id + ".bin");
        return new(url, path, board, thread, id, expectedSize: SmallPayload.Length, expectedMd5: SmallMd5);
    }

    private static async Task<MediaCommitResult> CommitAndPadManifestAsync(MediaStore writer, DownloadItem item, int targetBytes)
    {
        using MemoryStream stream = new(SmallPayload, writable: false);
        MediaCommitResult committed = await writer.CommitAsync(item, stream, default);
        string manifestPath = Path.Combine(Path.GetDirectoryName(item.DestinationPath)!, MediaStore.ManifestFileName);
        byte[] current = await File.ReadAllBytesAsync(manifestPath);
        Assert.True(current.Length < targetBytes);
        byte[] padded = new byte[targetBytes];
        current.CopyTo(padded, 0);
        Array.Fill(padded, (byte)' ', current.Length, targetBytes - current.Length);
        await File.WriteAllBytesAsync(manifestPath, padded);
        return committed;
    }

    private static MediaAssetSnapshot SmallSnapshot(string directory) =>
        new(directory, MediaManifestStatus.Available, 4, "generation-" + directory, Array.Empty<MediaAssetReference>());

    private static MediaAssetSnapshot HugeSnapshot(string directory, int assetCount)
    {
        MediaAssetReference[] assets = Enumerable.Range(0, assetCount)
            .Select(i => new MediaAssetReference(
                i.ToString("x64", CultureInfo.InvariantCulture),
                $"m{i}",
                "original",
                $"file-{i}.png",
                $"/tmp/{directory}/file-{i}.png",
                1024,
                new string('0', 64),
                $"https://stub.test/media/file-{i}.png",
                null,
                true))
            .ToArray();
        return new(directory, MediaManifestStatus.Available, 4, "generation-" + directory, assets);
    }
}
