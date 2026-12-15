using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed record MediaPersonOccurrence(MediaTagSubject Subject, string? Directory, string? AssetId)
{
    internal MediaPersonOccurrence Freeze(MediaPersonSnapshot snapshot) =>
        this with { Subject = MediaTagSubjects.Freeze(MediaTagSubjects.WithoutRegistration(Subject), snapshot.LocalRegistry) };

    internal bool Matches(GalleryEntry entry) => Directory == entry.Manifest.Directory && AssetId == entry.Asset.AssetId
        && MediaTagSubjects.Of(entry) == Subject;

    internal IEnumerable<PrivateMediaTagTarget> BoundTargets(ILookup<AttachmentRevisionReference, MediaTagKeyHandover> handovers)
    {
        if (Subject is not MediaTagSubject.Bound bound) yield break;
        yield return bound.Target;
        foreach (MediaTagKeyHandover handover in handovers[bound.Target.Reference])
            if (handover.PredecessorOf(bound.Target) is { } predecessor) yield return predecessor;
    }

    internal LocalMediaTagTarget? LocalTarget(MediaPersonSnapshot snapshot) =>
        Subject is MediaTagSubject.Local local ? snapshot.LocalRegistry.Resolve(local.Observation).Target : null;
}

internal sealed record MediaPersonUndo(MediaPersonCommit Commit, IReadOnlyList<MediaPersonOccurrence> Occurrences)
{
    internal static MediaPersonUndo? For(MediaPersonCommit commit, IReadOnlyList<MediaPersonOccurrence> occurrences)
    {
        MediaPersonAssignment[] delta = commit.Added.Concat(commit.Removed).ToArray();
        if (delta.Length == 0) return null;
        HashSet<PrivateMediaTagTarget> bound = delta.Select(item => item.Bound).OfType<PrivateMediaTagTarget>().ToHashSet();
        HashSet<LocalMediaTagTarget?> local = delta.Where(item => item.Local != null).Select(item => item.Local).ToHashSet();
        var handovers = commit.Handovers.ToLookup(item => item.To);
        return new(commit, occurrences.Where(item => local.Contains(item.LocalTarget(commit.Snapshot))
            || item.BoundTargets(handovers).Any(bound.Contains)).ToArray());
    }

    internal bool CoversDelta(IReadOnlyCollection<MediaTagKeyHandover> freshHandovers)
    {
        var handovers = freshHandovers.ToLookup(item => item.To);
        var bound = Occurrences.SelectMany(item => item.BoundTargets(handovers)).ToHashSet();
        var local = Occurrences.Select(item => item.LocalTarget(Commit.Snapshot)).ToHashSet();
        return Commit.Added.Concat(Commit.Removed).All(item => item.Bound is { } target ? bound.Contains(target)
            : item.Local != null && local.Contains(item.Local));
    }
}

internal sealed partial class DesktopSessionHost
{
    private MediaPersonStore? _mediaPersonStore;
    private MediaPersonSnapshot? _publishedMediaPersons;
    private long _mediaPersonDiskReads;
    internal long MediaPersonDiskReadsForTests => Interlocked.Read(ref _mediaPersonDiskReads);

    private MediaPersonStore EnsureMediaPersonStore() =>
        _profileLease.RunExclusive(() => _mediaPersonStore ??= new(_profileLease.ProfileDirectory, _profileLease));

    internal MediaPersonSnapshot? GetPublishedMediaPersonSnapshot() => Volatile.Read(ref _publishedMediaPersons);

    internal MediaPersonSnapshot? GetMediaPersonSnapshot() => ReadAndPublishMediaPersons(notify: true);

