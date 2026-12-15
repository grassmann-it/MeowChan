using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MeowChan.Transfer;

namespace MeowChan.Persistence;

internal sealed partial class PostBookmarkStore
{
    // Separate from legacy temps: an interrupted private publication must not be
    // silently removed by ordinary constructor cleanup. Not a backup or a journal.
    private const string PrivatePendingPrefix = "post-bookmarks.json.private-pending-";
    private const NativePrivateApplyStoreKind BookmarkStoreKind = NativePrivateApplyStoreKind.PostBookmarksAndNotes;

    // Internal persistence primitive only. No consent/target/lifecycle authority,
    // journal producer, retry scheduler or marker-retirement seam is supplied here.
    internal PrivateStoreBatch PrepareAdditiveBatch(Guid operationId, string contentPlanSha256,
        IReadOnlyList<PostBookmark> additions, CancellationToken token = default)
        => _lease.RunExclusive(() =>
        {
            token.ThrowIfCancellationRequested();
            var marker = new PrivateStoreOperationMarker(operationId, contentPlanSha256, BookmarkStoreKind);
            PrivateStoreOperationMarker.Validate(marker, BookmarkStoreKind);
            if (additions is null || additions.Count > ProfileStoreLimits.BookmarkCeiling) throw PrivateStoreBatchFiles.Invalid();
            try
            {
                // Snapshot and precheck the entire incoming budget before building
                // an after document. Never normalize, trim or repair incoming text.
                List<PostBookmark> input = new(additions.Count);
                HashSet<PostBookmarkKey> seen = new();
                long incomingBytes = 0;
                foreach (PostBookmark entry in additions)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry is null || entry.Key is null || entry.Note is null || entry.TextAnchor != null) throw PrivateStoreBatchFiles.Invalid();
                    ValidateBatchKey(entry.Key);
                    if (!string.Equals(entry.Note, NormalizeNote(entry.Note), StringComparison.Ordinal)
                        || !seen.Add(entry.Key)) throw PrivateStoreBatchFiles.Invalid();
                    incomingBytes = checked(incomingBytes + StrictUtf8.GetByteCount(entry.Key.Thread.Source)
                        + StrictUtf8.GetByteCount(entry.Key.Thread.Board) + StrictUtf8.GetByteCount(entry.Key.Thread.Thread!)
                        + StrictUtf8.GetByteCount(entry.Key.Post) + StrictUtf8.GetByteCount(entry.Note));
                    if (incomingBytes > MaximumDocumentBytes) throw PrivateStoreBatchFiles.Invalid();
                    input.Add(entry);
                }

                EnsureNoPrivatePending();
                var current = ReadBookmarkBatchState();
                PrivateStoreBatchFiles.EnsureUnmarked(current.Document.OperationMarker);
                Dictionary<PostBookmarkKey, string> existing = current.Document.Snapshot.Bookmarks
                    .ToDictionary(entry => entry.Key, entry => entry.Note);
                List<PostBookmark> added = new();
                foreach (PostBookmark entry in input)
                {
                    token.ThrowIfCancellationRequested();
                    if (existing.TryGetValue(entry.Key, out string? note))
                    {
                        if (!string.Equals(note, entry.Note, StringComparison.Ordinal)) throw PrivateStoreBatchFiles.Invalid();
                    }
                    else added.Add(entry);
                }
                if (added.Count > 0 && (long)existing.Count + added.Count > _lease.StoreLimits.Bookmarks) throw PrivateStoreBatchFiles.Invalid();
                if (added.Count == 0)
                    return new PrivateStoreBatch(_batchOwner, marker,
                        new(BookmarkStoreKind, current.Image, current.Image), null, 0);

                long revision = checked(current.Image.Revision + 1);
                Guid instance = current.Document.InstanceId ?? operationId;
                List<PostBookmark> values = current.Document.Snapshot.Bookmarks.ToList();
                values.AddRange(added.OrderBy(e => e.Key.Thread.Source, StringComparer.Ordinal)
                    .ThenBy(e => e.Key.Thread.Board, StringComparer.Ordinal)
                    .ThenBy(e => e.Key.Thread.Thread, StringComparer.Ordinal)
                    .ThenBy(e => e.Key.Post, StringComparer.Ordinal));
                int schema = BookmarkSchema(values, marker: true);
                byte[] bytes = SerializeBookmarkBatch(values, schema, revision, instance, marker);
                token.ThrowIfCancellationRequested();
                return new PrivateStoreBatch(_batchOwner, marker,
                    new(BookmarkStoreKind, current.Image, PrivateStoreBatchFiles.Image(bytes, schema, instance, revision)),
                    bytes, added.Count);
            }
            catch (Exception error) when (error is ArgumentException or OverflowException)
            { throw PrivateStoreBatchFiles.Invalid(); }
        });

    internal PrivateStoreBatchInspection InspectPreparedBatch(PrivateStoreBatch batch)
        => _lease.RunExclusive(() =>
        {
            EnsureOwnBookmarkBatch(batch);
            return InspectBookmarkBatchCore(batch);
        });

    internal PrivateStoreMarkerRetirementResult RetirePreparedBatchMarker(PrivateStoreBatch batch,
        Guid operationId, string contentPlanSha256, NativePrivateApplyStoreKind storeKind,
        NativePrivateApplyStoreImage expectedAfter, NativePrivateApplyStoreImage? expectedBackup,
        CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStartupWriter(token);
        return RetirePreparedBatchMarkerAdmitted(batch, operationId, contentPlanSha256, storeKind,
            expectedAfter, expectedBackup, admission, token);
    }

    internal PrivateStoreMarkerRetirementResult RetirePreparedBatchMarkerAdmitted(PrivateStoreBatch batch,
        Guid operationId, string contentPlanSha256, NativePrivateApplyStoreKind storeKind,
        NativePrivateApplyStoreImage expectedAfter, NativePrivateApplyStoreImage? expectedBackup,
        ProfileAdmissionToken admission, CancellationToken token = default)
        => _lease.RunPrivateStoreCommit(admission, () => RetirePreparedBatchMarkerCore(batch, operationId,
            contentPlanSha256, storeKind, expectedAfter, expectedBackup, token));

    private PrivateStoreMarkerRetirementResult RetirePreparedBatchMarkerCore(PrivateStoreBatch batch,
        Guid operationId, string contentPlanSha256, NativePrivateApplyStoreKind storeKind,
        NativePrivateApplyStoreImage expectedAfter, NativePrivateApplyStoreImage? expectedBackup,
        CancellationToken token)
    {
        EnsureOwnBookmarkBatch(batch);
        PrivateStoreMarkerRetirement.ValidateRequest(batch, operationId, contentPlanSha256, storeKind,
            expectedAfter, expectedBackup);
        token.ThrowIfCancellationRequested();
        PrivateStoreMarkerRetirement.EnsureNoPending(_lease, "post-bookmarks.json");

        // The retry fence is the exact unmarked projection of this batch's
        // marker-bearing after-image. A newer ordinary unmarked document is not
        // an acknowledgement of this operation and must fail closed.
        ParsedFile boundAfter = ParseBookmarkBytes(batch.CopyAfterBytes(), exactNotes: true);
        byte[] retiredBytes = CreateRetiredBytes(boundAfter.Snapshot);
        NativePrivateApplyStoreImage expectedRetired = PrivateStoreBatchFiles.Image(retiredBytes, BookmarkSchema(boundAfter.Snapshot.Bookmarks, marker: false),
            null, boundAfter.Snapshot.Revision);
        var current = ReadBookmarkBatchState();
        if (current.Document.OperationMarker is null
            && PrivateStoreBatchFiles.Same(current.Image, expectedRetired))
            return PrivateStoreMarkerRetirementResult.AlreadyRetired;

        if (current.Document.OperationMarker != batch.Marker
            || !PrivateStoreBatchFiles.Same(current.Image, expectedAfter))
            throw PrivateStoreBatchFiles.Invalid();

        string pending = System.IO.Path.Combine(_lease.ProfileDirectory,
            PrivatePendingPrefix + Guid.NewGuid().ToString("N"));
        bool created = false, publicationAttempted = false, publicationVerified = false;
        try
        {
            using (FileStream file = new(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(retiredBytes);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            if (!ObserveMarkedBatch(batch, expectedAfter)) throw PrivateStoreBatchFiles.Invalid();
            publicationAttempted = true;
            File.Move(pending, Path, overwrite: true);
            publicationVerified = ObserveRetiredBatch(retiredBytes);
            if (!publicationVerified) throw new IOException("Private bookmark marker retirement could not be verified.");
            return PrivateStoreMarkerRetirementResult.Retired;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (publicationAttempted && ObserveRetiredBatch(retiredBytes))
            {
                publicationVerified = true;
                return PrivateStoreMarkerRetirementResult.Retired;
            }
            throw new IOException("Private bookmark marker retirement could not be verified.");
        }
        finally
        {
            if (created && (!publicationAttempted || publicationVerified))
            {
                try { File.Delete(pending); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private bool ObserveMarkedBatch(PrivateStoreBatch batch, NativePrivateApplyStoreImage expectedAfter)
    {
        try
        {
            var current = ReadBookmarkBatchState();
            bool exact = current.Document.OperationMarker == batch.Marker
                && PrivateStoreBatchFiles.Same(current.Image, expectedAfter);
            PrivateStoreMarkerRetirement.EnsureReadback(_lease);
            return exact;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    private bool ObserveRetiredBatch(byte[] retiredBytes)
    {
        try
        {
            var current = ReadBookmarkBatchState();
            bool exact = current.Document.OperationMarker is null
                && PrivateStoreBatchFiles.Same(current.Image, PrivateStoreBatchFiles.Image(retiredBytes, BookmarkSchema(current.Document.Snapshot.Bookmarks, marker: false),
                    null, current.Document.Snapshot.Revision));
            PrivateStoreMarkerRetirement.EnsureReadback(_lease);
            return exact;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    private static byte[] CreateRetiredBytes(PostBookmarkSnapshot snapshot) => Serialize(snapshot);

    internal PrivateStoreBatchInspection CommitPreparedBatch(PrivateStoreBatch batch, CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStartupWriter(token);
        return CommitPreparedBatchAdmitted(batch, admission, token);
    }

    internal PrivateStoreBatchInspection CommitPreparedBatchAdmitted(PrivateStoreBatch batch,
        ProfileAdmissionToken admission, CancellationToken token = default)
        => _lease.RunPrivateStoreCommit(admission, () => CommitPreparedBatchCore(batch, token));

    private PrivateStoreBatchInspection CommitPreparedBatchCore(PrivateStoreBatch batch, CancellationToken token)
    {
        EnsureOwnBookmarkBatch(batch);
        token.ThrowIfCancellationRequested();
        PrivateStoreBatchInspection status = InspectBookmarkBatchCore(batch);
        if (status is PrivateStoreBatchInspection.ExactAfterWithMarker or PrivateStoreBatchInspection.NoChange)
            return status;
        if (status != PrivateStoreBatchInspection.ExactBefore) throw PrivateStoreBatchFiles.Invalid();
        EnsureNoPrivatePending();
        PrivateStoreBatchFiles.EnsureUnmarked(ReadBookmarkBatchState().Document.OperationMarker);

        // Keep the established bookmark flush + single-file replacement path.
        // No AtomicJsonFile (which could introduce note backups) is used.
        string pending = System.IO.Path.Combine(_lease.ProfileDirectory,
            PrivatePendingPrefix + Guid.NewGuid().ToString("N"));
        bool created = false, publicationAttempted = false, publicationVerified = false;
        try
        {
            byte[] bytes = batch.CopyAfterBytes();
            using (FileStream file = new(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            // Recheck exact primary immediately before the publication attempt,
            // after writing our temp. This is a cooperative lease fence, not CAS
            // against an arbitrary external editor or an old application.
            if (InspectBookmarkBatchCore(batch) != PrivateStoreBatchInspection.ExactBefore)
                throw PrivateStoreBatchFiles.Invalid();
            publicationAttempted = true;
            File.Move(pending, Path, overwrite: true);
            status = InspectBookmarkBatchCore(batch); // Deliberately uncancelled.
            publicationVerified = status == PrivateStoreBatchInspection.ExactAfterWithMarker;
            if (!publicationVerified) throw new IOException("Private bookmark publication could not be verified.");
            return status;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A possible publication is not failure/nonpublication merely
            // because the replace acknowledgement/read was lost.
            if (publicationAttempted && InspectBookmarkBatchCore(batch) == PrivateStoreBatchInspection.ExactAfterWithMarker)
            {
                publicationVerified = true;
                return PrivateStoreBatchInspection.ExactAfterWithMarker;
            }
            throw new IOException("Private bookmark publication could not be verified.");
        }
        finally
        {
            // Delete only this invocation's temp, never unknown pending evidence.
            // Unknown post-replace outcomes stay blocked for later integration.
            if (created && (!publicationAttempted || publicationVerified))
            {
                try { File.Delete(pending); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private PrivateStoreBatchInspection InspectBookmarkBatchCore(PrivateStoreBatch batch)
    {
        try
        {
            var current = ReadBookmarkBatchState();
            if (batch.HasChanges && PrivateStoreBatchFiles.Same(current.Image, batch.Fence.ExpectedAfter)
                && current.Document.OperationMarker == batch.Marker)
                return PrivateStoreBatchInspection.ExactAfterWithMarker;
            if (current.Document.OperationMarker is null && PrivateStoreBatchFiles.Same(current.Image, batch.Fence.Before))
                return batch.HasChanges ? PrivateStoreBatchInspection.ExactBefore : PrivateStoreBatchInspection.NoChange;
            return PrivateStoreBatchInspection.Drifted;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { return PrivateStoreBatchInspection.Unreadable; }
    }

    private void EnsureOwnBookmarkBatch(PrivateStoreBatch batch)
    {
        if (batch is null || !batch.IsOwnedBy(_batchOwner) || batch.Fence.Kind != BookmarkStoreKind
            || batch.Fence.BeforeBackup is not null)
            throw PrivateStoreBatchFiles.Invalid();
    }

    private (ParsedFile Document, NativePrivateApplyStoreImage Image) ReadBookmarkBatchState()
    {
        byte[]? bytes = PrivateStoreBatchFiles.ReadBytes(Path, MaximumDocumentBytes);
        ParsedFile document = ParseBookmarkBytes(bytes, exactNotes: true);
        return (document, bytes is null ? PrivateStoreBatchFiles.Missing()
            : PrivateStoreBatchFiles.Image(bytes, document.SchemaVersion, document.InstanceId, document.Snapshot.Revision));
    }

    private static void ValidateBatchKey(PostBookmarkKey key)
    {
        key.Validate();
        StrictUtf8.GetByteCount(key.Thread.Source);
        StrictUtf8.GetByteCount(key.Thread.Board);
        StrictUtf8.GetByteCount(key.Thread.Thread!);
        StrictUtf8.GetByteCount(key.Post);
    }

    private static byte[] SerializeBookmarkBatch(IReadOnlyList<PostBookmark> entries, int schema, long revision,
        Guid instance, PrivateStoreOperationMarker marker)
        => PrivateStoreBatchFiles.SerializeBounded(new
        {
            schemaVersion = schema,
            revision,
            bookmarks = entries.Select(entry =>
            {
                Dictionary<string, object?> fields = new()
                {
                    ["source"] = entry.Key.Thread.Source,
                    ["board"] = entry.Key.Thread.Board,
                    ["thread"] = entry.Key.Thread.Thread,
                    ["post"] = entry.Key.Post,
                    ["note"] = entry.Note
                };
                if (schema == 4) fields["textAnchor"] = entry.TextAnchor;
                return fields;
            }).ToArray(),
            instanceId = instance,
            operationMarker = marker
        }, MaximumDocumentBytes);

    private bool HasPrivatePending() => Directory.EnumerateFileSystemEntries(_lease.ProfileDirectory,
        PrivatePendingPrefix + "*").Any(file => Guid.TryParseExact(
            System.IO.Path.GetFileName(file)[PrivatePendingPrefix.Length..], "N", out _));

    private void EnsureNoPrivatePending()
    {
        try
        {
            if (HasPrivatePending()) throw PrivateStoreBatchFiles.Invalid();
        }
        catch (InvalidDataException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new IOException("Private bookmark recovery evidence could not be verified."); }
    }
}
