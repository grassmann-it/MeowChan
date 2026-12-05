using System.Text.Json;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class MediaReceiptFileTests
{
    [Theory]
    [InlineData(10u, 10u, 20, 100, 25, 25, true)]
    [InlineData(10u, 11u, 20, 100, 25, 25, false)]
    [InlineData(10u, 10u, 20, 100, 25, 24, false)]
    [InlineData(10u, 10u, 30, 100, 25, 29, false)]
    [InlineData(10u, 10u, 20, 100, 25, 100, false)]
    [InlineData(0u, 0u, 0, 100, 0, 25, false)]
    public void JournalEpochAndAvailableRangeAreBothRequired(uint before, uint after, int first, int next, int lowest, int sequence, bool valid)
        => Assert.Equal(valid, RegularProfileFile.IsCurrentReceiptSequence(before, after, first, next, lowest, sequence));

    [Fact]
    public void TimestampOnlyJournalRowsCannotBeUsedAfterDeserialization()
    {
        using TempDirectory directory = new();
        string original = Path.Combine(directory.Path, "file.bin");
        string manifest = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        File.WriteAllBytes(original, [1, 2, 3]);
        File.WriteAllText(manifest, "{}");
        var stamp = new VerifiedOriginalStamp(original, RegularProfileFile.TryGetIdentity(original)!.Value,
            RegularProfileFile.TryGetIdentity(manifest)!.Value, "asset");
        var roundTrip = JsonSerializer.Deserialize<VerifiedOriginalStamp>(JsonSerializer.Serialize(stamp));
        Assert.Equal(stamp, roundTrip);
        Assert.False(roundTrip!.Matches());
    }

    [WindowsMediaReceiptTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenSameSizeWriterPreventsReceiptMatchEvenBeforeItWrites(bool writeManifest)
    {
        using TempDirectory directory = new();
        string original = Path.Combine(directory.Path, "file.bin");
        string manifest = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        File.WriteAllBytes(original, [1, 2, 3]);
        File.WriteAllBytes(manifest, [1, 2, 3]);
        var originalProof = MediaReceiptFile.Read(original);
        var manifestProof = MediaReceiptFile.Read(manifest);
        string path = writeManifest ? manifest : original;
        var stamp = new VerifiedOriginalStamp(original, originalProof ?? default, manifestProof ?? default, "asset");
        Assert.Equal(originalProof != null && manifestProof != null, stamp.Matches());
        using FileStream writer = new(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        Assert.Null(MediaReceiptFile.TryOpen(path));
        Assert.False(stamp.Matches());
        writer.Write([3, 2, 1]);
        writer.Flush(flushToDisk: true);
        Assert.False(stamp.Matches());
        writer.Dispose();
        Assert.False(stamp.Matches());
        if (originalProof != null && manifestProof != null)
        {
            var currentOriginal = Assert.IsType<RegularProfileFileIdentity>(MediaReceiptFile.Read(original));
            var currentManifest = Assert.IsType<RegularProfileFileIdentity>(MediaReceiptFile.Read(manifest));
            var staleJournal = stamp with { File = currentOriginal with { ChangeJournal = currentOriginal.ChangeJournal!.Value ^ 1 },
                Manifest = currentManifest };
            Assert.False(staleJournal.Matches());
        }
    }
}

public sealed class UnixMediaReceiptFileTests
{
    [Theory]
    [InlineData(0xEF53u, true)]        // ext2/3/4
    [InlineData(0x58465342u, true)]    // XFS
    [InlineData(0x9123683Eu, true)]    // Btrfs
    [InlineData(0xF2F52010u, true)]    // F2FS
    [InlineData(0x2FC12FC1u, true)]    // ZFS
    [InlineData(0xCA451A4Eu, true)]    // bcachefs
    [InlineData(0x01021994u, true)]    // tmpfs
    [InlineData(0x65735546u, false)]   // FUSE and fuseblk
    [InlineData(0x6969u, false)]       // NFS
    [InlineData(0xFF534D42u, false)]   // CIFS
    [InlineData(0xFE534D42u, false)]   // SMB2
    [InlineData(0x01021997u, false)]   // 9p
    [InlineData(0x794C7630u, false)]   // overlayfs
    [InlineData(0x4D44u, false)]       // FAT (whole-second or coarser times)
    [InlineData(0x5346544Eu, false)]   // NTFS (ntfs-3g/legacy driver)
    [InlineData(0u, false)]            // fstatfs failed
    public void OnlyLocalLinuxFilesystemsWithNanosecondTimesIssueReceipts(uint type, bool expected)
        => Assert.Equal(expected, RegularProfileFile.IsLinuxReceiptFileSystem(type));

    [Theory]
    [InlineData("apfs", 0x1000u, true)]
    [InlineData("apfs", 0u, false)]
    [InlineData("hfs", 0x1000u, false)]
    [InlineData("smbfs", 0u, false)]
    [InlineData("nfs", 0u, false)]
    [InlineData("macfuse", 0x1000u, false)]
    public void OnlyLocalApfsIssuesReceiptsOnMacOS(string name, uint flags, bool expected)
        => Assert.Equal(expected, RegularProfileFile.IsMacReceiptFileSystem(name, flags));

    [UnixMediaReceiptFact]
    public void AUnixReceiptSurvivesARestartAndARewriteWithRestoredSizeAndTimeBreaksIt()
    {
        using TempDirectory directory = new();
        (string original, string manifest) = Files(directory.Path);
        RegularProfileFileIdentity originalProof = Assert.IsType<RegularProfileFileIdentity>(MediaReceiptFile.Read(original));
        RegularProfileFileIdentity manifestProof = Assert.IsType<RegularProfileFileIdentity>(MediaReceiptFile.Read(manifest));
        // The version is the statx identity tagged with the filesystem; the plain stamp stays the cache identity.
        Assert.Equal(RegularProfileFile.TryGetIdentity(original), originalProof with { ChangeJournal = null, ChangeSequence = null });
        Assert.Equal(originalProof.ChangeJournal, manifestProof.ChangeJournal);
        Assert.Equal(originalProof.ChangedSeconds * 1_000_000_000 + originalProof.ChangedNanoseconds, originalProof.ChangeSequence);
        var stamp = new VerifiedOriginalStamp(original, originalProof, manifestProof, "asset");
        Assert.True(stamp.Matches());
        var restarted = JsonSerializer.Deserialize<VerifiedOriginalStamp>(JsonSerializer.Serialize(stamp))!;
        Assert.True(restarted.Matches());

        // Same size and restored modification time: only the status-change time, which no process can set, moves.
        // Kernels before multigrain timestamps (6.13) advance file times once per timer tick; leave that tick.
        Thread.Sleep(50);
        DateTime modified = File.GetLastWriteTimeUtc(original);
        File.WriteAllBytes(original, [3, 2, 1]);
        File.SetLastWriteTimeUtc(original, modified);
        Assert.False(restarted.Matches(null, out bool originalMismatch));
        Assert.True(originalMismatch);
        Assert.NotEqual(originalProof, MediaReceiptFile.Read(original));
    }

    [UnixMediaReceiptFact]
    public void AUnixReceiptRejectsAnEqualReplacementAndAnEditedManifest()
    {
        using TempDirectory directory = new();
        (string original, string manifest) = Files(directory.Path);
        var stamp = new VerifiedOriginalStamp(original, MediaReceiptFile.Read(original)!.Value, MediaReceiptFile.Read(manifest)!.Value, "asset");
        Assert.True(stamp.Matches());

        string replacement = original + ".replacement";
        File.WriteAllBytes(replacement, [1, 2, 3]);
        File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(original));
        File.Move(replacement, original, overwrite: true);
        Assert.False(stamp.Matches(null, out bool replaced));
        Assert.True(replaced);

        var current = new VerifiedOriginalStamp(original, MediaReceiptFile.Read(original)!.Value, MediaReceiptFile.Read(manifest)!.Value, "asset");
        Assert.True(current.Matches());
        File.AppendAllText(manifest, "\n");
        Assert.False(current.Matches(null, out bool originalChanged));
        Assert.False(originalChanged); // a changed manifest is a background recheck, not a repair
    }

    private static (string Original, string Manifest) Files(string directory)
    {
        string original = Path.Combine(directory, "file.bin");
        string manifest = Path.Combine(directory, MediaStore.ManifestFileName);
        File.WriteAllBytes(original, [1, 2, 3]);
        File.WriteAllText(manifest, "{}");
        return (original, manifest);
    }
}

// xUnit 2 has no dynamic skip: probe the test workspace at discovery. Network, FUSE and whole-second
// filesystems keep hashing, so the receipt tests only claim coverage where a version can be captured.
public sealed class UnixMediaReceiptFactAttribute : FactAttribute
{
    public UnixMediaReceiptFactAttribute()
    {
        if (OperatingSystem.IsWindows()) { Skip = "Windows receipts use the USN journal."; return; }
        using TempDirectory directory = new();
        string probe = Path.Combine(directory.Path, "probe.bin");
        File.WriteAllBytes(probe, [1]);
        if (MediaReceiptFile.Read(probe) == null)
            Skip = "The test workspace is on a filesystem without receipt versions (network, FUSE or whole-second times).";
    }
}

public sealed class WindowsMediaReceiptTheoryAttribute : TheoryAttribute
{
    public WindowsMediaReceiptTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Requires Windows mandatory file sharing.";
    }
}
