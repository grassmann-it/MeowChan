using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MeowChan.Favorites;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;
using Xunit;

namespace MeowChan.Tests;

public sealed class MediaRejectStoreTests
{
    [Fact]
    public void SameNameAndBytesAndTwoVersionsStayDistinctAcrossLeases()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        GalleryEntry first = Original(temp.Path, "1", "media-a", 'a');
        GalleryEntry second = Original(temp.Path, "1", "media-b", 'a');
        GalleryEntry newVersion = Original(temp.Path, "1", "media-a", 'b');
        GalleryEntry otherThread = Original(temp.Path, "2", "media-a", 'a');
        FavoriteAssetKey a = Assert.IsType<FavoriteAssetKey>(MediaRejectStore.KeyOf(first));
        FavoriteAssetKey b = Assert.IsType<FavoriteAssetKey>(MediaRejectStore.KeyOf(second));
        FavoriteAssetKey version = Assert.IsType<FavoriteAssetKey>(MediaRejectStore.KeyOf(newVersion));
        FavoriteAssetKey thread = Assert.IsType<FavoriteAssetKey>(MediaRejectStore.KeyOf(otherThread));
        FavoriteAssetKey variant = a with { Variant = "other-original" };
        var relocated = Original(Path.Combine(temp.Path, "elsewhere"), "1", "media-a", 'A');
        Assert.NotEqual(first.Asset.Path, second.Asset.Path);
        Assert.Equal(Path.GetFileName(first.Asset.Path), Path.GetFileName(second.Asset.Path));
        Assert.Equal(a, MediaRejectStore.KeyOf(relocated));

        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            MediaRejectStore store = new(lease);
            Assert.Equal(0L, store.Read().Revision);
            var (firstCommit, changed) = store.Set(a, true);
            Assert.True(changed);
            Assert.Equal(1L, firstCommit.Revision);
            Assert.False(store.Set(a, true).Changed);
            Assert.True(store.Set(b, true).Changed);
            Assert.True(store.Set(version, true).Changed);
            Assert.True(store.Set(b, false).Changed);
            Assert.Equal(4L, store.Read().Revision);
            Assert.Single(firstCommit.Keys);
            Assert.Contains(a, (IReadOnlySet<FavoriteAssetKey>)firstCommit.Keys);
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile);
        MediaRejectSnapshot read = new MediaRejectStore(reopened).Read();
        Assert.Equal(4L, read.Revision);
        Assert.True(read.Keys.SetEquals([a, version]));
        Assert.DoesNotContain(thread, (IReadOnlySet<FavoriteAssetKey>)read.Keys);
        Assert.DoesNotContain(variant, (IReadOnlySet<FavoriteAssetKey>)read.Keys);
    }

    [Fact]
    public void GalleryAndLibraryAgreeOnTheOriginalAndRefuseUnstableIdentities()
    {
        using TempDirectory temp = new();
        GalleryEntry entry = Original(temp.Path, "1", "media-a", 'a');
        MediaAssetReference asset = entry.Asset;
        MediaLibraryEntry indexed = new(entry.Key.Thread, "Thread", 0, DateTimeOffset.UnixEpoch, null,
            null, null, null, null, null, entry.Manifest.Directory, asset.AssetId, asset.Sha256, asset.Length,
            asset.MediaIdentifier, asset.Variant, asset.OriginalFileName, SavedMediaKind.Image, MediaLibraryPresence.Present,
            Unassigned: true, Historical: false);
        Assert.Equal(FavoriteAssetKey.From(entry.Key.Thread, asset), MediaRejectStore.KeyOf(indexed));
        Assert.Null(MediaRejectStore.KeyOf(indexed with { Presence = MediaLibraryPresence.Missing }));
        Assert.Null(MediaRejectStore.KeyOf(indexed with { Sha256 = null }));
        Assert.Null(MediaRejectStore.KeyOf(indexed with { Variant = ArchivePreviewMedia.Variant }));
        Assert.Null(MediaRejectStore.KeyOf(entry with { Asset = asset with { PreviewOnly = true } }));
        Assert.Null(MediaRejectStore.KeyOf(indexed with { Sha256 = new string('z', 64) }));
        Assert.Null(MediaRejectStore.KeyOf(entry with { Asset = asset with { Sha256 = new string('b', 64) } }));
        ResourceId folder = FolderSourceIdentity.Thread(Guid.NewGuid());
        Assert.Null(MediaRejectStore.KeyOf(entry with { Key = entry.Key with { Thread = folder } }));
        Assert.Null(MediaRejectStore.KeyOf(indexed with { Thread = folder }));
        using IDisposable virtualManifest = VirtualMediaManifests.Register(temp.Path, (_, _, _) =>
            throw new InvalidOperationException("No manifest read expected."));
        Assert.Null(MediaRejectStore.KeyOf(entry));
        Assert.Null(MediaRejectStore.KeyOf(indexed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProfileSnapshotRestoresCommittedMarksButNotWriteResidue(bool upgrade)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile"), backup = Path.Combine(temp.Path, "backup");
        string restored = Path.Combine(temp.Path, "restored");
        string downloads = Directory.CreateDirectory(Path.Combine(temp.Path, "downloads")).FullName;
        Directory.CreateDirectory(backup);
        FavoriteAssetKey key = Key(1);
        byte[] committed;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            MediaRejectStore store = new(lease);
            Assert.True(store.Set(key, true).Changed);
            committed = File.ReadAllBytes(Path.Combine(profile, MediaRejectStore.FileName));
            File.WriteAllText(Path.Combine(profile, MediaRejectStore.TemporaryFileName), "interrupted write");
            ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, ProfileManifest.Inspect(profile), []);
            ProfileCopyOperation operation = new(null, null, default);
            ProfileSnapshot snapshot = upgrade
                ? ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, downloads, _ => long.MaxValue, operation)
                : ProfileSnapshot.CaptureManual(lease, backup, manifest, downloads, _ => long.MaxValue, operation);
            Assert.Contains(snapshot.Files, file => file.Name == MediaRejectStore.FileName);
            Assert.DoesNotContain(snapshot.Files, file => file.Name == MediaRejectStore.TemporaryFileName);
            // An actual restore, including the compatibility restore path for 1.1.3.
            snapshot.RestoreData(backup, restored, operation, forLegacy113: upgrade);
        }

        using ProfileLease reopened = ProfileLease.Acquire(restored);
        MediaRejectSnapshot read = new MediaRejectStore(reopened).Read();
        Assert.Equal(1L, read.Revision);
        Assert.True(read.Contains(key));
        Assert.Equal(committed, File.ReadAllBytes(Path.Combine(restored, MediaRejectStore.FileName)));
        Assert.False(File.Exists(Path.Combine(restored, MediaRejectStore.TemporaryFileName)));
    }

    [Fact]
    public void AnOlderStyleRatingsRewriteCannotLoseMarksAndMarkWritesDoNotTouchMedia()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        GalleryEntry entry = Original(temp.Path, "1", "media-a", 'a');
        FavoriteAssetKey key = Assert.IsType<FavoriteAssetKey>(MediaRejectStore.KeyOf(entry));
        Directory.CreateDirectory(entry.Manifest.Directory);
        string original = entry.Asset.Path, manifest = Path.Combine(entry.Manifest.Directory, "manifest.json");
        byte[] originalBytes = [3, 2, 1];
        File.WriteAllBytes(original, originalBytes);
        File.WriteAllText(manifest, "{\"test\":true}");
        string marksPath = Path.Combine(profile, MediaRejectStore.FileName);
        string ratingsPath = Path.Combine(profile, "media-ratings.json");
        byte[] committed;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            new MediaRatingStore(profile, lease).Set(key, 2);
            byte[] ratings = File.ReadAllBytes(ratingsPath);
            new MediaRejectStore(lease).Set(key, true);
            committed = File.ReadAllBytes(marksPath);
            Assert.Equal(ratings, File.ReadAllBytes(ratingsPath));
        }

        // This v1 typed writer is the pre-Q3 ratings path: it replaces the complete ratings document.
        using (ProfileLease older = ProfileLease.Acquire(profile))
            Assert.True(new MediaRatingStore(profile, older).Set(key, 5).Changed);

        using ProfileLease reopened = ProfileLease.Acquire(profile);
        MediaRejectStore store = new(reopened);
        Assert.Equal(committed, File.ReadAllBytes(marksPath));
        Assert.True(store.Read().Contains(key));
        byte[] newRatings = File.ReadAllBytes(ratingsPath);
        Assert.True(store.Set(key, false).Changed);
        Assert.Equal(2L, store.Read().Revision);
        Assert.Empty(store.Read().Keys);
        Assert.Equal(newRatings, File.ReadAllBytes(ratingsPath));
        Assert.Equal(originalBytes, File.ReadAllBytes(original));
        Assert.Equal("{\"test\":true}", File.ReadAllText(manifest));
    }

    [Fact]
    public void AbortedWritesNeitherPromoteStagedDataNorReplaceCommittedData()
    {
        using TempDirectory temp = new();
        string primary = Path.Combine(temp.Path, MediaRejectStore.FileName);
        string stage = Path.Combine(temp.Path, MediaRejectStore.TemporaryFileName);
        FavoriteAssetKey key = Key(1);
        byte[] old;
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            new MediaRejectStore(lease).Set(key, true);
            old = File.ReadAllBytes(primary);
            // Crash between stage flush and rename: even a complete, valid next revision is not committed.
            File.WriteAllBytes(stage, Document(1, 2, []));
        }

        using ProfileLease reopened = ProfileLease.Acquire(temp.Path);
        MediaRejectStore store = new(reopened);
        Assert.True(store.Read().Contains(key));
        Assert.Equal(1L, store.Read().Revision);
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => store.Set(key, false, cancel.Token));
        Assert.Equal(old, File.ReadAllBytes(primary));
        File.Delete(stage);
        Directory.CreateDirectory(stage);
        Exception? blocked = Record.Exception(() => store.Set(key, false));
        Assert.True(blocked is IOException or UnauthorizedAccessException, blocked?.ToString());
        Assert.Equal(old, File.ReadAllBytes(primary));
        Assert.True(store.Read().Contains(key));
        Directory.Delete(stage);
        Assert.True(store.Set(key, false).Changed);
        Assert.Equal(2L, store.Read().Revision);
        Assert.Empty(store.Read().Keys);
        Assert.False(File.Exists(stage));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"schemaVersion\":2,\"revision\":1,\"entries\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"revision\":1}")]
    [InlineData("{\"schemaVersion\":1,\"revision\":1,\"entries\":null}")]
    [InlineData("{\"schemaVersion\":1,\"revision\":1,\"entries\":[null]}")]
    [InlineData("{\"schemaVersion\":1,\"revision\":1,\"entries\":[],\"entries\":[]}")]
    public void BrokenOrFutureDocumentsAreNeverTreatedAsEmpty(string bad)
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        string path = Path.Combine(temp.Path, MediaRejectStore.FileName);
        File.WriteAllText(path, bad);
        MediaRejectStore store = new(lease);
        Assert.Throws<InvalidDataException>(() => store.Read());
        Assert.Throws<InvalidDataException>(() => store.Set(Key(1), true));
        Assert.Throws<InvalidDataException>(() => store.Set(Key(1), false));
        Assert.Equal(bad, File.ReadAllText(path));
    }

    [Fact]
    public void FullIndexCanBeReadAndUnmarkedButNotGrownPastLimit()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        string path = Path.Combine(temp.Path, MediaRejectStore.FileName);
        byte[] full = Document(1, 1, Enumerable.Range(0, ProfileStoreLimits.DefaultDeletionMarkEntries).Select(Key).ToArray());
        File.WriteAllBytes(path, full);
        MediaRejectStore store = new(lease);
        Assert.Equal(ProfileStoreLimits.DefaultDeletionMarkEntries, store.Read().Keys.Count);
        Assert.Throws<InvalidDataException>(() => store.Set(Key(ProfileStoreLimits.DefaultDeletionMarkEntries), true));
        Assert.Equal(full, File.ReadAllBytes(path));
        Assert.True(store.Set(Key(0), false).Changed);
        Assert.True(store.Set(Key(ProfileStoreLimits.DefaultDeletionMarkEntries), true).Changed);
    }

    [Fact]
    public void ConfiguredEntryLimitStopsGrowthTagsTheRefusalAndStillAllowsUnmarkingAfterLowering()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        MediaRejectStore store = new(lease);
        lease.StoreLimits.DeletionMarkEntries = ProfileStoreLimits.MinimumDeletionMarkEntries;
        for (int i = 0; i < ProfileStoreLimits.MinimumDeletionMarkEntries; i++) Assert.True(store.Set(Key(i), true).Changed);
        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => store.Set(Key(100_000), true));
        Assert.True(PrivateStoreLimit.TryDescribe(refused, out PrivateStoreLimitKind kind, out long limit));
        Assert.Equal(PrivateStoreLimitKind.DeletionMarkEntries, kind);
        Assert.Equal(ProfileStoreLimits.MinimumDeletionMarkEntries, limit);
        Assert.Equal(ProfileStoreLimits.MinimumDeletionMarkEntries, store.Read().Keys.Count);

        // A limit raised above the old fixed value is honoured, and a later lowering never makes the file unreadable.
        lease.StoreLimits.DeletionMarkEntries = ProfileStoreLimits.DefaultDeletionMarkEntries + 10;
        for (int i = ProfileStoreLimits.MinimumDeletionMarkEntries; i < ProfileStoreLimits.DefaultDeletionMarkEntries + 10; i++)
            Assert.True(store.Set(Key(i), true).Changed);
        lease.StoreLimits.DeletionMarkEntries = ProfileStoreLimits.MinimumDeletionMarkEntries;
        Assert.Equal(ProfileStoreLimits.DefaultDeletionMarkEntries + 10, store.Read().Keys.Count);
        Assert.Throws<InvalidDataException>(() => store.Set(Key(200_000), true));
        Assert.True(store.Set(Key(0), false).Changed);
        Assert.Equal(ProfileStoreLimits.DefaultDeletionMarkEntries + 9, store.Read().Keys.Count);
    }

    [Fact]
    public void ConfiguredFileLimitStopsGrowthTagsTheRefusalAndStillAllowsUnmarking()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        string path = Path.Combine(temp.Path, MediaRejectStore.FileName);
        const int count = 9_000;
        byte[] big = Document(1, 1, Enumerable.Range(0, count).Select(Key).ToArray());
        Assert.True(big.Length > ProfileStoreLimits.MinimumDeletionMarkFileBytes);
        File.WriteAllBytes(path, big);
        lease.StoreLimits.DeletionMarkEntries = 20_000;
        lease.StoreLimits.DeletionMarkFileBytes = ProfileStoreLimits.MinimumDeletionMarkFileBytes;
        MediaRejectStore store = new(lease);
        Assert.Equal(count, store.Read().Keys.Count);
        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => store.Set(Key(count), true));
        Assert.True(PrivateStoreLimit.TryDescribe(refused, out PrivateStoreLimitKind kind, out long limit));
        Assert.Equal(PrivateStoreLimitKind.DeletionMarkFile, kind);
        Assert.Equal(ProfileStoreLimits.MinimumDeletionMarkFileBytes, limit);
        Assert.Equal(big, File.ReadAllBytes(path));
        Assert.True(store.Set(Key(0), false).Changed);
        Assert.Equal(count - 1, store.Read().Keys.Count);
    }

    [Fact]
    public void OversizedPrimaryIsRefusedAndNotReplaced()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        string path = Path.Combine(temp.Path, MediaRejectStore.FileName);
        using (FileStream stream = File.Create(path)) stream.SetLength(ProfileStoreLimits.DeletionMarkFileCeilingBytes + 1L);
        MediaRejectStore store = new(lease);
        Assert.Throws<ProfileDocumentTooLargeException>(() => store.Read());
        Assert.Throws<ProfileDocumentTooLargeException>(() => store.Set(Key(1), true));
        Assert.Equal(ProfileStoreLimits.DeletionMarkFileCeilingBytes + 1L, new FileInfo(path).Length);
    }

    private static byte[] Document(int version, long revision, FavoriteAssetKey[] entries) =>
        JsonSerializer.SerializeToUtf8Bytes(new { SchemaVersion = version, Revision = revision, Entries = entries },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static FavoriteAssetKey Key(int i) => new(new("source", "board", "thread"), "id-" + i, "original", new('a', 64));

    private static GalleryEntry Original(string root, string thread, string id, char hash)
    {
        string directory = Path.Combine(root, thread, id + hash);
        const string name = "photo.png";
        MediaAssetReference asset = new(id + hash, id, "original", name, Path.Combine(directory, name), 3, new(hash, 64), "", name, true);
        return new(new(new("source", "board", thread), directory, asset.AssetId),
            new(directory, MediaManifestStatus.Available, 1, null, [asset]), asset, null, null, Historical: false, Unassigned: true);
    }
}
