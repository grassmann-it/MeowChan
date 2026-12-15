using Microsoft.Data.Sqlite;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class WorkStateStorageTargetPatchTests
{
    private const string Url = "https://stub.test/g/thread/123";

    [Fact]
    public void CommitLegacyTargetsReplacesNestedReceiptsWithoutLeakingOmittedFieldsAndPreservesUnknownFields()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        string path = Path.Combine(downloads.Path, "a.bin");
        string assetId = new('a', 64);
        DateTimeOffset now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

        RegularProfileFileIdentity linuxFile = new(1, 2, 3, 100, 0, 100, 0, ChangeSequence: 10, ChangeJournal: 20, ReceiptMetadata: 30);
        RegularProfileFileIdentity linuxManifest = new(1, 3, 4, 100, 0, 100, 0, ChangeSequence: 11, ChangeJournal: 20, ReceiptMetadata: 31);
        VerifiedMediaReceipt initialReceipt = new(new VerifiedOriginalStamp(path, linuxFile, linuxManifest, assetId), "vol:1", now);

        RegularProfileFileIdentity windowsFile = new(1, 2, 3, 100, 0, 100, 0, ChangeSequence: 12, ChangeJournal: 25, ReceiptMetadata: null);
        RegularProfileFileIdentity windowsManifest = new(1, 3, 4, 100, 0, 100, 0, ChangeSequence: 13, ChangeJournal: 25, ReceiptMetadata: null);
        VerifiedMediaReceipt replacementReceipt = new(new VerifiedOriginalStamp(path, windowsFile, windowsManifest, assetId), "vol:1", now.AddMinutes(5));

        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = new(profile.Path, lease);
        store.CommitIntent(new WorkResource
        {
            Url = Url, OutputRoot = downloads.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed
        });
        MediaWork initial = new()
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "a", DestinationPath = path,
            TargetVolume = "vol:1", DownloadUrl = "https://stub.test/a.bin", Status = MediaWorkStatus.Succeeded,
            CommittedAssetId = assetId, VerificationReceipt = initialReceipt
        };
        Assert.True(store.CommitMedia(initial));

        // Add an unknown top-level journal field directly in SQLite to verify CommitLegacyTargets preserves it.
        string dbPath = Path.Combine(profile.Path, "work-state.sqlite");
        using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString()))
        {
            db.Open();
            using SqliteCommand inject = db.CreateCommand();
            inject.CommandText = "UPDATE work_media SET payload=json_set(payload, '$.futureField', 'keep-me')";
            Assert.Equal(1, inject.ExecuteNonQuery());
        }

        MediaWork updated = initial with { VerificationReceipt = replacementReceipt };
        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
        {
            List<MediaWork> committed = store.CommitLegacyTargets([(initial, updated)], admission);
            Assert.Single(committed);

            // A stale CAS retry commits nothing.
            List<MediaWork> stale = store.CommitLegacyTargets([(initial, updated)], admission);
            Assert.Empty(stale);
        }

        MediaWork reloaded = Assert.Single(store.LoadMedia(Url, 1));
        Assert.Equal(replacementReceipt, reloaded.VerificationReceipt);
        Assert.Null(reloaded.VerificationReceipt!.Stamp.File.ReceiptMetadata);
        Assert.Null(reloaded.VerificationReceipt.Stamp.Manifest.ReceiptMetadata);

        using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString()))
        {
            db.Open();
            using SqliteCommand inspect = db.CreateCommand();
            inspect.CommandText = "SELECT json_extract(payload, '$.futureField') FROM work_media";
            Assert.Equal("keep-me", inspect.ExecuteScalar() as string);
        }
    }

    [Fact]
    public void SwitchCompletedStoragePathsKeepsLegacyDigestButClearsPathEvidenceOnlyWhenDestinationMoves()
    {
        using TempDirectory profile = new();
        using TempDirectory root = new();
        string sourceDir = Directory.CreateDirectory(Path.Combine(root.Path, "old")).FullName;
        string destDir = Directory.CreateDirectory(Path.Combine(root.Path, "new")).FullName;
        string otherDir = Directory.CreateDirectory(Path.Combine(root.Path, "other")).FullName;
        string sha = new('b', 64);
        DateTimeOffset now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        RegularProfileFileIdentity identity = new(1, 2, 3, 100, 0, 100, 0);
        LegacyCompletionTarget legacyTarget = new(identity, sha, now, identity);

        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = new(profile.Path, lease);
        store.CommitIntent(new WorkResource
        {
            Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed
        });
        MediaWork movingDestination = new()
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "a",
            DestinationPath = Path.Combine(sourceDir, "a.bin"),
            TargetVolume = "vol:1", DownloadUrl = "https://stub.test/a.bin",
            Status = MediaWorkStatus.Succeeded, LegacyTarget = legacyTarget
        };
        MediaWork movingLegacyOnly = new()
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "b",
            DestinationPath = Path.Combine(otherDir, "b.bin"),
            LegacyPath = Path.Combine(sourceDir, "b.bin"),
            TargetVolume = "vol:1", DownloadUrl = "https://stub.test/b.bin",
            Status = MediaWorkStatus.Succeeded, LegacyTarget = legacyTarget
        };
        Assert.True(store.CommitMedia(movingDestination));
        Assert.True(store.CommitMedia(movingLegacyOnly));

        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
        {
            store.SwitchCompletedStoragePaths(admission,
                new HashSet<string>(StringComparer.Ordinal) { Url },
                sourceDir, destDir,
                new HashSet<string>(StringComparer.Ordinal) { "a.bin", "b.bin" });
        }

        Dictionary<string, MediaWork> rows = store.LoadMedia(Url, 1).ToDictionary(r => r.MediaIdentifier, StringComparer.Ordinal);
        Assert.Equal(Path.Combine(destDir, "a.bin"), rows["a"].DestinationPath);
        Assert.Equal(new LegacyCompletionTarget(null, sha, null), rows["a"].LegacyTarget);

        Assert.Equal(Path.Combine(otherDir, "b.bin"), rows["b"].DestinationPath);
        Assert.Equal(Path.Combine(destDir, "b.bin"), rows["b"].LegacyPath);
        Assert.Equal(legacyTarget, rows["b"].LegacyTarget);
    }
}
