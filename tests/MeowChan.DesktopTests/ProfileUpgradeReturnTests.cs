using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

public sealed class ProfileUpgradeReturnTests
{
    [Fact]
    public void InsufficientSpaceLeavesTheSourceGenerationUntouched()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        byte[] settings = File.ReadAllBytes(Path.Combine(source, "settings.json"));
        IOException failure = Assert.Throws<IOException>(() => ProfileUpgrade.Open(source, root.Path, availableBytes: _ => 0));
        Assert.Contains("insufficient space", failure.Message, StringComparison.Ordinal);
        Assert.Equal(settings, File.ReadAllBytes(Path.Combine(source, "settings.json")));
        Assert.False(Directory.Exists(source + ".1.2.0"));
    }

    [Fact]
    public void UnknownWritablePartStopsBeforePublishingAnUpgrade()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string tabs = Path.Combine(source, BooruSearchTabStore.FileName);
        const string future = """{"version":21,"state":{}}""";
        File.WriteAllText(tabs, future);
        var failure = Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, root.Path));
        Assert.Contains("unsupported format 21", failure.Message, StringComparison.Ordinal);
        Assert.Equal(future, File.ReadAllText(tabs));
        Assert.False(Directory.Exists(source + ".1.2.0"));
    }

    [Fact]
    public void DamagedSnapshotCannotBeRestoredOrAdmittedForTheFirstTime()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string target;
        using (ProfileLease lease = ProfileUpgrade.Open(source, root.Path))
            target = lease.ProfileDirectory;
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(target));
        string damaged = Path.Combine(backup, ProfileSnapshot.DataName, "settings.json");
        byte[] bytes = File.ReadAllBytes(damaged);
        bytes[^1] ^= 1;
        File.WriteAllBytes(damaged, bytes);
        string restore = Path.Combine(root.Path, "restored");
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Throws<InvalidDataException>(() => snapshot.Restore(backup, restore));
        Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, root.Path));
        Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(target, root.Path));
        Assert.False(Directory.Exists(restore));
        Assert.Equal(ProfileManifest.Preparing, ProfileManifest.Read(target)!.State);
        Assert.NotEqual(bytes, File.ReadAllBytes(Path.Combine(source, "settings.json")));
    }

    [Fact]
    public void CancellationAtPublicationLeavesOneRetryableGeneration()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        using CancellationTokenSource cancellation = new();
        Assert.Throws<OperationCanceledException>(() => ProfileUpgrade.Open(source, root.Path,
            beforePublish: cancellation.Cancel, token: cancellation.Token));
        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
        Guid generation;
        using (ProfileLease first = ProfileUpgrade.Open(source, root.Path))
        {
            var manifest = ProfileManifest.Read(first.ProfileDirectory)!;
            Assert.Equal(ProfileManifest.Preparing, manifest.State);
            generation = manifest.Generation;
            Assert.Throws<IOException>(() => ProfileUpgrade.Open(source, root.Path));
        }
        using ProfileLease second = ProfileUpgrade.Open(source, root.Path);
        Assert.Equal(generation, ProfileManifest.Read(second.ProfileDirectory)!.Generation);
        ProfileUpgrade.Complete(second, []);
        Assert.Equal(ProfileManifest.Ready, ProfileManifest.Read(second.ProfileDirectory)!.State);
        Assert.Single(Directory.EnumerateDirectories(root.Path, "*.1.2.0"));
    }

    [Fact]
    public void PrivateV4ReviewReceiptIsPreservedAsItsOwnStoreFixture()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        var operation = Guid.NewGuid();
        var document = $$"""
            {"Version":4,"Revision":1,"Tags":[],"Threads":[],"Media":[],"LocalOccurrences":[],"LocalMedia":[],
             "Aliases":[],"LastReview":{"OperationId":"{{operation:D}}","Revision":1}
            }
            """;
        File.WriteAllText(Path.Combine(source, PrivateTagStore.FileName), document);
        using ProfileLease lease = ProfileUpgrade.Open(source, root.Path);
        Assert.Equal("1.2.0", ProfileManifest.Read(lease.ProfileDirectory)!.Parts[PrivateTagStore.FileName].MinimumReader);
        var store = new PrivateTagStore(lease.ProfileDirectory, lease);
        Assert.Equal(new PrivateTagReviewReceipt(operation, 1), store.LastReviewReceipt());
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
        string restored = Path.Combine(root.Path, "review-restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        Assert.Equal(document, File.ReadAllText(Path.Combine(restored, PrivateTagStore.FileName)));
    }

    [Legacy113WriterFact]
    public async Task ReleasedWriterCanEditAndReopenTheRestoredGenerationAfterUpgradeUse()
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "original");
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        const string originalName = "original.png";
        byte[] original = BooruUiFixtures.Png(5);
        await File.WriteAllBytesAsync(Path.Combine(downloads, originalName), original);
        using (Legacy113ProfileWriter historical = new())
        {
            await historical.WriteAsync(source, downloads, originalName);
            await historical.WriteTabsAsync(source, draft: false);
        }

        string working;
        string workingOriginal;
        await using (DesktopSessionHost host = new(source, providers: [], admitProfileUpgrade: true))
        {
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            working = host.ProfileDirectory;
            Assert.NotEqual(source, working);
            Assert.NotEqual(downloads, host.Config.DownloadPath);
            workingOriginal = Path.Combine(host.Config.DownloadPath, originalName);
            Assert.Equal(original, await File.ReadAllBytesAsync(workingOriginal));
        }

        await BooruSearchTabPersistenceTests.ReopenLegacyPageWithKnownEndAsync(working, editDeferredTab: true);
        using (ProfileLease lease = ProfileLease.Acquire(working))
        {
            var catalog = new BooruCatalogStore(working, lease);
            var previous = Assert.Single(catalog.Read().Posts);
            Assert.Equal("fixture-asset", previous.LocalAssetId);
            Assert.NotNull(previous.LocalPath);
            Assert.Equal(original, await File.ReadAllBytesAsync(previous.LocalPath));
            Assert.NotEqual(Path.Combine(downloads, originalName), previous.LocalPath);
            catalog.UpsertPost(new BooruPostClaim("e621", "123", BooruPostClaimPresence.None), DateTimeOffset.UtcNow);
        }

        await using (DesktopSessionHost reopened = new(source, providers: [], admitProfileUpgrade: true))
        {
            await reopened.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, reopened.State);
            Assert.Equal(working, reopened.ProfileDirectory);
            Assert.Equal(2, ProfileManifest.Read(working)!.Parts[BooruCatalogStore.FileName].Version);
        }
        await BooruSearchTabPersistenceTests.ReopenLegacyPageWithKnownEndAsync(working, editDeferredTab: false);

        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(1, snapshot.Profile.Parts[BooruSearchTabStore.FileName].Version);
        Assert.Contains(downloads, snapshot.Profile.ExternalMediaRoots);
        var media = Assert.IsType<ProfileExternalMedia>(snapshot.ExternalMedia);
        Assert.Equal(downloads, media.Root);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)), Assert.Single(media.Files).Sha256);
        snapshot.Restore(backup, restored);
        foreach (ProfileSnapshotFile file in snapshot.Files)
        {
            Assert.Equal(file.Sha256, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(restored, file.Name)))));
            Assert.Equal(file.Sha256, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(source, file.Name)))));
        }
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(downloads, originalName)));
        Assert.Equal(SHA256.HashData(original), SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(downloads, originalName))));
        string workingCatalog = Path.Combine(working, BooruCatalogStore.FileName);
        string sourceCatalog = Path.Combine(source, BooruCatalogStore.FileName);
        string restoredCatalog = Path.Combine(restored, BooruCatalogStore.FileName);
        string beforeReturn = FileHash(workingCatalog);
        string legacyHash = FileHash(sourceCatalog);
        using (Legacy113ProfileWriter returning = new())
            returning.CheckAndEdit(restored, downloads, originalName, edit: true);
        using (Legacy113ProfileWriter returning = new())
            returning.CheckAndEdit(restored, downloads, originalName, edit: false);
        Assert.NotEqual(legacyHash, FileHash(restoredCatalog));
        Assert.Equal(legacyHash, FileHash(sourceCatalog));
        Assert.Equal(beforeReturn, FileHash(workingCatalog));
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(downloads, originalName)));
        Assert.Equal(original, await File.ReadAllBytesAsync(workingOriginal));
        Assert.True(File.Exists(Path.Combine(working, BooruCatalogStore.FileName)));
        Assert.Equal(1, ProfileManifest.Inspect(restored)[BooruCatalogStore.FileName].Version);
    }

    [Legacy113WriterFact]
    public void ReleasedWriterCanEditTheEmptyReturnCatalogAfterVerifyingANativeMixedProfileSnapshot()
    {
        using TempDirectory root = new();
        string native = Path.Combine(root.Path, "native");
        string backup = Directory.CreateDirectory(Path.Combine(root.Path, "backup")).FullName;
        using (ProfileLease lease = ProfileUpgrade.Open(native, root.Path))
        {
            Config settings = Config.LoadConfig(native, lease);
            settings.DownloadPath = Path.Combine(native, "downloads");
            settings.SaveConfig(native);
            var catalog = new BooruCatalogStore(native, lease);
            catalog.UpsertPost(new BooruPostClaim("danbooru", "123", BooruPostClaimPresence.None), DateTimeOffset.UnixEpoch);
            catalog.UpsertPost(new BooruPostClaim("e621", "123", BooruPostClaimPresence.None), DateTimeOffset.UnixEpoch);
            catalog.UpsertWatcher(new("fixture-watcher", "danbooru", "cat", "Active", DateTimeOffset.UnixEpoch));
            ProfileUpgrade.Complete(lease, []);
            ProfileSnapshot.Capture(lease, backup, ProfileManifest.Read(native)!).Write(backup);
        }
        var snapshot = ProfileSnapshot.Read(backup);
        snapshot.VerifyData(backup);
        Assert.Equal(2, snapshot.Profile.Parts[BooruCatalogStore.FileName].Version);
        string original = Path.Combine(native, BooruCatalogStore.FileName);
        string hash = FileHash(original);

        // Exercise the return artifact with the release writer after the native snapshot is verified.
        string restored = Directory.CreateDirectory(Path.Combine(root.Path, "legacy-return")).FullName;
        string downloads = Path.Combine(restored, "downloads");
        using (Legacy113ProfileWriter returning = new())
            returning.CheckEmptyReturnAndEdit(restored, downloads, edit: true);
        using (Legacy113ProfileWriter returning = new())
            returning.CheckEmptyReturnAndEdit(restored, downloads, edit: false);
        Assert.Equal(hash, FileHash(original));
        snapshot.VerifyData(backup);
    }

    private static string FileHash(string path)
    {
        using FileStream file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static string CreateSource(string parent)
    {
        string source = Path.Combine(parent, "legacy");
        using ProfileLease lease = ProfileLease.Acquire(source);
        Config initial = Config.LoadConfig(source, lease);
        initial.DownloadPath = Path.Combine(source, "downloads");
        initial.SaveConfig(source);
        File.WriteAllText(Path.Combine(source, "unfinished.journal"), "pending");
        return source;
    }
}

