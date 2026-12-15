using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ProfileDatabaseDrainTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly ResourceId Thread = new("4chan", "g", "123");

    [Fact]
    public async Task ADiscardMarkerRejectsNewReadersWithoutStrandingTheDrain()
    {
        using TempDirectory temp = new();
        string missing = Path.Combine(temp.Path, "missing");
        await Assert.ThrowsAsync<FileNotFoundException>(() => ArchiveReader.OpenAsync(missing));
        string marker = Path.Combine(temp.Path, ProfileLease.DiscardMarkerName);
        ProfileDatabaseGate gate = ProfileDatabaseGate.ForDirectory(temp.Path);
        File.WriteAllText(marker, "discard");
        await Assert.ThrowsAsync<IOException>(() => ArchiveReader.OpenAsync(temp.Path));
        await Task.Run(() => { using var drain = gate.Drain(); }).WaitAsync(Deadline);
        File.Delete(marker);
        await Assert.ThrowsAsync<FileNotFoundException>(() => ArchiveReader.OpenAsync(temp.Path));
    }

    [Fact]
    public void DifferentNamesForTheSamePhysicalDirectoryShareDrainAndEpoch()
    {
        using TempDirectory temp = new();
        string original = Directory.CreateDirectory(Path.Combine(temp.Path, "original")).FullName;
        ProfileDirectoryIdentity before = ProfileDirectoryIdentity.ResolvePhysicalDirectory(original).Identity;
        ProfileDatabaseGate owner = ProfileDatabaseGate.ForDirectory(original);
        string moved = Path.Combine(temp.Path, "moved");
        // Renaming gives the same directory a different canonical path without requiring a privileged bind mount.
        Directory.Move(original, moved);
        var (alias, after) = ProfileDirectoryIdentity.ResolvePhysicalDirectory(moved);
        Assert.NotEqual(original, alias);
        Assert.Equal(before.Key, after.Key);
        ProfileDatabaseGate reader = ProfileDatabaseGate.ForDatabase(Path.Combine(alias, "archive.db"));
        long epoch = reader.Epoch;

        using (owner.Pin(epoch))
        {
            Assert.Throws<LockRecursionException>(() => { using var drain = reader.Drain(); });
            using (reader.Pin(epoch))
                Assert.Throws<LockRecursionException>(() => { using var drain = owner.Drain(); });
        }

        ProfileDatabaseGate missingPath = ProfileDatabaseGate.ForDirectory(original);
        using (missingPath.Drain())
        {
            Assert.False(reader.IsDrainingOnCurrentThread);
            missingPath.InvalidateReaders();
        }

        // Reuse the old path for a different directory; its discard marker must not affect the alias.
        Directory.CreateDirectory(original);
        Assert.NotEqual(before.Key, ProfileDirectoryIdentity.ResolvePhysicalDirectory(original).Identity.Key);
        ProfileDatabaseGate replacement = ProfileDatabaseGate.ForDirectory(original);
        Assert.Equal(0L, replacement.Epoch);
        File.WriteAllText(Path.Combine(original, ProfileLease.DiscardMarkerName), "discard");
        Assert.Throws<IOException>(() => { using var pin = replacement.Pin(); });
        using (reader.Pin(epoch)) { }

        using (owner.Drain())
        {
            using (reader.Drain()) Assert.True(owner.IsDrainingOnCurrentThread);
            Assert.True(reader.IsDrainingOnCurrentThread);
            Assert.False(replacement.IsDrainingOnCurrentThread);
            Assert.Throws<InvalidOperationException>(() => { using var pin = reader.Pin(epoch); });
            owner.InvalidateReaders();
        }
        Assert.Throws<ObjectDisposedException>(() => { using var pin = reader.Pin(epoch); });
        Assert.Equal(epoch + 1, reader.Epoch);
        Assert.Equal(0L, ProfileDatabaseGate.ForDirectory(original).Epoch);
    }

    [Fact]
    public async Task LeaseReleaseDrainsAnActiveHandleAndRejectsQueuedReadsBeforeThePathCanBeReused()
    {
        using TempDirectory temp = new();
        string profile = Directory.CreateDirectory(Path.Combine(temp.Path, "profile")).FullName;
        using ProfileLease lease = ProfileLease.Acquire(profile);
        WorkStateStore store = new(profile, lease);
        store.CommitIntent(Resource(profile));
        ProfileSqliteSession session = store.DatabaseSession;
        using var release = new ManualResetEventSlim();
        TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task active = Task.Run(() =>
        {
            using var reader = session.Read();
            held.SetResult();
            Assert.True(release.Wait(Deadline));
            Assert.True(reader.Connection.State == System.Data.ConnectionState.Open);
        });
        Task disposal = Task.CompletedTask;
        Task late = Task.CompletedTask;
        try
        {
            await held.Task.WaitAsync(Deadline);
            disposal = Task.Run(lease.Dispose);
            Assert.True(SpinWait.SpinUntil(() => lease.DatabaseGate.WaitingDrains > 0, Deadline));
            late = Task.Run(() => { using var reader = session.Read(); });
            Assert.True(SpinWait.SpinUntil(() => lease.DatabaseGate.WaitingReaders > 0, Deadline));
            Assert.True(lease.IsHeld);
            Assert.False(disposal.IsCompleted);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(active, disposal).WaitAsync(Deadline);
        }
        await Assert.ThrowsAsync<ObjectDisposedException>(() => late.WaitAsync(Deadline));
        Directory.Move(profile, Path.Combine(temp.Path, "moved"));
        using ProfileLease next = ProfileLease.Acquire(profile);
        Assert.Throws<ObjectDisposedException>(() => { using var reader = session.Read(); });
        Assert.Equal(1L, session.Counters.ReaderOpens);
    }

    [Fact]
    public async Task SnapshotHoldsDrainThroughTheCopyIncludingPassiveArchiveReaders()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using var storage = new LocalStorage(profile);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(Thread, "https://boards.4chan.org/g/thread/123",
            "Durable title", Path.Combine(temp.Path, "media"), CaptureEnabled: true));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        Assert.Equal("wal", catalog.DatabaseSession.JournalMode);
        string backup = Directory.CreateDirectory(Path.Combine(temp.Path, "backup")).FullName;
        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, [], []);
        TaskCompletionSource copying = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        Task<ProfileSnapshot> copy = Task.Run(() => ProfileSnapshot.CaptureManual(lease, backup, manifest, temp.Path,
            _ => long.MaxValue, new ProfileCopyOperation((path, _) =>
            {
                if (Path.GetFileName(path) != "archive.db" || !copying.TrySetResult()) return;
                Assert.True(release.Wait(Deadline));
            }, null, default)));
        Task<ArchiveThreadPage>? read = null;
        try
        {
            await copying.Task.WaitAsync(Deadline);
            read = reader.ListThreadsAsync();
            Assert.True(SpinWait.SpinUntil(() => lease.DatabaseGate.WaitingReaders > 0, Deadline));
            Assert.False(read.IsCompleted);
            Assert.False(File.Exists(catalog.DatabasePath + "-wal"));
            Assert.False(File.Exists(catalog.DatabasePath + "-shm"));
        }
        finally { release.Set(); }
        Assert.Equal("Durable title", Assert.Single((await read!.WaitAsync(Deadline)).Items).Title);
        Assert.DoesNotContain((await copy.WaitAsync(Deadline)).Files, file => file.Name.StartsWith("archive.db-", StringComparison.Ordinal));
        await using ArchiveReader restored = await ArchiveReader.OpenAsync(Path.Combine(backup, ProfileSnapshot.DataName));
        Assert.Equal("Durable title", Assert.Single((await restored.ListThreadsAsync()).Items).Title);
    }

    [Fact]
    public async Task APassiveReaderCannotReopenItsOldProfileAfterLeaseRelease()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using (var catalog = await ArchiveCatalog.OpenAsync(profile, lease)) { }
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        lease.Dispose();
        Directory.Move(profile, Path.Combine(temp.Path, "moved"));
        using ProfileLease replacement = ProfileLease.Acquire(profile);
        await using var replacementCatalog = await ArchiveCatalog.OpenAsync(profile, replacement);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ListThreadsAsync());
    }

    [Fact]
    public void SnapshotRefusesABusyForeignWalReaderAndKeepsAllCommitsForRetry()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using var storage = new LocalStorage(profile);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        WorkStateStore store = new(profile, lease);
        store.CommitIntent(Resource(profile));
        string dbPath = Path.Combine(profile, "work-state.sqlite");
        string backup = Directory.CreateDirectory(Path.Combine(temp.Path, "backup")).FullName;
        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, [], []);
        using (SqliteConnection foreign = new(new SqliteConnectionStringBuilder
               { DataSource = dbPath, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString()))
        {
            foreign.Open();
            using var transaction = foreign.BeginTransaction(deferred: true);
            using var command = foreign.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT count(*) FROM work_resources";
            Assert.Equal(1L, command.ExecuteScalar());
            store.CommitIntent(Resource(profile) with { Url = "https://stub.test/g/thread/124" });
            Assert.Throws<IOException>(() => ProfileSnapshot.CaptureManual(lease, backup, manifest, temp.Path, _ => long.MaxValue, default));
            Assert.True(new FileInfo(dbPath + "-wal").Length > 0);
            Assert.False(Directory.Exists(Path.Combine(backup, ProfileSnapshot.DataName)));
            Assert.Equal(1L, command.ExecuteScalar());
            transaction.Commit();
        }
        ProfileSnapshot.CaptureManual(lease, backup, manifest, temp.Path, _ => long.MaxValue, default);
        Assert.False(File.Exists(dbPath + "-wal"));
        Assert.False(File.Exists(dbPath + "-shm"));
        using var copied = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(backup, ProfileSnapshot.DataName, "work-state.sqlite"), Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        copied.Open();
        using var check = copied.CreateCommand();
        check.CommandText = "SELECT count(*) FROM work_resources";
        Assert.Equal(2L, check.ExecuteScalar());
    }

    private static WorkResource Resource(string profile) => new()
    {
        Url = "https://stub.test/g/thread/123", OutputRoot = profile, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
    };

    private sealed class LocalStorage : IDisposable
    {
        private readonly string _path;
        internal LocalStorage(string path)
        {
            _path = ProfileLease.NormalizeDirectory(path);
            ProfileStorageClass.OverridesForTests[_path] = ProfileStorageKind.LocalFixed;
        }
        public void Dispose() => ProfileStorageClass.OverridesForTests.TryRemove(_path, out _);
    }
}
