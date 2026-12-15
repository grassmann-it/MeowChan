using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Tests.GoalFixtures;
using MeowChan.Transfer;

namespace MeowChan.Tests.Transfer;

public sealed class NativeTransferDiskReadMeteringTests
{
    private static readonly DateTimeOffset ExportedAt = new(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExportWriteValidationImportStageAndPayloadCopyCountDiskReads()
    {
        using TempDirectory temp = new();
        await using NativeTransferArchiveFixture fixture = await NativeTransferArchiveFixture.CreateAsync();
        ReadOnlyMemory<byte> payload = fixture.StrictBytes;
        long payloadBytes = (long)payload.Length + fixture.LegacyBytes.Length;
        string payloadSha256 = Convert.ToHexStringLower(SHA256.HashData(payload.Span));

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(fixture.ProfilePath);
        TransferArchiveFreezeResult frozen = await NativeTransferArchiveExporter.FreezeAsync(
            reader, fixture.ThreadId, ExportedAt, Guid.NewGuid(), includeOriginals: true);
        Assert.True(frozen.IsFrozen, frozen.Error.ToString());
        Assert.Equal(2, frozen.Snapshot!.Payloads.Length);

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
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeExport >= payloadBytes * 2);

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
            Assert.True(Volatile.Read(ref local.DiskRead) - beforeStage >= packageLength + payloadBytes);

            long beforeCopy = Volatile.Read(ref local.DiskRead);
            using MemoryStream extracted = new();
            TransferMeasuredBlob measured = await stage.CopyPayloadToAsync(payloadSha256, extracted);
            Assert.Equal(payload.Length, measured.Length);
            Assert.Equal(payloadSha256, measured.Sha256);
            Assert.Equal(payload.ToArray(), extracted.ToArray());
            Assert.True(Volatile.Read(ref local.DiskRead) - beforeCopy >= payload.Length);
        }
        Assert.Equal(0, fixture.UnexpectedProviderCalls);
    }
}
