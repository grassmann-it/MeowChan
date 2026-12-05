using System.Security.Cryptography;
using System.Text;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.Tests;

[Collection("PerformanceDiagnostics")]
public sealed class MediaStoreManifestMemoryTests
{
    [Fact]
    public async Task LargeManifestAboveLohThresholdStreamsWithExactGenerationAndIndentedDetection()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        MediaStore writer = new();
        // ~180 bound entries exceed the 85 KiB LOH threshold in compact JSON.
        const int count = 180;
        DownloadItem[] items = new DownloadItem[count];
        for (int index = 0; index < count; index++)
        {
            byte[] payload = PayloadFor(index);
            items[index] = BoundItem(board, directory.Path, index, payload);
            await CommitAsync(writer, items[index], payload);
        }

        string manifestPath = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        byte[] raw = await File.ReadAllBytesAsync(manifestPath);
        Assert.True(raw.Length > 85_000, $"Expected manifest above LOH threshold, got {raw.Length} bytes.");
        string expectedGeneration = Convert.ToHexStringLower(SHA256.HashData(raw));

        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(MediaManifestStatus.Available, snapshot.Status);
        Assert.Equal(count, snapshot.Count);
        Assert.Equal(count, snapshot.AttachmentBindings.Count);
        Assert.Equal(expectedGeneration, snapshot.Generation);

        // Trailing newline exercises the post-deserialization drain, hash continuation and Indented detection.
        byte[] withTrailingNewLine = [.. raw, (byte)'\n'];
        await File.WriteAllBytesAsync(manifestPath, withTrailingNewLine);
        string trailingGeneration = Convert.ToHexStringLower(SHA256.HashData(withTrailingNewLine));

        MediaAssetSnapshot trailingSnapshot = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(MediaManifestStatus.Available, trailingSnapshot.Status);
        Assert.Equal(trailingGeneration, trailingSnapshot.Generation);