public sealed class BooruProfileFormatTests(ITestOutputHelper output)
{
    private const int MiB = 1024 * 1024;
    private const int MaximumBytes = BooruCatalogStore.MaximumDocumentBytes;

    [Fact]
    public void Scanning119MiBStaysWithinTheTimeAndAllocationBudgets()
    {
        using TempDirectory root = new();
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName);
        const string start = """{"posts":[{}""";
        const string end = """],"watchers":[],"schemaVersion":2}""";
        string tags = string.Join(',', Enumerable.Range(0, 46).Select(index =>
            $$"""{"name":"detailed_fixture_tag_{{index}}","category":"general"}"""));
        string post = $$""",{"sourceId":"e621","postId":"123","claim":{"fields":"tags","tags":[{{tags}}]},"findings":[]}""";
        WriteSizedCatalog(path, 119 * MiB, start, post, "", end, ' ');

        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        var formats = ProfileManifest.Inspect(root.Path);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;

        output.WriteLine("119 MiB: {0:F1} ms, {1} bytes allocated", elapsed.TotalMilliseconds, allocated);
        Assert.Equal(2, formats[BooruCatalogStore.FileName].Version);
        Assert.True(elapsed <= TimeSpan.FromSeconds(1.2), $"119 MiB scan took {elapsed.TotalMilliseconds:F1} ms.");
        Assert.InRange(allocated, 0, 4 * MiB);
    }

    [Theory]
    [InlineData("booru-catalog.json")]
    [InlineData("booru-catalog.json.bak")]
    public void ScansThroughLongUnicodeTokensToAnEscapedTopLevelMarker(string name)
    {
        using TempDirectory root = new();
        const string start = "{\"label\":\"";
        string label = new string('x', 64 * 1024 - start.Length - 4) + new string('雪', 32 * 1024);
        const string end = "\",\"posts\":[{\"schemaVersion\":99}],\"\\u0073CHEMAVERSION\":2,\"watchers\":[]}";
        File.WriteAllText(Path.Combine(root.Path, name), start + label + end, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.Equal(new ProfilePartFormat(2, "1.2.0", "1.2.0"), ProfileManifest.Inspect(root.Path)[name]);
    }

    [Theory]
    [InlineData("1,\"version\":2", "invalid format marker")]
    [InlineData("1.0", "invalid format marker")]
    [InlineData("\"1\"", "invalid format marker")]
    [InlineData("2147483648", "invalid format marker")]
    [InlineData("21", "unsupported format 21")]
    public void RejectsLateInvalidAndFutureMarkers(string marker, string message)
    {
        using TempDirectory root = new();
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName + ".bak");
        File.WriteAllText(path, "{\"posts\":[" + new string(' ', 96 * 1024) + "],\"schemaVersion\":" + marker + "}");
        var failure = Assert.Throws<InvalidDataException>(() => ProfileManifest.Inspect(root.Path));
        Assert.Contains(message, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"schemaVersion\":21,\"posts\":[")]
    [InlineData("{\"schemaVersion\":1,\"version\":2,\"posts\":[")]
    [InlineData("{\"schemaVersion\":1} {\"schemaVersion\":21}")]
    public void DamagedJsonLeavesTheFormatUndeclaredAndTheCatalogUnreadable(string document)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName);
        File.WriteAllText(path, document);
        Assert.DoesNotContain(BooruCatalogStore.FileName, ProfileManifest.Inspect(root.Path));
        Assert.Throws<InvalidDataException>(() => new BooruCatalogStore(root.Path, lease).Read());
        Assert.Equal(document, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void AppliesTheInclusive128MiBReadBoundary(int offset)
    {
        using TempDirectory root = new();
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName);
        WriteSizedCatalog(path, MaximumBytes + offset, """{"posts":[],"watchers":[],"schemaVersion":""",
            new string(' ', 16 * 1024), "", "1}", ' ');

        if (offset > 0)
            Assert.Throws<InvalidDataException>(() => ProfileManifest.Inspect(root.Path));
        else
            Assert.Equal(1, ProfileManifest.Inspect(root.Path)[BooruCatalogStore.FileName].Version);
    }

    [Fact]
    public void TheReadLimitAlsoAppliesWhenTheOpenCatalogGrows()
    {
        using TempDirectory root = new();
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName);
        using FileStream writer = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
        using FileStream reader = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var bounded = new ProfileBooruCatalogReadStream(reader);
        writer.SetLength(MaximumBytes + 1L);
        Assert.Throws<InvalidDataException>(() => bounded.CopyTo(Stream.Null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOversizedOriginalOrRelocatedBackupNeverPublishesTheUpgrade(bool afterRelocation)
    {
        using TempDirectory root = new();
        string source = Directory.CreateDirectory(Path.Combine(root.Path, "legacy")).FullName;
        string name = afterRelocation ? BooruCatalogStore.FileName + ".bak" : BooruCatalogStore.FileName;
        string path = Path.Combine(source, name);
        if (afterRelocation)
        {
            string oldPath = JsonSerializer.Serialize(Path.Combine(source, "downloads", "original.png"));
            string header = "{\n  \"schemaVersion\": 1,\n  \"posts\": [\n    {\n      \"localPath\": "
                + oldPath + "\n    }\n  ],\n  \"watchers\": [],\n  \"padding\": [\n";
            string item = "    \"" + new string('x', 8192) + "\",\n";
            WriteSizedCatalog(path, MaximumBytes - 1, header, item, "    \"", "\"\n  ]\n}", 'x');
        }
        else
        {
            using FileStream file = File.Create(path);
            file.SetLength(MaximumBytes + 1L);
        }

        byte[] hash;
        using (FileStream original = File.OpenRead(path))
            hash = SHA256.HashData(original);
        var failure = Assert.Throws<InvalidDataException>(() =>
            ProfileUpgrade.Open(source, Path.Combine(source, "downloads")));
        Assert.Contains("catalog exceeds its bounded size", failure.Message, StringComparison.Ordinal);
        using (FileStream original = File.OpenRead(path))
            Assert.Equal(hash, SHA256.HashData(original));
        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
    }

    private static void WriteSizedCatalog(string path, int length, string header, string item,
        string beforePadding, string footer, char pad)
    {
        using StreamWriter file = new(path, append: false, new UTF8Encoding(false), bufferSize: 64 * 1024);
        int remaining = length - Encoding.UTF8.GetByteCount(header + beforePadding + footer);
        int itemBytes = Encoding.UTF8.GetByteCount(item);
        file.Write(header);
        while (remaining >= itemBytes)
        {
            file.Write(item);
            remaining -= itemBytes;
        }
        file.Write(beforePadding);
        file.Write(new string(pad, remaining));
        file.Write(footer);
    }
}
