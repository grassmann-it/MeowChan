using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal enum PrivateTagLoadState { Ready, Unavailable }
// Unavailable never supplies an empty replacement vocabulary; callers must require Ready.
internal sealed record PrivateTagLoadSnapshot(PrivateTagLoadState State,
    PrivateTagStoreSnapshot? Snapshot, string? Error);

/// <summary>
/// Working-block limits for batched archive media-directory reads (start-up tag reconciliation and favorite
/// resolution). Each block uses <see cref="ArchiveReader.GetMediaDirectoriesBatchAsync"/>, whose SQL helper
/// chunks at <see cref="SqlChunkThreads"/> distinct thread IDs per statement.
/// </summary>
internal sealed class ArchiveDirectoryBatchLimits
{
    internal const int SqlChunkThreads = 300;
    internal const int DefaultBlockThreads = 900;
    internal const int MinimumBlockThreads = 1;
    internal const int MaximumBlockThreads = 3000;

    internal static ArchiveDirectoryBatchLimits Default { get; } = new();

    internal ArchiveDirectoryBatchLimits(int blockThreads = DefaultBlockThreads) =>
        BlockThreads = Math.Clamp(blockThreads, MinimumBlockThreads, MaximumBlockThreads);

    internal int BlockThreads { get; }

    internal static int StatementCount(int distinctThreads) =>
        distinctThreads <= 0 ? 0 : ((distinctThreads - 1) / SqlChunkThreads) + 1;
}

/// <summary>
/// Host commands for the profile's own tags (contract: private-tag-store-v1). Every mutation is an
/// admitted interactive command; reads are passive. Names never enter diagnostics targets.
/// </summary>
internal sealed partial class DesktopSessionHost
{
    private readonly object _privateTagsSync = new();
    private PrivateTagStore? _privateTagStore;
    private SavedFilterStore? _savedFilterStore;
    // Write limits from Settings, shared by every tag store instance of this profile (including media tag carry-over).
    private readonly PrivateTagLimits _privateTagLimits = new();
    private PrivateTagLoadSnapshot _publishedPrivateTags = new(PrivateTagLoadState.Unavailable, null, "Private tags are loading.");
    private bool _passiveMetadataInitialized;
    private long _privateTagDiskReads;
    private ArchiveDirectoryBatchLimits _archiveDirectoryBatchLimits = ArchiveDirectoryBatchLimits.Default;
    private long _archiveDirectoryBatchCalls;
    private long _archiveDirectoryBatchSelects;
    private long _archiveDirectorySingleCalls;
    private long _mediaTagReconcileThreads;

    internal long PrivateTagDiskReadsForTests => Interlocked.Read(ref _privateTagDiskReads);
    internal ArchiveDirectoryBatchLimits ArchiveDirectoryBatchLimits
    {
        get => Volatile.Read(ref _archiveDirectoryBatchLimits);
        set => Volatile.Write(ref _archiveDirectoryBatchLimits, value ?? ArchiveDirectoryBatchLimits.Default);
    }
    internal long ArchiveDirectoryBatchCallsForTests => Interlocked.Read(ref _archiveDirectoryBatchCalls);
    internal long ArchiveDirectoryBatchSelectsForTests => Interlocked.Read(ref _archiveDirectoryBatchSelects);
    internal long ArchiveDirectorySingleCallsForTests => Interlocked.Read(ref _archiveDirectorySingleCalls);
    internal long MediaTagReconcileThreadsForTests => Interlocked.Read(ref _mediaTagReconcileThreads);
    internal Func<ArchiveReader, IReadOnlyList<ResourceId>, CancellationToken,
        Task<IReadOnlyDictionary<ResourceId, IReadOnlyList<string>>>>? ArchiveMediaDirectoriesBatchForTests { get; set; }
    internal Func<ArchiveReader, ResourceId, CancellationToken, Task<IReadOnlyList<string>>>? ArchiveMediaDirectoriesSingleForTests { get; set; }

    /// <summary>Hands the configured own-tag limits (Settings, validated by <see cref="Config.Validate"/>) to the stores.</summary>
    private void ApplyPrivateTagLimits()
    {
        _privateTagLimits.TagLimit = Config.PrivateTagLimit;
        _privateTagLimits.DocumentLimitBytes = (long)Config.PrivateTagFileLimitMiB * 1024 * 1024;
        _privateTagLimits.CustomKindLimit = Config.PrivateTagCustomKindLimit;
        _privateTagLimits.MaximumParentsPerTag = Config.PrivateTagParentLimit;
        lock (_privateTagsSync)
            if (_savedFilterStore is { } saved) saved.MaximumSavedFilters = Config.SavedMediaFilterLimit;
    }

    /// <summary>The own-tag write limits the profile's tag store currently enforces (diagnostics, tests).</summary>
    internal (int Tags, long DocumentBytes) PrivateTagLimitValues => (_privateTagLimits.TagLimit, _privateTagLimits.DocumentLimitBytes);

    private PrivateTagStore EnsurePrivateTagStore()
    {
        lock (_privateTagsSync) return _privateTagStore ??= new(_profileLease.ProfileDirectory, _profileLease, _privateTagLimits);
    }

    private SavedFilterStore EnsureSavedFilterStore()
    {
        lock (_privateTagsSync)
            return _savedFilterStore ??= new(_profileLease.ProfileDirectory, _profileLease)
            {
                MaximumSavedFilters = Config.SavedMediaFilterLimit
            };
    }

