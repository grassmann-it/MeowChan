using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Transfer;

namespace MeowChan.Tests.Transfer;

public sealed class NativeTransferDiskReadMeteringTests
{
    private static readonly ResourceId ThreadId = new("stub", "b", "7701");
    private static readonly DateTimeOffset ExportedAt = new(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);

    private static byte[] CreatePayload(int length)
    {
        byte[] bytes = new byte[length];
        new Random(77).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public async Task ExportWriteValidationImportStageAndPayloadCopyCountDiskReads()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string mediaDir = Path.Combine(temp.Path, "media");
        byte[] payload = CreatePayload(128 * 1024);
        string payloadSha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string payloadMd5 = Convert.ToBase64String(MD5.HashData(payload));
        string payloadSha1 = Convert.ToBase64String(SHA1.HashData(payload));

        using ProfileLease lease = ProfileLease.Acquire(profile);
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
            throw new InvalidOperationException("Offline transfer export must not contact a provider."));
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        string url = $"https://stub.test/b/thread/{ThreadId.Thread}";
        ProbeThread thread = new(new ScopedBoard(provider, ThreadId.Board), new Uri(url));
        await catalog.RegisterThreadAsync(new(ThreadId, url, "Transfer meter fixture", mediaDir, CaptureEnabled: true));
        MediaProviderMetadata meta = new("111", "original", "https://stub.test/assets/111.bin", "111.bin",
            payload.Length, payloadMd5, payloadSha256) { ExpectedSha1 = payloadSha1 };
        string revKey = MediaRevisionKeys.CreateAttachmentKey(ThreadId, "7701", 0, meta);
        string destination = Path.Combine(mediaDir, "111.bin");
        DownloadItem item = new(new Uri(meta.Url), destination, provider, thread, "111",
            meta.ExpectedSize, meta.ExpectedMd5, meta.OriginalFileName)
        {
            ExpectedSha1 = meta.ExpectedSha1,
            ExpectedSha256 = meta.ExpectedSha256,
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(ThreadId, meta),
            AttachmentReferences = [new(ThreadId, "7701", 0, revKey)]
        };
        using (MemoryStream seed = new(payload))
            _ = await new MediaStore().CommitAsync(item, seed, CancellationToken.None);

        CapturedAttachment attachment = new(0, "111", Url: meta.Url, OriginalFileName: meta.OriginalFileName,
            PlannedPath: destination, ExpectedSize: payload.Length, ExpectedMd5: payloadMd5)
        { ExpectedSha1 = payloadSha1, ExpectedSha256 = payloadSha256, AttachmentRevisionKey = revKey };
        CapturedPost post = new("7701", 0, PostFieldPresence.All, ExportedAt, "subject", "author",
            "<p>transfer</p>", Attachments: [attachment]);
        await catalog.CaptureAsync(new(ThreadId, url, "Transfer meter fixture", ThreadSourceState.Archived,
            ExportedAt, mediaDir, [post]));

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        TransferArchiveFreezeResult frozen = await NativeTransferArchiveExporter.FreezeAsync(
            reader, ThreadId, ExportedAt, Guid.NewGuid(), includeOriginals: true);
        Assert.True(frozen.IsFrozen, frozen.Error.ToString());

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        string packagePath = Path.Combine(temp.Path, "package.meowchan-transfer.zip");
        long beforeExport = Volatile.Read(ref local.DiskRead);
        await using (FileStream packageFile = new(packagePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            TransferArchiveWriteResult written = await NativeTransferArchiveExporter.WriteAsync(frozen.Snapshot!, packageFile);
            Assert.True(written.IsComplete, written.Error.ToString());
        }
        long packageLength = new FileInfo(packagePath).Length;
        // Export reads the payload from disk into the ZIP and then reads back the staged ZIP for validation.
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeExport >= payload.Length * 2L);

        string stageDir = Path.Combine(temp.Path, "stage");
        Directory.CreateDirectory(stageDir);
        long beforeStage = Volatile.Read(ref local.DiskRead);
        NativeTransferImportStage stage;
        await using (FileStream source = RegularProfileFile.OpenRead(packagePath))
        {
            NativeTransferStageResult staged = await NativeTransferImportStage.CreateAsync(source, stageDir);
            Assert.Equal(NativeTransferStageError.None, staged.Error);
            stage = Assert.IsType<NativeTransferImportStage>(staged.Stage);
        }
        await using (stage)
        {
            // Staging reads the incoming package FileStream and validates the staged copy from disk.
            Assert.True(Volatile.Read(ref local.DiskRead) - beforeStage >= packageLength + payload.Length);

            long beforeCopy = Volatile.Read(ref local.DiskRead);
            using MemoryStream extracted = new();
            TransferMeasuredBlob measured = await stage.CopyPayloadToAsync(payloadSha256, extracted);
            Assert.Equal(payload.Length, measured.Length);
            Assert.Equal(payloadSha256, measured.Sha256);
            Assert.True(Volatile.Read(ref local.DiskRead) - beforeCopy >= payload.Length);
        }
    }

    private sealed class ScopedBoard(StubImageBoard provider, string code) : ProbeBoard(provider)
    {
        public override string BoardCode => code;
    }
}
