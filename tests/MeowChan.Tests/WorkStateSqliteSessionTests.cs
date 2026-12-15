using MeowChan.Downloader;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

/// <summary>
/// P53-PERF-3 #2: the work journal reuses one writer and one reader per lease, runs in WAL mode while open and is a
/// single rollback-journal file again whenever the lease, the shutdown or a profile copy closes it.
/// </summary>
public sealed class WorkStateSqliteSessionTests
{
    private const string Url = "https://stub.test/g/thread/123";

    [Fact]
    public async Task StorageRestoreReleasesTheWriterBetweenBatchesOfSixteen()
    {
        using TempDirectory profile = new();
        using TempDirectory media = new();
        using var lease = ProfileLease.Acquire(profile.Path);
        var store = new WorkStateStore(profile.Path, lease);
        store.CommitIntent(new() { Url = Url, OutputRoot = media.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
        for (int i = 0; i < 35; i++)
            Assert.True(store.CommitMedia(new() { ResourceUrl = Url, Generation = 1, MediaIdentifier = i.ToString(),
                DestinationPath = Path.Combine(media.Path, $"{i}.bin"), DownloadUrl = $"https://stub.test/{i}.bin", Status = MediaWorkStatus.Succeeded }));

        await using DownloadQueue queue = new(1, 1L << 30);
        queue.ConfigureWorkState(store);
        var access = WorkStateAccess.For(store);
        long before = access.CommittedWrites;
        using (var admission = lease.Admission.EnterStoreWriter())
            queue.RestoreLegacyTargets(null, store.LoadMedia(Url, 1), DownloadRootBinding.Capture(media.Path), media.Path,
                admission, CancellationToken.None);
        Assert.Equal(3L, access.CommittedWrites - before);
        Assert.All(store.LoadMedia(Url, 1), r => Assert.Equal(MediaWorkStatus.NeedsIntervention, r.Status));
    }

    [Fact]
    public void ReleasedWorkRowsSurviveUpgradeBackupAndTwoWalSessionsWithoutInventingVerification()
    {
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "profile")).FullName;
        string media = Directory.CreateDirectory(Path.Combine(temp.Path, "downloads")).FullName;
        string target = Path.Combine(media, "legacy.bin");
        string asset = new('a', 64);
        using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = DatabasePath(source), Pooling = false }.ToString()))
        {
            db.Open();
            using StreamReader fixture = new(typeof(WorkStateSqliteSessionTests).Assembly.GetManifestResourceStream("work-state-v113.sql")!);
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = fixture.ReadToEnd();
            command.Parameters.AddWithValue("$url", Url);
            command.Parameters.AddWithValue("$root", media);
            command.Parameters.AddWithValue("$target", target);
            command.Parameters.AddWithValue("$asset", asset);
            command.ExecuteNonQuery();
        }
        byte[] original = File.ReadAllBytes(DatabasePath(source));
        for (int start = 0; start < 2; start++)
        {
            using ProfileLease lease = ProfileUpgrade.Open(source, media);
            using StorageOverride local = new(lease.ProfileDirectory, ProfileStorageKind.LocalFixed);
            WorkStateStore store = new(lease.ProfileDirectory, lease);
            Assert.Equal(Url, Assert.Single(store.LoadResources()).Url);
            MediaWork row = Assert.Single(store.LoadMedia(Url, 1));
            Assert.Equal((MediaWorkStatus.Succeeded, 3, asset, target), (row.Status, row.Attempts, row.CommittedAssetId, row.DestinationPath));
            Assert.Null(row.VerificationReceipt);
            Assert.Null(row.TargetVolume);
            Assert.True(store.CommitMedia(row));
            Assert.Equal("wal", store.DatabaseSession.JournalMode);
            ProfileUpgrade.Complete(lease, [media]);
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
            Assert.Equal(original, File.ReadAllBytes(DatabasePath(Path.Combine(backup, ProfileSnapshot.DataName))));
        }
        Assert.Equal(original, File.ReadAllBytes(DatabasePath(source)));
    }

    [Fact]
    public void UpgradeRollsBackUncommittedPagesOnlyInItsWorkingCopy()
    {
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "crashed")).FullName;
        string crashed = DatabasePath(source);
        string live = Path.Combine(temp.Path, "writer.sqlite");
        using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = live, Pooling = false }.ToString()))
        {
            db.Open();
            using SqliteCommand setup = db.CreateCommand();
            setup.CommandText = """
                PRAGMA journal_mode=DELETE; PRAGMA page_size=1024; PRAGMA synchronous=FULL;
                PRAGMA cache_size=2; PRAGMA cache_spill=ON; PRAGMA user_version=1;
                CREATE TABLE saved(id INTEGER PRIMARY KEY, label TEXT, payload BLOB);
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<32)
                INSERT INTO saved SELECT i,'committed',zeroblob(2000) FROM n;
                """;
            setup.ExecuteNonQuery();
            using SqliteTransaction uncommitted = db.BeginTransaction();
            using SqliteCommand spill = db.CreateCommand();
            spill.Transaction = uncommitted;
            spill.CommandText = "UPDATE saved SET label='untrusted',payload=randomblob(2000)";
            spill.ExecuteNonQuery();
            CopyRollbackFixtureFile(live, crashed);
            CopyRollbackFixtureFile(live + "-journal", crashed + "-journal");
            uncommitted.Rollback();
        }
        byte[] before = File.ReadAllBytes(crashed), journal = File.ReadAllBytes(crashed + "-journal");
        ReadOnlySpan<byte> rollbackJournalMagic = [0xd9, 0xd5, 0x05, 0xf9, 0x20, 0xa1, 0x63, 0xd7];
        Assert.True(journal.Length > 512 && journal.AsSpan().StartsWith(rollbackJournalMagic),
            "The crash fixture must contain a hot rollback journal.");
        Assert.True(before.AsSpan().IndexOf("untrusted"u8) >= 0,
            "The crash fixture must contain uncommitted pages spilled to disk.");
        using ProfileLease working = ProfileUpgrade.Open(source, Path.Combine(temp.Path, "downloads"));
        string recovered = DatabasePath(working.ProfileDirectory);
        Assert.False(File.Exists(recovered + "-journal"));
        Assert.Equal("32", Scalar(recovered, "SELECT count(*) FROM saved WHERE label='committed' AND payload=zeroblob(2000)"));
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        string saved = DatabasePath(Path.Combine(backup, ProfileSnapshot.DataName));
        Assert.Equal(before, File.ReadAllBytes(saved));
        Assert.Equal(journal, File.ReadAllBytes(saved + "-journal"));
        Assert.Equal(before, File.ReadAllBytes(crashed));
        Assert.Equal(journal, File.ReadAllBytes(crashed + "-journal"));
    }

    private static void CopyRollbackFixtureFile(string source, string destination)
    {
        if (!OperatingSystem.IsMacOS())
        {
            File.Copy(source, destination);
            return;
        }

        // The only writer is paused in this test. Read the spilled bytes while SQLite still holds its lock.
        using FileStream input = RegularProfileFile.OpenRead(source, lockSharedOnUnix: false);
        using FileStream output = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    [Theory]
    [InlineData("work-state.sqlite", 1, false, false)]
    [InlineData("work-state.sqlite", 1, false, true)]
    [InlineData("work-state.sqlite", 1, true, false)]
    [InlineData("work-state.sqlite", 1, true, true)]
    [InlineData("archive.db", 13, false, false)]
    [InlineData("archive.db", 13, false, true)]
    [InlineData("archive.db", 13, true, false)]
    [InlineData("archive.db", 13, true, true)]
    public void NativeAndUpgradeStartupRecoverCommittedWalBeforeInspection(string name, int version, bool upgraded, bool blockedShm)
    {
        using TempDirectory temp = new();
        string source = Path.Combine(temp.Path, "source");
        string media = Path.Combine(temp.Path, "downloads");
        if (upgraded)
        {
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "settings.json"), "{}");
        }
        string profile;
        using (ProfileLease first = ProfileUpgrade.Open(source, media))
        {
            profile = first.ProfileDirectory;
            Assert.Equal(upgraded, ProfileUpgrade.HasPublishedGeneration(source));
            ProfileUpgrade.Complete(first, []);
        }
        string copied = Path.Combine(profile, name);
        CopyCrashWal(temp.Path, copied, version);
        // A directory makes the shared index unusable even as root. Recovery must not delete it.
        if (blockedShm) Directory.CreateDirectory(copied + "-shm");
        for (int start = 0; start < 2; start++)
        {
            using ProfileLease reopened = ProfileUpgrade.Open(source, media);
            Assert.Equal(profile, reopened.ProfileDirectory);
            Assert.False(File.Exists(copied + "-wal"));
            Assert.Equal(blockedShm, Directory.Exists(copied + "-shm"));
            Assert.Equal("delete", Pragma(copied, "journal_mode"));
            Assert.Equal("committed", Scalar(copied, "SELECT v FROM saved"));
        }
    }

    [Fact]
    public async Task TemporaryStartupWaitsForDatabaseAdmissionBeforeRecoveringItsManifestlessWal()
    {
        using TempDirectory temp = new();
        string profile = Directory.CreateDirectory(Path.Combine(temp.Path, "temporary")).FullName;
        string copied = DatabasePath(profile);
        CopyCrashWal(temp.Path, copied, 1);
        TimeSpan deadline = TimeSpan.FromSeconds(10);
        using ManualResetEventSlim release = new();
        TaskCompletionSource pinned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ProfileDatabaseGate gate = ProfileDatabaseGate.ForDirectory(profile);
        Task active = Task.Run(() =>
        {
            using IDisposable pin = gate.Pin();
            pinned.SetResult();
            Assert.True(release.Wait(deadline));
        });
        Task startup = Task.CompletedTask;
        try
        {
            await pinned.Task.WaitAsync(deadline);
            startup = Task.Run(() =>
            {
                using ProfileLease lease = ProfileUpgrade.Open(profile, temp.Path, temporary: true);
                Assert.Equal("committed", Scalar(copied, "SELECT v FROM saved"));
            });
            Assert.True(SpinWait.SpinUntil(() => gate.WaitingDrains > 0, deadline));
            Assert.False(startup.IsCompleted);
            Assert.True(new FileInfo(copied + "-wal").Length > 0);
            IOException conflict = Assert.Throws<IOException>(() => ProfileLease.Acquire(profile).Dispose());
            Assert.True(ProfileLease.IsLockConflict(conflict));
        }
        finally
        {
            release.Set();
            await Task.WhenAll(active, startup).WaitAsync(deadline);
        }
        Assert.False(File.Exists(copied + "-wal"));
        Assert.Null(ProfileManifest.Read(profile));
    }

    [Fact]
    public void StartupDoesNotDiscardWalWhenAForeignReadTransactionPreventsCheckpoint()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using (ProfileLease first = ProfileLease.Acquire(profile)) ProfileUpgrade.Complete(first, []);
        string path = DatabasePath(profile);
        using (SqliteConnection foreign = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            foreign.Open();
            using SqliteCommand write = foreign.CreateCommand();
            write.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; PRAGMA user_version=1;" +
                "CREATE TABLE saved(v); INSERT INTO saved VALUES('first');";
            write.ExecuteNonQuery();
            using (SqliteConnection reader = new(new SqliteConnectionStringBuilder
                   { DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString()))
            {
                reader.Open();
                using SqliteTransaction snapshot = reader.BeginTransaction(deferred: true);
                using SqliteCommand read = reader.CreateCommand();
                read.Transaction = snapshot;
                read.CommandText = "SELECT count(*) FROM saved";
                Assert.Equal(1L, read.ExecuteScalar());
                write.CommandText = "INSERT INTO saved VALUES('second')";
                write.ExecuteNonQuery();
                byte[] committedWal = TestFileSnapshot.Read(path + "-wal");
                Assert.NotEmpty(committedWal);
                Assert.Throws<IOException>(() => ProfileUpgrade.Open(profile, temp.Path).Dispose());
                Assert.Equal(committedWal, TestFileSnapshot.Read(path + "-wal"));
                Assert.Equal(1L, read.ExecuteScalar());
                snapshot.Commit();
            }
        }
        using ProfileLease reopened = ProfileUpgrade.Open(profile, temp.Path);
        Assert.Equal("2", Scalar(path, "SELECT count(*) FROM saved"));
        Assert.Equal("delete", Pragma(path, "journal_mode"));
    }

    [Fact]
    public void StartupNormalizesWalHeaderEvenWithoutSidecars()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using (ProfileLease first = ProfileLease.Acquire(profile)) ProfileUpgrade.Complete(first, []);
        string path = DatabasePath(profile);
        using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            db.Open();
            using SqliteCommand create = db.CreateCommand();
            create.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE saved(v); INSERT INTO saved VALUES('committed')";
            create.ExecuteNonQuery();
        }
        Assert.False(File.Exists(path + "-wal"));
        Assert.False(File.Exists(path + "-shm"));
        Assert.Equal(2, File.ReadAllBytes(path)[18]);
        using ProfileLease reopened = ProfileUpgrade.Open(profile, temp.Path);
        Assert.Equal("delete", Pragma(path, "journal_mode"));
        Assert.Equal("committed", Scalar(path, "SELECT v FROM saved"));
    }

    [Fact]
    public void StartupPreservesUnexpectedWalBesideARollbackModeDatabase()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using (ProfileLease first = ProfileLease.Acquire(profile)) ProfileUpgrade.Complete(first, []);
        string path = DatabasePath(profile);
        CopyCrashWal(temp.Path, path, 1);
        byte[] wal = TestFileSnapshot.Read(path + "-wal");
        string rollback = Path.Combine(temp.Path, "rollback.sqlite");
        using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = rollback, Pooling = false }.ToString()))
        {
            db.Open();
            using SqliteCommand create = db.CreateCommand();
            create.CommandText = "CREATE TABLE unrelated(v)";
            create.ExecuteNonQuery();
        }
        File.Copy(rollback, path, overwrite: true);
        Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(profile, temp.Path).Dispose());
        using ProfileLease direct = ProfileLease.Acquire(profile);
        Assert.Throws<InvalidDataException>(() => new WorkStateStore(profile, direct));
        Assert.Equal(wal, TestFileSnapshot.Read(path + "-wal"));
        Assert.Equal(File.ReadAllBytes(rollback), File.ReadAllBytes(path));
    }

    private static void CopyCrashWal(string temp, string copied, int version)
    {
        string live = Path.Combine(temp, "writer.sqlite");
        using SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = live, Pooling = false }.ToString());
        db.Open();
        using SqliteCommand write = db.CreateCommand();
        write.CommandText = $"PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA wal_autocheckpoint=0; PRAGMA user_version={version};" +
            "CREATE TABLE saved(v); INSERT INTO saved VALUES('committed');";
        write.ExecuteNonQuery();
        File.Copy(live, copied);
        File.Copy(live + "-wal", copied + "-wal");
    }

    [Fact]
    public void HundredsOfOperationsReuseOneWriterAndOneReaderInWalWithFullSync()
    {
        using TempDirectory temp = new();
        using StorageOverride local = new(temp.Path, ProfileStorageKind.LocalFixed);
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore store = new(temp.Path, lease);
        store.CommitIntent(Resource(temp.Path));
        for (int index = 0; index < 200; index++)
        {
            Assert.True(store.CommitMedia(Media(temp.Path, "media-" + (index % 20), attempts: index)));
            Assert.NotEmpty(store.LoadMedia(Url, 1));
        }
        var beforeReopen = store.DatabaseSession.Counters;
        Assert.Equal((1L, 1L, 0L), (beforeReopen.WriterOpens, beforeReopen.ReaderOpens, beforeReopen.TransientOpens));

        // Reopening on the same lease quiesces its connections and keeps the shared session.
        WorkStateStore second = new(temp.Path, lease);
        Assert.Equal(20, second.LoadMedia(Url, 1).Count);
        Assert.Same(store.DatabaseSession, second.DatabaseSession);
        var counters = store.DatabaseSession.Counters;
        Assert.Equal((2L, 2L, 0L), (counters.WriterOpens, counters.ReaderOpens, counters.TransientOpens));
        Assert.Equal(beforeReopen.Quiesces + 1, counters.Quiesces);
        Assert.Equal("wal", store.DatabaseSession.JournalMode);
        Assert.Equal(2L, store.DatabaseSession.Synchronous);
    }

    [Theory]
    [InlineData("LocalFixed", "wal")]
    [InlineData("Removable", "wal")]
    [InlineData("Unknown", "wal")]
    [InlineData("Network", "delete")]
    public void OpeningAnExistingStoreUsesFullSyncAndTheExpectedJournal(string kind, string expected)
    {
        using TempDirectory temp = new();
        using (ProfileLease first = ProfileLease.Acquire(temp.Path))
            new WorkStateStore(temp.Path, first).CommitIntent(Resource(temp.Path));
        Assert.Equal("delete", Pragma(DatabasePath(temp.Path), "journal_mode"));

        using StorageOverride storage = new(temp.Path, Enum.Parse<ProfileStorageKind>(kind));
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore store = new(temp.Path, lease);
        Assert.Equal(expected, store.DatabaseSession.JournalMode);
        Assert.Equal(2L, store.DatabaseSession.Synchronous);
        Assert.Equal(expected, Pragma(DatabasePath(temp.Path), "journal_mode"));
        Assert.Equal(Url, Assert.Single(store.LoadResources()).Url);
    }

    [Theory]
    [InlineData(false, "wal", 2L)]
    [InlineData(true, "delete", 2L)]
    public void RemovableDrivesKeepFullSyncAndNetworkDrivesKeepTheRollbackJournal(bool network, string mode, long synchronous)
    {
        using TempDirectory temp = new();
        using StorageOverride storage = new(temp.Path, network ? ProfileStorageKind.Network : ProfileStorageKind.Removable);
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore store = new(temp.Path, lease);
        store.CommitIntent(Resource(temp.Path));
        Assert.Equal(mode, store.DatabaseSession.JournalMode);
        Assert.Equal(synchronous, store.DatabaseSession.Synchronous);
        if (network) Assert.False(File.Exists(DatabasePath(temp.Path) + "-wal"));
    }

    [Theory]
    [InlineData("Network", "delete")]
    [InlineData("Unknown", "wal")]
    public void OpeningAnInheritedWalUsesTheCurrentStoragePolicy(string kind, string expected)
    {
        using TempDirectory temp = new();
        string path = DatabasePath(temp.Path);
        using (ProfileLease first = ProfileLease.Acquire(temp.Path))
            new WorkStateStore(temp.Path, first).CommitIntent(Resource(temp.Path));
        using (SqliteConnection db = new($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using SqliteCommand wal = db.CreateCommand();
            wal.CommandText = "PRAGMA journal_mode=WAL";
            Assert.Equal("wal", wal.ExecuteScalar());
        }
        using StorageOverride storage = new(temp.Path, Enum.Parse<ProfileStorageKind>(kind));
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore store = new(temp.Path, lease);
        Assert.Equal(expected, Pragma(path, "journal_mode"));
        Assert.Equal(Url, Assert.Single(store.LoadResources()).Url);
        Assert.True(store.CommitMedia(Media(temp.Path, "media", attempts: 1)));
        Assert.Equal(expected, store.DatabaseSession.JournalMode);
        Assert.Equal(2L, store.DatabaseSession.Synchronous);
    }

    [Fact]
    public void DisposingTheLeaseLeavesASingleFileThatMovesAtOnceWithEveryCommit()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using (StorageOverride local = new(profile, ProfileStorageKind.LocalFixed))
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            WorkStateStore store = new(profile, lease);
            store.CommitIntent(Resource(profile));
            Assert.True(store.CommitMedia(Media(profile, "media", attempts: 3)));
            Assert.True(File.Exists(DatabasePath(profile) + "-wal"));
        }
        Assert.False(File.Exists(DatabasePath(profile) + "-wal"));
        Assert.False(File.Exists(DatabasePath(profile) + "-shm"));
        string moved = Path.Combine(temp.Path, "moved");
        Directory.Move(profile, moved); // no handle survives the lease, also on Windows
        Assert.Equal("delete", Pragma(DatabasePath(moved), "journal_mode"));
        using ProfileLease reopened = ProfileLease.Acquire(moved);
        Assert.Equal(3, Assert.Single(new WorkStateStore(moved, reopened).LoadMedia(Url, 1)).Attempts);
    }

    [Fact]
    public void ShutdownClosesTheSessionAndLaterReadsUseShortLivedConnections()
    {
        using TempDirectory temp = new();
        using StorageOverride local = new(temp.Path, ProfileStorageKind.LocalFixed);
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore store = new(temp.Path, lease);
        store.CommitIntent(Resource(temp.Path));
        Assert.True(store.CommitMedia(Media(temp.Path, "media", attempts: 1)));
        lease.Admission.CompleteStartup();
        lease.Admission.BeginShutdown();
        lease.Admission.CompleteShutdown();

        Assert.False(File.Exists(DatabasePath(temp.Path) + "-wal"));
        Assert.Single(store.LoadMedia(Url, 1));
        Assert.Single(store.LoadMedia(Url, 1));
        Assert.Equal(2L, store.DatabaseSession.Counters.TransientOpens);
        Assert.False(File.Exists(DatabasePath(temp.Path) + "-wal"));
    }

    [Fact]
    public void AManualBackupDuringAWalSessionCopiesASingleFileWithTheLatestCommit()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using StorageOverride local = new(profile, ProfileStorageKind.LocalFixed);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        WorkStateStore store = new(profile, lease);
        store.CommitIntent(Resource(profile));
        Assert.True(store.CommitMedia(Media(profile, "media", attempts: 7)));
        Assert.True(File.Exists(DatabasePath(profile) + "-wal"));

        string backup = Directory.CreateDirectory(Path.Combine(temp.Path, "backup")).FullName;
        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, ProfileManifest.Inspect(profile), []);
        ProfileSnapshot snapshot = ProfileSnapshot.CaptureManual(lease, backup, manifest, temp.Path, _ => long.MaxValue, default);

        Assert.Contains(snapshot.Files, file => file.Name == "work-state.sqlite");
        Assert.DoesNotContain(snapshot.Files, file => file.Name.StartsWith("work-state.sqlite-", StringComparison.Ordinal));
        string copied = Path.Combine(backup, ProfileSnapshot.DataName, "work-state.sqlite");
        Assert.Equal("delete", Pragma(copied, "journal_mode"));
        Assert.Equal("1", Pragma(copied, "user_version"));
        Assert.Contains("\"attempts\":7", Scalar(copied, "SELECT payload FROM work_media"));

        // The live session reopens on the next operation and keeps working in WAL.
        Assert.True(store.CommitMedia(Media(profile, "media", attempts: 8)));
        Assert.Equal("wal", store.DatabaseSession.JournalMode);
        Assert.Equal(8, Assert.Single(store.LoadMedia(Url, 1)).Attempts);
    }

    [Fact]
    public void ALogLeftByACrashIsFoldedInBeforeInspectionAndRefusedForAnUpgradeSource()
    {
        using TempDirectory temp = new();
        string live = Path.Combine(temp.Path, "live"), crashed = Path.Combine(temp.Path, "crashed");
        Directory.CreateDirectory(live);
        Directory.CreateDirectory(crashed);
        string path = DatabasePath(live);
        using (SqliteConnection db = new($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; PRAGMA user_version=1;" +
                "CREATE TABLE t(v TEXT); INSERT INTO t VALUES('committed');";
            command.ExecuteNonQuery();
            // A copy taken while the writer is still open has the commit only in its log, like a hard crash leaves it.
            File.Copy(path, DatabasePath(crashed));
            File.Copy(path + "-wal", DatabasePath(crashed) + "-wal");
        }
        Assert.True(new FileInfo(DatabasePath(crashed) + "-wal").Length > 0);

        Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(crashed, Path.Combine(temp.Path, "downloads")));
        Assert.False(File.Exists(DatabasePath(crashed) + "-shm"));
        Assert.Throws<InvalidDataException>(() => ProfileSqliteMaintenance.PrepareProfileCopy(crashed, recover: false));
        Assert.True(File.Exists(DatabasePath(crashed) + "-wal")); // an upgrade source is never changed

        ProfileSqliteMaintenance.RecoverAfterCrashIfNeeded(crashed);
        Assert.False(File.Exists(DatabasePath(crashed) + "-wal"));
        Assert.False(File.Exists(DatabasePath(crashed) + "-shm"));
        Assert.Equal("delete", Pragma(DatabasePath(crashed), "journal_mode"));
        Assert.Equal("committed", Scalar(DatabasePath(crashed), "SELECT v FROM t"));
        ProfileSqliteMaintenance.RecoverAfterCrashIfNeeded(crashed); // nothing left to do
    }

    [Fact]
    public void ALogNextToAForeignFileIsRefusedWithoutOpeningIt()
    {
        using TempDirectory temp = new();
        File.WriteAllText(DatabasePath(temp.Path), "not a database");
        File.WriteAllText(DatabasePath(temp.Path) + "-wal", "x");
        Assert.Throws<InvalidDataException>(() => ProfileSqliteMaintenance.RecoverAfterCrashIfNeeded(temp.Path));
        Assert.Equal("not a database", File.ReadAllText(DatabasePath(temp.Path)));
    }

    [Fact]
    public async Task WalReaderDoesNotBlockBehindAnOpenWriterConnection()
    {
        using TempDirectory temp = new();
        using StorageOverride local = new(temp.Path, ProfileStorageKind.LocalFixed);
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore store = new(temp.Path, lease);
        store.CommitIntent(Resource(temp.Path));
        Assert.True(store.CommitMedia(Media(temp.Path, "media", attempts: 2)));
        Assert.Equal("wal", store.DatabaseSession.JournalMode);

        TimeSpan deadline = TimeSpan.FromSeconds(10);
        TaskCompletionSource writerHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseWriter = new();
        Task writerTask = Task.Run(() =>
        {
            using var writer = store.DatabaseSession.Write();
            writerHeld.SetResult();
            Assert.True(releaseWriter.Wait(deadline));
        });
        try
        {
            await writerHeld.Task.WaitAsync(deadline);
            Task<IReadOnlyList<MediaWork>> readTask = Task.Run(() => store.LoadMedia(Url, 1));
            IReadOnlyList<MediaWork> rows = await readTask.WaitAsync(deadline);
            Assert.Equal(2, Assert.Single(rows).Attempts);
        }
        finally
        {
            releaseWriter.Set();
            await writerTask.WaitAsync(deadline);
        }
    }

    private sealed class StorageOverride : IDisposable
    {
        private readonly string _directory;

        internal StorageOverride(string directory, ProfileStorageKind kind)
        {
            _directory = ProfileLease.NormalizeDirectory(directory);
            ProfileStorageClass.OverridesForTests[_directory] = kind;
        }

        public void Dispose() => ProfileStorageClass.OverridesForTests.TryRemove(_directory, out _);
    }

    private static string Pragma(string path, string name) => Scalar(path, "PRAGMA " + name);

    private static string Scalar(string path, string sql)
    {
        using SqliteConnection db = new(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    private static string DatabasePath(string directory) => Path.Combine(directory, "work-state.sqlite");

    private static WorkResource Resource(string directory) => new()
    {
        Url = Url, OutputRoot = directory, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
    };

    private static MediaWork Media(string directory, string id, int attempts) => new()
    {
        ResourceUrl = Url, Generation = 1, MediaIdentifier = id, DestinationPath = Path.Combine(directory, id + ".bin"),
        DownloadUrl = "https://stub.test/" + id + ".bin", Status = MediaWorkStatus.Waiting, Attempts = attempts
    };
}
