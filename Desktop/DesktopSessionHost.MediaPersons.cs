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
        });
        SignalChanged();
    }

    internal Task<MediaPersonCommit> SetMediaPersonAsync(Guid id, MediaPerson? create, IReadOnlyList<MediaPersonOccurrence> occurrences,
        bool assigned, long revision, Func<bool> current, CancellationToken token)
    {
        MediaPersonOccurrence[] confirmed = occurrences.Distinct().ToArray();
        return RunInteractiveWithAdmissionAsync(nameof(SetMediaPersonAsync), "performer",
            admission => MutateMediaPersonsAsync(confirmed, current, (store, handovers) => store.SetAdmitted(id, create,
                confirmed.Select(item => item.Subject).Distinct().ToArray(), assigned, revision, admission, token, handovers), token,
                collectHandovers: !assigned));
    }

    internal Task<MediaPersonCommit> UndoMediaPersonAsync(MediaPersonUndo undo, Func<bool> current, CancellationToken token) =>
        RunInteractiveWithAdmissionAsync(nameof(UndoMediaPersonAsync), "performer",
            admission => MutateMediaPersonsAsync(undo.Occurrences, current, (store, _) => store.UndoAdmitted(undo.Commit, admission, token),
                token, collectHandovers: undo.Commit.Handovers.Count > 0, undo: undo));

    internal Task<MediaPersonCommit> UpdateMediaPersonAsync(MediaPerson person, long revision, Func<bool> current, CancellationToken token) =>
        RunInteractiveWithAdmissionAsync(nameof(UpdateMediaPersonAsync), "performer",
            admission => MutateMediaPersonsAsync(null, current, (store, _) => store.UpdateAdmitted(person, revision, admission, token), token));

    private async Task<MediaPersonCommit> MutateMediaPersonsAsync(IReadOnlyList<MediaPersonOccurrence>? occurrences,
        Func<bool> current, Func<MediaPersonStore, IReadOnlyCollection<MediaTagKeyHandover>, MediaPersonCommit> change,
        CancellationToken token, bool collectHandovers = false, MediaPersonUndo? undo = null)
    {
        await _commands.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureReady();
            if (!await Dispatcher.UIThread.InvokeAsync(current, DispatcherPriority.Normal, token))
                throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
            MediaTagSubject[] subjects = occurrences?.Select(item => item.Subject).Distinct().ToArray() ?? [];
            List<MediaTagKeyHandover> handovers = new();
            if (occurrences != null)
            {
                if (subjects.Length == 0 || !AllowsLocalMediaSubjects(subjects))
                    throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                try
                {
                    await RevalidateLocalSubjectsAsync(subjects, token).ConfigureAwait(false);
                    await RevalidateBoundPersonOccurrencesAsync(occurrences, collectHandovers ? handovers : null, token).ConfigureAwait(false);
                }
                catch (Exception error) when (MetadataReadError(error) || error is Microsoft.Data.Sqlite.SqliteException)
                {
                    throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                }
            }
            if (undo?.CoversDelta(handovers) == false ||
                !await Dispatcher.UIThread.InvokeAsync(current, DispatcherPriority.Normal, token))
                throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);

            MediaPersonCommit commit = _profileLease.RunExclusive(() =>
            {
                token.ThrowIfCancellationRequested();
                if (occurrences != null && !AllowsLocalMediaSubjects(subjects))
                    throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                try
                {
                    MediaPersonCommit result = change(EnsureMediaPersonStore(), handovers);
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

    private async Task RevalidateBoundPersonOccurrencesAsync(IReadOnlyList<MediaPersonOccurrence> occurrences,
        List<MediaTagKeyHandover>? handovers, CancellationToken token)
    {
        MediaPersonOccurrence[] bound = occurrences.Where(item => item.Subject is MediaTagSubject.Bound).ToArray();
        if (bound.Length == 0) return;

        await using ArchiveReader reader = await OpenArchiveReaderAsync(token).ConfigureAwait(false);
        foreach (var group in bound.GroupBy(item => ((MediaTagSubject.Bound)item.Subject).Target.Reference.Resource))
        {
            ArchivedThreadView? thread = await reader.ReadThreadAsync(group.Key, token).ConfigureAwait(false);
            if (thread == null) throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
            IReadOnlyList<string> directories = await reader.GetMediaDirectoriesAsync(group.Key, token).ConfigureAwait(false);
            List<MediaAssetSnapshot> manifests = new();
            foreach (string directory in directories.Distinct(StringComparer.Ordinal))
                manifests.Add(await OpenMediaManifestAsync(directory, token).ConfigureAwait(false));

            var gallery = GallerySelection.BuildCancellable(thread, manifests, allSavedVersions: true, includeOtherMedia: true, token);
            foreach (MediaPersonOccurrence occurrence in group)
            {
                GalleryEntry[] matches = gallery.Entries.Where(occurrence.Matches).Take(2).ToArray();
                if (matches.Length != 1) throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
                GalleryEntry match = matches[0];
                await using Stream verified = await match.Manifest.OpenVerifiedReadAsync(match.Asset.AssetId, token).ConfigureAwait(false);
                if (handovers != null && occurrence.Subject is MediaTagSubject.Bound target)
                    handovers.AddRange(MediaTagKeyCarryOver.Handovers(match.Manifest, [target.Target.Reference]));
            }
        }
    }
}
