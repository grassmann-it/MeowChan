using MeowChan.Archive;
using MeowChan.Tests.GoalFixtures;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ArchiveExportMarkerSizeTests
{
    [Theory]
    [InlineData(1_999_999)]
    [InlineData(2_000_000)]
    [InlineData(2_000_001)]
    public async Task WriterAndReaderAgreeAtExactUtf8Boundary(int length)
    {
        await using NativeTransferArchiveFixture fixture = await NativeTransferArchiveFixture.CreateAsync();
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(fixture.ProfilePath);
        using TempDirectory output = new();
        string destination = Path.Combine(output.Path, "export");
        var export = await ArchiveHtmlExporter.ExportAsync(reader, fixture.ThreadId, destination, new(false));
        string marker = Path.Combine(destination, ArchiveExportMetadataFile.Name);
        // Keep the original timestamp, including its variable number of fractional digits.
        int padding = length - (int)new FileInfo(marker).Length;
        var metadata = export.Metadata! with { SourceUrl = export.Metadata!.SourceUrl + new string('x', padding) };
        File.Delete(marker);

        Task Write() => ArchiveExportMetadataFile.WriteMarkerAsync(destination, metadata, CancellationToken.None);
        if (length > 2_000_000)
        {
            await Assert.ThrowsAsync<InvalidDataException>(Write);
            Assert.Empty(Directory.GetFiles(destination, ArchiveExportMetadataFile.Name + "*"));
            return;
        }
        await Write();
        Assert.Equal(length, new FileInfo(marker).Length);
        var inspection = await ArchiveHtmlExporter.InspectAsync(destination, fixture.ThreadId);
        Assert.Equal(metadata.SourceUrl, inspection.Metadata.SourceUrl);
        Assert.False(inspection.RequiresBackup);
    }

    [Fact]
    public async Task OversizeDoesNotPublishNewExportOrMarkLegacyFolder()
    {
        await using NativeTransferArchiveFixture fixture = await NativeTransferArchiveFixture.CreateAsync();
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(fixture.ProfilePath);
        using TempDirectory output = new();
        string destination = Path.Combine(output.Path, "export");
        // Grow one serialized field instead of creating thousands of media files.
        ArchiveHtmlExportOptions options = new(false) { Language = new string('x', 2_000_000) };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            ArchiveHtmlExporter.ExportAsync(reader, fixture.ThreadId, destination, options));
        Assert.Equal(ArchiveExportMetadataFile.MarkerSizeError, error.Message);
        Assert.False(Directory.Exists(destination));
        Assert.Empty(Directory.GetDirectories(output.Path, ".meowchan-export-*"));

        string legacy = Directory.CreateDirectory(Path.Combine(output.Path, "ochan-legacy")).FullName;
        string index = Path.Combine(legacy, "index.html");
        File.WriteAllText(index, "4chan /b/ 7001");
        using (var connection = ArchiveSql.OpenConnection(reader.DatabasePath, SqliteOpenMode.ReadWrite))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE archive_threads SET url = url || $padding";
            command.Parameters.AddWithValue("$padding", new string('x', 2_000_000));
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            ArchiveExportLegacy.AssociateAsync(reader, fixture.ThreadId, legacy));
        Assert.Equal(ArchiveExportMetadataFile.MarkerSizeError, error.Message);
        Assert.Equal(index, Assert.Single(Directory.GetFiles(legacy)));
        Assert.Equal("4chan /b/ 7001", File.ReadAllText(index));
    }
}