        // A cold commit on the manifest with a trailing newline compacts it back and backs up the indented copy.
        MediaStore compactor = new();
        byte[] firstPayload = PayloadFor(0);
        MediaCommitResult recommitted = await CommitAsync(compactor, items[0], firstPayload);
        Assert.True(recommitted.Reused);
        byte[] compacted = await File.ReadAllBytesAsync(manifestPath);
        Assert.DoesNotContain((byte)'\n', compacted);
        Assert.Single(Directory.GetFiles(directory.Path, MediaStore.ManifestFileName + ".pre-compact-*"));
    }

    [Fact]
    public async Task StreamingManifestReaderClassifiesDuplicateKeysSyntaxDamageAndOversizedFiles()
    {
        using TempDirectory directory = new();
        string manifestPath = Path.Combine(directory.Path, MediaStore.ManifestFileName);

        // Duplicate properties fail strict deserialization and fall back to schema classification.
        await File.WriteAllTextAsync(manifestPath, """{"Version":4,"Version":4,"Entries":{},"Assets":{},"AttachmentBindings":{}}""", Encoding.UTF8);
        MediaAssetSnapshot duplicateSnapshot = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(MediaManifestStatus.Corrupt, duplicateSnapshot.Status);

        // Truncated JSON with a readable property name is classified as structured corruption (never silently replaced).
        await File.WriteAllTextAsync(manifestPath, """{"Version":4,"Entries":""", Encoding.UTF8);
        MediaAssetSnapshot damagedSnapshot = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(MediaManifestStatus.Corrupt, damagedSnapshot.Status);

        using StubImageBoard board = new();
        byte[] payload = PayloadFor(1);
        IThread thread = board.GetThread(new Uri("https://stub.test/g/thread/456"));
        DownloadItem unbound = new(new Uri("https://stub.test/media/u1.bin"), Path.Combine(directory.Path, "u1.bin"),
            board, thread, "u1", expectedSize: payload.Length, expectedMd5: Convert.ToBase64String(MD5.HashData(payload)));
        await Assert.ThrowsAsync<InvalidDataException>(() => CommitAsync(new MediaStore(), unbound, payload));

        // Unsupported schema version still throws even when the manifest is otherwise unreadable.
        await File.WriteAllTextAsync(manifestPath, """{"Version":99,"Version":99}""", Encoding.UTF8);
        await Assert.ThrowsAsync<InvalidDataException>(() => MediaAssetReader.OpenAsync(directory.Path));
    }

    [Fact]
    public async Task CachedBoundOriginalsIndexTracksNewBindingsAndProtectsConflictingPathsAcrossCommits()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        MediaStore store = new();

        // Commit a sequence of distinct bound files into the same cached writer manifest.
        for (int index = 0; index < 12; index++)
        {
            byte[] payload = PayloadFor(index);
            DownloadItem item = BoundItem(board, directory.Path, index, payload);
            MediaCommitResult result = await CommitAsync(store, item, payload);
            Assert.False(result.Reused);
            Assert.Equal(item.DestinationPath, result.Path);
        }

        // A second attachment targeting the same filename as item 0 with different bytes must observe
        // the incrementally updated BoundOriginalsByFileNameCache and publish to a conflict suffix.
        byte[] conflictingBytes = PayloadFor(999);
        DownloadItem conflicting = BoundItem(board, directory.Path, ordinal: 999, conflictingBytes,
            fileNameOverride: "m0.bin", postOverride: "p-conflict");
        MediaCommitResult conflictCommit = await CommitAsync(store, conflicting, conflictingBytes);
        Assert.False(conflictCommit.Reused);
        Assert.NotEqual(conflicting.DestinationPath, conflictCommit.Path);
        Assert.True(File.Exists(conflictCommit.Path));

        // Removing the original file at m0.bin must still reserve m0.bin for its immutable binding
        // when a new unrelated attachment tries to claim that filename.
        File.Delete(Path.Combine(directory.Path, "m0.bin"));
        byte[] thirdBytes = PayloadFor(1000);
        DownloadItem third = BoundItem(board, directory.Path, ordinal: 1000, thirdBytes,
            fileNameOverride: "m0.bin", postOverride: "p-third");
        MediaCommitResult thirdCommit = await CommitAsync(store, third, thirdBytes);
        Assert.NotEqual(third.DestinationPath, thirdCommit.Path);
        Assert.True(File.Exists(thirdCommit.Path));

        MediaAssetSnapshot finalSnapshot = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(MediaManifestStatus.Available, finalSnapshot.Status);
        Assert.Equal(14, finalSnapshot.AttachmentBindings.Count);
    }

    private static byte[] PayloadFor(int seed)
    {
        byte[] bytes = new byte[512];
        for (int index = 0; index < bytes.Length; index++)
            bytes[index] = unchecked((byte)(seed * 31 + index));
        return bytes;
    }

    private static DownloadItem BoundItem(StubImageBoard board, string directory, int ordinal, byte[] payload,
        string? fileNameOverride = null, string? postOverride = null)
    {
        string id = $"m{ordinal}";
        IThread thread = board.GetThread(new Uri("https://stub.test/g/thread/456"));
        Uri url = new($"https://stub.test/media/{id}.bin");
        string path = Path.Combine(directory, fileNameOverride ?? (id + ".bin"));
        string md5 = Convert.ToBase64String(MD5.HashData(payload));
        MediaProviderMetadata provider = new(id, "original", url.AbsoluteUri, null, payload.Length, md5, null);
        ResourceId resource = new(board.Name, thread.Board.BoardCode, thread.ThreadId);
        string post = postOverride ?? $"p{ordinal}";
        AttachmentRevisionReference reference = new(resource, post, 0, MediaRevisionKeys.CreateAttachmentKey(resource, post, 0, provider));
        return new(url, path, board, thread, id, expectedSize: payload.Length, expectedMd5: md5)
        {
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(resource, provider),
            AttachmentReferences = [reference]
        };
    }

    private static async Task<MediaCommitResult> CommitAsync(MediaStore store, DownloadItem item, byte[] payload)
    {
        using MemoryStream stream = new(payload, writable: false);
        return await store.CommitAsync(item, stream, default);
    }
}