    private MediaPersonSnapshot? ReadAndPublishMediaPersons(bool notify)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool changed = false;
        MediaPersonSnapshot? snapshot = _profileLease.RunExclusive(() =>
        {
            Interlocked.Increment(ref _mediaPersonDiskReads);
            MediaPersonSnapshot? read;
            try { read = EnsureMediaPersonStore().ReadSnapshot(); }
            catch (Exception error) when (MetadataReadError(error)) { read = null; }
            MediaPersonSnapshot? current = _publishedMediaPersons;
            if (read?.Revision == current?.Revision) return current;
            changed = true;
            Volatile.Write(ref _publishedMediaPersons, read);
            return read;
        });
        if (changed && notify) SignalChanged();
        return snapshot;
    }

    private void AdoptRelocatedMediaPersons(MediaPersonSnapshot snapshot)
    {
        _profileLease.RunExclusive(() =>
        {
            if (_publishedMediaPersons is not { } current || snapshot.Revision >= current.Revision)
                Volatile.Write(ref _publishedMediaPersons, snapshot);
            return true;
        });
        SignalChanged();
    }

    internal Task<MediaPersonCommit> SetMediaPersonAsync(Guid id, MediaPerson? create, IReadOnlyList<MediaPersonOccurrence> occurrences,
        bool assigned, long revision, Func<bool> current, CancellationToken token)
    {
        MediaPersonOccurrence[] confirmed = occurrences.Distinct().ToArray();
        return RunInteractiveWithAdmissionAsync(nameof(SetMediaPersonAsync), "performer",
            admission => MutateMediaPersonsAsync(confirmed, current, (store, evidence) =>
            {
                if (evidence.Incomplete.Count > 0) RequireUnambiguousPersonRemoval(store, id, revision, confirmed, evidence);
                return store.SetAdmitted(id, create, confirmed.Select(item => item.Subject).Distinct().ToArray(), assigned,
                    revision, admission, token, evidence.Handovers);
            }, token, collectHandovers: !assigned));
    }

    internal Task<MediaPersonCommit> UndoMediaPersonAsync(MediaPersonUndo undo, Func<bool> current, CancellationToken token) =>
        RunInteractiveWithAdmissionAsync(nameof(UndoMediaPersonAsync), "performer",
            admission => MutateMediaPersonsAsync(undo.Occurrences, current, (store, _) => store.UndoAdmitted(undo.Commit, admission, token),
                token, collectHandovers: undo.Commit.Handovers.Count > 0, undo: undo));

    internal Task<MediaPersonCommit> UpdateMediaPersonAsync(MediaPerson person, long revision, Func<bool> current, CancellationToken token) =>
        RunInteractiveWithAdmissionAsync(nameof(UpdateMediaPersonAsync), "performer",
            admission => MutateMediaPersonsAsync(null, current, (store, _) => store.UpdateAdmitted(person, revision, admission, token), token));

    private async Task<MediaPersonCommit> MutateMediaPersonsAsync(IReadOnlyList<MediaPersonOccurrence>? occurrences,
        Func<bool> current, Func<MediaPersonStore, MediaPersonBindingEvidence, MediaPersonCommit> change,
        CancellationToken token, bool collectHandovers = false, MediaPersonUndo? undo = null)
    {
        await _commands.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureReady();
            if (!await Dispatcher.UIThread.InvokeAsync(current, DispatcherPriority.Normal, token))
                throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
            MediaTagSubject[] subjects = occurrences?.Select(item => item.Subject).Distinct().ToArray() ?? [];
            MediaPersonBindingEvidence evidence = new();
            if (occurrences != null)
            {
                if (subjects.Length == 0 || !AllowsLocalMediaSubjects(subjects))
                    throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                try
                {
                    await RevalidateLocalSubjectsAsync(subjects, token).ConfigureAwait(false);
                    await RevalidateBoundPersonOccurrencesAsync(occurrences, collectHandovers ? evidence : null, token).ConfigureAwait(false);
                }
                catch (Exception error) when (MetadataReadError(error) || error is Microsoft.Data.Sqlite.SqliteException)
                {
                    throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                }
            }
            if (undo?.CoversDelta(evidence.Handovers) == false ||
                !await Dispatcher.UIThread.InvokeAsync(current, DispatcherPriority.Normal, token))
                throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);

            MediaPersonCommit commit = _profileLease.RunExclusive(() =>
            {
                token.ThrowIfCancellationRequested();
                if (occurrences != null && !AllowsLocalMediaSubjects(subjects))
                    throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                try
                {
                    MediaPersonCommit result = change(EnsureMediaPersonStore(), evidence);
                    if (result.Changed || _publishedMediaPersons?.Revision != result.Snapshot.Revision)
                        Volatile.Write(ref _publishedMediaPersons, result.Snapshot);
                    return result;
                }
                catch (InvalidDataException)
                {
                    if (_publishedMediaPersons != null)
                    {
                        Volatile.Write(ref _publishedMediaPersons, null);
                        SignalChanged();
                    }
                    throw;
                }
            });
            if (commit.Changed) SignalChanged();
            return commit;
        }
        finally { _commands.Release(); }
    }

    private sealed class MediaPersonBindingEvidence
    {
        internal List<MediaTagKeyHandover> Handovers { get; } = new();
        internal Dictionary<MediaIdentity, List<HashSet<PrivateMediaTagTarget>>> Incomplete { get; } = new();
    }

    private static void RequireUnambiguousPersonRemoval(MediaPersonStore store, Guid id, long revision,
        IReadOnlyList<MediaPersonOccurrence> confirmed, MediaPersonBindingEvidence evidence)
    {
        MediaPersonSnapshot snapshot = store.ReadSnapshot();
        if (snapshot.Revision != revision) throw new PrivateTagStoreException(PrivateTagStoreError.StaleRevision);
        var explicitTargets = confirmed.Select(item => item.Subject).OfType<MediaTagSubject.Bound>().Select(item => item.Target).ToHashSet();
        if (snapshot.Assignments.Any(item => item.PersonId == id && item.Bound is { } target
            && !explicitTargets.Contains(target) && evidence.Incomplete.TryGetValue(target.Identity, out var selectedChains)
            && selectedChains.Any(chain => !chain.Contains(target))))
            throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
    }

    private async Task RevalidateBoundPersonOccurrencesAsync(IReadOnlyList<MediaPersonOccurrence> occurrences,
        MediaPersonBindingEvidence? evidence, CancellationToken token)
    {
        MediaPersonOccurrence[] bound = occurrences.Where(item => item.Subject is MediaTagSubject.Bound).ToArray();
        if (bound.Length == 0) return;

        await using ArchiveReader reader = await OpenArchiveReaderAsync(token).ConfigureAwait(false);
        foreach (var group in bound.GroupBy(item => ((MediaTagSubject.Bound)item.Subject).Target.Reference.Resource))
        {
            ArchivedThreadView? thread = await reader.ReadThreadAsync(group.Key, token).ConfigureAwait(false);
            if (thread == null) throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
            IReadOnlyList<string> directories = thread.MediaDirectories;
            List<MediaAssetSnapshot> manifests = new();
            foreach (string directory in directories.Distinct(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                manifests.Add(await OpenMediaManifestAsync(directory, token).ConfigureAwait(false));
            }

            var gallery = GallerySelection.BuildCancellable(thread, manifests, allSavedVersions: true, includeOtherMedia: true, token);
            bool incomplete = manifests.Any(item => item.Status != MediaManifestStatus.Available);
            if (evidence != null && !await TryIncludeConventionalPersonProofManifestAsync(group.Key, manifests, token).ConfigureAwait(false))
                incomplete = true;
            HashSet<(string Directory, string AssetId)> verifiedAssets = new();
            foreach (MediaPersonOccurrence occurrence in group)
            {
                GalleryEntry[] matches = gallery.Entries.Where(occurrence.Matches).Take(2).ToArray();
                if (matches.Length != 1) throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                GalleryEntry match = matches[0];
                await VerifyPersonAssetAsync(match.Manifest, match.Asset, verifiedAssets, token).ConfigureAwait(false);
                if (evidence != null && occurrence.Subject is MediaTagSubject.Bound target)
                {
                    if (match.AttachmentResolution?.Binding is not { } binding)
                        throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                    HashSet<PrivateMediaTagTarget>? classified = incomplete ? new() : null;
                    await CollectPersonHandoversAsync(manifests, binding, target.Target, evidence.Handovers, classified, verifiedAssets, token)
                        .ConfigureAwait(false);
                    if (classified != null)
                    {
                        if (!evidence.Incomplete.TryGetValue(target.Target.Identity, out var chains))
                            evidence.Incomplete.Add(target.Target.Identity, chains = new());
                        chains.Add(classified);
                    }
                }
            }
        }
    }

    private async Task<bool> TryIncludeConventionalPersonProofManifestAsync(ResourceId thread, List<MediaAssetSnapshot> manifests,
        CancellationToken token)
    {
        // Startup reconciliation also reads this location for older captures.
        string directory;
        try { directory = StorageLayout.GetThreadDirectory(Config.DownloadPath, thread.Source, thread.Board, thread.Thread!); }
        catch (ArgumentException) { return true; }
        if (manifests.FirstOrDefault(manifest => string.Equals(manifest.Directory, directory, StringComparison.Ordinal)) is { } registered)
            return registered.Status == MediaManifestStatus.Available;

        MediaAssetSnapshot snapshot;
        try { snapshot = await OpenMediaManifestAsync(directory, token).ConfigureAwait(false); }
        catch (Exception error) when (MetadataReadError(error)) { return false; }
        if (snapshot.Status != MediaManifestStatus.Available) return false;
        manifests.Add(snapshot);
        return true;
    }

    private static async Task CollectPersonHandoversAsync(IReadOnlyList<MediaAssetSnapshot> manifests, MediaAttachmentBinding selected,
        PrivateMediaTagTarget target, List<MediaTagKeyHandover> handovers, HashSet<PrivateMediaTagTarget>? classified,
        HashSet<(string Directory, string AssetId)> verifiedAssets, CancellationToken token)
    {
        // A chain may span roots even if the gallery resolved this attachment in just one directory.
        AttachmentRevisionReference reference = selected.Reference;
        var copies = manifests.SelectMany(manifest => manifest.AttachmentBindings.Values
            .Where(binding => binding.Reference.Resource == reference.Resource && binding.Reference.PostId == reference.PostId
                && binding.Reference.Position == reference.Position)
            .Select(binding => (Manifest: manifest, Binding: binding))).ToLookup(item => item.Binding.Reference.RevisionKey, StringComparer.Ordinal);
        Dictionary<string, MediaAttachmentBinding> bindings = new(StringComparer.Ordinal);
        foreach (var group in copies)
        {
            token.ThrowIfCancellationRequested();
            MediaAttachmentBinding first = group.First().Binding;
            if (!group.Any(item => MediaTagKeyCarryOver.SameAttachmentAndBytes(item.Binding, selected)))
            {
                if (classified != null && first.Provider.Url != selected.Provider.Url && group.All(item => item.Binding == first)
                    && PrivateMediaTagTarget.TryCreate(first.Reference, first.Provider.MediaId, first.Provider.Variant, target.Role,
                        first.Actual.Sha256.ToLowerInvariant(), out var separate, out _) && separate is { } independent
                    && independent.Identity == target.Identity)
                {
                    try
                    {
                        MediaIntegrityValidation.ValidateBinding(group.Key, first);
                        foreach (var copy in group)
                            await VerifyPersonBindingAssetAsync(copy.Manifest, copy.Binding, verifiedAssets, token).ConfigureAwait(false);
                        classified.Add(independent);
                    }
                    catch (Exception error) when (MetadataReadError(error) || error is PrivateTagStoreException)
                    {
                        // An unreadable known revision supplies no proof of independence.
                    }
                }
                continue;
            }
            if (group.Any(item => item.Binding != first))
                throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
            bindings.Add(group.Key, first);
        }

        IReadOnlyList<MediaTagKeyHandover> proofs = MediaTagKeyCarryOver.Handovers(bindings, [reference]);
        foreach (string key in proofs.Select(item => item.FromRevisionKey).Append(reference.RevisionKey))
        foreach (var copy in copies[key])
            await VerifyPersonBindingAssetAsync(copy.Manifest, copy.Binding, verifiedAssets, token).ConfigureAwait(false);
        handovers.AddRange(proofs);
        if (classified != null)
            foreach (MediaTagKeyHandover proof in proofs)
                if (proof.PredecessorOf(target) is { } predecessor) classified.Add(predecessor);
    }

    private static Task VerifyPersonBindingAssetAsync(MediaAssetSnapshot manifest, MediaAttachmentBinding binding,
        HashSet<(string Directory, string AssetId)> verifiedAssets, CancellationToken token)
    {
        MediaAssetReference? asset = manifest.FindById(binding.AssetId);
        if (asset == null || !MediaAttachmentResolver.BindingMatchesAsset(binding, asset))
            throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
        return VerifyPersonAssetAsync(manifest, asset, verifiedAssets, token);
    }

    private static async Task VerifyPersonAssetAsync(MediaAssetSnapshot manifest, MediaAssetReference asset,
        HashSet<(string Directory, string AssetId)> verifiedAssets, CancellationToken token)
    {
        var key = (manifest.Directory, asset.AssetId);
        if (verifiedAssets.Contains(key)) return;
        await using Stream verified = await manifest.OpenVerifiedReadAsync(asset.AssetId, token).ConfigureAwait(false);
        verifiedAssets.Add(key);
    }
}
