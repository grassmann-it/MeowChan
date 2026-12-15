using System;
using System.Collections.Generic;
using System.Net;
using System.Linq;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan;

/// <summary>A canonical provider/board/thread identity, independent of display names.</summary>
public sealed record ResourceId(string Source, string Board, string? Thread = null);

public enum FailureKind { Http, Network, Timeout, InvalidData, Storage, Unknown }

/// <summary>
/// A machine-readable failure category with a human-readable diagnostic.
/// Optional evidence describes the current observation; it is not added to durable work state.
/// </summary>
public sealed record FailureInfo(FailureKind Kind, string Message, HttpStatusCode? HttpStatusCode = null)
{
    /// <summary>Optional producer-supplied code, for display only; not retry or action authority.</summary>
    public string? DiagnosticCode { get; init; }

    /// <summary>Optional reported retry time, not a scheduling instruction.</summary>
    public DateTimeOffset? RetryAt { get; init; }

    /// <summary>Optional typed transport evidence, not a measured phase or a remote root cause.</summary>
    public FailureNetworkStage? NetworkStage { get; init; }

    internal static FailureInfo FromException(Exception exception, bool media)
    {
        // Retain the existing call shape, but a media operation can fail while reading
        // the network OR writing storage. The flag alone cannot establish an I/O cause.
        FailureInfo failure = FailureDiagnostics.FromException(exception);
        return media && failure.DiagnosticCode == FailureDiagnostics.ResponseEndedCode
            ? failure with { Message = string.Empty } : failure;
    }
}

/// <summary>Copied state for one resource. Queue counts describe actual waiting and occupied worker slots.</summary>
public sealed record ThreadSnapshot(ResourceId Id, string Url, string Title, string DownloadDirectory,
    ThreadActivity Activity, ThreadSourceState SourceState, RequestPolicyProgress? RequestProgress,
    int KnownMedia, int CompletedMedia, IReadOnlyDictionary<string, FailureInfo> MediaFailures,
    FailureInfo? LastCheckFailure, DownloadCounts Downloads)
{
    /// <summary>Null for legacy providers without capture/selection support.</summary>
    public Archive.ThreadContentStatus? Content { get; init; }
    public ThreadWorkSnapshot? Work { get; init; }
    internal Boards.Base.ThreadEndgame? Endgame { get; init; }
    internal ThreadTitleSource? DisplayTitleSource { get; init; }
    /// <summary>The latest completed source check observed by this live watch.</summary>
    internal DateTimeOffset? LastCheckAtUtc { get; init; }
    /// <summary>The monitor's next automatic check, set once per check end; null when it is not scheduled.</summary>
    internal DateTimeOffset? NextCheckAtUtc { get; init; }
    public int SelectedMedia => Math.Max(0, KnownMedia - (Content?.ExcludedMedia ?? 0));
}

internal sealed record ThreadTitleSource(string Subject, string OpeningText, string OpeningTextWithSpoilers);

