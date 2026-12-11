namespace MeowChan.Persistence;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;
using MeowChan.Storage;

/// <summary>Authoritative watch intent and retry state. All writes are serialized by the profile lease.</summary>
public interface IWorkStateStore
{
    IReadOnlyList<WorkResource> LoadResources();
    IReadOnlyList<MediaWork> LoadMedia(string url, long generation);
    WorkResource CommitIntent(WorkResource resource);
    WorkResource? CommitEnd(string url, long generation, ThreadSourceStateValue source, DateTimeOffset observedAt, string? finalSnapshotJson = null);
    WorkResource? CommitState(WorkResource resource);
    bool CommitMedia(MediaWork media);
}

/// <summary>Persisted source state is independent of a provider instance and the post catalog.</summary>
public enum ThreadSourceStateValue { Active, Archived, NotFound }
public enum WorkIntent { Watching, Suppressed, Completed, Repairing }
public enum MediaWorkStatus { Ready, Waiting, Succeeded, NeedsIntervention, Expired, Excluded }
internal enum MediaWorkFailureReason { ResponseEnded = 1, ArchivedOriginalMissing = 2, BrowserChallenge = 3, Storage = 4, SourceRemoved = 5 }

public sealed record WorkResource
{
    public required string Url { get; init; }
    public required string OutputRoot { get; init; }
    public required long Generation { get; init; }
    public required WorkIntent Intent { get; init; }
    public required bool IsThread { get; init; }
    public bool Discovered { get; init; }
    public ThreadSourceStateValue Source { get; init; }
    public DateTimeOffset? EndObservedAt { get; init; }
    public bool CapturePending { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ArchiveOnce { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FailureInfo? ArchiveOnceFailure { get; init; }
    public string? FinalSnapshotJson { get; init; }

    /// <summary>
    /// The long-lived in-memory form of this row. The durable final snapshot text stays only while an unfinished
    /// one-time archive still needs it (<see cref="CapturePending"/>); otherwise the parsed snapshot on the watch is
    /// the runtime owner and the text must not be kept as a second UTF-16 copy in every cache.
    /// </summary>
    internal WorkResource RuntimeCopy() => CapturePending || FinalSnapshotJson == null ? this : WithoutFinalSnapshot();

    /// <summary>The row without the final snapshot text; for holders that never read it (queue owners, the work cache).</summary>
    internal WorkResource WithoutFinalSnapshot() => FinalSnapshotJson == null ? this : this with { FinalSnapshotJson = null };
}

public sealed partial record MediaWork
{
    public required string ResourceUrl { get; init; }
    public required long Generation { get; init; }
    public required string MediaIdentifier { get; init; }
    /// <summary>The source attachment variant, independent of its raw media identifier.</summary>
    public string Variant { get; init; } = "original";
    public required string DestinationPath { get; init; }
    // Absent in older journals. The current filesystem is not evidence of the original target.
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal string? TargetVolume { get; init; }
    public required string DownloadUrl { get; init; }
    public string? ExpectedMd5 { get; init; }
    public string? ExpectedSha256 { get; init; }
    public string? ExpectedSha1 { get; init; }
    public MeowChan.Storage.MediaProviderSizeHint? ProviderSizeHint { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal string? ThumbnailUrl { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    internal bool PreviewOnly { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal string? PreviewForRevisionKeys { get; init; }
    public string? AcquisitionRevisionKey { get; init; }
    private IReadOnlyList<AttachmentRevisionReference> _attachmentReferences = MediaAttachmentReferences.Empty;
    public IReadOnlyList<AttachmentRevisionReference> AttachmentReferences
    {
        get => _attachmentReferences;
        init => _attachmentReferences = MediaAttachmentReferences.CopyOf(value);
    }
    public string? CommittedAssetId { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal LocalOriginalReceipt? LocalOriginal { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal MediaDownloadResumeReceipt? ResumeReceipt { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal VerifiedMediaReceipt? VerificationReceipt { get; init; }
    public long? ExpectedSize { get; init; }
    public string? OriginalFileName { get; init; }
    public string? LegacyPath { get; init; }
    public MediaWorkStatus Status { get; init; }
    public int Attempts { get; init; }
    public int ConsecutiveNotFound { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
    public DateTimeOffset? DueAt { get; init; }
    public string? Failure { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal MediaWorkFailureReason? FailureReason { get; init; }
    internal bool HasFailure => Failure != null || FailureReason != null;
    public int? HttpStatus { get; init; }
    public bool ManualAttempt { get; init; }
}

/// <summary>SQLite work journal under the same exclusive lease as the session and archive.</summary>
public sealed partial class WorkStateStore : IWorkStateStore, IConditionalWorkStateStore, IMediaVariantWorkStateStore
{
    private readonly ProfileLease _lease;
    internal object CoordinationIdentity => _lease;
    internal ProfileLease ProfileLease => _lease;
    // Instance-scoped deterministic test observer. Unset in production; invoked
    // only after a use has been accepted, and conveys no token or write authority.
    internal Action? AdmittedWriteObserver { get; set; }
    internal T RunAdmitted<T>(ProfileAdmissionToken admission, Func<T> operation) =>
        _lease.Admission.RunWithToken(admission, () =>
        {
            AdmittedWriteObserver?.Invoke();
            return operation();
        }, ProfileAdmissionKind.Startup, ProfileAdmissionKind.Ordinary);
    private long _resourcePointReads, _mediaPointReads, _mediaVariantReads, _resourceBatchReads, _mediaBatchReads, _materializedRows;
    internal WorkStoreQueryCounts QueryCounts => new(Interlocked.Read(ref _resourcePointReads), Interlocked.Read(ref _mediaPointReads),
        Interlocked.Read(ref _resourceBatchReads), Interlocked.Read(ref _mediaBatchReads), Interlocked.Read(ref _materializedRows));
    /// <summary>Targeted (resource, generation, media, variant) prefix reads (tests, diagnostics).</summary>
    internal long MediaVariantReads => Interlocked.Read(ref _mediaVariantReads);
    private readonly string _databasePath;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public WorkStateStore(string profileDirectory, ProfileLease lease) : this(lease)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
        InitializeAdmitted(profileDirectory, admission);
    }

    // Borrow the caller's exact Startup/Ordinary reservation. Never cache or dispose it.
    internal WorkStateStore(string profileDirectory, ProfileLease lease, ProfileAdmissionToken admission) : this(lease)
    {
        InitializeAdmitted(profileDirectory, admission);
    }

    private WorkStateStore(ProfileLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        _lease = lease;
        _databasePath = Path.Combine(lease.ProfileDirectory, "work-state.sqlite");
    }

    private void InitializeAdmitted(string profileDirectory, ProfileAdmissionToken admission) =>
        _lease.RunStoreWrite(admission, () =>
        {
            // Validate the path and live lease inside the use-pin, before opening SQLite.
            // In particular no preliminary lease-monitor wait may precede the pin.
            _lease.EnsureMatches(profileDirectory);
            // Bootstrap may recover inherited WAL on a fresh connection. Drain passive database uses while
            // checking and migrating the schema, without converting the journal of an unrecognized store.
            using (_lease.DatabaseGate.Drain())
            {
                _lease.QuiesceDatabaseForBootstrap(_databasePath);
                ProfileSqliteMaintenance.CheckInheritedWal(_databasePath);
                using SqliteConnection db = OpenTransient(SqliteOpenMode.ReadWriteCreate);
                using SqlitePagerReads reads = new(db, MediaReadLane.JournalPagerEstimate, includeOpenReads: true);
                Initialize(db);
            }
            // Apply the runtime journal policy on open, including when a local store was left in DELETE.
            using var writer = Session.Write();
            return true;
        });

    // Reads wait only for this journal's own session, not for the lease monitor that every other store's writes hold
    // (P53-PERF-3, like the folder source catalog). Writes keep the monitor; the session serializes both on this file.
    private T RunRead<T>(Func<T> operation)
    {
        ObjectDisposedException.ThrowIf(!_lease.IsHeld, _lease);
        return operation();
    }

    public IReadOnlyList<WorkResource> LoadResources() => RunRead(() => LoadResourcesCore(unreadable: null));

    // Restore and the presentation cache read every row they can and report the others by key.
    // Unreadable rows stay in place: LoadResources, point reads and archive cleanup keep
    // rejecting them, so a row of unknown state is never treated as absent or overwritten.
    internal WorkResourceLoad LoadReadableResources() => RunRead(() =>
    {
        List<UnreadableWorkRow> unreadable = new();
        IReadOnlyList<WorkResource> resources = LoadResourcesCore(unreadable);
        return new WorkResourceLoad(resources, unreadable);
    });

    // Discovery for a full projection rebuild. A key conveys no authority: the caller
    // re-reads and validates the current row under its URL fence before loading media.
    internal string[] LoadResourceUrls() => RunRead(() =>
    {
        Interlocked.Increment(ref _resourceBatchReads);
        using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "SELECT url FROM work_resources ORDER BY url";
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> urls = new();
        while (reader.Read()) urls.Add(reader.GetString(0));
        PerformanceDiagnostics.Record("work.sql", "resource-keys", value: urls.Count);
        return urls.ToArray();
    });

    private IReadOnlyList<WorkResource> LoadResourcesCore(List<UnreadableWorkRow>? unreadable) =>
        EnumerateResources(unreadable).ToList();

    private IEnumerable<WorkResource> EnumerateResources(List<UnreadableWorkRow>? unreadable)
    {
        Interlocked.Increment(ref _resourceBatchReads);
        using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "SELECT url,payload FROM work_resources ORDER BY url";
        using SqliteDataReader reader = command.ExecuteReader();
        long count = 0;
        while (reader.Read())
        {
            string url = reader.GetString(0);
            WorkResource resource;
            try
            {
                resource = ReadShared<WorkResource>(reader.GetString(1), url);
            }
            catch (Exception exception) when (unreadable != null && exception is (InvalidDataException or JsonException))
            {
                unreadable.Add(new UnreadableWorkRow(url, exception.Message));
                continue;
            }
            Interlocked.Increment(ref _materializedRows);
            count++;
            yield return resource;
        }
        PerformanceDiagnostics.Record("work.sql", "resource-batch", value: count);
        if (unreadable is { Count: > 0 }) PerformanceDiagnostics.Record("work.sql", "resource-unreadable", value: unreadable.Count);
    }

    public IReadOnlyList<MediaWork> LoadMedia(string url, long generation) => RunRead(() =>
        EnumerateMedia(url, generation).ToList().AsReadOnly());

    // Do not short-circuit: a bad row anywhere in this generation must fail the
    // read, even if a preceding row already matched the startup repair predicate.
    internal bool ScanMedia(string url, long generation, Func<MediaWork, bool> matches) => RunRead(() =>
    {
        bool found = false;
        foreach (MediaWork media in EnumerateMedia(url, generation))
            if (!found) found = matches(media);
        return found;
    });

    private const string LoadMediaSql =
        "SELECT media_id,variant,target,payload FROM work_media WHERE resource_url=$url AND generation=$generation ORDER BY media_id,variant,target";
    private const string FindMediaByVariantSql =
        "SELECT target,payload FROM work_media WHERE resource_url=$url AND generation=$generation AND media_id=$id AND variant=$variant ORDER BY target";
    private const string FindMediaSql =
        "SELECT payload FROM work_media WHERE resource_url=$url AND generation=$generation AND media_id=$id AND variant=$variant AND target=$target";
    private const string WriteMediaSql =
        "INSERT INTO work_media(resource_url,generation,media_id,variant,target,payload) VALUES($url,$generation,$id,$variant,$target,$payload) ON CONFLICT(resource_url,generation,media_id,variant,target) DO UPDATE SET payload=excluded.payload";
    private const string FindResourceSql = "SELECT payload FROM work_resources WHERE url=$url";
    private const string WriteResourceSql =
        "INSERT INTO work_resources(url,payload) VALUES($url,$payload) ON CONFLICT(url) DO UPDATE SET payload=excluded.payload";

    private IEnumerable<MediaWork> EnumerateMedia(string url, long generation)
    {
        Interlocked.Increment(ref _mediaBatchReads);
        using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
        using ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared(LoadMediaSql, transaction: null, static command =>
        {
            command.Parameters.Add("$url", SqliteType.Text);
            command.Parameters.Add("$generation", SqliteType.Integer);
        });
        SqliteDataReader reader;
        try
        {
            SqliteCommand command = lease.Command;
            command.Parameters[0].Value = url;
            command.Parameters[1].Value = generation;
            reader = command.ExecuteReader();
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
        using (reader)
        {
            long count = 0;
            while (reader.Read())
            {
                MediaWorkKey key = new(url, generation, reader.GetString(0), reader.GetString(1), reader.GetString(2));
                MediaWork media = ReadShared<MediaWork>(reader.GetString(3), url, key);
                Interlocked.Increment(ref _materializedRows);
                count++;
                yield return media;
            }
            PerformanceDiagnostics.Record("work.sql", "media-batch", watch: url, epoch: generation, value: count);
        }
    }

    WorkResource? IConditionalWorkStateStore.FindResource(string url) => RunRead(() =>
    {
        using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
        return FindResource(db, transaction: null, url);
    });

    // Every check of a watch reads each of its media rows here. The single statement is its own read transaction
    // and the session reader keeps it compiled; the read no longer pays BEGIN, a compilation and ROLLBACK per row.
    MediaWork? IConditionalWorkStateStore.FindMedia(MediaWorkKey key) => RunRead(() =>
    {
        using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
        return FindMedia(db, transaction: null, key);
    });

    IReadOnlyList<MediaWork> IMediaVariantWorkStateStore.FindMediaByVariant(string url, long generation, string mediaId, string variant)
        => FindMediaByVariant(url, generation, mediaId, variant);

    internal IReadOnlyList<MediaWork> FindMediaByVariant(string url, long generation, string mediaId, string variant)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(mediaId);
        ArgumentNullException.ThrowIfNull(variant);
        return RunRead<IReadOnlyList<MediaWork>>(() =>
        {
            Interlocked.Increment(ref _mediaPointReads);
            Interlocked.Increment(ref _mediaVariantReads);
            using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
            using ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared(FindMediaByVariantSql, transaction: null, static command =>
            {
                command.Parameters.Add("$url", SqliteType.Text);
                command.Parameters.Add("$generation", SqliteType.Integer);
                command.Parameters.Add("$id", SqliteType.Text);
                command.Parameters.Add("$variant", SqliteType.Text);
            });
            try
            {
                SqliteCommand command = lease.Command;
                command.Parameters[0].Value = url;
                command.Parameters[1].Value = generation;
                command.Parameters[2].Value = mediaId;
                command.Parameters[3].Value = variant;
                using SqliteDataReader reader = command.ExecuteReader();
                List<MediaWork>? matches = null;
                long count = 0;
                while (reader.Read())
                {
                    MediaWorkKey key = new(url, generation, mediaId, variant, reader.GetString(0));
                    MediaWork media = ReadShared<MediaWork>(reader.GetString(1), url, key);
                    Interlocked.Increment(ref _materializedRows);
                    count++;
                    (matches ??= new List<MediaWork>()).Add(media);
                }
                PerformanceDiagnostics.Record("work.sql", "media-variant", watch: url, asset: mediaId, epoch: generation, value: count);
                if (matches == null) return Array.Empty<MediaWork>();
                return matches.AsReadOnly();
            }
            catch (SqliteException)
            {
                lease.Invalidate();
                throw;
            }
        });
    }

    bool IConditionalWorkStateStore.TryCommitMedia(MediaWork next, MediaWork? expected)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
        return TryCommitMediaAdmitted(next, expected, admission);
    }

    internal bool TryCommitMediaAdmitted(MediaWork next, MediaWork? expected, ProfileAdmissionToken admission) =>
        RunAdmitted(admission, () =>
        {
            WorkStateAccess access = WorkStateAccess.For(this);
            using IDisposable fence = access.Enter(next.ResourceUrl);
            bool result = TryCommitMediaCore(next, expected);
            if (result) access.MarkMediaDirty(MediaWorkKey.Of(next));
            return result;
        });

    // Internal continuation only: the caller must already hold an accepted
    // Startup/Ordinary use-pin. WorkStateAccess uses this after its outer
    // RunAdmitted has pinned the borrowed token; reacquiring the token here
    // would reject an already accepted operation after Dispose requests release.
    internal bool TryCommitMediaCore(MediaWork next, MediaWork? expected) => _lease.RunExclusive(() =>
    {
        ValidateMedia(next);
        using ProfileSqliteSession.SessionConnection db = Open();
        using SqliteTransaction transaction = db.BeginTransaction();
        WorkOwner? owner = FindOwner(db, transaction, next.ResourceUrl);
        if (owner == null || owner.Value.Generation != next.Generation || owner.Value.Intent == WorkIntent.Suppressed
            || !WorkStateComparison.Equal(FindMedia(db, transaction, MediaWorkKey.Of(next)), expected)) return false;
        WriteMedia(db, transaction, next);
        transaction.Commit();
        WorkStateAccess.For(this).NoteCommittedWrite();
        return true;
    });

    // One FULL-sync transaction for a watch's media retry batch under its URL fence.
    // Preserves exact per-row compare-and-swap against Expected and returns only the committed rows.
    internal List<MediaWork> TryCommitMediaBatchCore(string url, long generation,
        IReadOnlyList<(MediaWork Next, MediaWork Expected)> updates) => _lease.RunExclusive(() =>
    {
        List<MediaWork> committed = new(updates.Count);
        if (updates.Count == 0) return committed;
        foreach (var (next, expected) in updates)
        {
            if (next.ResourceUrl != url || next.Generation != generation || MediaWorkKey.Of(next) != MediaWorkKey.Of(expected))
                throw new ArgumentException("A conditional batch update cannot change its media key or owner.", nameof(updates));
            ValidateMedia(next);
        }
        using ProfileSqliteSession.SessionConnection db = Open();
        using SqliteTransaction transaction = db.BeginTransaction();
        WorkOwner? owner = FindOwner(db, transaction, url);
        if (owner == null || owner.Value.Generation != generation || owner.Value.Intent == WorkIntent.Suppressed)
            return committed;
        foreach (var (next, expected) in updates)
        {
            if (!WorkStateComparison.Equal(FindMedia(db, transaction, MediaWorkKey.Of(next)), expected)) continue;
            WriteMedia(db, transaction, next);
            committed.Add(next);
        }
        if (committed.Count > 0)
        {
            transaction.Commit();
            WorkStateAccess.For(this).NoteCommittedWrite();
        }
        return committed;
    });

    // One FULL-sync transaction per storage batch, including its local-original locator updates.
    // The caller holds its resource fence and supplies only rows from that generation.
    internal List<MediaWork> CommitLegacyTargets(List<(MediaWork Old, MediaWork Next)> changes, ProfileAdmissionToken admission)
    {
        MediaWork first = changes[0].Old;
        var committed = new List<MediaWork>();
        _lease.RunStoreWrite(admission, () =>
        {
            using var db = Open();
            using var transaction = db.BeginTransaction();
            WorkResourceSummary? owner = FindOwnerSummary(db, transaction, first.ResourceUrl);
            if (owner == null || owner.Value.Generation != first.Generation || owner.Value.Intent == WorkIntent.Suppressed) return false;
            using var update = db.CreateCommand();
            update.Transaction = transaction;
            // Keep unknown top-level journal fields while replacing nested receipt sub-objects wholesale
            // so omitted [JsonIgnore(WhenWritingNull)] fields cannot leak across RFC 7396 merge patches.
            update.CommandText = """
                UPDATE work_media
                SET payload=json_patch(json_remove(payload,'$.legacyTarget','$.verificationReceipt','$.resumeReceipt','$.localOriginal'), $patch)
                WHERE resource_url=$url AND generation=$generation AND media_id=$id AND variant=$variant AND target=$target
                """;
            update.Parameters.AddWithValue("$url", owner.Value.Url);
            update.Parameters.AddWithValue("$generation", owner.Value.Generation);
            var id = update.Parameters.Add("$id", SqliteType.Text);
            var variant = update.Parameters.Add("$variant", SqliteType.Text);
            var target = update.Parameters.Add("$target", SqliteType.Text);
            var patch = update.Parameters.Add("$patch", SqliteType.Text);
            update.Prepare();
            foreach (var (old, next) in changes)
            {
                if (old.ResourceUrl != owner.Value.Url || old.Generation != owner.Value.Generation || MediaWorkKey.Of(old) != MediaWorkKey.Of(next))
                    throw new InvalidOperationException("Storage confirmation changed its work identity.");
                if (!WorkStateComparison.Equal(FindMedia(db, transaction, MediaWorkKey.Of(old)), old)) continue;
                id.Value = old.MediaIdentifier;
                variant.Value = old.Variant;
                target.Value = old.DestinationPath;
                patch.Value = JsonSerializer.Serialize(new { next.Status, next.TargetVolume, next.LegacyTarget, next.CommittedAssetId, next.DueAt,
                    next.ManualAttempt, next.Attempts, next.ConsecutiveNotFound, next.HttpStatus, next.Failure, next.FailureReason,
                    next.ResumeReceipt, next.VerificationReceipt, next.LocalOriginal }, Json);
                update.ExecuteNonQuery();
                WriteLocalOriginalLocator(db, transaction, next);
                committed.Add(next);
            }
            if (committed.Count > 0)
            {
                transaction.Commit();
                WorkStateAccess.For(this).NoteCommittedWrite();
            }
            return committed.Count > 0;
        });
        foreach (var row in committed) WorkStateAccess.For(this).MarkMediaDirty(MediaWorkKey.Of(row));
        return committed;
    }

    public WorkResource CommitIntent(WorkResource resource)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
        return CommitIntentAdmitted(resource, admission);
    }

    internal WorkResource CommitIntentAdmitted(WorkResource resource, ProfileAdmissionToken admission) =>
        RunAdmitted(admission, () =>
        {
            using IDisposable fence = WorkStateAccess.For(this).Enter(resource.Url);
            WorkResource result = CommitIntentCore(resource);
            WorkStateAccess.For(this).MarkDirty(resource.Url);
            return result;
        });
    WorkResource IConditionalWorkStateStore.CommitIntentUnderFence(WorkResource resource)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
        return CommitIntentUnderFence(resource, admission);
    }
    internal WorkResource CommitIntentUnderFence(WorkResource resource, ProfileAdmissionToken admission) =>
        _lease.RunStoreWrite(admission, () => CommitIntentCore(resource));

    public WorkResource? CommitState(WorkResource resource)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
        return CommitStateAdmitted(resource, admission);
    }

    internal WorkResource? CommitStateAdmitted(WorkResource resource, ProfileAdmissionToken admission) =>
        RunAdmitted(admission, () =>
        {
            using IDisposable fence = WorkStateAccess.For(this).Enter(resource.Url);
            WorkResource? result = CommitStateCore(resource);
            if (result != null) WorkStateAccess.For(this).MarkDirty(resource.Url);
            return result;
        });
    WorkResource? IConditionalWorkStateStore.CommitStateUnderFence(WorkResource resource)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
        return CommitStateUnderFence(resource, admission);
    }
    internal WorkResource? CommitStateUnderFence(WorkResource resource, ProfileAdmissionToken admission) =>
        _lease.RunStoreWrite(admission, () => CommitStateCore(resource));

    public WorkResource? CommitEnd(string url, long generation, ThreadSourceStateValue source,
        DateTimeOffset observedAt, string? finalSnapshotJson = null)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
        return CommitEndAdmitted(url, generation, source, observedAt, finalSnapshotJson, admission);
    }

    internal WorkResource? CommitEndAdmitted(string url, long generation, ThreadSourceStateValue source,
        DateTimeOffset observedAt, string? finalSnapshotJson, ProfileAdmissionToken admission) =>
        RunAdmitted(admission, () =>
        {
            using IDisposable fence = WorkStateAccess.For(this).Enter(url);
            WorkResource? result = CommitEndCore(url, generation, source, observedAt, finalSnapshotJson);
            if (result != null) WorkStateAccess.For(this).MarkDirty(url);
            return result;
        });

    WorkResource? IConditionalWorkStateStore.CommitEndUnderFence(string url, long generation,
        ThreadSourceStateValue source, DateTimeOffset observedAt, string? finalSnapshotJson)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
        return CommitEndUnderFence(url, generation, source, observedAt, finalSnapshotJson, admission);
    }
    internal WorkResource? CommitEndUnderFence(string url, long generation, ThreadSourceStateValue source,
        DateTimeOffset observedAt, string? finalSnapshotJson, ProfileAdmissionToken admission) =>
        _lease.RunStoreWrite(admission, () => CommitEndCore(url, generation, source, observedAt, finalSnapshotJson));

    public bool CommitMedia(MediaWork media)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
        return CommitMediaAdmitted(media, admission);
    }

    internal bool CommitMediaAdmitted(MediaWork media, ProfileAdmissionToken admission) =>
        RunAdmitted(admission, () =>
        {
            using IDisposable fence = WorkStateAccess.For(this).Enter(media.ResourceUrl);
            bool result = CommitMediaCore(media);
            if (result) WorkStateAccess.For(this).MarkMediaDirty(MediaWorkKey.Of(media));
            return result;
        });

    // Internal continuation only; caller must already hold an accepted
    // Startup/Ordinary use-pin and the resource fence.
    internal WorkResource CommitIntentCore(WorkResource resource) => _lease.RunExclusive(() =>
    {
        Validate(resource);
        using ProfileSqliteSession.SessionConnection db = Open();
        using SqliteTransaction transaction = db.BeginTransaction();
        WorkResource? previous = FindResource(db, transaction, resource.Url);
        if (previous != null && resource.Generation <= previous.Generation)
            throw new InvalidOperationException("Watch generation must advance when intent changes.");
        WriteResource(db, transaction, resource);
        transaction.Commit();
        WorkStateAccess.For(this).NoteCommittedWrite();
        return resource;
    });

    // Internal continuation only: caller must already hold a Startup/Ordinary use-pin
    // and the resource fence. WorkStateAccess keeps that pin across its point read
    // and this transaction; reacquiring the borrowed token here would reject an
    // already accepted operation when Dispose requests release during the read.
    internal WorkResource? CommitEndCore(string url, long generation, ThreadSourceStateValue source, DateTimeOffset observedAt, string? finalSnapshotJson = null)
        => _lease.RunExclusive(() =>
    {
        if (!Enum.IsDefined(source) || source == ThreadSourceStateValue.Active) throw new ArgumentOutOfRangeException(nameof(source));
        using ProfileSqliteSession.SessionConnection db = Open();
        using SqliteTransaction transaction = db.BeginTransaction();
        WorkResource? previous = FindResource(db, transaction, url);
        if (previous == null || previous.Generation != generation || previous.Intent != WorkIntent.Watching) return null;
        WorkResource next = previous with
        {
            Source = source,
            EndObservedAt = previous.EndObservedAt ?? observedAt,
            CapturePending = previous.Source == ThreadSourceStateValue.Active || previous.CapturePending,
            FinalSnapshotJson = finalSnapshotJson ?? previous.FinalSnapshotJson
        };
        WriteResource(db, transaction, next);
        transaction.Commit();
        WorkStateAccess.For(this).NoteCommittedWrite();
        return next;
    });

    // Internal continuation only; caller must already hold an accepted
    // Startup/Ordinary use-pin and the resource fence.
    internal WorkResource? CommitStateCore(WorkResource resource, WorkResource? expected = null,
        (long Connection, long Version)? projectionVersion = null) => _lease.RunExclusive(() =>
    {
        Validate(resource);
        using ProfileSqliteSession.SessionConnection db = Open();
        using SqliteTransaction transaction = db.BeginTransaction();
        WorkResource? previous = FindResource(db, transaction, resource.Url);
        if (projectionVersion is { } version && GetProjectionVersion(db, transaction) != version) return null;
        if (previous == null || previous.Generation != resource.Generation || expected != null && previous.RuntimeCopy() != expected.RuntimeCopy()) return null;
        if (previous.Intent == WorkIntent.Suppressed && resource.Intent != WorkIntent.Suppressed) return null;
        if (previous.EndObservedAt != null && resource.EndObservedAt != previous.EndObservedAt)
            throw new InvalidOperationException("The first observed source end is immutable within a generation.");
        // Runtime copies omit the final snapshot text once it is no longer needed. A state write must keep the
        // durable text instead of erasing it with such a copy; the caller still receives its runtime form.
        WorkResource stored = resource.FinalSnapshotJson == null && previous.FinalSnapshotJson != null
            ? resource with { FinalSnapshotJson = previous.FinalSnapshotJson } : resource;
        WriteResource(db, transaction, stored);
        transaction.Commit();
        WorkStateAccess.For(this).NoteCommittedWrite();
        return resource;
    });

    private bool CommitMediaCore(MediaWork media) => _lease.RunExclusive(() =>
    {
        ValidateMedia(media);
        using ProfileSqliteSession.SessionConnection db = Open();
        using SqliteTransaction transaction = db.BeginTransaction();
        WorkOwner? owner = FindOwner(db, transaction, media.ResourceUrl);
        if (owner == null || owner.Value.Generation != media.Generation || owner.Value.Intent == WorkIntent.Suppressed) return false;
        WriteMedia(db, transaction, media);
        transaction.Commit();
        WorkStateAccess.For(this).NoteCommittedWrite();
        return true;
    });

    private MediaWork? FindMedia(ProfileSqliteSession.SessionConnection db, SqliteTransaction? transaction, MediaWorkKey key)
    {
        Interlocked.Increment(ref _mediaPointReads);
        object? payload;
        using (ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared(FindMediaSql, transaction, static command =>
        {
            command.Parameters.Add("$url", SqliteType.Text);
            command.Parameters.Add("$generation", SqliteType.Integer);
            command.Parameters.Add("$id", SqliteType.Text);
            command.Parameters.Add("$variant", SqliteType.Text);
            command.Parameters.Add("$target", SqliteType.Text);
        }))
        {
            try
            {
                SqliteCommand command = lease.Command;
                command.Parameters[0].Value = key.Url;
                command.Parameters[1].Value = key.Generation;
                command.Parameters[2].Value = key.MediaId;
                command.Parameters[3].Value = key.Variant;
                command.Parameters[4].Value = key.Target;
                payload = command.ExecuteScalar();
            }
            catch (SqliteException)
            {
                lease.Invalidate();
                throw;
            }
        }
        if (payload == null) return null;
        Interlocked.Increment(ref _materializedRows);
        return ReadShared<MediaWork>((string)payload, key.Url, key);
    }

    private static void WriteMedia(ProfileSqliteSession.SessionConnection db, SqliteTransaction transaction, MediaWork media)
    {
        using (ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared(WriteMediaSql, transaction, static command =>
        {
            command.Parameters.Add("$url", SqliteType.Text);
            command.Parameters.Add("$generation", SqliteType.Integer);
            command.Parameters.Add("$id", SqliteType.Text);
            command.Parameters.Add("$variant", SqliteType.Text);
            command.Parameters.Add("$target", SqliteType.Text);
            command.Parameters.Add("$payload", SqliteType.Text);
        }))
        {
            try
            {
                SqliteCommand command = lease.Command;
                command.Parameters[0].Value = media.ResourceUrl;
                command.Parameters[1].Value = media.Generation;
                command.Parameters[2].Value = media.MediaIdentifier;
                command.Parameters[3].Value = media.Variant;
                command.Parameters[4].Value = media.DestinationPath;
                command.Parameters[5].Value = JsonSerializer.Serialize(media, Json);
                command.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                lease.Invalidate();
                throw;
            }
        }
        WriteLocalOriginalLocator(db, transaction, media);
    }

    // Retention (user decision 11.11.2026): only media rows of a generation lower than their resource's
    // current generation are removed. Every LoadMedia/FindMedia names the owner's current generation
    // (restore, work cache, queue binding, retries and archive cleanup). The local archive
    // file check can use the completed receipts passively until this explicit prune.
    // The owner's generation is read exactly as restore reads it;
    // resource rows always stay (they fix the generation number), and media of a missing or unreadable
    // resource row is of unknown state and stays. Media payloads are not parsed: a corrupt media row is
    // kept or removed by its key columns like any other. A verified copy is written before the first
    // DELETE; without it nothing is deleted. One backup is kept next to the journal: a later effective
    // run replaces it only after its own copy is complete and verified. No schema change, no new index:
    // the primary key prefix (resource_url,generation) serves both statements.
    internal const string PruneBackupFileName = "work-state.before-prune.sqlite";

    // Instance-scoped deterministic test observer, unset in production: invoked inside the open
    // deletion transaction after each owner's DELETE, with the number of owners processed so far.
    internal Action<int>? PruneDeleteObserver { get; set; }
    internal Func<SafeFileHandle, SafeFileHandle>? PruneBackupSyncHandleForTests { get; set; }

    // The startup snapshot supplies only validated keys and generation fences. The write
    // transaction revalidates the owners that actually have something to prune.
    internal WorkJournalPrune PruneSupersededMedia(ProfileAdmissionToken? admission,
        IReadOnlyList<(string Url, long Generation)>? generations = null)
    {
        if (admission != null) return _lease.RunStoreWrite(admission, Prune);
        using ProfileAdmissionToken local = _lease.Admission.EnterStoreWriter();
        return _lease.RunStoreWrite(local, Prune);

        WorkJournalPrune Prune() => PruneSupersededMediaCore(generations);
    }

    private WorkJournalPrune PruneSupersededMediaCore(IReadOnlyList<(string Url, long Generation)>? generations)
    {
        string backup = Path.Combine(_lease.ProfileDirectory, PruneBackupFileName);
        string partial = backup + ".tmp";
        try
        {
            // Fast read-only precheck: avoid opening a transient write transaction or copying/deserializing
            // FinalSnapshotJson blobs on the common startup path where no superseded work_media rows exist.
            if (generations is { Count: 0 } || generations is null && !HasSupersededMedia())
            {
                PerformanceDiagnostics.Record("work.sql", "media-prune", value: 0);
                return new WorkJournalPrune(0, null);
            }
            generations ??= LoadReadableResources().Resources.Where(resource => resource.Generation > 1)
                .Select(resource => (resource.Url, resource.Generation)).ToArray();
            using SqliteConnection db = OpenTransient(SqliteOpenMode.ReadWriteCreate);
            // IMMEDIATE: the reserved lock admits readers (the copy below) but no other writer,
            // so the copy and the deletion see the same rows. Disposal without commit rolls back.
            using SqliteTransaction transaction = db.BeginTransaction();
            List<(string Url, long Generation, bool IsThread)> owners = new();
            long superseded = 0;
            using (SqliteCommand count = db.CreateCommand())
            {
                count.Transaction = transaction;
                count.CommandText = "SELECT COUNT(*) FROM work_media WHERE resource_url=$url AND generation<$generation";
                SqliteParameter url = count.Parameters.Add("$url", SqliteType.Text), generation = count.Parameters.Add("$generation", SqliteType.Integer);
                foreach (var candidate in generations)
                {
                    url.Value = candidate.Url; generation.Value = candidate.Generation;
                    long rows = (long)count.ExecuteScalar()!;
                    if (rows == 0) continue;
                    try
                    {
                        using SqliteCommand read = db.CreateCommand();
                        read.Transaction = transaction;
                        read.CommandText = FindResourceSql;
                        read.Parameters.AddWithValue("$url", candidate.Url);
                        WorkResource? owner = read.ExecuteScalar() is string payload
                            ? ReadShared<WorkResource>(payload, candidate.Url) : null;
                        if (owner?.Generation != candidate.Generation) continue;
                        owners.Add((owner.Url, owner.Generation, owner.IsThread));
                        superseded += rows;
                    }
                    catch (Exception exception) when (exception is InvalidDataException or JsonException) { }
                }
            }
            if (superseded == 0)
            {
                PerformanceDiagnostics.Record("work.sql", "media-prune", value: 0);
                return new WorkJournalPrune(0, null);
            }
            (long Media, long Resources) expected = CountRows(db, transaction);
            try
            {
                File.Delete(partial);
                using (SqliteConnection source = OpenTransient(SqliteOpenMode.ReadOnly))
                using (var reads = new SqlitePagerReads(source, MediaReadLane.JournalPagerEstimate, includeOpenReads: true))
                using (SqliteCommand copy = source.CreateCommand())
                {
                    copy.CommandText = "VACUUM INTO $path";
                    copy.Parameters.AddWithValue("$path", partial);
                    copy.ExecuteNonQuery();
                }
                // VACUUM INTO does not sync its output; the copy must be durable before rows go.
                using (FileStream written = new(partial, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) written.Flush(flushToDisk: true);
                // Only a copy that opens, passes the quick check and holds every row may stand in for them.
                using (SqliteConnection copied = new(new SqliteConnectionStringBuilder
                    { DataSource = partial, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
                {
                    copied.Open();
                    using SqlitePagerReads reads = new(copied, MediaReadLane.JournalPagerEstimate, includeOpenReads: true);
                    using SqliteCommand check = copied.CreateCommand();
                    check.CommandText = "PRAGMA quick_check";
                    if (check.ExecuteScalar() as string != "ok" || CountRows(copied, null) != expected)
                        throw new InvalidDataException("The written copy does not match the work journal.");
                }
                using var directory = OperatingSystem.IsWindows() ? null : ProfileDirectoryIdentity.OpenDirectory(_lease.ProfileDirectory);
                if (directory != null) _lease.EnsureDirectoryIdentity(directory);
                File.Move(partial, backup, overwrite: true);
                if (directory != null)
                {
                    // Flushing the SQLite file does not make the rename durable. In WAL mode the
                    // following DELETE commit need not sync the directory with the backup entry.
                    ProfileDirectoryIdentity.FlushPosixDirectory(directory, PruneBackupSyncHandleForTests);
                    _lease.EnsureDirectoryIdentity(directory);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
            {
                try { File.Delete(partial); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
                PerformanceDiagnostics.Record("work.sql", "media-prune-backup-failed", value: superseded);
                return new WorkJournalPrune(0, $"The work journal backup '{backup}' could not be written ({exception.Message}); " +
                    $"{superseded} superseded media rows were kept.");
            }
            long removed = 0;
            using (SqliteCommand delete = db.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM work_media WHERE resource_url=$url AND generation<$generation";
                SqliteParameter url = delete.Parameters.Add("$url", SqliteType.Text), generation = delete.Parameters.Add("$generation", SqliteType.Integer);
                int processed = 0;
                foreach (var owner in owners)
                {
                    if (owner.IsThread) RememberArchiveMediaStorage(db, transaction, owner.Url, owner.Generation);
                    url.Value = owner.Url; generation.Value = owner.Generation;
                    removed += delete.ExecuteNonQuery();
                    PruneDeleteObserver?.Invoke(++processed);
                }
            }
            // Unreachable under the reserved lock; if it ever differs, roll back rather than guess.
            if (removed != superseded)
                return new WorkJournalPrune(0, "Superseded work journal media changed during pruning; every row was kept.");
            transaction.Commit();
            WorkStateAccess.For(this).NoteCommittedWrite();
            PerformanceDiagnostics.Record("work.sql", "media-prune", value: removed);
            return new WorkJournalPrune(removed, null);
        }
        catch (Exception exception) when (exception is SqliteException or InvalidDataException or JsonException)
        {
            // The transaction rolled back: every row is still in place.
            PerformanceDiagnostics.Record("work.sql", "media-prune-failed", value: 0);
            return new WorkJournalPrune(0, $"Superseded work journal media could not be removed ({exception.Message}); every row was kept.");
        }
    }

    private bool HasSupersededMedia()
    {
        using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
        using SqliteTransaction transaction = db.BeginTransaction(deferred: true);
        List<(string Url, long MinGeneration)> candidates = new();
        using (SqliteCommand command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT resource_url, MIN(generation) FROM work_media GROUP BY resource_url";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read()) candidates.Add((reader.GetString(0), reader.GetInt64(1)));
        }
        if (candidates.Count == 0) return false;
        foreach (var (url, minGeneration) in candidates)
        {
            try
            {
                if (FindOwnerSummary(db, transaction, url) is { } owner && minGeneration < owner.Generation)
                    return true;
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException)
            {
                // An unreadable resource row keeps its media untouched, matching the full prune pass.
            }
        }
        return false;
    }

    private static (long Media, long Resources) CountRows(SqliteConnection db, SqliteTransaction? transaction)
    {
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT (SELECT COUNT(*) FROM work_media),(SELECT COUNT(*) FROM work_resources)";
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    internal void SwitchCompletedStoragePaths(ProfileAdmissionToken admission, IReadOnlySet<string> urls,
        string source, string destination, IReadOnlySet<string> names, string? newVolume = null,
        IReadOnlyDictionary<string, RelocatedWorkOriginal>? copiedOriginals = null)
    {
        if (urls.Count == 0) return;
        _lease.RunStoreWrite(admission, () =>
        {
            foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" })
                ProfileSnapshot.CheckProfileEntry(_databasePath + suffix);
            // Rare and closure-bound: its own short-lived connection keeps the functions off the session writer.
            using SqliteConnection db = OpenTransient(SqliteOpenMode.ReadWrite);
            db.CreateFunction("relocated_work_path", (string? path) =>
            {
                if (path == null || !Path.IsPathFullyQualified(path)) return path;
                string full = Path.GetFullPath(path);
                string name = Path.GetFileName(full);
                return StorageRelocationPaths.Equal(Path.GetDirectoryName(full), source) && names.Contains(name)
                    ? Path.Combine(destination, name) : path;
            });
            var originalsByName = copiedOriginals?.Values.ToLookup(copy => copy.Asset.RequestedFileName, StringComparer.Ordinal);
            db.CreateFunction("relocated_work_original", (string target, string payload) =>
            {
                if (newVolume == null || copiedOriginals is not { Count: > 0 }) return false;
                try
                {
                    MediaWork item = Read<MediaWork>(payload);
                    if (item.DestinationPath != target) return false;
                    string name = Path.GetFileName(target);
                    return item.CommittedAssetId is { } id
                        ? copiedOriginals.TryGetValue(id, out var copied) && Matches(copied)
                        : item.LegacyTarget?.Sha256 is { } sha && originalsByName![name]
                            .Count(copy => Matches(copy) && string.Equals(copy.Asset.Sha256, sha, StringComparison.OrdinalIgnoreCase)) == 1;

                    bool Matches(RelocatedWorkOriginal copy) =>
                        copy.Asset.RequestedFileName == name
                        && copy.Asset.Variant == item.Variant && copy.Asset.MediaIdentifier == item.MediaIdentifier
                        && (item.AttachmentReferences.Count == 0 ? copy.Bindings.Count == 0
                            : item.AttachmentReferences.Any(copy.Bindings.Contains));
                }
                catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException)
                { return false; }
            });
            using SqliteTransaction transaction = db.BeginTransaction();
            using SqliteCommand command = db.CreateCommand();
            command.Transaction = transaction;
            // A same-volume move only proves location, not that the copy matches a recorded legacy digest.
            command.CommandText = """
                UPDATE work_media
                SET target=relocated_work_path(target),
                    payload=json_patch(json_set(
                        CASE WHEN target IS relocated_work_path(target) THEN payload
                            WHEN json_extract(payload,'$.legacyTarget.sha256') IS NULL
                                THEN json_remove(payload,'$.localOriginal','$.verificationReceipt','$.legacyTarget')
                            ELSE json_remove(payload,'$.localOriginal','$.verificationReceipt',
                                '$.legacyTarget.file','$.legacyTarget.checkedAt','$.legacyTarget.mismatch') END,
                        '$.destinationPath',relocated_work_path(target),
                        '$.legacyPath',relocated_work_path(json_extract(payload,'$.legacyPath'))),
                        CASE WHEN target IS relocated_work_path(target) THEN '{}'
                            WHEN relocated_work_original(target,payload) THEN json_object('targetVolume',$volume)
                            WHEN json_extract(payload,'$.committedAssetId') IS NULL
                                AND json_type(payload,'$.legacyTarget')='object'
                                AND (json_extract(payload,'$.legacyTarget.sha256') IS NOT NULL
                                    OR json_extract(payload,'$.targetVolume') IS NOT $volume)
                                THEN '{"targetVolume":null}'
                            ELSE '{}' END)
                WHERE resource_url=$url AND json_extract(payload,'$.status')=$succeeded
                    AND (target IS NOT relocated_work_path(target)
                    OR json_extract(payload,'$.legacyPath') IS NOT relocated_work_path(json_extract(payload,'$.legacyPath')));
                """;
            command.Parameters.AddWithValue("$succeeded", (int)MediaWorkStatus.Succeeded);
            command.Parameters.AddWithValue("$volume", (object?)newVolume ?? DBNull.Value);
            SqliteParameter urlParameter = command.Parameters.Add("$url", SqliteType.Text);
            foreach (string url in urls)
            {
                urlParameter.Value = url;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
            WorkStateAccess.For(this).NoteCommittedWrite();
            foreach (string url in urls) WorkStateAccess.For(this).MarkDirty(url);
            return true;
        });
    }

    // Every store of this lease shares one session on the journal: a reused read-only connection and a reused writer
    // with FULL sync and WAL where supported (P53-PERF-3). The lease closes it before releasing the profile and when
    // the admission shuts down.
    private ProfileSqliteSession? _session;
    private ProfileSqliteSession Session => _session ??= _lease.GetDatabaseSession(_databasePath);

    /// <summary>The journal's connection session (diagnostics and tests).</summary>
    internal ProfileSqliteSession DatabaseSession => Session;

    // Scrub profile-local resume evidence only in the staged restore copy.
    internal static void PrepareProfileCopy(string profile)
    {
        StripResumeReceipts(Path.Combine(profile, "work-state.sqlite"));
        StripResumeReceipts(Path.Combine(profile, PruneBackupFileName));
    }

    private static void StripResumeReceipts(string path)
    {
        if (!IsSqliteFile(path)) return;
        bool hasReceipts;
        try
        {
            using SqliteConnection probe = OpenStandalone(path, SqliteOpenMode.ReadOnly);
            if (!HasWorkMediaTable(probe)) return;
            using SqliteCommand check = probe.CreateCommand();
            check.CommandText = "SELECT 1 FROM work_media WHERE instr(lower(payload), 'resumereceipt') > 0 LIMIT 1";
            hasReceipts = check.ExecuteScalar() != null;
        }
        catch (SqliteException) { return; }
        if (!hasReceipts) return;

        using SqliteConnection db = OpenStandalone(path, SqliteOpenMode.ReadWrite);
        using SqliteTransaction transaction = db.BeginTransaction();
        List<(long RowId, string Payload)> updates = new();
        using (SqliteCommand select = db.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT rowid, payload FROM work_media WHERE instr(lower(payload), 'resumereceipt') > 0";
            using SqliteDataReader rows = select.ExecuteReader();
            while (rows.Read())
            {
                long rowId = rows.GetInt64(0);
                string raw = rows.GetString(1);
                try
                {
                    if (JsonNode.Parse(raw) is not JsonObject payload) continue;
                    string[] keys = payload.Select(pair => pair.Key)
                        .Where(key => key.Equals("resumeReceipt", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (keys.Length == 0) continue;
                    foreach (string key in keys) payload.Remove(key);
                    updates.Add((rowId, payload.ToJsonString()));
                }
                catch (JsonException) { /* Keep unreadable rows intact for owner recovery. */ }
            }
        }
        if (updates.Count != 0)
        {
            using SqliteCommand update = db.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE work_media SET payload=$payload WHERE rowid=$id";
            SqliteParameter payloadParam = update.Parameters.Add("$payload", SqliteType.Text);
            SqliteParameter idParam = update.Parameters.Add("$id", SqliteType.Integer);
            foreach (var (rowId, payload) in updates)
            {
                payloadParam.Value = payload;
                idParam.Value = rowId;
                update.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    private static bool IsSqliteFile(string path)
    {
        try
        {
            ProfileSnapshot.CheckProfileEntry(path);
            using FileStream stream = RegularProfileFile.OpenSqliteRead(path);
            Span<byte> header = stackalloc byte[16];
            return RegularProfileFile.HasSingleLink(stream.SafeFileHandle)
                && stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                && header.StartsWith("SQLite format 3\0"u8);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException
            or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    private static SqliteConnection OpenStandalone(string path, SqliteOpenMode mode)
    {
        SqliteConnection? db = null;
        try
        {
            db = new(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = mode, Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 5
            }.ToString());
            db.Open();
            using SqliteCommand options = db.CreateCommand();
            options.CommandText = mode == SqliteOpenMode.ReadOnly
                ? "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;"
                : "PRAGMA trusted_schema=OFF; PRAGMA synchronous=FULL;";
            options.ExecuteNonQuery();
            ProfileSqliteTuning.ApplyConnectionPragmas(db, ProfileSqliteDatabaseKind.WorkState,
                ProfileSqliteConnectionRole.TransientMaintenance, ProfileStorageKind.Unknown, tuning: null);
            SqliteConnection opened = db;
            db = null;
            return opened;
        }
        finally { db?.Dispose(); }
    }

    private static bool HasWorkMediaTable(SqliteConnection db)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='work_media'";
        return command.ExecuteScalar() != null;
    }

    internal (long Connection, long Version) ReadProjectionVersion() => RunRead(() =>
    {
        using ProfileSqliteSession.SessionConnection db = Session.ObserveExternalChanges();
        return GetProjectionVersion(db);
    });

    internal (long Connection, long Version, long CommittedWrites) ReadJournalVersion() => RunRead(() =>
    {
        WorkStateAccess access = WorkStateAccess.For(this);
        long before = access.CommittedWrites;
        using ProfileSqliteSession.SessionConnection db = Session.ObserveExternalChanges();
        (long connection, long version) = GetProjectionVersion(db);
        long after = access.CommittedWrites;
        return (connection, version, before == after ? before : after);
    });

    private static (long Connection, long Version) GetProjectionVersion(ProfileSqliteSession.SessionConnection db,
        SqliteTransaction? transaction = null)
    {
        using ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared("PRAGMA data_version", transaction);
        try
        {
            return (db.Generation, (long)lease.Command.ExecuteScalar()!);
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
    }

    private ProfileSqliteSession.SessionConnection OpenReadOnly() => Session.Read();

    // Only admitted runtime cores use the writer.
    private ProfileSqliteSession.SessionConnection Open() => Session.Write();

    private SqliteConnection OpenTransient(SqliteOpenMode mode)
    {
        // Initialization and rare maintenance own short-lived native connections. Pooling would retain database
        // handles beyond the profile lease and prevent moving/deleting a closed profile on Windows.
        SqliteConnection db = mode == SqliteOpenMode.ReadOnly ? OpenConnection()
            : ProfileSqliteJournalPolicy.OpenTransientWriter(OpenConnection, _lease.StorageKind(),
                ValidateInheritedWalSchema, _lease.SqliteTuning);
        try
        {
            ProfileSqliteTuning.ApplyConnectionPragmas(db, ProfileSqliteDatabaseKind.WorkState,
                ProfileSqliteConnectionRole.TransientMaintenance, _lease.StorageKind(), _lease.SqliteTuning);
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }

        SqliteConnection OpenConnection()
        {
            SqliteConnection connection = new(new SqliteConnectionStringBuilder
            { DataSource = _databasePath, Mode = mode, Cache = SqliteCacheMode.Private, Pooling = false }.ToString());
            try
            {
                connection.Open();
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }
    }

    private static void ValidateInheritedWalSchema(SqliteConnection db)
    {
        using SqliteTransaction transaction = db.BeginTransaction(deferred: true);
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        if ((long)command.ExecuteScalar()! is < 0 or > SchemaVersion)
            throw new InvalidDataException("The work journal schema is unsupported.");
        // Version zero is a valid legacy journal but is also SQLite's default. Require the two core
        // tables and their stable columns before changing journal mode. Older journals lack variant.
        command.CommandText = "SELECT url,payload FROM work_resources LIMIT 0; " +
            "SELECT resource_url,generation,media_id,target,payload FROM work_media LIMIT 0;";
        using (SqliteDataReader rows = command.ExecuteReader()) { while (rows.NextResult()) { } }
        transaction.Commit();
    }

    // PRAGMA user_version marks the journal layout. 0 is every journal written before the marker;
    // its layout is still detected by columns below. A newer marker fails before any change, so
    // this build never rewrites a layout it does not know. Builds before the marker ignore it.
    private const long SchemaVersion = 1;

    private static void Initialize(SqliteConnection db)
    {
        ProfileSqliteTuning.ApplyNewDatabasePageSizeIfEmpty(db, ProfileSqliteDatabaseKind.WorkState);
        using SqliteTransaction transaction = db.BeginTransaction();
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        long version = (long)command.ExecuteScalar()!;
        if (version > SchemaVersion)
            throw new InvalidDataException($"The work journal uses schema version {version}; this version supports up to {SchemaVersion}.");
        command.CommandText = "CREATE TABLE IF NOT EXISTS work_resources(url TEXT PRIMARY KEY,payload TEXT NOT NULL); " +
            "CREATE TABLE IF NOT EXISTS work_media(resource_url TEXT NOT NULL,generation INTEGER NOT NULL,media_id TEXT NOT NULL," +
            "variant TEXT NOT NULL DEFAULT 'original',target TEXT NOT NULL,payload TEXT NOT NULL,PRIMARY KEY(resource_url,generation,media_id,variant,target));"
            + BooruWatcherVisitTables + ArchiveDeletionStorageSchema;
        command.ExecuteNonQuery();
        command.CommandText = "PRAGMA table_info(work_media)";
        bool hasVariant = false;
        using (SqliteDataReader columns = command.ExecuteReader())
            while (columns.Read()) hasVariant |= string.Equals(columns.GetString(1), "variant", StringComparison.Ordinal);
        if (!hasVariant)
        {
            // SQLite cannot extend a primary key in place. Migrate the table in the same
            // atomic transaction; legacy payloads deserialize with Variant=original.
            command.CommandText = "ALTER TABLE work_media RENAME TO work_media_legacy; " +
                "CREATE TABLE work_media(resource_url TEXT NOT NULL,generation INTEGER NOT NULL,media_id TEXT NOT NULL," +
                "variant TEXT NOT NULL DEFAULT 'original',target TEXT NOT NULL,payload TEXT NOT NULL,PRIMARY KEY(resource_url,generation,media_id,variant,target)); " +
                "INSERT INTO work_media(resource_url,generation,media_id,variant,target,payload) " +
                "SELECT resource_url,generation,media_id,'original',target,payload FROM work_media_legacy; " +
                "DROP TABLE work_media_legacy;";
            command.ExecuteNonQuery();
        }
        if (version < SchemaVersion)
        {
            // Stamped in the same transaction as any layout migration above.
            command.CommandText = "PRAGMA user_version=" + SchemaVersion;
            command.ExecuteNonQuery();
        }
        command.CommandText = LocalOriginalSchema;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private WorkResource? FindResource(ProfileSqliteSession.SessionConnection db, SqliteTransaction? transaction, string url)
    {
        Interlocked.Increment(ref _resourcePointReads);
        object? payload;
        using (ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared(FindResourceSql, transaction,
            static command => command.Parameters.Add("$url", SqliteType.Text)))
        {
            try
            {
                lease.Command.Parameters[0].Value = url;
                payload = lease.Command.ExecuteScalar();
            }
            catch (SqliteException)
            {
                lease.Invalidate();
                throw;
            }
        }
        if (payload == null) return null;
        Interlocked.Increment(ref _materializedRows);
        return ReadShared<WorkResource>((string)payload, url);
    }

    // One native JSON read of exactly the values Validate(WorkResource), owner checks and the work cache read.
    // FinalSnapshotJson is type-checked in place without copying or parsing hundreds of KiB per media job.
    private const string OwnerFactsSql = "SELECT CASE WHEN json_valid(payload) " +
        "AND (json_type(payload,'$.finalSnapshotJson') IS NULL OR json_type(payload,'$.finalSnapshotJson') IN ('null','text')) " +
        "THEN json_extract(payload," +
        "'$.url','$.generation','$.intent','$.source','$.outputRoot','$.isThread','$.endObservedAt','$.capturePending','$.archiveOnce') END " +
        "FROM work_resources WHERE url=$url";

    /// <summary>
    /// Generation and intent of a watch row for an owner check. The row of a finished thread also holds its final
    /// snapshot (hundreds of KiB of JSON text). The full point read copied and parsed that text once per medium of
    /// the thread, on every admission round and every media commit. Here SQLite reads the checked values in place.
    /// A missing, damaged or unexpected row takes the strict full read and is reported exactly as before.
    /// </summary>
    internal WorkOwner? FindOwner(string url) => FindOwnerSummary(url)?.Owner;

    internal WorkResourceSummary? FindOwnerSummary(string url) => RunRead<WorkResourceSummary?>(() =>
    {
        using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
        return FindOwnerSummary(db, transaction: null, url);
    });

    private WorkOwner? FindOwner(ProfileSqliteSession.SessionConnection db, SqliteTransaction? transaction, string url)
        => FindOwnerSummary(db, transaction, url)?.Owner;

    private WorkResourceSummary? FindOwnerSummary(ProfileSqliteSession.SessionConnection db, SqliteTransaction? transaction, string url)
    {
        string? facts;
        using (ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared(OwnerFactsSql, transaction,
            static command => command.Parameters.Add("$url", SqliteType.Text)))
        {
            try
            {
                lease.Command.Parameters[0].Value = url;
                facts = lease.Command.ExecuteScalar() as string;
            }
            catch (SqliteException)
            {
                lease.Invalidate();
                throw;
            }
        }
        if (facts != null && TryReadOwnerSummary(facts, url, out WorkResourceSummary summary))
        {
            Interlocked.Increment(ref _resourcePointReads);
            Interlocked.Increment(ref _ownerFactReads);
            return summary;
        }
        WorkResource? resource = FindResource(db, transaction, url);
        return resource == null ? null : WorkResourceSummary.From(resource);
    }

    private long _ownerFactReads;
    /// <summary>Owner checks answered without materializing the watch row (tests, diagnostics).</summary>
    internal long OwnerFactReads => Interlocked.Read(ref _ownerFactReads);

    private static bool TryReadOwnerSummary(string facts, string url, out WorkResourceSummary summary)
    {
        summary = default;
        try
        {
            using JsonDocument document = JsonDocument.Parse(facts);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != 9) return false;
            JsonElement source = root[3];
            ThreadSourceStateValue sourceValue = ThreadSourceStateValue.Active;
            if (source.ValueKind != JsonValueKind.Null)
            {
                if (source.ValueKind != JsonValueKind.Number || !source.TryGetInt32(out int state)
                    || !Enum.IsDefined((ThreadSourceStateValue)state)) return false;
                sourceValue = (ThreadSourceStateValue)state;
            }
            if (root[0].ValueKind != JsonValueKind.String || !string.Equals(root[0].GetString(), url, StringComparison.Ordinal)
                || !Uri.TryCreate(url, UriKind.Absolute, out _)
                || root[1].ValueKind != JsonValueKind.Number || !root[1].TryGetInt64(out long generation) || generation < 1
                || root[2].ValueKind != JsonValueKind.Number || !root[2].TryGetInt32(out int intent)
                || !Enum.IsDefined((WorkIntent)intent)
                || root[4].ValueKind != JsonValueKind.String || !Path.IsPathFullyQualified(root[4].GetString() ?? string.Empty)
                || root[5].ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
            DateTimeOffset? endObservedAt = null;
            JsonElement end = root[6];
            if (end.ValueKind != JsonValueKind.Null)
            {
                if (end.ValueKind != JsonValueKind.String || !end.TryGetDateTimeOffset(out DateTimeOffset observed)) return false;
                endObservedAt = observed;
            }
            if (!TryReadOptionalBool(root[7], out bool capturePending) || !TryReadOptionalBool(root[8], out bool archiveOnce))
                return false;
            summary = new WorkResourceSummary(url, generation, (WorkIntent)intent, sourceValue,
                root[5].ValueKind == JsonValueKind.True, endObservedAt, capturePending, archiveOnce);
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static bool TryReadOptionalBool(JsonElement value, out bool result)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.False) { result = false; return true; }
        if (value.ValueKind == JsonValueKind.True) { result = true; return true; }
        result = false;
        return false;
    }

    private static void WriteResource(ProfileSqliteSession.SessionConnection db, SqliteTransaction transaction, WorkResource resource)
    {
        using ProfileSqliteSession.PreparedCommandLease lease = db.RentPrepared(WriteResourceSql, transaction, static command =>
        {
            command.Parameters.Add("$url", SqliteType.Text);
            command.Parameters.Add("$payload", SqliteType.Text);
        });
        try
        {
            SqliteCommand command = lease.Command;
            command.Parameters[0].Value = resource.Url;
            command.Parameters[1].Value = JsonSerializer.Serialize(resource, Json);
            command.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
    }

    private readonly WorkMediaDerivationCache _mediaDerivations = new();
    internal long MediaKeyDerivations => _mediaDerivations.SuccessfulDerivations;

    private void ValidateMedia(MediaWork media) => Validate(media, _mediaDerivations);

    private static T Read<T>(string payload, WorkMediaDerivationCache? mediaDerivations = null)
    {
        T value = JsonSerializer.Deserialize<T>(payload, Json) ?? throw new InvalidDataException("A work state row contains null.");
        if (value is WorkResource resource) Validate(resource);
        if (value is MediaWork media) Validate(media, mediaDerivations);
        return value;
    }
    internal static void Validate(WorkResource resource)
    {
        if (!Uri.TryCreate(resource.Url, UriKind.Absolute, out _) || !Path.IsPathFullyQualified(resource.OutputRoot) || resource.Generation < 1
            || !Enum.IsDefined(resource.Intent) || !Enum.IsDefined(resource.Source))
            throw new InvalidDataException("Invalid durable watch intent.");
    }
    internal static void Validate(MediaWork media) => Validate(media, null);

    private static void Validate(MediaWork media, WorkMediaDerivationCache? mediaDerivations)
    {
        if (!Uri.TryCreate(media.ResourceUrl, UriKind.Absolute, out _) || !Uri.TryCreate(media.DownloadUrl, UriKind.Absolute, out _)
            || !Path.IsPathFullyQualified(media.DestinationPath) || string.IsNullOrEmpty(media.MediaIdentifier)
            || string.IsNullOrWhiteSpace(media.Variant) || media.Generation < 1
            || !Enum.IsDefined(media.Status) || media.Attempts < 0 || media.ConsecutiveNotFound < 0 || media.ExpectedSize < 0
            || media.HttpStatus is < 100 or > 599
            || media.DueAt != null && media.LastAttemptAt != null && media.DueAt < media.LastAttemptAt)
            throw new InvalidDataException("Invalid durable media work.");
        if (media.ExpectedSha256 != null && !MediaIntegrityValidation.IsSha256(media.ExpectedSha256)
            || media.CommittedAssetId != null && !MediaIntegrityValidation.IsSha256(media.CommittedAssetId)
            || media.AttachmentReferences == null)
            throw new InvalidDataException("Invalid durable media integrity metadata.");
        MediaProviderMetadata provider = new(media.MediaIdentifier, media.Variant, media.DownloadUrl, media.OriginalFileName,
            media.ExpectedSize, media.ExpectedMd5, media.ExpectedSha256) { ExpectedSha1 = media.ExpectedSha1, ProviderSizeHint = media.ProviderSizeHint };
        // Older work descriptors preserve raw provider MD5 until transfer validation.
        // New optional evidence is strict without making historical payloads unreadable.
        MediaIntegrityValidation.ValidateSha1(media.ExpectedSha1);
        MediaIntegrityValidation.ValidateSizeHint(media.ProviderSizeHint);
        WorkMediaDerivationCache.Validate(provider, media.AcquisitionRevisionKey, media.AttachmentReferences, mediaDerivations);
    }
}

internal sealed record UnreadableWorkRow(string Url, string Reason);
internal sealed record WorkJournalPrune(long Removed, string? Warning);
internal sealed record WorkResourceLoad(IReadOnlyList<WorkResource> Resources, IReadOnlyList<UnreadableWorkRow> Unreadable);

internal readonly record struct WorkStoreQueryCounts(long ResourcePointReads, long MediaPointReads,
    long ResourceBatchReads, long MediaBatchReads, long MaterializedRows);
