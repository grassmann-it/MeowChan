using System.Security.Cryptography;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class LegacyTrashMediaAccessTests
{
    private static readonly byte[] Bytes = [12, 24, 48, 96];

    internal static LegacyTrashEntry Reserve(ProfileLease lease, string path, byte[] bytes, LegacyTrashPhase phase)
    {
        string directory = Path.GetDirectoryName(path)!;
        LegacyTrashFileEvidence evidence = new(new("volume", "original", null), bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), 1);
        LegacyTrashSnapshot snapshot = new(Path.GetDirectoryName(directory)!, "root", new(directory, "parent", Path.GetFileName(path)), evidence);
        LegacyTrashEntry reservation = new(Guid.NewGuid(), snapshot, "stage", "registered revision", ["registered occurrence"],
            DateTimeOffset.UtcNow, phase);
        new LegacyTrashStore(lease).Insert(reservation);
        return reservation;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReobservedOriginalAndLegacyAdoptionStayBlockedWhileOtherSlotsCanRun(bool conflictName)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string requested = Path.Combine(directory, "123.png");
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem Item(string path, string id, string? legacy = null) =>
            new(new Uri("https://stub.test/media/" + id), path, board, thread, id, expectedSize: Bytes.Length,
                expectedMd5: Convert.ToBase64String(MD5.HashData(Bytes)), legacyPath: legacy) { ContentProfileLease = lease };
        var original = Item(requested, "123");
        MediaStore media = new();
        if (conflictName) await File.WriteAllBytesAsync(requested, [1]);
        using MemoryStream payload = new(Bytes);
        MediaCommitResult committed = await media.CommitAsync(original, payload, CancellationToken.None);
        Assert.Equal(conflictName, committed.Path != requested);
        byte[] manifest = await File.ReadAllBytesAsync(Path.Combine(directory, MediaStore.ManifestFileName));

        var cached = new MediaManifestCache(profileDirectory: profile);
        MediaAssetSnapshot before = await cached.OpenAsync(directory);
        var reservation = Reserve(lease, committed.Path, Bytes, LegacyTrashPhase.Parked);
        string parked = Path.Combine(temp.Path, "held-original");
        File.Move(committed.Path, parked);
        await File.WriteAllBytesAsync(committed.Path, Bytes); // A different object with the correct digest.
        DownloadQueue queue = new(1, 1L << 30);
        try
        {
            queue.BindProfileLease(lease);
            queue.SetPaused(true);
            Assert.False(queue.TryEnqueue(original));
            Assert.False(await queue.EnqueueAsync(Item(Path.Combine(directory, "another.png"), "legacy", committed.Path)));
            await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => media.TryRestoreAsync(original, CancellationToken.None));
            await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => before.OpenVerifiedReadAsync(committed.AssetId!));
            cached.Invalidate();
            Assert.Empty((await cached.OpenAsync(directory)).GetPage());
            Assert.True(queue.TryEnqueue(Item(Path.Combine(directory, "available.png"), "unrelated")));
            Assert.Equal(manifest, await File.ReadAllBytesAsync(Path.Combine(directory, MediaStore.ManifestFileName)));

            File.Delete(committed.Path);
            File.Move(parked, committed.Path);
            new LegacyTrashStore(lease).Remove(reservation); // The restore releases the name only after the move.
            cached.Invalidate();
            Assert.Equal(committed.AssetId, Assert.Single((await cached.OpenAsync(directory)).GetPage()).AssetId);
            await using var reopened = await before.OpenVerifiedReadAsync(committed.AssetId!);
            Assert.Equal(Bytes, await ReadAsync(reopened));
            Assert.True(queue.TryEnqueue(original));
        }
        finally { await queue.StopAllAsync(); }
    }

    [Fact]
    public async Task DistinctProviderBytesCanUseAnotherConflictFileWhileThePreviousNameStaysReserved()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(Path.Combine(temp.Path, "profile"));
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string requested = Path.Combine(directory, "123.png");
        await File.WriteAllBytesAsync(requested, [1]);
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem Item(byte[] bytes) => new(new Uri("https://stub.test/media/123"), requested, board, thread, "123",
            expectedSize: bytes.Length, expectedMd5: Convert.ToBase64String(MD5.HashData(bytes))) { ContentProfileLease = lease };
        var media = new MediaStore();
        using MemoryStream original = new(Bytes);
        var saved = await media.CommitAsync(Item(Bytes), original, CancellationToken.None);
        Assert.NotEqual(requested, saved.Path);
        Reserve(lease, saved.Path, Bytes, LegacyTrashPhase.Parked);
        File.Move(saved.Path, Path.Combine(temp.Path, "parked"));
        byte[] replacement = [77, 66, 55, 44];
        await File.WriteAllBytesAsync(saved.Path, replacement);
        var updated = Item(replacement);
        Assert.Null(await media.TryRestoreAsync(updated, CancellationToken.None));
        using MemoryStream freshBytes = new(replacement);
        var fresh = await media.CommitAsync(updated, freshBytes, CancellationToken.None);
        Assert.False(fresh.Reused);
        Assert.NotEqual(saved.Path, fresh.Path);
        Assert.Equal(replacement, await File.ReadAllBytesAsync(fresh.Path));
        Assert.Equal(replacement, await File.ReadAllBytesAsync(saved.Path));
    }

    [Fact]
    public async Task PurgedSourceCannotBeAdoptedOrPublishedWhenTheAppReopensTheProfile()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string path = Path.Combine(directory, "old.png");
        using (ProfileLease first = ProfileLease.Acquire(profile)) Reserve(first, path, Bytes, LegacyTrashPhase.Purged);
        using ProfileLease next = ProfileLease.Acquire(profile);
        using StubImageBoard board = new();
        await File.WriteAllBytesAsync(path, Bytes);
        var item = new DownloadItem(new Uri("https://stub.test/media/123"), path, board,
            board.GetThread(new Uri("https://stub.test/g/thread/123")), "123") { ContentProfileLease = next };
        using MemoryStream payload = new(Bytes);
        await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => new MediaStore().CommitAsync(item, payload, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(directory, MediaStore.ManifestFileName)));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(path));
    }

    private static async Task<byte[]> ReadAsync(Stream source)
    {
        using MemoryStream bytes = new();
        await source.CopyToAsync(bytes);
        return bytes.ToArray();
    }
}
