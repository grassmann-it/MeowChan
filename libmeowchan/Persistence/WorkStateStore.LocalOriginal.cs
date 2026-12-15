using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

// A profile copy keeps the journal for recovery, but cannot reuse the former owner's external
// originals. A source receipt is bound to the physical profile and the published file.
internal sealed record LocalOriginalReceipt(string Sha256, string Name, string ProfileIdentity,
    string DirectoryIdentity, RegularProfileFileIdentity FileIdentity);

public sealed partial class WorkStateStore
{
    // Empty on upgrade. Hints are written with a newly committed receipt and retired by
    // triggers, including when a compatible older writer updates the work state.
    private const string LocalOriginalSchema = """
        CREATE TABLE IF NOT EXISTS work_local_originals (
            resource_url TEXT NOT NULL, generation INTEGER NOT NULL, media_id TEXT NOT NULL,
            variant TEXT NOT NULL, target TEXT NOT NULL, profile_identity TEXT NOT NULL, sha256 TEXT NOT NULL,
            PRIMARY KEY(resource_url,generation,media_id,variant,target)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS work_local_original_sha ON work_local_originals(profile_identity,sha256,resource_url);
        CREATE TRIGGER IF NOT EXISTS work_local_original_media_update AFTER UPDATE ON work_media BEGIN
            DELETE FROM work_local_originals WHERE resource_url=OLD.resource_url AND generation=OLD.generation
                AND media_id=OLD.media_id AND variant=OLD.variant AND target=OLD.target
                AND (OLD.resource_url IS NOT NEW.resource_url OR OLD.generation IS NOT NEW.generation
                    OR OLD.media_id IS NOT NEW.media_id OR OLD.variant IS NOT NEW.variant OR OLD.target IS NOT NEW.target
                    OR CASE WHEN json_valid(NEW.payload) THEN
                        json_extract(NEW.payload,'$.status') IS NOT 2 OR json_extract(NEW.payload,'$.localOriginal') IS NULL
                    ELSE 1 END);
        END;
        CREATE TRIGGER IF NOT EXISTS work_local_original_media_delete AFTER DELETE ON work_media BEGIN
            DELETE FROM work_local_originals WHERE resource_url=OLD.resource_url AND generation=OLD.generation
                AND media_id=OLD.media_id AND variant=OLD.variant AND target=OLD.target;
        END;
        CREATE TRIGGER IF NOT EXISTS work_local_original_owner_update AFTER UPDATE OF payload ON work_resources BEGIN
            DELETE FROM work_local_originals WHERE resource_url=OLD.url AND generation IS NOT
                CASE WHEN json_valid(NEW.payload) THEN
                    CASE WHEN json_extract(NEW.payload,'$.intent') != 1
                        THEN json_extract(NEW.payload,'$.generation') ELSE NULL END
                ELSE NULL END;
        END;
        CREATE TRIGGER IF NOT EXISTS work_local_original_owner_delete AFTER DELETE ON work_resources BEGIN
            DELETE FROM work_local_originals WHERE resource_url=OLD.url;
        END;
        """;
    private const int MaximumLocalOriginalCandidates = 4;

    private const string WriteLocalOriginalLocatorSql = """
        INSERT INTO work_local_originals(resource_url,generation,media_id,variant,target,profile_identity,sha256)
        VALUES($url,$generation,$media,$variant,$target,$owner,$sha)
        ON CONFLICT(resource_url,generation,media_id,variant,target) DO UPDATE
            SET profile_identity=excluded.profile_identity,sha256=excluded.sha256
        """;

    private const string FindLocalOriginalsSelect = """
        SELECT w.resource_url,w.generation,w.media_id,w.variant,w.target,w.payload
        FROM work_local_originals h INDEXED BY work_local_original_sha
        JOIN work_media w USING(resource_url,generation,media_id,variant,target)
        WHERE h.profile_identity=$owner AND h.sha256=$sha
        """;
    private const string FindLocalOriginalsBeforeSql = FindLocalOriginalsSelect + " AND h.resource_url<$url LIMIT $budget";
    private const string FindLocalOriginalsAfterSql = FindLocalOriginalsSelect + " AND h.resource_url>$url LIMIT $budget";

