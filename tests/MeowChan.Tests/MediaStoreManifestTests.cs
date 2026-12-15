using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;
using Xunit.Abstractions;

namespace MeowChan.Tests;

[Collection("PerformanceDiagnostics")]
public sealed class MediaStoreManifestTests(ITestOutputHelper output)
{
    private static readonly byte[] Payload = Enumerable.Range(0, 600_000).Select(i => (byte)i).ToArray();
    private static readonly string Md5 = Convert.ToBase64String(MD5.HashData(Payload));
    private static readonly string Sha1 = Convert.ToBase64String(SHA1.HashData(Payload));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneManifestParseServesAWholeThreadAndVerificationHashesOnlySha256(bool bound)
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        const int count = 24;
        DownloadItem[] items = Enumerable.Range(0, count).Select(i => Item(board, directory.Path, i, bound)).ToArray();
        MediaStore writer = new();
        foreach (DownloadItem item in items) await Commit(writer, item);

        MediaStore reader = new();
        using var run = PerformanceDiagnostics.BeginRun("writer-manifest-cache", board.Name, directory.Path, countEveryEvent: true);
        foreach (DownloadItem item in items) Assert.NotNull(await reader.TryRestoreAsync(item, default));
        long manifestBytes = new FileInfo(Path.Combine(directory.Path, MediaStore.ManifestFileName)).Length;
        Assert.Equal(manifestBytes, Assert.Single(run.Snapshot().Events.Where(e => e.Phase == "media.manifest.parse")).Value);
        var hashes = run.Snapshot().Events.Where(e => e.Phase == "media.file.hash").ToArray();
        Assert.Equal(count, hashes.Length);
        Assert.All(hashes, e => Assert.Equal(0, e.Value));
        Assert.DoesNotContain(run.Snapshot().Events, e => e.Phase == "media.manifest.write");
    }

    [Fact]
    public async Task ReleasingOrDisablingTheWriterCacheReopensTheSameVerifiedManifest()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        DownloadItem item = Item(board, directory.Path, 0, bound: false);
        MediaStore store = new();
        MediaCommitResult saved = await Commit(store, item);
        using var run = PerformanceDiagnostics.BeginRun("writer-cache-release", board.Name, directory.Path, countEveryEvent: true);

        async Task Restore(int expectedParses)
        {
            MediaCommitResult? actual = await store.TryRestoreAsync(item, default);
            Assert.Equal(saved.AssetId, Assert.IsType<MediaCommitResult>(actual).AssetId);
            Assert.Equal(expectedParses, run.Snapshot().Events.Count(e => e.Phase == "media.manifest.parse"));
        }

        await Restore(0);
        store.ReleaseWriterManifests();
        await Restore(1);
        await Restore(1);
        store.SetWriterManifestCacheMiB(0);
        await Restore(2);
        await Restore(3);
        store.SetWriterManifestCacheMiB(MediaStore.WriterManifestCacheMaxMiB);
        await Restore(4);
        await Restore(4);
        Assert.DoesNotContain(run.Snapshot().Events, e => e.Phase == "media.manifest.write");
    }

    [Fact]
    public async Task AnAtomicReplacementWithTheSameLengthAndMtimeInvalidatesTheManifest()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        DownloadItem item = Item(board, directory.Path, 0, bound: false);
        MediaStore store = new();
        MediaCommitResult result = await Commit(store, item);
        Assert.NotNull(await store.TryRestoreAsync(item, default));

        string path = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        string replacement = path + ".replacement";
        byte[] bytes = await File.ReadAllBytesAsync(path);
        string edited = Encoding.UTF8.GetString(bytes).Replace(result.Sha256, new string('0', 64), StringComparison.Ordinal);
        Assert.Equal(bytes.Length, Encoding.UTF8.GetByteCount(edited));
        await File.WriteAllTextAsync(replacement, edited);
        File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(path));
        File.Move(replacement, path, overwrite: true);

        using var run = PerformanceDiagnostics.BeginRun("writer-manifest-replacement", board.Name, directory.Path, countEveryEvent: true);
        // No provider hashes: a damaged manifest checksum cannot fall through to orphan recovery.
        DownloadItem simple = new(item.DownloadUri, item.DestinationPath, board, item.Thread, item.MediaIdentifier);
        Assert.Null(await store.TryRestoreAsync(simple, default));
        Assert.Single(run.Snapshot().Events.Where(e => e.Phase == "media.manifest.parse"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DownloadReappliesItsBindingToTheGenerationInstalledDuringPublication(int replacementAt)
    {
        using TempDirectory live = new(), sync = new();
        using StubImageBoard board = new();
        var store = new MediaStore();
        await Commit(store, Item(board, live.Path, 0, true));
        await Commit(store, Item(board, sync.Path, 0, true));
        var external = await Commit(store, Item(board, sync.Path, 1, true));
        File.Copy(external.Path, Path.Combine(live.Path, Path.GetFileName(external.Path)));
        string manifest = Path.Combine(live.Path, MediaStore.ManifestFileName);
        string replacement = manifest + ".sync";
        File.Copy(Path.Combine(sync.Path, MediaStore.ManifestFileName), replacement);
        var writer = new MediaStore((from, to, overwrite) =>
        {
            if (File.Exists(replacement) && replacementAt == (to == manifest ? 1 : 0))
                File.Move(replacement, manifest, overwrite: true);
            File.Move(from, to, overwrite);
            if (File.Exists(replacement) && replacementAt == 2 && to == manifest)
                File.Move(replacement, manifest, overwrite: true);
        });
        DownloadItem local = Item(board, live.Path, 2, true);
        await Commit(writer, local);
        var snapshot = await MediaAssetReader.OpenAsync(live.Path);
        Assert.Equal(3, snapshot.Count);
        Assert.Equal(3, snapshot.AttachmentBindings.Count);
        for (int index = 0; index < 3; index++)
            Assert.NotNull(await new MediaStore().TryRestoreAsync(Item(board, live.Path, index, true), default));
    }

    [Fact]
    public async Task RehashingABoundOriginalKeepsItsDurableReceipt()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        DownloadItem item = Item(board, directory.Path, 0, bound: true);
        item = item.WithWorkAuthority(item.Thread.Url, 1);
        MediaCommitResult saved = await Commit(new MediaStore(), item);
        string manifest = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        bool supportsReceipts = MediaReceiptFile.Read(saved.Path) != null && MediaReceiptFile.Read(manifest) != null;

        int hashes = 0;
        MediaStore reader = new(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes));
        MediaCommitResult restored = Assert.IsType<MediaCommitResult>(await reader.TryRestoreAsync(item, default));
        Assert.Equal(1, hashes);
        Assert.True(restored.Reused);
        Assert.Equal(saved.AssetId, restored.AssetId);
        if (supportsReceipts)
            Assert.True(Assert.IsType<VerifiedOriginalStamp>(restored.Verification).Matches());
        else
            Assert.Null(restored.Verification);
    }

    [Fact]
    public async Task AnOwnedManifestCommitDoesNotReviveProofFromBeforeAnExternalEdit()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        board.ThreadFactory = _ => thread;
        DownloadItem first = Item(board, directory.Path, 0, bound: true);
        DownloadItem second = Item(board, directory.Path, 1, bound: true);
        DownloadItem third = Item(board, directory.Path, 2, bound: true);
        first = first.WithWorkAuthority(thread.Url, 1);
        second = second.WithWorkAuthority(thread.Url, 1);
        third = third.WithWorkAuthority(thread.Url, 1);
        MediaStore store = new();

        var firstCommit = await Commit(store, first);
        string path = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        // Windows requires USN evidence. Other platforms fall back to byte verification
        // when the original or manifest cannot supply a native version.
        bool canProve = OperatingSystem.IsWindows()
            || MediaReceiptFile.Read(first.DestinationPath) != null && MediaReceiptFile.Read(path) != null;
        if (canProve)
        {
            AssertReceipt(firstCommit, true, "First receipt after the commit returned");
        }
        var secondCommit = await Commit(store, second);
        if (!canProve)
        {
            Assert.Null(firstCommit.Verification);
            Assert.Null(secondCommit.Verification);
            Assert.True((await store.TryRestoreAsync(first, default))!.Reused);
            Assert.Null((await store.TryRestoreAsync(first, default))!.Verification);
            return;
        }
        AssertReceipt(firstCommit, true, "First receipt after a second owned publication");
        AssertReceipt(secondCommit, true, "Second receipt after the commit returned");
        await File.AppendAllTextAsync(path, "\n");
        AssertReceipt(firstCommit, false, "First receipt after the external edit");

        var thirdCommit = await Commit(store, third);
        AssertReceipt(thirdCommit, true, "Third receipt after the commit returned");
        AssertReceipt(firstCommit, false, "First receipt after publication following the external edit");
        AssertReceipt(secondCommit, false, "Second receipt after publication following the external edit");

        void AssertReceipt(MediaCommitResult commit, bool expected, string step)
        {
            var proof = commit.Verification;
            bool originalChanged = false;
            bool matches = proof != null && proof.Matches(null, out originalChanged);
            output.WriteLine($"{step}. Matches: {matches}; original changed: {originalChanged}.");
            output.WriteLine($"Original: saved {proof?.File}; current {MediaReceiptFile.Read(commit.Path) ?? RegularProfileFile.TryGetIdentity(commit.Path)}.");
            output.WriteLine($"Manifest: saved {proof?.Manifest}; current {MediaReceiptFile.Read(path) ?? RegularProfileFile.TryGetIdentity(path)}.");
            Assert.IsType<VerifiedOriginalStamp>(proof);
            Assert.Equal(expected, matches);
        }
    }

    [Fact]
    public async Task RepairRefusesAnOriginalReplacedAtPublicationAuthorization()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        DownloadItem item = Item(board, directory.Path, 0, bound: true);
        item = item.WithWorkAuthority(item.Thread.Url, 1);
        MediaStore store = new();
        MediaCommitResult original = await Commit(store, item);
        string manifest = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        byte[] manifestBefore = await File.ReadAllBytesAsync(manifest);
        await File.WriteAllBytesAsync(original.Path, new byte[] { 1, 2, 3 });
        byte[] externalBytes = [4, 5, 6];
        string external = Path.Combine(directory.Path, "external.bin");
        await File.WriteAllBytesAsync(external, externalBytes);
        var repair = item.WithPublicationAuthorization(() => File.Move(external, original.Path, overwrite: true));

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => Commit(store, repair));

        Assert.Equal("The damaged bound asset changed during repair.", failure.Message);
        Assert.Equal(externalBytes, await File.ReadAllBytesAsync(original.Path));
        Assert.Equal(manifestBefore, await File.ReadAllBytesAsync(manifest));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.corrupt-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdenticalPublicationChecksManifestBytesWhenHandleIdentityIsUnavailable(bool changed)
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        DownloadItem item = Item(board, directory.Path, 0, bound: true);
        await Commit(new MediaStore(), item);
        string path = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        byte[] before = await File.ReadAllBytesAsync(path);

        int handleProbes = 0;
        int publications = 0;
        MediaStore fallback = new((source, destination, replace) =>
        {
            File.Move(source, destination, replace);
            if (destination == path) publications++;
        }, readWriterManifestHandleIdentity: _ =>
        {
            handleProbes++;
            return null;
        });

        // Model the Windows fallback where a probe of the name succeeds but the open handle has no file ID.
        if (changed)
        {
            DownloadItem concurrent = item.WithPublicationAuthorization(() => File.AppendAllText(path, "\n"));
            await Assert.ThrowsAsync<InvalidDataException>(() => Commit(fallback, concurrent));
            Assert.Equal(1, handleProbes);
            Assert.Equal(before.Concat(new byte[] { (byte)'\n' }).ToArray(), await File.ReadAllBytesAsync(path));
        }
        else
        {
            Assert.True((await Commit(fallback, item)).Reused);
            Assert.True((await Commit(fallback, item)).Reused);
            Assert.Equal(2, handleProbes);
            Assert.Equal(before, await File.ReadAllBytesAsync(path));
        }
        Assert.Equal(0, publications);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReleasedManifestAndInterruptedPublicationPreserveTheOriginalAsset(bool interrupted)
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        DownloadItem item = Item(board, directory.Path, 0, bound: false);
        await File.WriteAllBytesAsync(item.DestinationPath, Payload);
        string primary = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        string previous = interrupted ? Path.Combine(directory.Path, ".meowchan-manifest-publishing.json") : primary;
        using (var fixture = typeof(MediaStoreManifestTests).Assembly.GetManifestResourceStream("media-manifest-v113.json")!)
        await using (var file = File.Create(previous)) await fixture.CopyToAsync(file);
        byte[] old = await File.ReadAllBytesAsync(previous);
        var writer = new MediaStore();
        Assert.True((await Commit(writer, item)).Reused);
        byte[] compact = await File.ReadAllBytesAsync(primary);
        string backup = Assert.Single(Directory.GetFiles(directory.Path, MediaStore.ManifestFileName + ".pre-compact-*"));
        Assert.Equal(old, await File.ReadAllBytesAsync(backup));
        Assert.True(compact.Length < old.Length);
        Assert.DoesNotContain((byte)'\n', compact);
        var snapshot = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal("a125fec596f8f4945093f44d581936ac3ac2ced9999ea5d362738945e8278979", Assert.Single(snapshot.GetPage()).AssetId);
        Assert.True((await Commit(new MediaStore(), item)).Reused);
        Assert.Equal(compact, await File.ReadAllBytesAsync(primary));
        Assert.Equal(backup, Assert.Single(Directory.GetFiles(directory.Path, MediaStore.ManifestFileName + ".pre-compact-*")));
        Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
    }

    [Fact]
    public async Task PrettyManifestMigratesOnceAndSubsequentIdenticalCommitsKeepItsIdentity()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        DownloadItem[] items = Enumerable.Range(0, 24).Select(i => Item(board, directory.Path, i, bound: true)).ToArray();
        string path = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        int publications = 0;
        MediaStore store = new((source, destination, replace) =>
        {
            File.Move(source, destination, replace);
            if (destination == path) publications++;
        });
        foreach (DownloadItem item in items) await Commit(store, item);
        Assert.Equal(items.Length, publications);

        JsonObject legacy = JsonNode.Parse(await File.ReadAllBytesAsync(path))!.AsObject();
        // Recreate the null fields emitted by the former v4 writer, as well as its indentation.
        foreach (var bindingEntry in legacy["AttachmentBindings"]!.AsObject())
        {
            JsonNode binding = bindingEntry.Value!;
            binding["Provider"]!["ExpectedSha256"] = null;
            binding["Provider"]!["ExpectedSha1"] = null;
            binding["Provider"]!["ProviderSizeHint"] = null;
            binding["Provider"]!["OriginalFileName"] = null;
            binding["Acceptance"]!["ProfileId"] = null;
            binding["Acceptance"]!["PluginOwnerId"] = null;
            binding["Acceptance"]!["SourceId"] = null;
            binding["Acceptance"]!["PolicyRevision"] = null;
        }
        foreach (var entry in legacy["Entries"]!.AsObject()) entry.Value!["OriginalFileName"] = null;
        foreach (var asset in legacy["Assets"]!.AsObject()) asset.Value!["Entry"]!["OriginalFileName"] = null;
        byte[] before = JsonSerializer.SerializeToUtf8Bytes(legacy, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllBytesAsync(path, before);
        MediaAssetSnapshot old = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(items.Length, old.Count);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));

        using var run = PerformanceDiagnostics.BeginRun("writer-manifest-compaction", board.Name, directory.Path, countEveryEvent: true);
        Assert.True((await Commit(store, items[0])).Reused);
        byte[] after = await File.ReadAllBytesAsync(path);
        Assert.True(after.Length * 4 < before.Length * 3);
        output.WriteLine($"24 bound originals, v4 manifest: {before.Length} -> {after.Length} bytes");
        Assert.DoesNotContain((byte)'\n', after);
        Assert.Equal(items.Length + 1, publications);
        foreach (DownloadItem item in items) Assert.True((await Commit(store, item)).Reused);
        Assert.Equal(items.Length + 1, publications);
        Assert.Single(run.Snapshot().Events.Where(e => e.Phase == "media.manifest.parse"));
        Assert.Single(run.Snapshot().Events.Where(e => e.Phase == "media.manifest.write"));
        var current = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(old.GetPage().ToArray(), current.GetPage().ToArray());
        Assert.Equal(old.AttachmentBindings.OrderBy(p => p.Key), current.AttachmentBindings.OrderBy(p => p.Key));
    }

    [Fact]
    public async Task HistoricalBindingStillMeasuresMissingSha1AndRecommitStoresIt()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        DownloadItem item = Item(board, directory.Path, 0, bound: true);
        MediaStore store = new();
        await Commit(store, item);
        string path = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        JsonObject legacy = JsonNode.Parse(await File.ReadAllBytesAsync(path))!.AsObject();
        legacy["Version"] = 3;
        foreach (var entry in legacy["Entries"]!.AsObject()) entry.Value!.AsObject().Remove("Sha1");
        foreach (var asset in legacy["Assets"]!.AsObject()) asset.Value!["Entry"]!.AsObject().Remove("Sha1");
        string key = item.AttachmentReferences[0].RevisionKey;
        legacy["AttachmentBindings"]![key]!["Actual"]!.AsObject().Remove("Sha1");
        await File.WriteAllTextAsync(path, legacy.ToJsonString());

        using var run = PerformanceDiagnostics.BeginRun("writer-manifest-historical-sha1", board.Name, directory.Path, countEveryEvent: true);
        Assert.NotNull(await store.TryRestoreAsync(item, default));
        Assert.Equal(2, Assert.Single(run.Snapshot().Events.Where(e => e.Phase == "media.file.hash")).Value);
        Assert.True((await Commit(store, item)).Reused);
        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(4, snapshot.ManifestVersion);
        Assert.Equal(Sha1, Assert.Single(snapshot.GetPage()).Sha1);
        Assert.Null(snapshot.FindAttachmentBinding(key)!.Actual.Sha1);
    }

    [Fact]
    public void StrictRestoreConflictCheckTreatsCaseVariantNamesAsConflictingOnWindowsAndMacOS()
    {
        (string FileName, long Length, string Sha256, string? Md5)[] claims =
        [
            ("Image.jpg", 10, new string('a', 64), "md5a"),
            ("image.jpg", 10, new string('b', 64), "md5b")
        ];
        Assert.True(MediaStore.HasConflictingFileClaims(claims, caseInsensitiveFileNames: true));
        Assert.False(MediaStore.HasConflictingFileClaims(claims, caseInsensitiveFileNames: false));

        (string FileName, long Length, string Sha256, string? Md5)[] matching =
        [
            ("Image.jpg", 10, new string('a', 64), "md5a"),
            ("image.jpg", 10, new string('A', 64), "md5a")
        ];
        Assert.False(MediaStore.HasConflictingFileClaims(matching, caseInsensitiveFileNames: true));
    }

    [Fact]
    public async Task ConsecutiveManifestPublicationsSucceedWhilePassiveReaderHoldsEarlierGeneration()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        MediaStore store = new();
        await Commit(store, Item(board, directory.Path, 0, bound: true));
        string manifestPath = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        byte[] firstGeneration = await File.ReadAllBytesAsync(manifestPath);

        using (FileStream passiveReader = new(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            // Two consecutive publications reuse the fixed claimed manifest name while the passive reader keeps generation 1 open.
            await Commit(store, Item(board, directory.Path, 1, bound: true));
            await Commit(store, Item(board, directory.Path, 2, bound: true));

            byte[] readFromHeld = new byte[firstGeneration.Length];
            await passiveReader.ReadExactlyAsync(readFromHeld);
            Assert.Equal(-1, passiveReader.ReadByte());
            Assert.Equal(firstGeneration, readFromHeld);
        }

        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(3, snapshot.Count);
    }

    private static DownloadItem Item(StubImageBoard board, string directory, int ordinal, bool bound)
    {
        string id = $"m{ordinal}";
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        Uri url = new($"https://stub.test/media/{id}.bin");
        string path = Path.Combine(directory, id + ".bin");
        if (!bound) return new(url, path, board, thread, id, expectedSize: Payload.Length, expectedMd5: Md5);
        MediaProviderMetadata provider = new(id, "original", url.AbsoluteUri, null, Payload.Length, Md5, null);
        ResourceId resource = new(board.Name, thread.Board.BoardCode, thread.ThreadId);
        string post = $"p{ordinal}";
        AttachmentRevisionReference reference = new(resource, post, 0, MediaRevisionKeys.CreateAttachmentKey(resource, post, 0, provider));
        return new(url, path, board, thread, id, expectedSize: Payload.Length, expectedMd5: Md5)
        {
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(resource, provider),
            AttachmentReferences = [reference]
        };
    }

    private static async Task<MediaCommitResult> Commit(MediaStore store, DownloadItem item)
    {
        using MemoryStream stream = new(Payload, writable: false);
        return await store.CommitAsync(item, stream, default);
    }
}
