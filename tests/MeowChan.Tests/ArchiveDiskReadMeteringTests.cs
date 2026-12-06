using System.Security.Cryptography;
using System.Text;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class ArchiveDiskReadMeteringTests
{
    private static readonly ResourceId ThreadId = new("stub", "g", "123");
    private const string Volume = "archive-meter-volume";

    private static byte[] CreatePayload(int length)
    {
        byte[] bytes = new byte[length];
        new Random(42).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public async Task ArchiveLocalFileCheckCountsAndThrottlesReadBytes()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "media");
        byte[] payload = CreatePayload(256 * 1024);
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
            throw new InvalidOperationException("Offline local check must not contact a provider."));
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        ThreadWorkSnapshot saved = await SaveThreadMediaAsync(catalog, provider, ThreadId, directory, "verified", payload);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        BudgetTime clock = new();
        BandwidthLimiter limiter = new(1024 * 1024, clock);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);

        using IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(limiter);
        Task<ArchiveLocalFileCheckResult> run = Task.Run(() =>
            ArchiveLocalFileCheck.RunAsync(reader, ThreadId, [saved], null, CancellationToken.None, readVolume: _ => Volume));

        await TestWait.UntilAsync(() => clock.TimerCount > 0 || run.IsCompleted,
            "ArchiveLocalFileCheck did not engage the read budget timer.");
        Assert.True(clock.TimerCount > 0);
        Assert.False(run.IsCompleted);

        for (int step = 0; step < 32 && !run.IsCompleted; step++)
        {
            clock.Advance(TimeSpan.FromSeconds(0.1));
            await Task.Delay(5);
        }

        ArchiveLocalFileCheckResult report = await run.WaitAsync(TestWait.Timeout);
        Assert.Equal(1L, report.Verified);
        Assert.True(scope.Bytes >= payload.Length);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= payload.Length);
    }

    [Fact]
    public async Task ArchiveHtmlExportInspectionAndLegacyScanCountDiskReads()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "media");
        byte[] payload = CreatePayload(128 * 1024);
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
            throw new InvalidOperationException("Offline export must not contact a provider."));
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        _ = await SaveThreadMediaAsync(catalog, provider, ThreadId, directory, "sample", payload);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        string exportDir = Path.Combine(temp.Path, "export");
        long beforeExport = Volatile.Read(ref local.DiskRead);
        ArchiveHtmlExportResult exported = await ArchiveHtmlExporter.ExportAsync(reader, ThreadId, exportDir);
        Assert.Equal(1, exported.FileCount);
        // Copy read + read-back hash + metadata creation hash all read the exported payload from disk.
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeExport >= payload.Length * 3L);

        long beforeInspect = Volatile.Read(ref local.DiskRead);
        ArchiveExportInspection inspected = await ArchiveExportMetadataFile.InspectAsync(exportDir, ThreadId);
        Assert.Empty(inspected.ModifiedPaths);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeInspect >= payload.Length);

        string legacyParent = Path.Combine(temp.Path, "legacy-parent");
        string legacyFolder = Path.Combine(legacyParent, "meowchan-legacy-123");
        Directory.CreateDirectory(legacyFolder);
        byte[] legacyHtml = Encoding.UTF8.GetBytes("<html><body>stub /g/ 123 " + new string('x', 8192) + "</body></html>");
        await File.WriteAllBytesAsync(Path.Combine(legacyFolder, "index.html"), legacyHtml);

        long beforeLegacy = Volatile.Read(ref local.DiskRead);
        IReadOnlyList<ArchiveLegacyExportCandidate> candidates = ArchiveExportLegacy.FindCandidates(legacyParent, ThreadId);
        Assert.Single(candidates);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeLegacy >= legacyHtml.Length);
    }

    [Fact]
    public async Task ArchiveCollectionHtmlExportAndInspectionCountDiskReads()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Path.Combine(temp.Path, "media");
        byte[] payload = CreatePayload(128 * 1024);
        using ProfileLease owner = ProfileLease.Acquire(profile);
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
            throw new InvalidOperationException("Offline collection export must not contact a provider."));
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, owner);
        _ = await SaveThreadMediaAsync(catalog, provider, ThreadId, directory, "sample", payload);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        string exportDir = Path.Combine(temp.Path, "collection-export");
        long beforeExport = Volatile.Read(ref local.DiskRead);
        ArchiveCollectionHtmlExportResult exported = await ArchiveCollectionHtmlExporter.ExportAsync(reader, [ThreadId], exportDir);
        Assert.Equal(1, exported.FileCount);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeExport >= payload.Length * 3L);

        long beforeInspect = Volatile.Read(ref local.DiskRead);
        ArchiveCollectionExportInspection inspected = await ArchiveCollectionExportMetadataFile.InspectAsync(exportDir, [ThreadId]);
        Assert.Empty(inspected.ModifiedPaths);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeInspect >= payload.Length);
    }

    private sealed class ScopedBoard(StubImageBoard provider, string code) : ProbeBoard(provider)
    {
        public override string BoardCode => code;
    }

    private static async Task<ThreadWorkSnapshot> SaveThreadMediaAsync(ArchiveCatalog catalog, StubImageBoard board,
        ResourceId id, string directory, string name, byte[] payload)
    {
        string url = $"https://stub.test/{id.Source}/{id.Board}/{id.Thread}";
        ProbeThread thread = new(new ScopedBoard(board, id.Board),
            new Uri($"https://stub.test/{id.Board}/thread/{id.Thread}"));
        await catalog.RegisterThreadAsync(new(id, url, "Meter fixture", directory, CaptureEnabled: true));
        string sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        MediaProviderMetadata provider = new(name, "original", $"https://stub.test/assets/{name}.png",
            name + ".png", payload.Length, null, sha256);
        string key = MediaRevisionKeys.CreateAttachmentKey(id, "1", 0, provider);
        string destination = Path.Combine(directory, name + ".png");
        DownloadItem item = new(new Uri(provider.Url), destination, board, thread, name,
            provider.ExpectedSize, provider.ExpectedMd5, provider.OriginalFileName)
        {
            ExpectedSha256 = provider.ExpectedSha256,
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(id, provider),
            AttachmentReferences = [new(id, "1", 0, key)]
        };
        using MemoryStream data = new(payload);
        MediaCommitResult committed = await new MediaStore().CommitAsync(item, data, CancellationToken.None);
        MediaWork mediaWork = new()
        {
            ResourceUrl = url,
            Generation = 1,
            MediaIdentifier = name,
            DestinationPath = destination,
            DownloadUrl = provider.Url,
            TargetVolume = Volume,
            Status = MediaWorkStatus.Succeeded,
            CommittedAssetId = committed.AssetId,
            AttachmentReferences = item.AttachmentReferences,
            OriginalFileName = item.OriginalFileName,
            ExpectedSize = item.ExpectedSize,
            ExpectedSha256 = item.ExpectedSha256,
            AcquisitionRevisionKey = item.AcquisitionRevisionKey
        };
        CapturedPost post = new("1", 0, PostFieldPresence.Attachments, Attachments:
        [
            new CapturedAttachment(0, name, Url: provider.Url, OriginalFileName: provider.OriginalFileName,
                PlannedPath: destination, ExpectedSize: payload.Length) { ExpectedSha256 = provider.ExpectedSha256 }
        ]);
        await catalog.CaptureAsync(new(id, url, "Meter fixture", ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory, [post]));
        return new(url, WorkIntent.Completed, ThreadSourceStateValue.Archived, null, false, [mediaWork]);
    }
}
