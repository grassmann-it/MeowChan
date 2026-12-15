using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Transfer;

namespace MeowChan.Desktop;

internal enum MediaConflictUserAction { Keep, Discard, Promote }
internal enum MediaConflictUserStatus { Open, Kept, Discarded, Promoted }
internal enum MediaConflictActionOutcome { Applied, AlreadyApplied, Missing, NotAllowed, Unavailable }

/// <summary>The ledger row stays path-free. The selected row can resolve its local previews on demand.</summary>
internal sealed record MediaConflictRow(string Id, MeowChan.ResourceId Resource, string ActiveSha256,
    string CandidateSha256, long ActiveBytes, long CandidateBytes, MediaConflictUserStatus Status)
{
    internal Func<CancellationToken, Task<(MediaConflictPreview? Active, MediaConflictPreview? Candidate)>>? ReadPreviews { get; init; }
}

internal sealed record MediaConflictPreview(GalleryEntry? Original, MediaDerivedRepresentation? Poster,
    int? Width, int? Height, DateTimeOffset? SavedAt, AttachmentRevisionReference? Reference = null);

internal sealed record MediaConflictPage(int Total, IReadOnlyList<MediaConflictRow> Rows);

internal sealed partial class DesktopSessionHost
{
    // Both dialogs use a placeholder whenever the current content rules disallow clear pixels.
    internal bool AllowsClearMediaDialogPreview(ResourceId resource, CancellationToken token) =>
        !BooruMediaIdentity.IsProviderNamespace(resource)
        || ReadInspectorBooruTreatment(resource, published: null, LocalMediaContent.PreviewPrivacyEnabled, token)
            == BooruPreviewTreatment.Show;

    internal async Task<MediaConflictPage> ListMediaConflictsAsync(int offset, int limit, CancellationToken token)
    {
        EnsureReady();
        await using ArchiveReader reader = await _content.OpenReaderAsync(token).ConfigureAwait(false);
        (int total, List<PersistedMediaConflict> items) = await reader.ReadMediaConflictsAsync(offset, limit, token).ConfigureAwait(false);
        return new(total, items.Select(item => new MediaConflictRow(item.Entry.Identity.IdentitySha256,
            item.Entry.Identity.Resource, item.Entry.Identity.ActiveVariantSha256, item.Entry.Identity.CandidateVariantSha256,
            item.Entry.Target.ByteLength, item.Entry.Candidate.ByteLength, MapStatus(item.Entry.Resolution))
            { ReadPreviews = cancellation => ReadMediaConflictPreviewsAsync(item, cancellation) }).ToArray());
    }

    private async Task<(MediaConflictPreview? Active, MediaConflictPreview? Candidate)> ReadMediaConflictPreviewsAsync(
        PersistedMediaConflict conflict, CancellationToken token)
    {
        NativeMediaConflictIdentity identity = conflict.Entry.Identity;
        var (directories, operation) = await _content.Catalog.ReadAsync(connection =>
        {
            using var transaction = connection.BeginTransaction(deferred: true);
            var roots = ArchiveSql.ReadMediaDirectories(connection, transaction, identity.Resource);
            NativeMediaPersistedMergeOperation? merge = null;
            try
            {
                merge = ArchiveSql.ReadPersistedMediaMergeOperation(connection, transaction,
                    conflict.Provenance.OperationId, conflict.Provenance.RequestSha256, token);
            }
            catch (InvalidDataException) { } // An unreadable import record still leaves the registered originals.
            transaction.Commit();
            return (roots, merge);
        }, token).ConfigureAwait(false);

        // The committed Full root holds original candidate bytes even when only the Safe root is registered.
        string? full = operation is { State: NativeMediaImportOperationState.Committed }
            && operation.Identity.Resource == identity.Resource ? operation.Full.Directory : null;
        MediaConflictPreview? active = null;
        MediaConflictPreview? candidate = null;
        MediaOccurrence? slot = null;
        if (full != null && await OpenConflictManifestAsync(full, token).ConfigureAwait(false) is { } imported)
        {
            slot = imported.OriginalEvidence.FirstOrDefault(e => ConflictSlotMatches(identity, e.Occurrence))?.Occurrence;
            candidate = FindConflictPreview(imported, identity, slot, conflict.Entry.Candidate, token);
        }
        foreach (string directory in directories)
        {
            token.ThrowIfCancellationRequested();
            if (await OpenConflictManifestAsync(directory, token).ConfigureAwait(false) is not { } manifest) continue;
            active = PreferConflictPreview(active, FindConflictPreview(manifest, identity, slot, conflict.Entry.Target, token));
            if (candidate?.Original == null)
                candidate = PreferConflictPreview(candidate, FindConflictPreview(manifest, identity, slot, conflict.Entry.Candidate, token));
            if (active?.Original != null && candidate?.Original != null) break;
        }
        if (full != null && candidate?.SavedAt == null)
            candidate = (candidate ?? new(null, null, null, null, null)) with { SavedAt = operation!.Identity.ImportedAtUtc };
        if (active is { Reference: { } reference } && (active.Width == null || active.Height == null))
        {
            // Locally captured originals may have their dimensions only in the archive's attachment row.
            // Require the same bound revision so a later capture of this slot cannot supply the wrong size.
            var (width, height) = await _content.Catalog.ReadAsync(connection =>
            {
                using var command = ArchiveSql.Command(connection, null, """
                    SELECT width,height FROM archive_attachments
                    WHERE source=$source AND board=$board AND thread=$thread AND post=$post AND position=$position
                      AND attachment_revision_key=$revision
                    """);
                ArchiveSql.AddId(command, reference.Resource);
                command.Parameters.AddWithValue("$post", reference.PostId);
                command.Parameters.AddWithValue("$position", reference.Position);
                command.Parameters.AddWithValue("$revision", reference.RevisionKey);
                using var reader = command.ExecuteReader();
                if (!reader.Read()) return ((int?)null, (int?)null);
                return (reader.IsDBNull(0) ? (int?)null : reader.GetInt32(0),
                    reader.IsDBNull(1) ? (int?)null : reader.GetInt32(1));
            }, token).ConfigureAwait(false);
            active = active with { Width = active.Width ?? width, Height = active.Height ?? height };
        }
        return (active, candidate);
    }