    private static void WriteLocalOriginalLocator(ProfileSqliteSession.SessionConnection db, SqliteTransaction transaction, MediaWork media)
    {
        if (media.Status != MediaWorkStatus.Succeeded || media.LocalOriginal is not { } receipt) return;
        using ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared(WriteLocalOriginalLocatorSql, transaction, static command =>
        {
            command.Parameters.Add("$url", SqliteType.Text);
            command.Parameters.Add("$generation", SqliteType.Integer);
            command.Parameters.Add("$media", SqliteType.Text);
            command.Parameters.Add("$variant", SqliteType.Text);
            command.Parameters.Add("$target", SqliteType.Text);
            command.Parameters.Add("$owner", SqliteType.Text);
            command.Parameters.Add("$sha", SqliteType.Text);
        });
        try
        {
            SqliteCommand command = lease.Command;
            command.Parameters[0].Value = media.ResourceUrl;
            command.Parameters[1].Value = media.Generation;
            command.Parameters[2].Value = media.MediaIdentifier;
            command.Parameters[3].Value = media.Variant;
            command.Parameters[4].Value = media.DestinationPath;
            command.Parameters[5].Value = receipt.ProfileIdentity;
            command.Parameters[6].Value = receipt.Sha256;
            command.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
    }

    internal IReadOnlyList<MediaWork> FindLocalOriginals(string sha256, string targetResourceUrl, CancellationToken token) =>
        _lease.RunExclusive<IReadOnlyList<MediaWork>>(() =>
        {
            _lease.EnsureDirectoryIdentity();
            string owner = ProfileDirectoryIdentity.Capture(_lease.ProfileDirectory).RelocationToken;
            using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
            using SqliteTransaction read = db.BeginTransaction(deferred: true);
            List<MediaWork> candidates = new();
            // Each range starts at another resource, even if the target has thousands of equal attachments.
            ReadCandidates(FindLocalOriginalsBeforeSql, MaximumLocalOriginalCandidates);
            if (candidates.Count < MaximumLocalOriginalCandidates)
                ReadCandidates(FindLocalOriginalsAfterSql, MaximumLocalOriginalCandidates - candidates.Count);
            return candidates;

            void ReadCandidates(string sql, int budget)
            {
                using ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared(sql, read, static command =>
                {
                    command.Parameters.Add("$owner", SqliteType.Text);
                    command.Parameters.Add("$sha", SqliteType.Text);
                    command.Parameters.Add("$url", SqliteType.Text);
                    command.Parameters.Add("$budget", SqliteType.Integer);
                });
                try
                {
                    SqliteCommand command = lease.Command;
                    command.Parameters[0].Value = owner;
                    command.Parameters[1].Value = sha256;
                    command.Parameters[2].Value = targetResourceUrl;
                    command.Parameters[3].Value = budget;
                    using SqliteDataReader rows = command.ExecuteReader();
                    while (rows.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        MediaWork media = Read<MediaWork>(rows.GetString(5));
                        MediaWorkKey key = new(rows.GetString(0), rows.GetInt64(1), rows.GetString(2), rows.GetString(3), rows.GetString(4));
                        if (MediaWorkKey.Of(media) == key && media.Status == MediaWorkStatus.Succeeded
                            && media.CommittedAssetId != null && media.LocalOriginal?.Sha256 == sha256)
                            candidates.Add(JournalText.Share(media, key.Url));
                    }
                }
                catch (SqliteException)
                {
                    lease.Invalidate();
                    throw;
                }
            }
        });

    // Called at the publication edge, while the actual profile lease is held. Do not take a
    // second resource fence: another worker may be committing in the opposite direction.
    internal bool IsCurrentLocalOriginal(MediaWork candidate) => _lease.RunExclusive(() =>
    {
        using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
        using SqliteTransaction read = db.BeginTransaction(deferred: true);
        return FindOwnerSummary(db, read, candidate.ResourceUrl) is { IsThread: true, Intent: not WorkIntent.Suppressed } owner
            && owner.Generation == candidate.Generation
            && WorkStateComparison.Equal(FindMedia(db, read, MediaWorkKey.Of(candidate)), candidate);
    });
}
