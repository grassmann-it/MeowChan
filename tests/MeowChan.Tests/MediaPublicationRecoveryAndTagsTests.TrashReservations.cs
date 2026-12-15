using System.Runtime.ExceptionServices;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Testing;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

/// <summary>P53-PERF-V8 / P-020: legacy trash reservation probes.</summary>
public sealed partial class MediaPublicationRecoveryAndTagsTests
{
    private const int LegacyTrashApplicationId = 0x4D434C54;

    [Fact]
    public void MissingTrashJournalIsAnsweredWithoutAnyException() => WithTrashProfile((profile, original) =>
    {
        int thread = Environment.CurrentManagedThreadId;
        int exceptions = 0;
        void Observe(object? sender, FirstChanceExceptionEventArgs args)
        {
            if (Environment.CurrentManagedThreadId == thread) exceptions++;
        }
        AppDomain.CurrentDomain.FirstChanceException += Observe;
        try
        {
            for (int i = 0; i < 25; i++)
            {
                Assert.False(LegacyTrashStore.IsOriginalReserved(profile, original));
                Assert.Empty(LegacyTrashStore.ReadReservedPaths(profile));
                Assert.True(LegacyTrashStore.ReadReservations(profile).IsEmpty);
                Assert.False(LegacyTrashStore.HasDirectoryReservation(profile, Path.GetDirectoryName(original)!));
            }
        }
        finally { AppDomain.CurrentDomain.FirstChanceException -= Observe; }
        Assert.Equal(0, exceptions);
    });

    [Fact]
    public void MissingEntryProbeReportsAbsenceButStillRejectsBrokenParents()
    {
        string directory = TemporaryWorkspacePaths.CreateDirectory("meowchan-v8-probe-");
        try
        {
            Assert.False(RegularProfileFile.TryGetEntryAttributes(Path.Combine(directory, "absent.db"), out _));
            string file = Path.Combine(directory, "file");
            File.WriteAllText(file, "x");
            Assert.True(RegularProfileFile.TryGetEntryAttributes(file, out FileAttributes attributes));
            Assert.Equal(0, (int)(attributes & FileAttributes.Directory));
            Assert.Throws<FileNotFoundException>(() => RegularProfileFile.GetEntryAttributes(Path.Combine(directory, "absent.db")));
            if (!OperatingSystem.IsWindows())
                Assert.Throws<DirectoryNotFoundException>(() => RegularProfileFile.TryGetEntryAttributes(Path.Combine(file, "child"), out _));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void EmptyTrashJournalIsReusedUntilItsIdentityOrEpochChanges() => WithTrashProfile((profile, original) =>
    {
        string database = CreateRawTrashJournal(profile);
        LegacyTrashStore.ReservationDatabaseOpensOnThread = 0;
        Assert.False(LegacyTrashStore.IsOriginalReserved(profile, original));
        Assert.Equal(1, LegacyTrashStore.ReservationDatabaseOpensOnThread);
        for (int i = 0; i < 10; i++) Assert.False(LegacyTrashStore.IsOriginalReserved(profile, original));
        Assert.True(LegacyTrashStore.ReadReservations(profile).IsEmpty);
        Assert.Equal(1, LegacyTrashStore.ReservationDatabaseOpensOnThread);

        // A mutation of this process (Park, Restore, Empty) advances the epoch: the next probe reads afresh.
        LegacyTrashStore.AdvanceMutationEpoch(database);
        Assert.False(LegacyTrashStore.IsOriginalReserved(profile, original));
        Assert.Equal(2, LegacyTrashStore.ReservationDatabaseOpensOnThread);

        // An external writer (another process, a restored backup) changes the file identity.
        InsertRawReservation(database, original);
        Assert.True(LegacyTrashStore.IsOriginalReserved(profile, original));
        Assert.True(LegacyTrashStore.IsOriginalReserved(profile, original));
        Assert.Equal(4, LegacyTrashStore.ReservationDatabaseOpensOnThread);
    });

    [Fact]
    public void TrashJournalSidecarOrReplacedCopyForcesAFreshRead() => WithTrashProfile((profile, original) =>
    {
        string database = CreateRawTrashJournal(profile);
        Assert.False(LegacyTrashStore.IsOriginalReserved(profile, original));
        LegacyTrashStore.ReservationDatabaseOpensOnThread = 0;

        File.WriteAllBytes(database + "-journal", []);
        Assert.False(LegacyTrashStore.IsOriginalReserved(profile, original));
        Assert.False(LegacyTrashStore.IsOriginalReserved(profile, original));
        Assert.Equal(2, LegacyTrashStore.ReservationDatabaseOpensOnThread);
        File.Delete(database + "-journal");

        // A copy with a reservation put in place of the empty journal (e.g. profile copy back) is a new identity.
        string other = Path.Combine(Path.GetDirectoryName(profile)!, "other-profile");
        Directory.CreateDirectory(other);
        string copy = CreateRawTrashJournal(other);
        InsertRawReservation(copy, original);
        File.Move(copy, database, overwrite: true);
        Assert.True(LegacyTrashStore.IsOriginalReserved(profile, original));
    });

    private static void WithTrashProfile(Action<string, string> test)
    {
        string directory = TemporaryWorkspacePaths.CreateDirectory("meowchan-v8-trash-");
        try
        {
            string profile = Path.Combine(directory, "profile");
            Directory.CreateDirectory(profile);
            string original = Path.Combine(directory, "downloads", "thread", "a.jpg");
            test(profile, original);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    // Same layout as LegacyTrashStore.Create (schema 3, rollback journal mode).
    private static string CreateRawTrashJournal(string profile)
    {
        string path = Path.Combine(profile, LegacyTrashStore.FileName);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"""
            PRAGMA application_id={LegacyTrashApplicationId};
            PRAGMA user_version=3;
            CREATE TABLE legacy_trash (
                ordinal INTEGER PRIMARY KEY, id TEXT NOT NULL UNIQUE, original_path TEXT NOT NULL UNIQUE,
                original_directory TEXT NOT NULL, phase INTEGER NOT NULL, entry_json TEXT NOT NULL, owner_profile TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
        return path;
    }

    private static void InsertRawReservation(string database, string original)
    {
        string key = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? original.ToUpperInvariant() : original;
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "INSERT INTO legacy_trash(id,original_path,original_directory,phase,entry_json,owner_profile) "
            + "VALUES ($id,$path,$directory,2,'{}','other')";
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$path", key);
        command.Parameters.AddWithValue("$directory", Path.GetDirectoryName(key)!);
        command.ExecuteNonQuery();
    }
}
