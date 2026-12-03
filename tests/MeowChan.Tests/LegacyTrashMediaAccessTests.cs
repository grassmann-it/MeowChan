using System.Net;
using System.Security.Cryptography;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class LegacyTrashMediaAccessTests
{
    private static readonly byte[] Bytes = [12, 24, 48, 96];

    internal static LegacyTrashEntry Reserve(ProfileLease lease, string path, byte[] bytes, LegacyTrashPhase phase)
    {
        string directory = Path.GetDirectoryName(path)!;
        LegacyTrashFileEvidence evidence = new(new("volume", "original", null), bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), 1);
        string root = Path.GetDirectoryName(directory)!;
        LegacyTrashSnapshot snapshot = new(root, LegacyTrashReservations.TryDirectoryToken(root) ?? "root",
            new(directory, LegacyTrashReservations.TryDirectoryToken(directory) ?? "parent", Path.GetFileName(path)), evidence);
        LegacyTrashEntry reservation = new(Guid.NewGuid(), snapshot, "stage", "registered revision", ["registered occurrence"],
            DateTimeOffset.UtcNow, phase);
        new LegacyTrashStore(lease).Insert(reservation);
        return reservation;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReobservedOriginalAndLegacyAdoptionStayBlockedWhileOtherSlotsCanRun(bool conflictName)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string requested = Path.Combine(directory, "123.png");
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem Item(string path, string id, string? legacy = null) =>
            new(new Uri("https://stub.test/media/" + id), path, board, thread, id, expectedSize: Bytes.Length,
                expectedMd5: Convert.ToBase64String(MD5.HashData(Bytes)), legacyPath: legacy) { ContentProfileLease = lease };
        var original = Item(requested, "123");
        MediaStore media = new();
        if (conflictName) await File.WriteAllBytesAsync(requested, [1]);
        using MemoryStream payload = new(Bytes);
        MediaCommitResult committed = await media.CommitAsync(original, payload, CancellationToken.None);
        Assert.Equal(conflictName, committed.Path != requested);
        byte[] manifest = await File.ReadAllBytesAsync(Path.Combine(directory, MediaStore.ManifestFileName));

        var cached = new MediaManifestCache(profileDirectory: profile);
        MediaAssetSnapshot before = await cached.OpenAsync(directory);
        var reservation = Reserve(lease, committed.Path, Bytes, LegacyTrashPhase.Parked);
        string parked = Path.Combine(temp.Path, "held-original");
        File.Move(committed.Path, parked);
        await File.WriteAllBytesAsync(committed.Path, Bytes); // A different object with the correct digest.
        DownloadQueue queue = new(1, 1L << 30);
        try
        {
            queue.BindProfileLease(lease);
            queue.SetPaused(true);
            Assert.False(queue.TryEnqueue(original));
            Assert.False(await queue.EnqueueAsync(Item(Path.Combine(directory, "another.png"), "legacy", committed.Path)));
            await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => media.TryRestoreAsync(original, CancellationToken.None));
            await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => before.OpenVerifiedReadAsync(committed.AssetId!));
            cached.Invalidate();
            Assert.Empty((await cached.OpenAsync(directory)).GetPage());
            Assert.True(queue.TryEnqueue(Item(Path.Combine(directory, "available.png"), "unrelated")));
            Assert.Equal(manifest, await File.ReadAllBytesAsync(Path.Combine(directory, MediaStore.ManifestFileName)));

            File.Delete(committed.Path);
            File.Move(parked, committed.Path);
            new LegacyTrashStore(lease).Remove(reservation); // The restore releases the name only after the move.
            cached.Invalidate();
            Assert.Equal(committed.AssetId, Assert.Single((await cached.OpenAsync(directory)).GetPage()).AssetId);
            await using var reopened = await before.OpenVerifiedReadAsync(committed.AssetId!);
            Assert.Equal(Bytes, await ReadAsync(reopened));
            Assert.True(queue.TryEnqueue(original));
        }
        finally { await queue.StopAllAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstDownloadInANewDirectoryWithAnIndependentlyParkedNameIsAdmittedAndPersisted(bool conflictName)
    {
        using TempDirectory temp = new();
        using ProfileLease owner = ProfileLease.Acquire(Path.Combine(temp.Path, "profile"));
        WorkStateStore work = new(owner.ProfileDirectory, owner);
        owner.Admission.CompleteStartup();
        string existing = Directory.CreateDirectory(Path.Combine(temp.Path, "existing")).FullName;
        string parkedName = conflictName ? "image." + Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant() + ".1.png" : "image.png";
        string old = Path.Combine(existing, parkedName);
        Reserve(owner, old, Bytes, LegacyTrashPhase.Parked);
        await File.WriteAllBytesAsync(old, [81]); // Another object at the retained source name.
        string newDirectory = Path.Combine(temp.Path, "new-thread", "originals");
        string target = Path.Combine(newDirectory, "image.png");
        string legacyDirectory = Path.Combine(temp.Path, "g", "123");
        int requests = 0;
        DelegateHandler? handler = new((_, _) =>
        {
            Interlocked.Increment(ref requests);
            Assert.True(Directory.Exists(newDirectory));
            Assert.False(LegacyTrashStore.IsOriginalReserved(owner.ProfileDirectory, target));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) });
        });
        StubImageBoard provider;
        try
        {
            provider = new(handler);
            handler = null; // The board's HttpClient now owns the handler.
        }
        finally { handler?.Dispose(); }
        using StubImageBoard board = provider;
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        var item = new DownloadItem(new Uri("https://stub.test/media/123"), target, board, thread, "new",
            expectedSize: Bytes.Length, expectedMd5: Convert.ToBase64String(MD5.HashData(Bytes)),
            legacyPath: Path.Combine(legacyDirectory, "image.png")) { ContentProfileLease = owner };
        var media = new MediaStore();
        Assert.Null(await media.TryRestoreAsync(item, CancellationToken.None));
        Assert.False(Directory.Exists(newDirectory));
        var queue = new DownloadQueue(1, 1L << 30);
        try
        {
            queue.ConfigureWorkState(work);
            queue.BindProfileLease(owner);
            var watched = work.CommitIntent(new WorkResource
            {
                Url = thread.Url, Generation = 1, OutputRoot = temp.Path, Intent = WorkIntent.Watching, IsThread = true
            });
            queue.BindWork(thread, watched);
            queue.SetPaused(true);
            Assert.True(await queue.EnqueueAsync(item).WaitAsync(TestWait.Timeout));
            Assert.Equal(MediaWorkStatus.Ready, Assert.Single(work.LoadMedia(watched.Url, watched.Generation)).Status);
            Assert.False(Directory.Exists(newDirectory));
            queue.SetPaused(false);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(MediaWorkStatus.Succeeded, Assert.Single(work.LoadMedia(watched.Url, watched.Generation)).Status);
            Assert.Equal(1, requests);
            Assert.False(Directory.Exists(legacyDirectory));
            Assert.Equal(Bytes, await File.ReadAllBytesAsync(target));
            Assert.Equal(new byte[] { 81 }, await File.ReadAllBytesAsync(old));
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOfflineRecordedParentAndAnUnreachableDownloadBaseKeepTheirOriginalAndConflictNames(bool conflictName)
    {
        using TempDirectory temp = new();
        using ProfileLease owner = ProfileLease.Acquire(Path.Combine(temp.Path, "profile"));
        owner.Admission.CompleteStartup();
        string existing = Directory.CreateDirectory(Path.Combine(temp.Path, "once-online")).FullName;
        string unavailable = Path.Combine(temp.Path, "unavailable-base");
        await File.WriteAllBytesAsync(unavailable, [91]); // A regular file cannot supply a target directory identity.
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem Item(string directory) => new(new Uri("https://stub.test/media/123"), Path.Combine(directory, "image.png"),
            board, thread, "123") { ContentProfileLease = owner };
        var media = new MediaStore();
        if (conflictName) await File.WriteAllBytesAsync(Path.Combine(existing, "image.png"), [99]);
        using MemoryStream data = new(Bytes);
        var original = await media.CommitAsync(Item(existing), data, CancellationToken.None);
        Assert.Equal(conflictName, Path.GetFileName(original.Path) != "image.png");
        Reserve(owner, original.Path, Bytes, LegacyTrashPhase.Parked);
        File.Move(original.Path, Path.Combine(temp.Path, "held-original"));
        var queue = new DownloadQueue(1, 1L << 30);
        try
        {
            queue.BindProfileLease(owner);
            queue.SetPaused(true);
            var obstructed = Item(Path.Combine(unavailable, "media"));
            Assert.False(queue.TryEnqueue(obstructed));
            await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => media.CommitAsync(obstructed, Stream.Null, CancellationToken.None));

            string proposed = Path.Combine(temp.Path, "proposed");
            var fresh = Item(proposed);
            var unmounted = fresh.WithTargetVolume("unavailable-prior-volume");
            Assert.False(queue.TryEnqueue(unmounted));
            await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => media.CommitAsync(unmounted, Stream.Null, CancellationToken.None));
            Assert.False(Directory.Exists(proposed));
            Assert.Null(await media.TryRestoreAsync(fresh, CancellationToken.None));
            Directory.Move(existing, proposed); // The earlier proof may now refer to this actual target.
            await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() =>
                media.CommitAsync(Item(Path.Combine(existing, "absent-child")), Stream.Null, CancellationToken.None));
            await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => media.CommitAsync(Item(existing), Stream.Null, CancellationToken.None));
            Assert.False(queue.TryEnqueue(Item(existing)));
            Assert.False(Directory.Exists(existing));
            Assert.Equal(new byte[] { 91 }, await File.ReadAllBytesAsync(unavailable));
            await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => media.CommitAsync(fresh, Stream.Null, CancellationToken.None));
            Assert.False(queue.TryEnqueue(fresh));
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Fact]
    public async Task DistinctProviderBytesCanUseAnotherConflictFileWhileThePreviousNameStaysReserved()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(Path.Combine(temp.Path, "profile"));
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string requested = Path.Combine(directory, "123.png");
        await File.WriteAllBytesAsync(requested, [1]);
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem Item(byte[] bytes) => new(new Uri("https://stub.test/media/123"), requested, board, thread, "123",
            expectedSize: bytes.Length, expectedMd5: Convert.ToBase64String(MD5.HashData(bytes))) { ContentProfileLease = lease };
        var media = new MediaStore();
        using MemoryStream original = new(Bytes);
        var saved = await media.CommitAsync(Item(Bytes), original, CancellationToken.None);
        Assert.NotEqual(requested, saved.Path);
        Reserve(lease, saved.Path, Bytes, LegacyTrashPhase.Parked);
        File.Move(saved.Path, Path.Combine(temp.Path, "parked"));
        byte[] replacement = [77, 66, 55, 44];
        await File.WriteAllBytesAsync(saved.Path, replacement);
        var updated = Item(replacement);
        Assert.Null(await media.TryRestoreAsync(updated, CancellationToken.None));
        using MemoryStream freshBytes = new(replacement);
        var fresh = await media.CommitAsync(updated, freshBytes, CancellationToken.None);
        Assert.False(fresh.Reused);
        Assert.NotEqual(saved.Path, fresh.Path);
        Assert.Equal(replacement, await File.ReadAllBytesAsync(fresh.Path));
        Assert.Equal(replacement, await File.ReadAllBytesAsync(saved.Path));
    }

    [Fact]
    public async Task PurgedSourceCannotBeAdoptedOrPublishedWhenTheAppReopensTheProfile()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string path = Path.Combine(directory, "old.png");
        using (ProfileLease first = ProfileLease.Acquire(profile)) Reserve(first, path, Bytes, LegacyTrashPhase.Purged);
        using ProfileLease next = ProfileLease.Acquire(profile);
        using StubImageBoard board = new();
        await File.WriteAllBytesAsync(path, Bytes);
        var item = new DownloadItem(new Uri("https://stub.test/media/123"), path, board,
            board.GetThread(new Uri("https://stub.test/g/thread/123")), "123") { ContentProfileLease = next };
        using MemoryStream payload = new(Bytes);
        await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => new MediaStore().CommitAsync(item, payload, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(directory, MediaStore.ManifestFileName)));
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProfileCopyRespectsAnotherOwnersConflictFilenameWithoutAcquiringTrashAuthority(bool replacementAtOldName)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string requested = Path.Combine(directory, "slot.png");
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem Item(string id, ProfileLease lease) => new(new Uri("https://stub.test/media/" + id),
            requested, board, thread, id, expectedSize: Bytes.Length, expectedMd5: Convert.ToBase64String(MD5.HashData(Bytes)))
            { ContentProfileLease = lease };
        MediaCommitResult first;
        using (ProfileLease owner = ProfileLease.Acquire(profile))
        {
            await File.WriteAllBytesAsync(requested, [1]);
            using MemoryStream data = new(Bytes);
            first = await new MediaStore().CommitAsync(Item("old", owner), data, CancellationToken.None);
            Assert.NotEqual(requested, first.Path);
            Reserve(owner, first.Path, Bytes, LegacyTrashPhase.Parked);
            File.Move(first.Path, Path.Combine(temp.Path, "held-original"));
        }
        if (replacementAtOldName) await File.WriteAllBytesAsync(first.Path, Bytes);
        string copy = Directory.CreateDirectory(Path.Combine(temp.Path, "independent-profile")).FullName;
        File.Copy(Path.Combine(profile, LegacyTrashStore.FileName), Path.Combine(copy, LegacyTrashStore.FileName));
        using ProfileLease clone = ProfileLease.Acquire(copy);
        var journal = new LegacyTrashStore(clone);
        Assert.Empty(journal.Read());
        Assert.Null(journal.FindByOriginalPath(first.Path));
        var display = await MediaAssetReader.OpenAsync(directory, copy, CancellationToken.None);
        Assert.Null(display.FindById(first.AssetId!));
        var inventory = await MediaAssetReader.OpenAsync(directory, copy, CancellationToken.None, presentation: false);
        await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => inventory.OpenVerifiedReadAsync(first.AssetId!));

        // A different media identity happens to have exactly the old SHA and conflict basename.
        var media = new MediaStore();
        DownloadItem next = Item("new", clone);
        Assert.Null(await media.TryRestoreAsync(next, CancellationToken.None));
        using MemoryStream input = new(Bytes);
        var saved = await media.CommitAsync(next, input, CancellationToken.None);
        Assert.False(saved.Reused);
        Assert.NotEqual(first.Path, saved.Path);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(saved.Path));
        Assert.Equal(replacementAtOldName, File.Exists(first.Path));
    }

    [Fact]
    public async Task UnrelatedRequestsShareOneReservedManifestReadUntilTheReservationOrManifestChanges()
    {
        using TempDirectory temp = new();
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        using StubImageBoard board = new();
        var thread = board.GetThread(new Uri("https://stub.test/g/thread/123"));
        DownloadItem Item(string id) => new(new Uri("https://stub.test/media/" + id), Path.Combine(directory, id + ".png"), board, thread, id);
        var media = new MediaStore();
        using MemoryStream first = new(Bytes);
        var saved = await media.CommitAsync(Item("one"), first, CancellationToken.None);
        int reads = 0;
        var index = new LegacyTrashDownloadIndex(path =>
        {
            Interlocked.Increment(ref reads);
            return MediaAssetReader.OpenAsync(path).GetAwaiter().GetResult();
        });
        var reserved = new HashSet<string> { saved.Path };
        await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(() =>
            Assert.Null(index.Find(directory, reserved, Item("unrelated" + i))))));
        Assert.Equal(1, reads);
        Assert.Equal(saved.Path, index.Find(directory, reserved, Item("one")));

        var different = new HashSet<string> { Path.Combine(directory, "two.png") };
        Assert.Null(index.Find(directory, different, Item("one")));
        Assert.Equal(2, reads);
        using MemoryStream second = new(Bytes);
        var other = await media.CommitAsync(Item("two"), second, CancellationToken.None);
        Assert.Equal(other.Path, index.Find(directory, different, Item("two")));
        Assert.Equal(3, reads);
    }

    [Fact]
    public async Task OriginalNameStaysReservedThroughARenamedParentAndAReplacementVolumeWhileOtherNamesRemainAvailable()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        string parent = Directory.CreateDirectory(Path.Combine(temp.Path, "original-media")).FullName;
        string original = Path.Combine(parent, "image.png");
        using StubImageBoard board = new();
        var item = new DownloadItem(new Uri("https://stub.test/media/123"), original, board,
            board.GetThread(new Uri("https://stub.test/g/thread/123")), "123") { ContentProfileLease = owner };
        using MemoryStream data = new(Bytes);
        var saved = await new MediaStore().CommitAsync(item, data, CancellationToken.None);
        var reservation = Reserve(owner, original, Bytes, LegacyTrashPhase.Parked);
        File.Move(original, Path.Combine(temp.Path, "held-original"));
        string alias = Path.Combine(temp.Path, "renamed-media");
        Directory.Move(parent, alias);
        Directory.CreateDirectory(parent);
        string other = Directory.CreateDirectory(Path.Combine(temp.Path, "independent-media")).FullName;
        string aliasPath = Path.Combine(alias, "image.png");
        await File.WriteAllBytesAsync(aliasPath, Bytes);

        Assert.True(LegacyTrashStore.IsOriginalReserved(profile, aliasPath));
        Assert.True(LegacyTrashStore.IsOriginalReserved(profile, original));
        Assert.False(LegacyTrashStore.IsOriginalReserved(profile, Path.Combine(other, "image.png")));
        Assert.False(LegacyTrashStore.IsOriginalReserved(profile, Path.Combine(alias, "different.png")));
        var round = LegacyTrashStore.ReadReservations(profile);
        Assert.True(round.Contains(aliasPath));
        Assert.True(round.ContainsDirectory(alias));
        Assert.False(round.ContainsDirectory(other));
        Assert.True(LegacyTrashStore.HasReservedDirectory(profile, alias, LegacyTrashReservations.TryDirectoryToken(alias)));
        Assert.False(LegacyTrashStore.HasReservedDirectory(profile, other, LegacyTrashReservations.TryDirectoryToken(other)));
        Assert.Contains(aliasPath, round.PathsIn(alias));
        Assert.Contains(aliasPath, LegacyTrashService.ReadReservedPaths(profile, alias));
        Assert.Null(new LegacyTrashStore(owner).FindByOriginalPath(aliasPath)); // Read blocking grants no alternate mutation authority.

        var manifest = await MediaAssetReader.OpenAsync(alias, profile, CancellationToken.None, presentation: false);
        await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => manifest.OpenVerifiedReadAsync(saved.AssetId!));
        if (!OperatingSystem.IsWindows())
        {
            string symbolicAlias = Path.Combine(temp.Path, "linked-media");
            Directory.CreateSymbolicLink(symbolicAlias, alias);
            Assert.True(LegacyTrashStore.IsOriginalReserved(profile, Path.Combine(symbolicAlias, "image.png")));
        }
        string offline = Path.Combine(temp.Path, "currently-offline");
        Assert.True(LegacyTrashStore.IsOriginalReserved(profile, Path.Combine(offline, "image.png")));
        Assert.False(LegacyTrashStore.IsOriginalReserved(profile, Path.Combine(offline, "different.png")));

        new LegacyTrashStore(owner).Remove(reservation);
        Assert.False(LegacyTrashStore.IsOriginalReserved(profile, aliasPath));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EarlierJournalProtectsItsRenamedOriginalBeforeAndAfterAnOrdinaryWrite(int version)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using ProfileLease owner = ProfileLease.Acquire(profile);
        string parent = Directory.CreateDirectory(Path.Combine(temp.Path, "media")).FullName;
        string original = Path.Combine(parent, "image.png");
        var parked = Reserve(owner, original, Bytes, LegacyTrashPhase.Parked);
        string database = Path.Combine(profile, LegacyTrashStore.FileName);
        object? Sql(string sql)
        {
            using SqliteConnection connection = new(new SqliteConnectionStringBuilder
            {
                DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }
        // The v1 schema had no profile owner. Both previous schemas contained the full native
        // directory evidence in the JSON record and used only an index on the lexical directory.
        Sql("DROP INDEX legacy_trash_name; DROP INDEX legacy_trash_parent;");
        if (version == 1) Sql("ALTER TABLE legacy_trash DROP COLUMN owner_profile");
        Sql(version == 1 ? "PRAGMA user_version=1" : "PRAGMA user_version=2");
        string renamed = Path.Combine(temp.Path, "moved-media");
        Directory.Move(parent, renamed);
        string alias = Path.Combine(renamed, "image.png");
        Assert.True(LegacyTrashStore.IsOriginalReserved(profile, alias));
        Assert.True(LegacyTrashStore.ReadReservations(profile).Contains(alias));
        Assert.Equal((long)version, Sql("PRAGMA user_version"));
        var journal = new LegacyTrashStore(owner);
        Assert.Equal(version == 2 ? parked.Id : (Guid?)null, journal.FindByOriginalPath(original)?.Id);

        var newer = Reserve(owner, Path.Combine(renamed, "other.png"), Bytes, LegacyTrashPhase.Parked);
        Assert.Equal(3L, Sql("PRAGMA user_version"));
        Assert.Equal(2L, Sql("SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('legacy_trash_name','legacy_trash_parent')"));
        Assert.Equal(newer.Id, journal.FindByOriginalPath(newer.OriginalPath)?.Id);
        Assert.Equal(version == 2 ? parked.Id : (Guid?)null, journal.FindByOriginalPath(original)?.Id);
        Assert.Null(journal.FindByOriginalPath(alias));
        Assert.True(LegacyTrashStore.IsOriginalReserved(profile, alias));
        Assert.True(LegacyTrashStore.IsOriginalReserved(profile, original));
    }

    private static async Task<byte[]> ReadAsync(Stream source)
    {
        using MemoryStream bytes = new();
        await source.CopyToAsync(bytes);
        return bytes.ToArray();
    }
}
