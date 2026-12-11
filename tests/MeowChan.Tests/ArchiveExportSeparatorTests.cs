using MeowChan.Archive;
using MeowChan.Tests.GoalFixtures;

namespace MeowChan.Tests;

public sealed class ArchiveExportSeparatorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateDistinguishesLiteralBackslashFromMediaDirectory(bool collection)
    {
        await using NativeTransferArchiveFixture fixture = await NativeTransferArchiveFixture.CreateAsync();
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(fixture.ProfilePath);
        using TempDirectory output = new();
        string destination = Path.Combine(output.Path, "export");
        var id = fixture.ThreadId;
        IReadOnlyList<ArchiveExportFile> files = collection
            ? (await ArchiveCollectionHtmlExporter.ExportAsync(reader, [id], destination)).Metadata!.Files
            : (await ArchiveHtmlExporter.ExportAsync(reader, id, destination)).Metadata!.Files;
        string media = Directory.EnumerateFiles(Path.Combine(destination, "media")).First();
        string name = Path.GetFileName(media);
        Assert.Contains(files, file => file.Path == "media/" + name);
        string extra = @"media\" + name;
        string path = Path.Combine(destination, extra);
        byte[] original = await File.ReadAllBytesAsync(media);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.DoesNotContain(files, file => file.Path == extra);
            return;
        }

        byte[] foreign = [0, 255, 17, 93];
        await File.WriteAllBytesAsync(path, foreign);
        string? backup;
        if (collection)
        {
            var inspection = await ArchiveCollectionHtmlExporter.InspectAsync(destination, [id]);
            Assert.Equal(extra, Assert.Single(inspection.ExtraPaths));
            backup = (await ArchiveCollectionHtmlExporter.UpdateAsync(reader, [id], destination,
                inspection.Metadata.ExportId, inspection.Metadata.Generation, inspection.ObservedFingerprint,
                confirmPreserveBackup: true)).BackupDirectory;
        }
        else
        {
            var inspection = await ArchiveHtmlExporter.InspectAsync(destination, id);
            Assert.Equal(extra, Assert.Single(inspection.ExtraPaths));
            backup = (await ArchiveHtmlExporter.UpdateAsync(reader, id, destination,
                inspection.Metadata.ExportId, inspection.Metadata.Generation, confirmPreserveBackup: true,
                expectedObservedFingerprint: inspection.ObservedFingerprint)).BackupDirectory;
        }
        Assert.NotNull(backup);
        Assert.Equal(foreign, await File.ReadAllBytesAsync(Path.Combine(backup, extra)));
        Assert.Equal(original, await File.ReadAllBytesAsync(media));
    }

    [Fact]
    public async Task LegacyAssociationRejectsUnrepresentableNameBeforePublishingMarker()
    {
        if (OperatingSystem.IsWindows()) return;
        await using NativeTransferArchiveFixture fixture = await NativeTransferArchiveFixture.CreateAsync();
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(fixture.ProfilePath);
        using TempDirectory output = new();
        string legacy = Directory.CreateDirectory(Path.Combine(output.Path, "ochan-legacy")).FullName;
        await File.WriteAllTextAsync(Path.Combine(legacy, "index.html"), "4chan /b/ 7001");
        string path = Path.Combine(legacy, @"media\abc.jpg");
        await File.WriteAllTextAsync(path, "keep");

        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveExportLegacy.AssociateAsync(reader, fixture.ThreadId, legacy));
        Assert.False(File.Exists(Path.Combine(legacy, ArchiveExportMetadataFile.Name)));
        Assert.Equal("keep", await File.ReadAllTextAsync(path));
    }
}
