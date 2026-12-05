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
    public void VolumeGuidRootExtractionHandlesLongPathsAndRejectsNonVolumePaths()
    {
        const string root = @"\\?\Volume{01234567-89ab-cdef-0123-456789abcdef}";
        string longPath = root + @"\" + new string('a', 1200) + @"\file.bin";
        Assert.Equal(root, RegularProfileFile.TryExtractVolumeGuidRoot(root + @"\file.bin"));
        Assert.Equal(root, RegularProfileFile.TryExtractVolumeGuidRoot(longPath));
        Assert.Null(RegularProfileFile.TryExtractVolumeGuidRoot(root));
        Assert.Null(RegularProfileFile.TryExtractVolumeGuidRoot(@"\\?\C:\media\file.bin"));
        Assert.Null(RegularProfileFile.TryExtractVolumeGuidRoot(@"\\?\Volume{missing-brace\file.bin"));
    }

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

public sealed class WindowsMediaReceiptTheoryAttribute : TheoryAttribute
{
    public WindowsMediaReceiptTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Requires Windows mandatory file sharing.";
    }
}
