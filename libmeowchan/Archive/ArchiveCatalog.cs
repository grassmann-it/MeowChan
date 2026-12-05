using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Archive;

/// <summary>
/// Local metadata writer, independent of provider and UI lifetimes. The caller owns its ProfileLease.
/// SQLite work runs on the pool and is serialized by that lease; media files may live elsewhere.
/// </summary>
public sealed partial class ArchiveCatalog : IAsyncDisposable
{
    private readonly ProfileLease _lease;
    private bool _disposed;
    private ArchiveCatalog(string databasePath, ProfileLease lease) { DatabasePath = databasePath; _lease = lease; }
    public string DatabasePath { get; }

    public static Task<ArchiveCatalog> OpenAsync(string profileDirectory, ProfileLease lease,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission,
            () => OpenAdmittedAsync(profileDirectory, lease, admission, cancellationToken));
    }

    internal static Task<ArchiveCatalog> OpenAdmittedAsync(string profileDirectory, ProfileLease lease,
        ProfileAdmissionToken admission, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(admission);
        string directory = ProfileLease.NormalizeDirectory(profileDirectory);
        return Task.Run(() => lease.RunStoreWrite(admission, () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            lease.EnsureMatches(directory);
            string path = Path.Combine(directory, "archive.db");
            // Bootstrap can recover an inherited WAL even when the host did not run ProfileUpgrade.
            // Exclude passive readers until this connection and its schema transaction have closed.
            using (lease.DatabaseGate.Drain())
            using (SqliteConnection connection = ProfileSqliteJournalPolicy.OpenTransientWriter(
                OpenBootstrapConnection, lease.StorageKind(),
                db => ArchiveSql.ValidateSchema(db)))
            using (SqliteTransaction transaction = connection.BeginTransaction(deferred: false))
            {
                int version = ArchiveSql.GetPragma(connection, "user_version", transaction);
                int application = ArchiveSql.GetPragma(connection, "application_id", transaction);
                bool fresh = version == 0 && application == 0;
                if (fresh)
                {
                    using SqliteCommand existing = ArchiveSql.Command(connection, transaction,
                        "SELECT name FROM sqlite_master WHERE substr(name,1,7)<>'sqlite_' LIMIT 1");
                    if (existing.ExecuteScalar() != null)
                        throw new InvalidDataException("The archive path contains an unrelated database.");
                    ArchiveSql.CreateContentSchema(connection, transaction);
                    CreateDecisionSchema(connection, transaction);
                    ArchiveSql.CreateSearchSchema(connection, transaction);
                    ArchiveSql.CreateSourceContractSchema(connection, transaction);
                    ArchiveSql.CreateIntegritySchema(connection, transaction);
                    ArchiveSql.CreateNativeImportSchema(connection, transaction);
                    ArchiveSql.CreateMediaTransferSchema10(connection, transaction);
                }
                else
                {
                    ArchiveSql.ValidateSchema(connection, transaction);
                    if (version < 8)
                    {
                        if (version == 1) ArchiveSql.MigrateSearchSchema(connection, transaction, cancellationToken);
                        if (version <= 2) ArchiveSql.CreateSourceContractSchema(connection, transaction);
                        ArchiveSql.CreateIntegritySchema(connection, transaction);
                        if (version < 6) ArchiveSql.CreateNativeImportSchema(connection, transaction);
                        if (version < 7) ArchiveSql.CreateMediaImportSchema(connection, transaction);
                        ArchiveSql.CreateMediaMergeSchema(connection, transaction);
                    }
                }
                if (fresh || version < 9)
                    ArchiveSql.CreateLocalCollectionSchema(connection, transaction);
                if (!fresh && version < 10)
                    ArchiveSql.MigrateMediaTransferSchema10(connection, transaction, cancellationToken);
                if (fresh || version < 10)
                {
                    ArchiveSql.ValidateTargetSchema(connection, transaction, 10);
                    if (fresh)
                    {
                        using SqliteCommand app = ArchiveSql.Command(connection, transaction,
                            $"PRAGMA application_id={ArchiveSql.ApplicationId}");
                        app.ExecuteNonQuery();
                    }
                    using SqliteCommand stamp = ArchiveSql.Command(connection, transaction, "PRAGMA user_version=10");
                    stamp.ExecuteNonQuery();
                }
                if (fresh || version < 11)
                {
                    // Both fresh and upgraded catalogs reach schema10 first. The additive
                    // ALTER and both stamps are atomic in this same outer transaction.
                    ArchiveSql.MigratePostAttachmentPresenceSchema11(connection, transaction, cancellationToken);
                    ArchiveSql.ValidateTargetSchema(connection, transaction, 11);
                    using SqliteCommand stamp = ArchiveSql.Command(connection, transaction, "PRAGMA user_version=11");
                    stamp.ExecuteNonQuery();
                }
                if (fresh || version < 12)
                {
                    ArchiveSql.MigrateMediaConflictSchema12(connection, transaction, cancellationToken);
                    ArchiveSql.ValidateTargetSchema(connection, transaction, 12);
                    using SqliteCommand stamp = ArchiveSql.Command(connection, transaction, "PRAGMA user_version=12");
                    stamp.ExecuteNonQuery();
                }
                if (fresh || version < 13)
                {
                    ArchiveSql.MigrateAttachmentDimensionsSchema13(connection, transaction, cancellationToken);
                    ArchiveSql.ValidateTargetSchema(connection, transaction, 13);
                    using SqliteCommand stamp = ArchiveSql.Command(connection, transaction, "PRAGMA user_version=13");
                    stamp.ExecuteNonQuery();
                }
                // Additive indexes and the quote backfill also apply to catalogs at the current schema version.
                ArchiveSql.EnsureBoardTitleHistoryIndex(connection, transaction, cancellationToken);
                ArchiveSql.EnsureThreadCaptureOrderIndex(connection, transaction, cancellationToken);
                ArchiveSql.EnsureCurrentQuoteIndex(connection, transaction, rebuild: version > 1, cancellationToken);
                EnsureStorageRelocationSchema(connection, transaction);
                ArchiveSql.EnsureCaptureObservationSchema(connection, transaction);
                EnsureWatchValidatorSchema(connection, transaction);
                ArchiveSql.EnsureExportMediaRegistrationSchema(connection, transaction);
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
            }
            ArchiveCatalog catalog = new(path, lease);
            // The schema is accepted, so the session can now enter WAL even if the existing file was in DELETE.
            using var writer = catalog.Session.Write();
            return catalog;

            SqliteConnection OpenBootstrapConnection()
            {
                cancellationToken.ThrowIfCancellationRequested();
                ProfileSqliteMaintenance.CheckInheritedWal(path);
                return ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadWriteCreate, setFullSync: false);
            }
        }), cancellationToken);
    }

    /// <summary>Registers media-only threads too. Re-registration preserves an existing capture preference.</summary>
    public Task<ArchiveThreadSummary> RegisterThreadAsync(ArchiveThreadRegistration registration,
        CancellationToken cancellationToken = default)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission, () => RegisterThreadAdmittedAsync(admission, registration, cancellationToken));
    }

    internal Task<ArchiveThreadSummary> RegisterThreadAdmittedAsync(ProfileAdmissionToken admission,
        ArchiveThreadRegistration registration, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateRegistration(registration);
        BeforeWriteDispatchForTests?.Invoke(admission);
        return RegisterCoreAsync();

        async Task<ArchiveThreadSummary> RegisterCoreAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            PreloadedProof? proof = await PreloadRegistrationProofAsync(registration.Id, registration.MediaDirectory, cancellationToken)
                .ConfigureAwait(false);
            return await WriteAdmittedAsync(admission, (connection, transaction) =>
            {
                Register(connection, transaction, registration, DateTimeOffset.UtcNow, proof, cancellationToken);
                return ArchiveSql.ReadSummary(connection, transaction, registration.Id)!;
            }, cancellationToken, dispatched: true).ConfigureAwait(false);
        }
    }

    // Combines thread registration and watch-binding read into one admitted transaction so restoring or adding a
    // watch avoids a second pool hop, a second read snapshot and a duplicate ReadSummary query.
    internal Task<ArchiveWatchRegistrationResult> BindThreadAdmittedAsync(ProfileAdmissionToken admission,
        ArchiveThreadRegistration registration, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateRegistration(registration);
        BeforeWriteDispatchForTests?.Invoke(admission);
        return BindCoreAsync();

        async Task<ArchiveWatchRegistrationResult> BindCoreAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            PreloadedProof? proof = await PreloadRegistrationProofAsync(registration.Id, registration.MediaDirectory, cancellationToken)
                .ConfigureAwait(false);
            return await WriteAdmittedAsync(admission, (connection, transaction) =>
            {
                Register(connection, transaction, registration, DateTimeOffset.UtcNow, proof, cancellationToken);
                ArchiveThreadSummary summary = ArchiveSql.ReadSummary(connection, transaction, registration.Id)!;
                ArchiveWatchBinding binding = ArchiveSql.ReadWatchBindingForExistingThread(connection, transaction, registration.Id, cancellationToken);
                return new ArchiveWatchRegistrationResult(summary, binding);
            }, cancellationToken, dispatched: true).ConfigureAwait(false);
        }
    }

    // Batches startup restore registration and watch-binding reads into one proof precheck and one write transaction
    // instead of 3 pool hops and 1 write transaction per restored watch.
    internal Task<Dictionary<ResourceId, ArchiveWatchRegistrationResult>> BindThreadsBatchAdmittedAsync(
        ProfileAdmissionToken admission, IReadOnlyList<ArchiveThreadRegistration> registrations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        foreach (ArchiveThreadRegistration registration in registrations)
            ArchiveValidation.ValidateRegistration(registration);
        if (registrations.Count == 0)
            return Task.FromResult(new Dictionary<ResourceId, ArchiveWatchRegistrationResult>());
        BeforeWriteDispatchForTests?.Invoke(admission);
        return BindBatchCoreAsync();

        async Task<Dictionary<ResourceId, ArchiveWatchRegistrationResult>> BindBatchCoreAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<ResourceId, PreloadedProof> proofs = await PreloadRegistrationProofsAsync(registrations, cancellationToken)
                .ConfigureAwait(false);
            return await WriteAdmittedAsync(admission, (connection, transaction) =>
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                bool hasRelocations = HasStorageRelocations(connection, transaction);
                bool checkCleanupJournals = ArchiveCleanupJournal.HasJournals(_lease.ProfileDirectory);
                Dictionary<ResourceId, ArchiveWatchRegistrationResult> results = new(registrations.Count);
                foreach (ArchiveThreadRegistration registration in registrations)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    proofs.TryGetValue(registration.Id, out PreloadedProof? proof);
                    Register(connection, transaction, registration, now, proof, cancellationToken,
                        observedContent: false, checkCleanupJournals: checkCleanupJournals, hasRelocations: hasRelocations);
                    ArchiveThreadSummary summary = ArchiveSql.ReadSummary(connection, transaction, registration.Id)!;
                    ArchiveWatchBinding binding = ArchiveSql.ReadWatchBindingForExistingThread(connection, transaction, registration.Id, cancellationToken);
                    results[registration.Id] = new ArchiveWatchRegistrationResult(summary, binding);
                }
                return results;
            }, cancellationToken, dispatched: true).ConfigureAwait(false);
        }
    }

    // Metadata-only observation. Does not enable capture, save posts, or claim a
    // content capture timestamp. Registration/startup is deliberately not observation.
    internal Task UpdateObservedTitleAsync(ResourceId id, string title, CancellationToken cancellationToken = default)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission, () => UpdateObservedTitleAdmittedAsync(admission, id, title, cancellationToken));
    }

    internal Task UpdateObservedTitleAdmittedAsync(ProfileAdmissionToken admission, ResourceId id, string title,
        CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return WriteAdmittedAsync(admission, (connection, transaction) =>
        {
            if (string.IsNullOrWhiteSpace(title)) return true;
            using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
                UPDATE archive_threads SET title=$title,search_text=$search,revision=revision+1
                WHERE source=$source AND board=$board AND thread=$thread AND title<>$title
                """);
            ArchiveSql.AddId(command, id);
            command.Parameters.AddWithValue("$title", title);
            command.Parameters.AddWithValue("$search", id.Source + "\n" + id.Board + "\n" + id.Thread + "\n" + ArchiveText.PlainText(title));
            command.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }

    public Task<bool?> GetCaptureEnabledAsync(ResourceId id, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync<bool?>(connection => ArchiveSql.ReadSummary(connection, null, id)?.CaptureEnabled, cancellationToken);
    }

    public Task SetCaptureEnabledAsync(ResourceId id, bool enabled, CancellationToken cancellationToken = default)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission, () => SetCaptureEnabledAdmittedAsync(admission, id, enabled, cancellationToken));
    }

    internal Task SetCaptureEnabledAdmittedAsync(ProfileAdmissionToken admission, ResourceId id, bool enabled,
        CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return WriteAdmittedAsync(admission, (connection, transaction) =>
        {
            using SqliteCommand command = ArchiveSql.Command(connection, transaction,
                "UPDATE archive_threads SET capture_enabled=$enabled, revision=revision+1 WHERE source=$source AND board=$board AND thread=$thread");
            ArchiveSql.AddId(command, id);
            command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
            if (command.ExecuteNonQuery() != 1) throw new KeyNotFoundException("The archive thread is not registered.");
            return true;
        }, cancellationToken);
    }

    /// <summary>Records observed source availability without claiming a new content capture or changing posts.</summary>
    public Task UpdateSourceStateAsync(ResourceId id, ThreadSourceState sourceState, CancellationToken cancellationToken = default)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission, () => UpdateSourceStateAdmittedAsync(admission, id, sourceState, cancellationToken));
    }

    internal Task UpdateSourceStateAdmittedAsync(ProfileAdmissionToken admission, ResourceId id, ThreadSourceState sourceState,
        CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        if (!Enum.IsDefined(sourceState)) throw new ArgumentOutOfRangeException(nameof(sourceState));
        return WriteAdmittedAsync(admission, (connection, transaction) =>
        {
            using SqliteCommand command = ArchiveSql.Command(connection, transaction,
                "UPDATE archive_threads SET source_state=$state, revision=revision+1 WHERE source=$source AND board=$board AND thread=$thread");
            ArchiveSql.AddId(command, id);
            command.Parameters.AddWithValue("$state", (int)sourceState);
            if (command.ExecuteNonQuery() != 1) throw new KeyNotFoundException("The archive thread is not registered.");
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Explicitly commits a successful content observation. Capture preference controls callers' admission,
    /// not this explicit operation. Posts and missing fields are retained; this never commits media bytes.
    /// </summary>
    public Task CaptureAsync(CapturedThreadSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission, () => CaptureAdmittedAsync(admission, snapshot, cancellationToken));
    }

    internal Task CaptureAdmittedAsync(ProfileAdmissionToken admission, CapturedThreadSnapshot snapshot,
        CancellationToken cancellationToken = default)
        => CaptureFrozenAsync(admission, StampObservedAttachments(snapshot), cancellationToken);

    // Runtime restores/replays are not new observations. Their explicit legacy null keys
    // and previously frozen revisions must survive persistence without reclassification.
    internal Task CapturePreservingRevisionsAsync(CapturedThreadSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission, () => CapturePreservingRevisionsAdmittedAsync(admission, snapshot, cancellationToken));
    }

    internal Task CapturePreservingRevisionsAdmittedAsync(ProfileAdmissionToken admission, CapturedThreadSnapshot snapshot,
        CancellationToken cancellationToken = default)
        => CaptureFrozenAsync(admission, ArchiveValidation.CopySnapshot(snapshot), cancellationToken);

    private Task CaptureFrozenAsync(ProfileAdmissionToken admission, CapturedThreadSnapshot captured, CancellationToken cancellationToken)
    {
        BeforeWriteDispatchForTests?.Invoke(admission);
        return CaptureCoreAsync();

        async Task<bool> CaptureCoreAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            PreloadedProof? proof = await PreloadRegistrationProofAsync(captured.Id, captured.MediaDirectory, cancellationToken)
                .ConfigureAwait(false);
            return await WriteAdmittedAsync(admission, (connection, transaction) => CaptureLocked(connection, transaction, proof),
                cancellationToken, dispatched: true).ConfigureAwait(false);
        }

        bool CaptureLocked(SqliteConnection connection, SqliteTransaction transaction, PreloadedProof? proof)
        {
            string? beforeUrl = ArchiveSql.ReadCaptureUrl(connection, transaction, captured.Id);
            bool urlChanged = beforeUrl != null && beforeUrl != captured.Url;
            Register(connection, transaction, new ArchiveThreadRegistration(captured.Id, captured.Url,
                captured.Title, captured.MediaDirectory, true, captured.SourceState), captured.CapturedAt, proof,
                cancellationToken, observedContent: true);
            ArchiveSql.WritePostOrder(connection, transaction, captured.Id, captured.DecimalPostOrder);
            using var delta = new ArchiveSql.CaptureDelta(connection, transaction, captured.Id, cancellationToken);
            Span<byte> digest = stackalloc byte[32];
            foreach (CapturedPost next in captured.Posts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                delta.Digest(next, digest);
                if (delta.Matches(next.PostId, digest)) continue;
                BeforeCapturePostReadForTests?.Invoke(next.PostId);
                CapturedPost? previous = delta.ReadPost(next.PostId, cancellationToken);
                CapturedPost merged = previous != null
                    ? ArchiveCaptureMerge.MergePost(previous, KeepRelocatedAttachmentPaths(connection, transaction, captured.Id, previous, next)) : next;
                if (previous == null || !SamePostFields(previous, merged))
                    WritePost(connection, transaction, captured.Id, merged);
                WriteChangedAttachments(connection, transaction, captured.Id, previous, merged);
                if (!urlChanged && (previous == null || previous.Html != merged.Html))
                    ArchiveSql.WriteQuotes(connection, transaction, captured.Id, captured.Url, merged);
                delta.Record(next.PostId, digest);
            }
            if (urlChanged)
                ArchiveSql.RebuildCaptureQuotes(connection, transaction, captured.Id, captured.Url, cancellationToken);
            using SqliteCommand update = ArchiveSql.Command(connection, transaction,
                "UPDATE archive_threads SET last_captured_at=$captured, revision=revision+1 WHERE source=$source AND board=$board AND thread=$thread");
            ArchiveSql.AddId(update, captured.Id);
            update.Parameters.AddWithValue("$captured", ArchiveSql.Date(captured.CapturedAt));
            update.ExecuteNonQuery();
            return true;
        }
    }

    // Narrow compatibility owner: acquire synchronously before scheduling, release only
    // after the task (including cancelled-before-dispatch and fault paths) has settled.
    internal Task<T> WriteAsync<T>(Func<SqliteConnection, SqliteTransaction, T> operation,
        CancellationToken cancellationToken = default)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission, () => WriteAdmittedAsync(admission, operation, cancellationToken));
    }

    // Observation seams for deterministic scheduling/commit lifetime tests; no authority.
    internal Action<ProfileAdmissionToken>? BeforeWriteDispatchForTests { get; set; }
    internal Action<ProfileAdmissionToken>? AfterWriteCommitForTests { get; set; }
    internal Action<string>? BeforeCapturePostReadForTests { get; set; }

    internal Task<T> WriteAdmittedAsync<T>(ProfileAdmissionToken admission,
        Func<SqliteConnection, SqliteTransaction, T> operation, CancellationToken cancellationToken = default)
        => WriteAdmittedAsync(admission, operation, cancellationToken, dispatched: false);

    // dispatched: the caller already ran the dispatch seam synchronously, before awaiting its own preparation.
    private Task<T> WriteAdmittedAsync<T>(ProfileAdmissionToken admission,
        Func<SqliteConnection, SqliteTransaction, T> operation, CancellationToken cancellationToken, bool dispatched)
    {
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(operation);
        if (!dispatched) BeforeWriteDispatchForTests?.Invoke(admission);
        return Task.Run(() => _lease.RunStoreWrite(admission,
            () => WriteTransaction(admission, operation, cancellationToken)), cancellationToken);
    }

    // Only live Apply owns Exclusive. Startup is deliberately NOT an alternative,
    // even though RunPrivateStoreCommit also supports explicitly startup-owned work.
    internal Task<T> WriteTransferAdmittedAsync<T>(ProfileAdmissionToken admission,
        Func<SqliteConnection, SqliteTransaction, T> operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(operation);
        if (admission.Kind != ProfileAdmissionKind.Exclusive)
            throw new InvalidOperationException("Catalog transfer writes require exclusive profile admission.");
        BeforeWriteDispatchForTests?.Invoke(admission);
        return Task.Run(() => _lease.RunPrivateStoreCommit(admission,
            () => WriteTransaction(admission, operation, cancellationToken)), cancellationToken);
    }

    // Entire synchronous SQL lifetime, including rollback/disposal on faults and
    // commit on success, stays inside the lease's real consumer pin.
    private T WriteTransaction<T>(ProfileAdmissionToken admission,
        Func<SqliteConnection, SqliteTransaction, T> operation, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        T result;
        using (ProfileSqliteSession.SessionConnection session = Session.Write())
        {
            SqliteConnection connection = session.Connection;
            using SqliteTransaction transaction = connection.BeginTransaction();
            ValidateOnce(session, transaction, ref _validatedWriter);
            result = operation(connection, transaction);
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
        }
        AfterWriteCommitForTests?.Invoke(admission);
        return result;
    }

    // One writer and one reader per lease, reused across operations (P53-PERF-3); the schema is validated once per
    // connection the session opens, not on every read and write.
    private ProfileSqliteSession? _session;
    // Generations of the session connections already validated (0: none yet).
    private long _validatedWriter, _validatedReader;
    private long _schemaValidations;
    private ProfileSqliteSession Session => _session ??= _lease.GetDatabaseSession(DatabasePath,
        static (path, mode) => ArchiveSql.OpenConnection(path, mode, setFullSync: false), SqliteOpenMode.ReadWrite);

    /// <summary>The catalog's connection session (diagnostics and tests).</summary>
    internal ProfileSqliteSession DatabaseSession => Session;

    /// <summary>Full schema validations run by this catalog since it was opened (diagnostics and tests).</summary>
    internal long SchemaValidations => Interlocked.Read(ref _schemaValidations);

    // Called while the session connection is held, so the remembered connection cannot change meanwhile.
    private void ValidateOnce(ProfileSqliteSession.SessionConnection session, SqliteTransaction? transaction, ref long validated)
    {
        if (session.Generation == validated) return;
        ArchiveSql.ValidateSchema(session.Connection, transaction);
        Interlocked.Increment(ref _schemaValidations);
        validated = session.Generation;
    }

    private static async Task<T> CompleteOwnedWriteAsync<T>(ProfileAdmissionToken admission, Func<Task<T>> operation)
    {
        try { return await operation().ConfigureAwait(false); }
        finally { admission.Dispose(); }
    }

    private static async Task CompleteOwnedWriteAsync(ProfileAdmissionToken admission, Func<Task> operation)
    {
        try { await operation().ConfigureAwait(false); }
        finally { admission.Dispose(); }
    }

    // Reads wait only for the catalog's own session, not for the lease monitor every other store's writes hold
    // (P53-PERF-3). A read never takes the monitor while it holds the session, so the lock order stays acyclic.
    internal Task<T> ReadAsync<T>(Func<SqliteConnection, T> operation, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            using IDisposable pin = _lease.PinDatabase();
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            using ProfileSqliteSession.SessionConnection session = Session.Read();
            SqliteConnection connection = session.Connection;
            ValidateOnce(session, null, ref _validatedReader);
            T result = operation(connection);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }, cancellationToken);

    private Task<T> ReadSnapshotAsync<T>(Func<SqliteConnection, SqliteTransaction, T> read, CancellationToken token) =>
        ReadAsync(connection =>
        {
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
            T result;
            try { result = read(connection, transaction); }
            catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
            token.ThrowIfCancellationRequested();
            transaction.Commit();
            return result;
        }, token);

    public ValueTask DisposeAsync()
        => new ValueTask(Task.Run(() => _lease.RunExclusive(() =>
        {
            using IDisposable drain = _lease.DatabaseGate.Drain();
            _disposed = true;
            _session?.Quiesce(strict: false);
            return true;
        })));

    // The export proof of a media directory that is new to its thread, read before the write transaction: opening the
    // directory and its manifest is file I/O that must neither block a pool thread nor hold the transaction open.
    private sealed record PreloadedProof(string Directory, ArchiveExportMediaRegistration? Proof);

    private async Task<PreloadedProof?> PreloadRegistrationProofAsync(ResourceId id, string mediaDirectory, CancellationToken token)
    {
        string? fresh = await ReadAsync(connection =>
        {
            string directory = RelocatedRegistrationDirectory(connection, null, id, mediaDirectory);
            using SqliteCommand known = ArchiveSql.Command(connection, null,
                "SELECT 1 FROM archive_media_directories WHERE source=$source AND board=$board AND thread=$thread AND directory=$directory");
            ArchiveSql.AddId(known, id);
            known.Parameters.AddWithValue("$directory", directory);
            return known.ExecuteScalar() == null ? directory : null;
        }, token).ConfigureAwait(false);
        // Almost every capture names a directory the thread already has: no file system access at all.
        return fresh == null ? null : new PreloadedProof(fresh, await CaptureExportProofAsync(fresh, token).ConfigureAwait(false));
    }

    private static async Task<ArchiveExportMediaRegistration?> CaptureExportProofAsync(string mediaDirectory, CancellationToken token)
    {
        try
        {
            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mediaDirectory));
            if (VirtualMediaManifests.OwnsDirectory(path)) return null;
            using var root = ProfileDirectoryIdentity.OpenDirectory(path);
            ProfileDirectoryIdentity identity = ProfileDirectoryIdentity.Capture(root);
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenInDirectoryAsync(path, root, token).ConfigureAwait(false);
            if (manifest.Status != MediaManifestStatus.Available || manifest.Generation is not { } generation) return null;
            return new(identity.RelocationToken, generation);
        }
        catch (Exception error) when (ArchiveReader.IsExportDirectoryProofFailure(error)) { return null; }
    }

    private async Task<Dictionary<ResourceId, PreloadedProof>> PreloadRegistrationProofsAsync(
        IReadOnlyList<ArchiveThreadRegistration> registrations, CancellationToken token)
    {
        List<(ResourceId Id, string Directory)> missing = await ReadAsync(connection =>
        {
            List<(ResourceId Id, string Directory)> fresh = new();
            bool hasRelocations = HasStorageRelocations(connection, null);
            using SqliteCommand known = ArchiveSql.Command(connection, null,
                "SELECT 1 FROM archive_media_directories WHERE source=$source AND board=$board AND thread=$thread AND directory=$directory");
            SqliteParameter source = known.Parameters.Add("$source", SqliteType.Text);
            SqliteParameter board = known.Parameters.Add("$board", SqliteType.Text);
            SqliteParameter thread = known.Parameters.Add("$thread", SqliteType.Text);
            SqliteParameter dir = known.Parameters.Add("$directory", SqliteType.Text);
            foreach (ArchiveThreadRegistration registration in registrations)
            {
                token.ThrowIfCancellationRequested();
                string directory = hasRelocations
                    ? RelocatedRegistrationDirectory(connection, null, registration.Id, registration.MediaDirectory)
                    : registration.MediaDirectory;
                source.Value = registration.Id.Source;
                board.Value = registration.Id.Board;
                thread.Value = registration.Id.Thread!;
                dir.Value = directory;
                if (known.ExecuteScalar() == null) fresh.Add((registration.Id, directory));
            }
            return fresh;
        }, token).ConfigureAwait(false);

        Dictionary<ResourceId, PreloadedProof> proofs = new();
        foreach (var (id, directory) in missing)
        {
            token.ThrowIfCancellationRequested();
            proofs[id] = new PreloadedProof(directory, await CaptureExportProofAsync(directory, token).ConfigureAwait(false));
        }
        return proofs;
    }

    private static bool HasStorageRelocations(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using SqliteCommand check = ArchiveSql.Command(connection, transaction,
            "SELECT 1 FROM storage_relocation_directories LIMIT 1");
        return check.ExecuteScalar() != null;
    }

    private void Register(SqliteConnection connection, SqliteTransaction transaction,
        ArchiveThreadRegistration registration, DateTimeOffset firstSeenAt, PreloadedProof? preloaded, CancellationToken token,
        bool observedContent = false, bool checkCleanupJournals = true, bool hasRelocations = true)
    {
        string mediaDirectory = hasRelocations
            ? RelocatedRegistrationDirectory(connection, transaction, registration.Id, registration.MediaDirectory)
            : registration.MediaDirectory;
        if (checkCleanupJournals)
            ArchiveCleanupJournal.RemoveBeforeRegistration(_lease.ProfileDirectory, CanonicalDeletionDirectory(mediaDirectory),
                () => ReadCleanupOwnedDirectories(connection, transaction, token));
        using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
            INSERT INTO archive_threads(source,board,thread,url,title,media_directory,source_state,capture_enabled,first_seen_at,revision,search_text)
            VALUES($source,$board,$thread,$url,$title,$directory,$state,$capture,$first,0,$search)
            ON CONFLICT(source,board,thread) DO UPDATE SET url=excluded.url,
                title=CASE WHEN $hasTitle=1 AND ($observed=1 OR trim(archive_threads.title)='') THEN excluded.title ELSE archive_threads.title END,
                search_text=CASE WHEN $hasTitle=1 AND ($observed=1 OR trim(archive_threads.title)='') THEN excluded.search_text ELSE archive_threads.search_text END,
                media_directory=excluded.media_directory,
                source_state=CASE WHEN $observed=1 OR archive_threads.last_captured_at IS NULL THEN excluded.source_state ELSE archive_threads.source_state END
            WHERE archive_threads.url IS NOT excluded.url OR archive_threads.media_directory IS NOT excluded.media_directory
                OR ($hasTitle=1 AND ($observed=1 OR trim(archive_threads.title)='')
                    AND (archive_threads.title IS NOT excluded.title OR archive_threads.search_text IS NOT excluded.search_text))
                OR (($observed=1 OR archive_threads.last_captured_at IS NULL) AND archive_threads.source_state IS NOT excluded.source_state)
            """);
        // P-018: identical master data matches no row of the upsert, so a repeated registration writes no page.
        ArchiveSql.AddId(command, registration.Id);
        command.Parameters.AddWithValue("$url", registration.Url);
        command.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(registration.Title) ? string.Empty : registration.Title);
        command.Parameters.AddWithValue("$hasTitle", string.IsNullOrWhiteSpace(registration.Title) ? 0 : 1);
        command.Parameters.AddWithValue("$search", registration.Id.Source + "\n" + registration.Id.Board + "\n" + registration.Id.Thread + "\n" + ArchiveText.PlainText(registration.Title));
        command.Parameters.AddWithValue("$directory", mediaDirectory);
        command.Parameters.AddWithValue("$state", (int)registration.SourceState);
        command.Parameters.AddWithValue("$capture", registration.CaptureEnabled ? 1 : 0);
        command.Parameters.AddWithValue("$first", ArchiveSql.Date(firstSeenAt));
        command.Parameters.AddWithValue("$observed", observedContent ? 1 : 0);
        command.ExecuteNonQuery();
        if (!InsertMediaDirectory(connection, transaction, registration.Id, mediaDirectory)) return;
        // Existing paths cannot acquire proof on a later registration: the files there may already have been replaced.
        // Only the proof read for exactly this new directory counts. If the directory resolved differently since (a
        // relocation in between), it stays without proof rather than reading files inside the transaction.
        if (preloaded is { Proof: { } proof } && string.Equals(preloaded.Directory, mediaDirectory, StringComparison.Ordinal))
            ArchiveSql.WriteExportMediaRegistration(connection, transaction, registration.Id, mediaDirectory, proof);
    }

    private static bool InsertMediaDirectory(SqliteConnection connection, SqliteTransaction transaction, ResourceId id, string path)
    {
        using SqliteCommand directory = ArchiveSql.Command(connection, transaction, """
            INSERT INTO archive_media_directories(source,board,thread,directory)
            VALUES($source,$board,$thread,$directory) ON CONFLICT DO NOTHING
            """);
        ArchiveSql.AddId(directory, id);
        directory.Parameters.AddWithValue("$directory", path);
        return directory.ExecuteNonQuery() != 0;
    }

    private static bool SamePostFields(CapturedPost previous, CapturedPost post) =>
        previous.Ordinal == post.Ordinal && previous.Fields == post.Fields
        && previous.PostedAt == post.PostedAt && previous.Subject == post.Subject
        && previous.Author == post.Author && previous.Html == post.Html
        && previous.IsDeleted == post.IsDeleted
        && (previous.Attachments == null) == (post.Attachments == null);

    private static void WritePost(SqliteConnection connection, SqliteTransaction transaction, ResourceId id, CapturedPost post)
    {
        using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
            INSERT INTO archive_posts(source,board,thread,post,ordinal,fields,posted_at,subject,author,html,is_deleted,search_text,attachments_were_null)
            VALUES($source,$board,$thread,$post,$ordinal,$fields,$posted,$subject,$author,$html,$deleted,$search,$attachmentsNull)
            ON CONFLICT(source,board,thread,post) DO UPDATE SET ordinal=excluded.ordinal,fields=excluded.fields,
                posted_at=excluded.posted_at,subject=excluded.subject,author=excluded.author,html=excluded.html,is_deleted=excluded.is_deleted,search_text=excluded.search_text,
                attachments_were_null=excluded.attachments_were_null
            """);
        ArchiveSql.AddId(command, id);
        command.Parameters.AddWithValue("$post", post.PostId);
        command.Parameters.AddWithValue("$ordinal", post.Ordinal);
        command.Parameters.AddWithValue("$fields", (int)post.Fields);
        command.Parameters.AddWithValue("$posted", post.PostedAt.HasValue ? ArchiveSql.Date(post.PostedAt.Value) : DBNull.Value);
        command.Parameters.AddWithValue("$subject", (object?)post.Subject ?? DBNull.Value);
        command.Parameters.AddWithValue("$author", (object?)post.Author ?? DBNull.Value);
        command.Parameters.AddWithValue("$html", (object?)post.Html ?? DBNull.Value);
        command.Parameters.AddWithValue("$search", post.PostId + "\n" + ArchiveText.PlainText(post.Subject) + "\n" + ArchiveText.PlainText(post.Author) + "\n" + ArchiveText.PlainText(post.Html));
        command.Parameters.AddWithValue("$deleted", post.IsDeleted ? 1 : 0);
        command.Parameters.AddWithValue("$attachmentsNull", post.Attachments == null ? 1 : 0);
        command.ExecuteNonQuery();
    }

    private static void WriteChangedAttachments(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId id, CapturedPost? previous, CapturedPost post)
    {
        if (post.Attachments is not { Count: > 0 } attachments) return;
        // The capture merge keeps old positions and sorts by position. Compare the
        // merged rows against the ordered rows read from SQLite in one pass.
        IReadOnlyList<CapturedAttachment> old = previous?.Attachments ?? Array.Empty<CapturedAttachment>();
        int oldIndex = 0;
        foreach (CapturedAttachment attachment in attachments)
        {
            while (oldIndex < old.Count && old[oldIndex].Position < attachment.Position) oldIndex++;
            if (oldIndex < old.Count && old[oldIndex] == attachment) continue;
            using SqliteCommand insert = ArchiveSql.Command(connection, transaction, """
                INSERT INTO archive_attachments(source,board,thread,post,position,media_id,variant,url,original_name,planned_path,expected_size,expected_md5,width,height,is_deleted,expected_sha256,attachment_revision_key,expected_sha1,provider_size_hint_json)
                VALUES($source,$board,$thread,$post,$position,$media,$variant,$url,$name,$path,$size,$md5,$width,$height,$deleted,$sha,$attachmentRevision,$sha1,$sizeHint)
                ON CONFLICT(source,board,thread,post,position) DO UPDATE SET
                    media_id=excluded.media_id,variant=excluded.variant,url=excluded.url,original_name=excluded.original_name,
                    planned_path=excluded.planned_path,expected_size=excluded.expected_size,expected_md5=excluded.expected_md5,
                    width=excluded.width,height=excluded.height,is_deleted=excluded.is_deleted,expected_sha256=excluded.expected_sha256,
                    attachment_revision_key=excluded.attachment_revision_key,expected_sha1=excluded.expected_sha1,
                    provider_size_hint_json=excluded.provider_size_hint_json
                """);
            ArchiveSql.AddId(insert, id);
            insert.Parameters.AddWithValue("$post", post.PostId);
            insert.Parameters.AddWithValue("$position", attachment.Position);
            insert.Parameters.AddWithValue("$media", (object?)attachment.MediaId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$variant", attachment.Variant);
            insert.Parameters.AddWithValue("$url", (object?)attachment.Url ?? DBNull.Value);
            insert.Parameters.AddWithValue("$name", (object?)attachment.OriginalFileName ?? DBNull.Value);
            insert.Parameters.AddWithValue("$path", (object?)attachment.PlannedPath ?? DBNull.Value);
            insert.Parameters.AddWithValue("$size", (object?)attachment.ExpectedSize ?? DBNull.Value);
            insert.Parameters.AddWithValue("$md5", (object?)attachment.ExpectedMd5 ?? DBNull.Value);
            insert.Parameters.AddWithValue("$width", (object?)attachment.Width ?? DBNull.Value);
            insert.Parameters.AddWithValue("$height", (object?)attachment.Height ?? DBNull.Value);
            insert.Parameters.AddWithValue("$sha", (object?)attachment.ExpectedSha256 ?? DBNull.Value);
            insert.Parameters.AddWithValue("$sha1", (object?)attachment.ExpectedSha1 ?? DBNull.Value);
            insert.Parameters.AddWithValue("$sizeHint", (object?)ArchiveSql.WriteSizeHint(attachment.ProviderSizeHint) ?? DBNull.Value);
            insert.Parameters.AddWithValue("$attachmentRevision", (object?)attachment.AttachmentRevisionKey ?? DBNull.Value);
            insert.Parameters.AddWithValue("$deleted", attachment.IsDeleted ? 1 : 0);
            insert.ExecuteNonQuery();
        }
    }
}

internal sealed record ArchiveWatchRegistrationResult(ArchiveThreadSummary Summary, ArchiveWatchBinding Binding);
