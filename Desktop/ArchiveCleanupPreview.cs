using System;
using System.Collections.Generic;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal enum ArchiveCleanupEligibility { Candidate, Protected, Active, Kept, Unknown }
internal enum ArchiveCleanupReason
{
    ThreadFavorite, MediaFavorite, MediaRating, PostBookmark, ReaderGroup, ReadingPosition, OpenView,
    ActiveWatch, PendingWork, SharedDirectory, MediaUnknown, ProtectionUnknown, WorkUnknown,
    MoreThanTwoAssets, EvidenceChanged, CatalogChanged, RecycleReservation,
    // Appended so existing numeric values and their ordering stay unchanged.
    PrivateTag, GalleryMetadata, MediaLabel, OpenTagQueue, MediaPerson, MediaAlbum
}

internal sealed record ArchiveCleanupStorageAnchor(ResourceId Thread, string Directory,
    string ManifestGeneration, MediaAssetReference Asset, string ParentFingerprint);

internal sealed record ArchiveCleanupDirectoryEvidence(string Directory, string? ManifestGeneration,
    IReadOnlyList<MediaAssetReference> Assets, long VerifiedBytes, bool Missing,
    ArchiveCleanupStorageAnchor? StorageAnchor, string Fingerprint, string? Error)
{
    public bool RecycleReserved { get; init; }

    // Generation and verified asset fields already participate in the cleanup evidence token.
    [System.Text.Json.Serialization.JsonIgnore]
    public MediaAssetSnapshot? Manifest { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal ArchiveCleanupJournal? Journal { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlySet<string>? RemovedPaths { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal RegularProfileFileIdentity? StagedIdentity { get; init; }

    internal bool IsPresent(string path) => RemovedPaths?.Contains(path) != true;
}

internal sealed record ArchiveCleanupMediaEvidence(int? SavedAssetCount, long VerifiedBytes,
    IReadOnlyList<ArchiveCleanupDirectoryEvidence> Directories, string EvidenceToken, string? Error);

internal sealed record ArchiveCleanupAlbumWitness(MediaAlbumMemberKey Key, ResourceId Thread,
    string Directory, string Path, string Fingerprint);

internal sealed record ArchiveCleanupPreviewRow(ArchiveThreadSummary Summary, ArchiveCleanupMediaEvidence Media,
    ArchiveCleanupEligibility Eligibility, IReadOnlyList<ArchiveCleanupReason> Reasons, string EvidenceToken)
{
    internal IReadOnlyList<ArchiveCleanupAlbumWitness> AlbumWitnesses { get; init; } = [];
    public ResourceId Id => Summary.Id;
    public string Title => Summary.Title;
    public int PostCount => Summary.PostCount;
}

/// <summary>Frozen complete-profile evidence. It is never itself permission to delete.</summary>
internal sealed record ArchiveCleanupPreview(string ProfileBinding, int PolicyVersion,
    IReadOnlyList<ArchiveCleanupPreviewRow> Rows, IReadOnlyList<ResourceId> OpenThreadIds,
    string EvidenceToken, string ProtectionToken, string WorkToken, bool Complete, bool IsStale,
    IReadOnlyList<string> Errors)
{
    internal IReadOnlyCollection<MediaAlbumMemberKey> AlbumMembers { get; init; } = [];
    internal string MediaAnnotationsProof { get; init; } = string.Empty;
    public const int MaximumSavedAssets = 2;
}