    internal SavedFilterSnapshot GetSavedFilters() => EnsureSavedFilterStore().Load();

    internal Task<SavedFilterSnapshot> SaveMediaFilterAsync(string name, string queryText, bool anyTags,
        CancellationToken token = default) => RunInteractiveWithAdmissionAsync(nameof(SaveMediaFilterAsync), "filter",
        admission => Task.Run(() => EnsureSavedFilterStore().SaveAdmitted(name, queryText, anyTags, admission, token), token));

    internal Task<SavedFilterSnapshot> DeleteMediaFilterAsync(Guid id,
        CancellationToken token = default) => RunInteractiveWithAdmissionAsync(nameof(DeleteMediaFilterAsync), id.ToString("D"),
        admission => Task.Run(() => EnsureSavedFilterStore().DeleteAdmitted(id, admission, token), token));

    private void AdoptRelocatedPrivateTags(PrivateTagStoreSnapshot snapshot)
    {
        lock (_privateTagsSync)
        {
            if (_publishedPrivateTags.Snapshot is not { } current || snapshot.Revision >= current.Revision)
                Volatile.Write(ref _publishedPrivateTags, new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, snapshot, null));
        }
        SignalChanged();
    }

    /// <summary>Last committed or revalidated view; never touches the disk.</summary>
    internal PrivateTagLoadSnapshot GetPublishedPrivateTagSnapshot() => Volatile.Read(ref _publishedPrivateTags);

    /// <summary>Revalidates the complete on-disk tag index.</summary>
    internal PrivateTagLoadSnapshot GetPrivateTagSnapshot()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_privateTagsSync)
        {
            Interlocked.Increment(ref _privateTagDiskReads);
            try
            {
                _privateTagStore ??= new(_profileLease.ProfileDirectory, _profileLease, _privateTagLimits);
                var published = new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, _privateTagStore.ReadSnapshot(), null);
                Volatile.Write(ref _publishedPrivateTags, published);
                return published;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                var unavailable = new PrivateTagLoadSnapshot(PrivateTagLoadState.Unavailable, null, error.Message);
                Volatile.Write(ref _publishedPrivateTags, unavailable);
                return unavailable;
            }
        }
    }

    /// <summary>Creates a tag or returns the existing tag with the same comparison key.</summary>
    internal Task<PrivateTagCommit> DefinePrivateTagAsync(string name, CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(DefinePrivateTagAsync), "definition",
            admission => MutatePrivateTagsAsync(store => store.DefineAdmitted(name, admission, null, token), token));

    internal Task<PrivateTagCommit> DefinePrivateTagWithKindAsync(string name, PrivateTagKind kind, long expectedRevision,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(DefinePrivateTagWithKindAsync), "definition",
            admission => MutatePrivateTagsAsync(store => store.DefineWithKindAdmitted(name, kind, admission, expectedRevision, token), token));

    internal Task<PrivateTagCommit> SetPrivateTagKindAsync(TagId tag, PrivateTagKind kind, long expectedRevision,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(SetPrivateTagKindAsync), "tag kind",
            admission => MutatePrivateTagsAsync(store => store.SetKindAdmitted(tag, kind, admission, expectedRevision, token), token));

    internal async Task<(PrivateTagKind Id, PrivateTagStoreSnapshot Snapshot)> CreatePrivateTagKindAsync(string name,
        long expectedRevision, CancellationToken token = default)
    {
        PrivateTagKind id = default;
        PrivateTagCommit commit = await RunInteractiveWithAdmissionAsync(nameof(CreatePrivateTagKindAsync), "custom kind",
            admission => MutatePrivateTagsAsync(store =>
            {
                var created = store.CreateCustomKindAdmitted(name, admission, expectedRevision, token);
                id = created.Id;
                return created.Commit;
            }, token)).ConfigureAwait(false);
        return (id, commit.Snapshot);
    }

    internal Task<PrivateTagCommit> RenamePrivateTagKindAsync(PrivateTagKind kind, string name, long expectedRevision,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(RenamePrivateTagKindAsync), "custom kind",
            admission => MutatePrivateTagsAsync(store => store.RenameCustomKindAdmitted(kind, name, admission, expectedRevision, token), token));

    internal Task<PrivateTagCommit> RenamePrivateTagAsync(TagId tag, string name, long expectedRevision,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(RenamePrivateTagAsync), tag.Value.ToString("N"),
            admission => MutatePrivateTagsAsync(store => store.RenameAdmitted(tag, name, admission, expectedRevision, token), token));

    internal Task<PrivateTagCommit> AddPrivateTagParentAsync(TagId child, TagId parent, long expectedRevision,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(AddPrivateTagParentAsync), child.Value.ToString("N"),
            admission => MutatePrivateTagsAsync(store => store.AddParentAdmitted(child, parent, admission, expectedRevision, token), token));

    internal Task<PrivateTagCommit> RemovePrivateTagParentAsync(TagId child, TagId parent, long expectedRevision,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(RemovePrivateTagParentAsync), child.Value.ToString("N"),
            admission => MutatePrivateTagsAsync(store => store.RemoveParentAdmitted(child, parent, admission, expectedRevision, token), token));

    /// <summary>Idempotent thread membership; media of the thread are not tagged.</summary>
    internal Task<PrivateTagCommit> SetThreadTagAsync(TagId tag, ResourceId thread, bool assigned,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(SetThreadTagAsync), tag.Value.ToString("N") + " " + thread,
            admission => MutatePrivateTagsAsync(store => store.SetThreadAdmitted(tag, thread, assigned, admission, null, token), token));

    internal Task<PrivateTagCommit> DefineAndSetGalleryThreadTagAsync(ResourceId thread, string name, Func<bool> allowsWrite,
        CancellationToken token) => MutateGalleryThreadTagsAsync(thread, allowsWrite,
            (store, admission) => store.DefineAndSetThreadAdmitted(name, thread, admission, token), token);

    internal Task<PrivateTagCommit> RemoveGalleryThreadTagAsync(ResourceId thread, TagId tag, Func<bool> allowsWrite,
        CancellationToken token) => MutateGalleryThreadTagsAsync(thread, allowsWrite,
            (store, admission) => store.SetThreadAdmitted(tag, thread, false, admission, null, token), token);

    private Task<PrivateTagCommit> MutateGalleryThreadTagsAsync(ResourceId thread, Func<bool> allowsWrite,
        Func<PrivateTagStore, ProfileAdmissionToken, PrivateTagCommit> change, CancellationToken token)
        => RunInteractiveWithAdmissionAsync("gallery.thread-tags", thread.ToString(),
            admission => MutatePrivateTagsAsync(store => _profileLease.RunExclusive(() =>
            {
                // Hold the profile lease through the check and the write. The gallery may
                // still show its old list while the new content boundary is being loaded.
                if (!AllowsLocalMediaThread(thread) || !allowsWrite())
                    throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                token.ThrowIfCancellationRequested();
                return change(store, admission);
            }), token));

    /// <summary>Idempotent membership of one exact media version.</summary>
    internal Task<PrivateTagCommit> SetMediaTagAsync(TagId tag, PrivateMediaTagTarget target, bool assigned,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(SetMediaTagAsync),
            tag.Value.ToString("N") + " " + target?.Reference.RevisionKey + " " + target?.Role,
            admission => MutatePrivateTagsAsync(store => store.SetMediaAdmitted(tag, target, assigned, admission, null, token), token));

    /// <summary>
    /// One tag on several exact media versions as a single admitted write: all or none. With an expected
    /// revision the write is refused (stale) if the tags changed since the caller looked.
    /// </summary>
    internal Task<PrivateTagCommit> SetMediaTagsAsync(TagId tag, IReadOnlyList<PrivateMediaTagTarget> targets, bool assigned,
        long? expectedRevision = null, CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(SetMediaTagsAsync), tag.Value.ToString("N") + " " + targets?.Count + " media",
            admission => MutatePrivateTagsAsync(store => store.SetMediaBatchAdmitted(tag, targets!, assigned, admission, expectedRevision, token), token));

    /// <summary>
    /// One tag on media subjects (bound versions and/or loose local files) as a single admitted write: all or none.
    /// Before an add, every local subject is revalidated against the catalog and its manifest and its bytes are hashed,
    /// inside the command section, so neither a frozen view nor a cache authorizes a write and a concurrent permanent
    /// deletion cannot interleave. A failed revalidation rejects the whole write as TargetUnavailable. Removal needs no
    /// file: an orphaned assignment stays removable.
    /// </summary>
    internal Task<PrivateTagCommit> SetMediaSubjectTagsAsync(TagId tag, IReadOnlyList<MediaTagSubject> subjects, bool assigned,
        long? expectedRevision = null, CancellationToken token = default) =>
        SetMediaSubjectTagsAsync(tag, subjects, assigned, expectedRevision, null, token);

    private Task<PrivateTagCommit> SetMediaSubjectTagsAsync(TagId tag, IReadOnlyList<MediaTagSubject> subjects, bool assigned,
        long? expectedRevision, Func<IReadOnlyList<MediaTagSubject>, bool>? allowsWrite, CancellationToken token)
    {
        MediaTagSubject[] frozen = (subjects ?? throw new ArgumentNullException(nameof(subjects))).ToArray();
        return RunInteractiveWithAdmissionAsync(nameof(SetMediaSubjectTagsAsync), tag.Value.ToString("N") + " " + SubjectKey(frozen),
            admission => MutatePrivateTagsAsync(store => WriteAllowedMediaSubjects(frozen, allowsWrite,
                () => store.SetMediaSubjectsAdmitted(tag, frozen, assigned, admission, expectedRevision, token)),
                token, assigned ? ct => RevalidateLocalSubjectsAsync(frozen, ct) : null));
    }

    internal Task<PrivateTagCommit> SetMediaSubjectTagAsync(TagId tag, MediaTagSubject subject, bool assigned,
        CancellationToken token = default) => SetMediaSubjectTagsAsync(tag, new[] { subject }, assigned, null, token);

    /// <summary>
    /// Several tags on one media subject as a single admitted write: all or none. Before an add, a local subject is revalidated
    /// against the catalog and its manifest and its bytes are hashed, exactly like <see cref="SetMediaSubjectTagsAsync"/>.
    /// </summary>
    internal Task<PrivateTagCommit> SetMediaSubjectTagSetAsync(IReadOnlyList<TagId> tags, MediaTagSubject subject, bool assigned,
        long? expectedRevision = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(subject);
        TagId[] ids = tags.ToArray();
        MediaTagSubject[] frozen = { subject };
        return RunInteractiveWithAdmissionAsync(nameof(SetMediaSubjectTagSetAsync), ids.Length + " tags " + SubjectKey(frozen),
            admission => MutatePrivateTagsAsync(store => store.SetSubjectTagsAdmitted(ids, subject, assigned, admission, expectedRevision, token),
                token, assigned ? ct => RevalidateLocalSubjectsAsync(frozen, ct) : null));
    }

    /// <summary>Create-or-get by name and assign to the subjects in ONE admitted write (no stray new tag on failure).</summary>
    internal Task<PrivateTagCommit> DefineAndSetMediaSubjectTagsAsync(string name, IReadOnlyList<MediaTagSubject> subjects,
        long? expectedRevision = null, CancellationToken token = default) =>
        DefineAndSetMediaSubjectTagsAsync(name, subjects, expectedRevision, null, token);

    private Task<PrivateTagCommit> DefineAndSetMediaSubjectTagsAsync(string name, IReadOnlyList<MediaTagSubject> subjects,
        long? expectedRevision, Func<IReadOnlyList<MediaTagSubject>, bool>? allowsWrite, CancellationToken token)
    {
        MediaTagSubject[] frozen = (subjects ?? throw new ArgumentNullException(nameof(subjects))).ToArray();
        return RunInteractiveWithAdmissionAsync(nameof(DefineAndSetMediaSubjectTagsAsync), "definition " + SubjectKey(frozen),
            admission => MutatePrivateTagsAsync(store => WriteAllowedMediaSubjects(frozen, allowsWrite,
                () => store.DefineAndSetMediaSubjectsAdmitted(name, frozen, admission, expectedRevision, token)),
                token, ct => RevalidateLocalSubjectsAsync(frozen, ct)));
    }

    internal MediaSelectionTagServices SelectionTagServices(Func<IReadOnlyList<MediaTagSubject>, bool>? allowsWrite = null) =>
        new(GetPublishedPrivateTagSnapshot,
            (name, subjects, revision, token) => DefineAndSetMediaSubjectTagsAsync(name, subjects, revision, allowsWrite, token),
            (tag, subjects, assigned, revision, token) => SetMediaSubjectTagsAsync(tag, subjects, assigned, revision, allowsWrite, token),
            allowsWrite, this, AddMediaTagEntryAsync, UndoMediaTagEntryAsync);

    private PrivateTagCommit WriteAllowedMediaSubjects(IReadOnlyList<MediaTagSubject> subjects,
        Func<IReadOnlyList<MediaTagSubject>, bool>? allowsWrite, Func<PrivateTagCommit> write)
    {
        if (allowsWrite == null) return write();
        return _profileLease.RunExclusive(() =>
        {
            if (!allowsWrite(subjects)) throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
            return write();
        });
    }

    /// <summary>
    /// "Apply tags to a media set": create-or-get every named tag and assign all of them to the subjects in ONE admitted,
    /// atomic tag-store write after ONE verification pass over the subjects (each local file is checked and hashed once,
    /// independent of the number of tags). A rejection (tag limit, failed verification, stale registration) writes nothing.
    /// </summary>
    internal Task<PrivateTagCommit> DefineAndSetMediaSubjectTagBatchAsync(IReadOnlyList<string> names,
        IReadOnlyList<MediaTagSubject> subjects, long? expectedRevision = null, CancellationToken token = default,
        Func<IReadOnlyList<MediaTagSubject>, bool>? allowsWrite = null)
    {
        string[] tags = (names ?? throw new ArgumentNullException(nameof(names))).ToArray();
        MediaTagSubject[] frozen = (subjects ?? throw new ArgumentNullException(nameof(subjects))).ToArray();
        return RunInteractiveWithAdmissionAsync(nameof(DefineAndSetMediaSubjectTagBatchAsync), tags.Length + " tags " + SubjectKey(frozen),
            admission => MutatePrivateTagsAsync(store => WriteAllowedMediaSubjects(frozen, allowsWrite,
                () => store.DefineAndSetMediaSubjectsBatchAdmitted(tags, frozen, admission, expectedRevision, token)),
                token, ct => RevalidateLocalSubjectsAsync(frozen, ct)));
    }

    internal Task<PrivateTagCommit> DefineAndSetMediaSubjectTagAsync(string name, MediaTagSubject subject,
        CancellationToken token = default) => DefineAndSetMediaSubjectTagsAsync(name, new[] { subject }, null, token);

    /// <summary>Test seam: replaces the catalog/manifest revalidation of local subjects before an add.</summary>
    internal Func<IReadOnlyList<LocalMediaObservation>, CancellationToken, Task<IReadOnlyList<LocalMediaCheck>>>? LocalMediaChecksForTests { get; set; }
    internal Func<string, CancellationToken, Task<MediaAssetSnapshot>>? OpenLocalTagManifestForTests { get; set; }
    internal Action<LocalMediaObservation>? LocalTagOriginalOpenedForTests { get; set; }

    private async Task RevalidateLocalSubjectsAsync(IReadOnlyList<MediaTagSubject> subjects, CancellationToken token)
    {
        LocalMediaObservation[] local = subjects.OfType<MediaTagSubject.Local>().Select(item => item.Observation).Distinct().ToArray();
        if (local.Length == 0) return;
        IReadOnlyList<LocalMediaCheck> checks = LocalMediaChecksForTests is { } seam ? await seam(local, token).ConfigureAwait(false)
            : await LocalMediaTagRevalidation.CheckAsync(local, OpenArchiveReaderAsync, OpenLocalTagManifestForTests ?? OpenMediaManifestAsync,
                verifyBytes: true, token, ReadManualImportCatalog, ReadBooruCatalog, OpenBooruOriginal).ConfigureAwait(false);
        if (checks.Count != local.Length || checks.Any(check => check != LocalMediaCheck.Verified))
            throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);

        FileStream OpenBooruOriginal(LocalMediaObservation observation, Func<FileStream> open)
        {
            // Catalog changes and saved content rules share the profile lease with this original open.
            // Release it before hashing the bytes.
            FileStream stream = _profileLease.RunExclusive(() =>
            {
                if (!BooruMediaIdentity.TryGetPostKey(observation.Locator.Thread, out BooruPostKey post)
                    || ReadBooruCatalog()?.VisiblePost(post) is not { } current
                    || current.LocalAssetId != observation.AssetId
                    || !string.Equals(BooruMediaProjection.DirectoryOf(current), observation.Locator.Directory, StringComparison.Ordinal))
                    throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                token.ThrowIfCancellationRequested();
                return open();
            });
            try { LocalTagOriginalOpenedForTests?.Invoke(observation); return stream; }
            catch { stream.Dispose(); throw; }
        }
    }

    // Diagnostics name the count and kinds only; never paths or file names.
    private static string SubjectKey(IReadOnlyCollection<MediaTagSubject> subjects) =>
        subjects.Count == 1 && subjects.First() is MediaTagSubject.Bound bound
            ? bound.Target.Reference.RevisionKey + " " + bound.Target.Role
            : subjects.Count + " media " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(string.Join("\n", subjects.Select(item => item switch
                {
                    MediaTagSubject.Bound b => "b " + b.Target.Reference.RevisionKey + " " + b.Target.Role,
                    MediaTagSubject.Local l => "l " + l.Observation.Locator.Thread + " " + l.Observation.AssetId,
                    _ => string.Empty
                })))))[..16];

    /// <summary>
    /// Inspects which local media tag assignments no longer reach a loose file (orphans), against a fresh tag snapshot.
    /// Read-only: nothing is repaired, retargeted or removed.
    /// </summary>
    internal async Task<LocalMediaTagInspection?> InspectLocalMediaTagOrphansAsync(CancellationToken token = default)
    {
        PrivateTagStoreSnapshot? snapshot = await Task.Run(() => GetPrivateTagSnapshot().Snapshot, token).ConfigureAwait(false);
        if (snapshot == null) return null;
        return await LocalMediaTagRevalidation.InspectAsync(snapshot, OpenArchiveReaderAsync, OpenMediaManifestAsync, token,
                ReadManualImportCatalog, ReadBooruCatalog)
            .ConfigureAwait(false);
    }

    /// <summary>Removes exactly the given local assignments (orphans) in one write bound to the inspected revision. Tags stay.</summary>
    internal Task<PrivateTagCommit> RemoveLocalMediaTagAssignmentsAsync(IReadOnlyCollection<PrivateLocalMediaTagAssignment> assignments,
        long expectedRevision, CancellationToken token = default)
    {
        PrivateLocalMediaTagAssignment[] frozen = (assignments ?? throw new ArgumentNullException(nameof(assignments))).ToArray();
        return RunInteractiveWithAdmissionAsync(nameof(RemoveLocalMediaTagAssignmentsAsync), "orphans " + frozen.Length,
            admission => MutatePrivateTagsAsync(store => store.RemoveLocalAssignmentsAdmitted(frozen, admission, expectedRevision, token), token));
    }

    /// <summary>Deletes a tag and all of its assignments, bound to the revision the caller confirmed against.</summary>
    internal Task<PrivateTagCommit> DeletePrivateTagAsync(TagId tag, long expectedRevision,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(DeletePrivateTagAsync), tag.Value.ToString("N"),
            admission => MutatePrivateTagsAsync(store => store.DeleteAdmitted(tag, admission, expectedRevision, token), token));

    /// <summary>Deletes several tags and all of their assignments in one write, bound to the revision the caller confirmed against.</summary>
    internal Task<PrivateTagCommit> DeletePrivateTagsAsync(IReadOnlyCollection<TagId> tags, long expectedRevision,
        CancellationToken token = default)
    {
        TagId[] frozen = (tags ?? throw new ArgumentNullException(nameof(tags))).ToArray();
        return RunInteractiveWithAdmissionAsync(nameof(DeletePrivateTagsAsync), frozen.Length + " tags",
            admission => MutatePrivateTagsAsync(store => store.DeleteManyAdmitted(frozen, admission, expectedRevision, token), token));
    }

    /// <summary>
    /// Merges tags into <paramref name="target"/> as ONE admitted write bound to the revision the caller looked at: assignments move,
    /// duplicates collapse, the merged names become aliases. Runs on a worker like every command, so a large library never blocks the UI.
    /// The returned undo is valid until the next tag write.
    /// </summary>
    internal async Task<PrivateTagMergeCommit> MergePrivateTagsAsync(TagId target, IReadOnlyList<TagId> merged, long expectedRevision,
        CancellationToken token = default)
    {
        TagId[] frozen = (merged ?? throw new ArgumentNullException(nameof(merged))).ToArray();
        PrivateTagMergeCommit? result = null;
        await RunInteractiveWithAdmissionAsync(nameof(MergePrivateTagsAsync), target.Value.ToString("N") + " " + frozen.Length + " tags",
            admission => MutatePrivateTagsAsync(store =>
            {
                result = store.MergeAdmitted(target, frozen, admission, expectedRevision, token);
                return result.Commit;
            }, token)).ConfigureAwait(false);
        return result!;
    }

    /// <summary>Takes a merge back in one admitted write; refused as stale once anything else changed the tags.</summary>
    internal Task<PrivateTagCommit> UndoPrivateTagMergeAsync(PrivateTagMergeUndo undo, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(undo);
        return RunInteractiveWithAdmissionAsync(nameof(UndoPrivateTagMergeAsync), undo.Target.Value.ToString("N"),
            admission => MutatePrivateTagsAsync(store => store.UndoMergeAdmitted(undo, admission, token), token));
    }

    /// <summary>Gives a tag another name (alias), bound to the revision the caller looked at.</summary>
    internal Task<PrivateTagCommit> AddPrivateTagAliasAsync(TagId tag, string name, long expectedRevision, CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(AddPrivateTagAliasAsync), tag.Value.ToString("N"),
            admission => MutatePrivateTagsAsync(store => store.AddAliasAdmitted(tag, name, admission, expectedRevision, token), token));

    /// <summary>Removes an alias by name, bound to the revision the caller looked at.</summary>
    internal Task<PrivateTagCommit> RemovePrivateTagAliasAsync(string name, long expectedRevision, CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(RemovePrivateTagAliasAsync), "alias",
            admission => MutatePrivateTagsAsync(store => store.RemoveAliasAdmitted(name, admission, expectedRevision, token), token));

    // Called by the deletion owner while _commands is held, only for actually deleted IDs.
    // The catalog deletions are already committed, so this is not cancelable. Removes thread, bound and local
    // assignments of those threads and their local registrations; tag definitions stay.
    private void CleanupPrivateTags(IReadOnlyCollection<ResourceId> deleted, ProfileAdmissionToken admission, CancellationToken token = default)
    {
        lock (_privateTagsSync)
        {
            _privateTagStore ??= new(_profileLease.ProfileDirectory, _profileLease, _privateTagLimits);
            PrivateTagCommit commit = _privateTagStore.RemoveThreadsAdmitted(deleted, admission, token);
            Volatile.Write(ref _publishedPrivateTags, new(PrivateTagLoadState.Ready, commit.Snapshot, null));
        }
    }

    /// <summary>
    /// Retries the tag cleanup of permanently deleted threads after it failed (for example a damaged backup).
    /// Idempotent: assignments already removed change nothing. Threads reimported meanwhile stay untouched.
    /// Tag definitions stay.
    /// </summary>
    internal Task RetryPrivateTagCleanupAsync(IReadOnlyCollection<ResourceId> frozenIds, CancellationToken token = default)
    {
        ResourceId[] frozen = (frozenIds ?? throw new ArgumentNullException(nameof(frozenIds))).Distinct().ToArray();
        return RunInteractiveWithAdmissionAsync(nameof(RetryPrivateTagCleanupAsync), "profile", async admission =>
        {
            bool removed;
            await _commands.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureReady();
                token.ThrowIfCancellationRequested();
                removed = await Task.Run(() =>
                {
                    lock (_privateTagsSync)
                    {
                        return _profileLease.RunStoreWrite(admission, () =>
                        {
                            IReadOnlyList<ResourceId> absent = _content.Catalog.ReadAbsentThreads(frozen, token);
                            token.ThrowIfCancellationRequested();
                            if (absent.Count == 0) return false;
                            CleanupPrivateTags(absent, admission, token);
                            return true;
                        });
                    }
                }, token).ConfigureAwait(false);
            }
            finally { _commands.Release(); }
            if (removed) SignalChanged();
        });
    }

    private int _privateTagsRefreshState; // 0 = idle, 1 = running, 2 = rerun pending

    /// <summary>
    /// The download queue wrote a media-tag carry-over straight to the tag file (read-modify-write under the
    /// lease, so it cannot overwrite or be overwritten by a host write). Refresh the published view from disk so
    /// the UI shows the carried tags without a restart. Concurrent completions coalesce into one active worker
    /// instead of fanning out ThreadPool tasks that contend on the profile lease.
    /// </summary>
    private void OnMediaTagsCarriedOver()
    {
        if (Interlocked.Exchange(ref _privateTagsRefreshState, 2) != 0) return;
        _ = Task.Run(RunCoalescedPrivateTagRefresh);
    }

    private void RunCoalescedPrivateTagRefresh()
    {
        while (true)
        {
            Interlocked.Exchange(ref _privateTagsRefreshState, 1);
            RefreshPublishedPrivateTagsCore();
            if (Interlocked.CompareExchange(ref _privateTagsRefreshState, 0, 1) == 1) return;
        }
    }

    internal Task RefreshPublishedPrivateTagsAsync() => Task.Run(RefreshPublishedPrivateTagsCore);

    private void RefreshPublishedPrivateTagsCore()
    {
        try
        {
            if (_disposed) return;
            GetMediaPersonSnapshot();
            GetPrivateTagSnapshot();
            SignalChanged();
        }
        catch (ObjectDisposedException) { /* Stopped meanwhile. */ }
        catch (Exception error) { _logger.Debug(error, "Could not refresh the private tag view."); }
    }

    internal ProfileLease ProfileLeaseForTests => _profileLease;

    private Task? _mediaTagReconcile;

    /// <summary>The background reconcile started after Ready; tests await it, shutdown drains it.</summary>
    internal Task MediaTagReconcileForTests => _mediaTagReconcile ?? Task.CompletedTask;

    /// <summary>
    /// Starts the one-time background pass that completes media-tag hand-overs a stop between a media commit and
    /// its tag write may have lost. It never delays start (it begins after Ready) and only reads the manifests of
    /// threads that carry media tags.
    /// </summary>
    private void StartMediaTagReconcile()
        => _mediaTagReconcile ??= Task.Run(() => ReconcileMediaTagKeysAsync(_startupCancellation.Token, reusePublished: true));

    internal Task ReconcileMediaTagKeysAsync(CancellationToken token) =>
        ReconcileMediaTagKeysAsync(token, reusePublished: false);

    private async Task ReconcileMediaTagKeysAsync(CancellationToken token, bool reusePublished)
    {
        try
        {
            using var measurement = MeowChan.Diagnostics.PerformanceDiagnostics.Measure("host.tags.reconcile", epoch: _epoch);
            bool usePublished = reusePublished && Volatile.Read(ref _passiveMetadataInitialized);
            PrivateTagStoreSnapshot? tags = usePublished
                ? GetPublishedPrivateTagSnapshot().Snapshot
                : GetPrivateTagSnapshot().Snapshot;
            MediaPersonSnapshot? persons = usePublished
                ? GetPublishedMediaPersonSnapshot()
                : GetMediaPersonSnapshot();
            var targets = (tags?.MediaAssignments.Select(a => a.Target) ?? [])
                .Concat(persons?.Assignments.Select(a => a.Bound).OfType<PrivateMediaTagTarget>() ?? []).ToArray();
            if (targets.Length == 0) return;
            List<(ResourceId Thread, HashSet<string> Keys)> grouped = GroupReconcileTargetsByThread(targets);
            Interlocked.Add(ref _mediaTagReconcileThreads, grouped.Count);
            ArchiveReader? reader = null;
            IReadOnlyList<MediaTagKeyHandover> pending;
            int runBatchCalls = 0, runBatchSelects = 0, runSingleCalls = 0;
            try
            {
                try { reader = await OpenArchiveReaderAsync(token).ConfigureAwait(false); }
                catch (FileNotFoundException) { /* A profile may keep tags without an archive catalog. */ }
                int blockSize = ArchiveDirectoryBatchLimits.BlockThreads;
                List<MediaTagKeyHandover> collected = new();
                for (int start = 0; start < grouped.Count; start += blockSize)
                {
                    token.ThrowIfCancellationRequested();
                    int count = Math.Min(blockSize, grouped.Count - start);
                    IReadOnlyDictionary<ResourceId, IReadOnlyList<string>>? batchDirectories = null;
                    if (reader != null)
                    {
                        ResourceId[] blockThreads = new ResourceId[count];
                        for (int offset = 0; offset < count; offset++) blockThreads[offset] = grouped[start + offset].Thread;
                        runBatchCalls++;
                        batchDirectories = await TryReadMediaDirectoriesBatchAsync(reader, blockThreads, token).ConfigureAwait(false);
                        if (batchDirectories != null) runBatchSelects += ArchiveDirectoryBatchLimits.StatementCount(count);
                    }
                    for (int offset = 0; offset < count; offset++)
                    {
                        (ResourceId thread, HashSet<string> keys) = grouped[start + offset];
                        collected.AddRange(await MediaTagKeyCarryOver.FindPendingForThreadAsync(thread, keys, (id, ct) =>
                        {
                            if (reader == null)
                                return ct.IsCancellationRequested
                                    ? Task.FromCanceled<IReadOnlyList<string>>(ct)
                                    : Task.FromResult(CombineReconcileMediaDirectories(null, id));
                            if (batchDirectories != null && batchDirectories.TryGetValue(id, out IReadOnlyList<string>? archived))
                                return ct.IsCancellationRequested
                                    ? Task.FromCanceled<IReadOnlyList<string>>(ct)
                                    : Task.FromResult(CombineReconcileMediaDirectories(archived, id));
                            runSingleCalls++;
                            return ResolveReconcileMediaDirectoriesFallbackAsync(reader, id, ct);
                        }, token).ConfigureAwait(false));
                    }
                }
                pending = Array.AsReadOnly(collected.ToArray());
            }
            finally { if (reader != null) await reader.DisposeAsync().ConfigureAwait(false); }
            string directoryOutcome = reader == null ? "no-catalog" : runSingleCalls > 0 ? "fallback" : "batch";
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("host.tags.reconcile.batches", directoryOutcome,
                epoch: _epoch, revision: grouped.Count, value: runBatchCalls);
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("host.tags.reconcile.selects", directoryOutcome,
                epoch: _epoch, revision: grouped.Count, value: runBatchSelects + runSingleCalls);
            if (pending.Count == 0) return;
            await RunInteractiveWithAdmissionAsync("reconcile-media-tags", "profile",
                async admission =>
                {
                    if (persons != null && EnsureMediaPersonStore().CarryAssignments(pending, admission, token))
                    {
                        GetMediaPersonSnapshot();
                        SignalChanged();
                    }
                    if (tags != null)
                        await MutatePrivateTagsAsync(store => store.CarryMediaAssignmentsAdmitted(pending, admission, token), token)
                            .ConfigureAwait(false);
                },
                captureAfter: false).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
            or DesktopSessionBusyException or InvalidOperationException) { /* Stopping or busy: the next start reconciles. */ }
        catch (Exception error) { _logger.Warning(error, "Could not reconcile private media tags."); }
    }

    private static List<(ResourceId Thread, HashSet<string> Keys)> GroupReconcileTargetsByThread(
        IReadOnlyList<PrivateMediaTagTarget> targets)
    {
        List<(ResourceId Thread, HashSet<string> Keys)> ordered = new();
        Dictionary<ResourceId, HashSet<string>> byThread = new();
        for (int index = 0; index < targets.Count; index++)
        {
            PrivateMediaTagTarget target = targets[index];
            ResourceId thread = target.Reference.Resource;
            if (!byThread.TryGetValue(thread, out HashSet<string>? keys))
            {
                keys = new HashSet<string>(StringComparer.Ordinal);
                byThread.Add(thread, keys);
                ordered.Add((thread, keys));
            }
            keys.Add(target.Reference.RevisionKey);
        }
        return ordered;
    }

    private async Task<IReadOnlyDictionary<ResourceId, IReadOnlyList<string>>?> TryReadMediaDirectoriesBatchAsync(
        ArchiveReader reader, IReadOnlyList<ResourceId> threads, CancellationToken token)
    {
        Interlocked.Increment(ref _archiveDirectoryBatchCalls);
        int selects = ArchiveDirectoryBatchLimits.StatementCount(threads.Count);
        try
        {
            IReadOnlyDictionary<ResourceId, IReadOnlyList<string>> result = ArchiveMediaDirectoriesBatchForTests is { } seam
                ? await seam(reader, threads, token).ConfigureAwait(false)
                : await reader.GetMediaDirectoriesBatchAsync(threads, token).ConfigureAwait(false);
            Interlocked.Add(ref _archiveDirectoryBatchSelects, selects);
            return result;
        }
        catch (Exception error) when (!token.IsCancellationRequested
            && error is not OperationCanceledException and not ObjectDisposedException)
        {
            // A batch failure must not discard readable threads in the block; callers fall back per thread.
            return null;
        }
    }

    private Task<IReadOnlyList<string>> ReadMediaDirectoriesSingleAsync(
        ArchiveReader reader, ResourceId thread, CancellationToken token)
    {
        Interlocked.Increment(ref _archiveDirectorySingleCalls);
        return ArchiveMediaDirectoriesSingleForTests is { } seam
            ? seam(reader, thread, token)
            : reader.GetMediaDirectoriesAsync(thread, token);
    }

    private async Task<IReadOnlyList<string>> ResolveReconcileMediaDirectoriesFallbackAsync(
        ArchiveReader reader, ResourceId thread, CancellationToken token)
    {
        IReadOnlyList<string>? archived = null;
        try
        {
            archived = await ReadMediaDirectoriesSingleAsync(reader, thread, token).ConfigureAwait(false);
        }
        catch (Exception error) when (!token.IsCancellationRequested
            && error is ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            // Keep processing other readable threads and the conventional directory on a per-thread catalog failure;
            // IOException, InvalidDataException and UnauthorizedAccessException stay on FindPendingForThreadAsync's path.
        }
        return CombineReconcileMediaDirectories(archived, thread);
    }

    private IReadOnlyList<string> CombineReconcileMediaDirectories(IReadOnlyList<string>? archived, ResourceId thread)
    {
        List<string> directories = archived is { Count: > 0 } ? new(archived.Count + 1) : new(1);
        if (archived != null) directories.AddRange(archived);
        try { directories.Add(StorageLayout.GetThreadDirectory(Config.DownloadPath, thread.Source, thread.Board, thread.Thread!)); }
        catch (ArgumentException) { /* Older provider identities may not use storage-safe segments. */ }
        return directories;
    }

    private async Task<PrivateTagCommit> MutatePrivateTagsAsync(Func<PrivateTagStore, PrivateTagCommit> change,
        CancellationToken token, Func<CancellationToken, Task>? precheck = null)
    {
        await _commands.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureReady();
            // Revalidation runs while the command section is held: a permanent deletion cannot run between it and the write.
            if (precheck != null) await precheck(token).ConfigureAwait(false);
            PrivateTagCommit commit;
            lock (_privateTagsSync)
            {
                token.ThrowIfCancellationRequested();
                _privateTagStore ??= new(_profileLease.ProfileDirectory, _profileLease, _privateTagLimits);
                // A rejected or failed change throws here and leaves the published view untouched.
                commit = change(_privateTagStore);
                Volatile.Write(ref _publishedPrivateTags, new(PrivateTagLoadState.Ready, commit.Snapshot, null));
            }
            if (commit.Changed) SignalChanged();
            return commit;
        }
        finally { _commands.Release(); }
    }
}