    private async Task<MediaAssetSnapshot?> OpenConflictManifestAsync(string directory, CancellationToken token)
    {
        try
        {
            MediaAssetSnapshot manifest = await OpenMediaManifestAsync(directory, token).ConfigureAwait(false);
            return manifest.Status == MediaManifestStatus.Available ? manifest : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        { return null; }
    }

    private static bool ConflictSlotMatches(NativeMediaConflictIdentity identity, MediaOccurrence occurrence) =>
        occurrence.Resource == identity.Resource && (NativeMediaConflictOccurrence.V2(occurrence) == identity.OccurrenceSha256
            || NativeMediaConflictOccurrence.V1(occurrence) == identity.OccurrenceSha256);

    private static MediaConflictPreview? FindConflictPreview(MediaAssetSnapshot manifest, NativeMediaConflictIdentity identity,
        MediaOccurrence? slot, NativeMediaConflictVariantProjection variant, CancellationToken token)
    {
        bool IsSlot(MediaOccurrence occurrence) => slot == null ? ConflictSlotMatches(identity, occurrence)
            : occurrence.Resource == slot.Resource && occurrence.PostId == slot.PostId && occurrence.Position == slot.Position;

        string sha256 = variant.VariantSha256;
        MediaOriginalEvidence? evidence = manifest.OriginalEvidence.FirstOrDefault(e => e.OriginalByteVersion?.Sha256 == sha256 && IsSlot(e.Occurrence));
        MediaAttachmentBinding? binding = manifest.AttachmentBindings.Values.FirstOrDefault(b =>
            b.Actual.Sha256 == sha256 && b.Actual.Length == variant.ByteLength && IsSlot(new(b.Reference.Resource,
                b.Reference.PostId, b.Reference.Position, b.PassiveImport?.IncomingRevisionKey ?? b.Reference.RevisionKey)));
        MediaAssetReference? asset = binding == null ? null : manifest.FindById(binding.AssetId);
        // Older roots can record the exact original without an occurrence binding.
        for (int offset = 0; asset == null && offset < manifest.Count; offset += 500)
        {
            token.ThrowIfCancellationRequested();
            asset = manifest.GetPage(offset, 500).FirstOrDefault(a => !a.PreviewOnly && a.Sha256 == sha256 && a.Length == variant.ByteLength);
        }
        if (asset == null && evidence == null && binding == null) return null;
        GalleryEntry? original = asset == null ? null : new(new(identity.Resource, manifest.Directory, asset.AssetId),
            manifest, asset, null, evidence?.Metadata, Historical: !asset.IsCurrent, Unassigned: binding == null);
        MediaDerivedRepresentation? poster = original?.Kind == SavedMediaKind.Video
            ? manifest.DerivedRepresentations.FirstOrDefault(d => d.Kind == MediaDerivedKind.VideoPosterPng
                && d.Blob != null && d.SourceVersion.Sha256 == sha256 && IsSlot(d.Parent)) : null;
        return new(original, poster, evidence?.Metadata.Width, evidence?.Metadata.Height,
            binding?.Acceptance.AcceptedAtUtc ?? evidence?.Origin.ImportedAtUtc, binding?.Reference);
    }

    private static MediaConflictPreview? PreferConflictPreview(MediaConflictPreview? previous, MediaConflictPreview? next)
    {
        if (next == null || previous?.Original != null) return previous;
        if (previous == null) return next;
        return next with { Width = next.Width ?? previous.Width, Height = next.Height ?? previous.Height,
            SavedAt = next.SavedAt ?? previous.SavedAt };
    }

    // The user decision is recorded in the archive ledger only. It never changes the active value,
    // favorites, ratings or notes; Discard reclaims nothing until the cleanup path removes unreferenced bytes.
    internal async Task<MediaConflictActionOutcome> DecideMediaConflictAsync(string id, MediaConflictUserAction action,
        CancellationToken token)
    {
        EnsureReady();
        if (action == MediaConflictUserAction.Promote)
        {
            // Promote writes a new immutable root and records the decision in one transaction; the active
            // bytes, favorites, ratings and notes of the slot are never rewritten.
            MediaPromoteResult promoted = await _content.Catalog.PromoteMediaConflictAsync(id, new MeowChan.Storage.MediaStore(), token)
                .ConfigureAwait(false);
            return promoted.Status switch
            {
                MediaPromoteStatus.Promoted => MediaConflictActionOutcome.Applied,
                MediaPromoteStatus.AlreadyPromoted => MediaConflictActionOutcome.AlreadyApplied,
                MediaPromoteStatus.Missing => MediaConflictActionOutcome.Missing,
                MediaPromoteStatus.NotAllowed => MediaConflictActionOutcome.NotAllowed,
                _ => MediaConflictActionOutcome.Unavailable // alternative bytes gone or the slot changed meanwhile
            };
        }
        NativeMediaConflictResolutionStatus status = action switch
        {
            MediaConflictUserAction.Keep => NativeMediaConflictResolutionStatus.Kept,
            MediaConflictUserAction.Discard => NativeMediaConflictResolutionStatus.Discarded,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        ArchiveSql.MediaConflictDecisionOutcome outcome = await _content.Catalog
            .DecideMediaConflictAsync(id, status, DateTimeOffset.UtcNow, token).ConfigureAwait(false);
        return outcome switch
        {
            ArchiveSql.MediaConflictDecisionOutcome.Applied => MediaConflictActionOutcome.Applied,
            ArchiveSql.MediaConflictDecisionOutcome.AlreadyApplied => MediaConflictActionOutcome.AlreadyApplied,
            ArchiveSql.MediaConflictDecisionOutcome.Missing => MediaConflictActionOutcome.Missing,
            _ => MediaConflictActionOutcome.NotAllowed
        };
    }

    // Reclaiming frees whole unreferenced alternative roots of operations whose conflicts are all decided.
    // It never touches ledger rows, active bytes, favorites, ratings or notes.
    internal async Task<MeowChan.Archive.MediaReclaimSummary> PreviewMediaReclaimAsync(CancellationToken token)
    {
        EnsureReady();
        var summary = await _content.Catalog.PreviewMediaReclaimAsync(token).ConfigureAwait(false);
        return summary;
    }

    internal async Task<MeowChan.Archive.MediaReclaimSummary> ReclaimMediaAsync(CancellationToken token)
    {
        EnsureReady();
        var summary = await _content.Catalog.ReclaimMediaAsync(new MeowChan.Storage.MediaStore(), token).ConfigureAwait(false);
        return summary;
    }

    private static MediaConflictUserStatus MapStatus(NativeMediaConflictResolutionStatus status) => status switch
    {
        NativeMediaConflictResolutionStatus.Kept => MediaConflictUserStatus.Kept,
        NativeMediaConflictResolutionStatus.Discarded => MediaConflictUserStatus.Discarded,
        NativeMediaConflictResolutionStatus.Promoted => MediaConflictUserStatus.Promoted,
        _ => MediaConflictUserStatus.Open
    };
}