/// <summary>Durable source, intent, and media work, also available after automatic completion.</summary>
public sealed record ThreadWorkSnapshot(string Url, WorkIntent Intent, ThreadSourceStateValue Source,
    DateTimeOffset? EndObservedAt, bool CapturePending, IReadOnlyList<MediaWork> Media)
{
    public bool ArchiveOnce { get; init; }
    public DateTimeOffset? Deadline => EndObservedAt?.AddHours(12);
    public int SavedMedia => Counts.Saved;
    public int MissingMedia => Math.Max(0, Counts.ActiveMedia - Counts.Saved);
    /// <summary>Media that need the user (intervention or expired).</summary>
    public int ErrorMedia => Counts.Errors;
    internal int ActiveMediaCount => Counts.ActiveMedia;
    internal int WaitingMedia => Counts.Waiting;
    internal int SavedOriginals => Counts.SavedOriginals;
    internal int SavedArchivePreviews => Counts.SavedArchivePreviews;
    internal int ArchivedMissingOriginals => Counts.ArchivedMissingOriginals;
    internal bool HasArchivePreviewFallbacks => Source == ThreadSourceStateValue.Archived && Counts.SavedArchivePreviews > 0;
    internal bool IsArchivedThumbnailsOnly => Source == ThreadSourceStateValue.Archived && Counts.SavedArchivePreviews > 0 && Counts.SavedOriginals == 0;
    internal bool HasArchivedOriginalsMissing => Counts.ArchivedMissingOriginals > 0;
    internal int UnconfirmedTargets => Counts.Unconfirmed;
    internal bool NeedsStorageCheck => Counts.NeedsStorageCheck;
    internal bool HasStorageCandidates => Counts.HasStorageCandidates || Intent == WorkIntent.Repairing && Counts.NeedsStorageCheck;
    public DateTimeOffset? NextDueAt => Counts.NextDue;

    // P-055: rows, sorting, tooltips and the header read these counts many times per frame. They are computed once per
    // immutable media list. The cache is keyed by the list instance (not a field), so record equality and `with`
    // copies stay exactly as before: a copy with another media list gets its own counts.
    private sealed record MediaCounts(int ActiveMedia, int Saved, int Errors, int Unconfirmed, int Waiting, DateTimeOffset? NextDue,
        bool HasStorageCandidates, bool NeedsStorageCheck, int SavedOriginals, int SavedArchivePreviews, int ArchivedMissingOriginals);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<MediaWork>, MediaCounts> CountCache = new();
    private MediaCounts Counts => CountCache.GetValue(Media, static media =>
    {
        HashSet<string>? previewCovered = null;
        foreach (MediaWork item in media)
        {
            if (Storage.ArchivePreviewMedia.IsPreviewVariant(item.Variant) && item.Status != MediaWorkStatus.Excluded)
                (previewCovered ??= new HashSet<string>(StringComparer.Ordinal)).Add(item.MediaIdentifier);
        }
        int activeMedia = 0, saved = 0, errors = 0, unconfirmed = 0, waiting = 0;
        int savedOriginals = 0, savedArchivePreviews = 0, archivedMissingOriginals = 0;
        bool hasStorageCandidates = false, needsStorageCheck = false;
        DateTimeOffset? next = null;
        foreach (MediaWork item in media)
        {
            bool isArchivePreview = Storage.ArchivePreviewMedia.IsPreviewVariant(item.Variant);
            if (isArchivePreview && item.Status == MediaWorkStatus.Excluded) continue;
            bool isArchivedMissingOriginal = !isArchivePreview
                && item.Status == MediaWorkStatus.Expired
                && item.FailureReason == MediaWorkFailureReason.ArchivedOriginalMissing;
            if (isArchivedMissingOriginal) archivedMissingOriginals++;
            if (isArchivedMissingOriginal && previewCovered != null && previewCovered.Contains(item.MediaIdentifier))
                continue;
            activeMedia++;
            needsStorageCheck |= item.NeedsStorageCheck;
            hasStorageCandidates |= item.IsStorageConfirmationCandidate;
            if (item.RequiresTargetConfirmation)
            {
                unconfirmed++;
                errors++;
                continue;
            }
            if (item.Status == MediaWorkStatus.Succeeded)
            {
                saved++;
                if (isArchivePreview) savedArchivePreviews++;
                else savedOriginals++;
            }
            else if (item.Status is MediaWorkStatus.NeedsIntervention or MediaWorkStatus.Expired) errors++;
            if (item.Status == MediaWorkStatus.Waiting)
            {
                waiting++;
                if (item.DueAt is { } due && (next == null || due < next)) next = due;
            }
        }
        return new MediaCounts(activeMedia, saved, errors, unconfirmed, waiting, next, hasStorageCandidates, needsStorageCheck,
            savedOriginals, savedArchivePreviews, archivedMissingOriginals);
    });
}

public sealed record BoardSnapshot(ResourceId Id, string Url, string Name, string DownloadDirectory,
    RequestPolicyProgress? RequestProgress, FailureInfo? LastCheckFailure);

/// <summary>
/// Defensive state copies. Membership, each resource and the queue are captured coherently;
/// independent workers are not paused to create a global transaction. Warnings retain the latest 32 entries.
/// </summary>
public sealed record DownloadSessionSnapshot(IReadOnlyList<ThreadSnapshot> Threads,
    IReadOnlyList<BoardSnapshot> Boards, bool IsStopping, IReadOnlyList<string> Warnings)
{
    public bool IsPaused { get; init; }
}

/// <summary>Read-only membership capture retaining exact resource handles alongside defensive state copies.</summary>
public sealed record RegistryView(IReadOnlyDictionary<IThread, ThreadSnapshot> Threads,
    IReadOnlyDictionary<IBoard, BoardSnapshot> Boards, bool IsStopping, IReadOnlyList<string> Warnings)
{
    public bool IsPaused { get; init; }
}
