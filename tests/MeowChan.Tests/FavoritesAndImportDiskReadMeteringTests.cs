using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Favorites;
using MeowChan.Http;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class FavoritesAndImportDiskReadMeteringTests
{
    private static readonly ResourceId Thread = new("stub", "g", "123");

    [Fact]
    public async Task FavoriteExportAndFavoriteStoresCountDiskReads()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        byte[] payload = new byte[48 * 1024];
        new Random(5101).NextBytes(payload);

        FavoriteExportAsset original = await CommitAsync(directory.Path, board, payload, "456");
        string profile = Path.Combine(directory.Path, "profile");
        using (ProfileLease seedLease = ProfileLease.Acquire(profile))
        {
            FavoriteStore seedStore = new(profile, seedLease);
            Assert.True(seedStore.SetFavorite(new FavoriteEntry(original.Key, original.Length, original.OriginalFileName), true));
        }

        string threadFavoritesPath = Path.Combine(profile, "thread-favorites.json");
        byte[] threadFavoritesBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { Version = 1, Revision = 1L, Threads = new[] { Thread } }));
        File.WriteAllBytes(threadFavoritesPath, threadFavoritesBytes);

        long favoritesBytes = new FileInfo(Path.Combine(profile, "media-favorites.json")).Length;
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);

        string exportDir = Path.Combine(directory.Path, "export");
        long before = Volatile.Read(ref local.DiskRead);
        FavoriteExportResult exported = await FavoriteOriginalExporter.ExportAsync([original], exportDir);
        Assert.Equal(1, exported.Copied);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= payload.Length * 2L);

        before = Volatile.Read(ref local.DiskRead);
        FavoriteExportResult again = await FavoriteOriginalExporter.ExportAsync([original], exportDir);
        Assert.Equal(1, again.AlreadyExists);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= payload.Length * 3L);

        using ProfileLease lease = ProfileLease.Acquire(profile);

        before = Volatile.Read(ref local.DiskRead);
        Assert.Single(new FavoriteStore(profile, lease).List());
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= favoritesBytes);

        before = Volatile.Read(ref local.DiskRead);
        Assert.Single(new ThreadFavoriteStore(profile, lease).ReadSnapshot().Threads);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= threadFavoritesBytes.Length);
    }

    [Fact]
    public async Task ManualImportPlanExecuteAndCatalogReadCountDiskReads()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        string downloads = Path.Combine(directory.Path, "downloads");
        string source = Path.Combine(directory.Path, "source");
        Directory.CreateDirectory(source);

        byte[] png = new byte[64 * 1024];
        new Random(5202).NextBytes(png);
        byte[] header = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        header.CopyTo(png, 0);
        File.WriteAllBytes(Path.Combine(source, "sample.png"), png);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);

        long before = Volatile.Read(ref local.DiskRead);
        ManualImportPlan plan = await ManualImportPlanner.PlanAsync(
            new ManualImportRequest([source]), ManualImportLimits.Default, downloads,
            _ => Task.FromResult(ManualImportKnownMedia.Empty), progress: null, token: CancellationToken.None);
        Assert.Single(plan.New);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= png.Length);

        string catalogPath;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            ManualImportCatalogStore store = new(profile, lease);
            catalogPath = store.FilePath;
            ManualImportExecutor executor = new(store, new MediaStore(), freeSpace: _ => null);
            using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();

            before = Volatile.Read(ref local.DiskRead);
            ManualImportResult result = await executor.ExecuteAsync(
                plan, new ManualImportOptions("Metered", Array.Empty<string>()), downloads, admission, null, default);
            Assert.Equal(1, result.Copied);
            Assert.True(Volatile.Read(ref local.DiskRead) - before >= png.Length);
        }

        long catalogBytes = new FileInfo(catalogPath).Length;
        using (ProfileLease reopened = ProfileLease.Acquire(profile))
        {
            before = Volatile.Read(ref local.DiskRead);
            ManualImportCatalogSnapshot snapshot = new ManualImportCatalogStore(profile, reopened).Read();
            Assert.Single(snapshot.Batches);
            Assert.True(Volatile.Read(ref local.DiskRead) - before >= catalogBytes);
        }
    }

    private static async Task<FavoriteExportAsset> CommitAsync(string root, StubImageBoard board, byte[] bytes, string mediaId)
    {
        DownloadItem item = new(new Uri($"https://stub.test/media/{mediaId}.bin"),
            Path.Combine(root, "media", "stub", "g", "123", mediaId + ".bin"), board,
            board.GetThread(new Uri("https://stub.test/g/thread/123")), mediaId,
            bytes.Length, Convert.ToBase64String(MD5.HashData(bytes)), "same-name.bin");
        using MemoryStream stream = new(bytes, writable: false);
        MediaCommitResult committed = await new MediaStore().CommitAsync(item, stream, CancellationToken.None);
        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(committed.Path)!);
        MediaAssetReference asset = snapshot.FindById(committed.AssetId!)!;
        return FavoriteExportAsset.From(Thread, snapshot, asset);
    }
}
