using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Tags;

namespace MeowChan.Gallery;

/// <summary>
/// P-058: what changed between two states of the own tags when nothing else did: the bound media targets and the threads whose tag
/// assignments differ. Made only when that answer is complete (<see cref="Between"/>); otherwise the caller takes the full path.
/// </summary>
internal sealed class MediaLibraryTagDelta
{
    private MediaLibraryTagDelta(HashSet<PrivateMediaTagTarget> targets, HashSet<ResourceId> threads)
    {
        MediaTargets = targets;
        Threads = threads;
        HashSet<ResourceId> affected = new(threads);
        foreach (PrivateMediaTagTarget target in targets) affected.Add(target.Reference.Resource);
        AffectedThreads = affected;
    }

    /// <summary>Bound media targets that gained or lost a tag.</summary>
    internal IReadOnlySet<PrivateMediaTagTarget> MediaTargets { get; }
    /// <summary>Threads that gained or lost a thread tag (every occurrence of such a thread carries its tags).</summary>
    internal IReadOnlySet<ResourceId> Threads { get; }
    /// <summary>Every thread an occurrence touched by this delta can belong to.</summary>
    internal IReadOnlySet<ResourceId> AffectedThreads { get; }
    internal bool IsEmpty => MediaTargets.Count == 0 && Threads.Count == 0;

    /// <summary>Whether the tags <see cref="MediaLibraryUserData.TagsOf"/> gives for <paramref name="entry"/> may differ between the two states.</summary>
    internal bool Touches(MediaLibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (Threads.Contains(entry.Thread)) return true;
        return MediaTargets.Count > 0 && MediaLibraryFilterEngine.TagTarget(entry) is { } target && MediaTargets.Contains(target);
    }

    /// <summary>
    /// The delta from <paramref name="before"/> to <paramref name="after"/>, or null when it would not be the whole truth: another store than
    /// the tags changed (favorites, ratings, labels, people), tags are unavailable on either side, the vocabulary changed (a new, renamed,
    /// merged or deleted tag, an alias, a former id: the filter resolves names and ids through it), or a local (unbound) occurrence changed
    /// its tags or registration. Linear in the number of assignments; reads no entry.
    /// </summary>
    internal static MediaLibraryTagDelta? Between(MediaLibraryUserData before, MediaLibraryUserData after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (!ReferenceEquals(before.FavoriteSource, after.FavoriteSource) || !ReferenceEquals(before.RatingSource, after.RatingSource)
            || !ReferenceEquals(before.LabelSource, after.LabelSource) || !ReferenceEquals(before.PersonSnapshot, after.PersonSnapshot))
            return null;
        if (before.TagSnapshot is not { } old || after.TagSnapshot is not { } next) return null;
        if (!SameVocabulary(old, next)) return null;
        if (!ReferenceEquals(old.LocalRegistry, next.LocalRegistry)
            && !old.LocalRegistry.Occurrences.SequenceEqual(next.LocalRegistry.Occurrences)) return null;
        if (!old.LocalAssignments.SequenceEqual(next.LocalAssignments)) return null;
        HashSet<PrivateMediaTagTarget> targets = new();
        if (!ReferenceEquals(old.MediaAssignments, next.MediaAssignments))
        {
            HashSet<PrivateMediaTagAssignment> was = new(old.MediaAssignments), now = new(next.MediaAssignments);
            foreach (PrivateMediaTagAssignment item in next.MediaAssignments) if (!was.Contains(item)) targets.Add(item.Target);
            foreach (PrivateMediaTagAssignment item in old.MediaAssignments) if (!now.Contains(item)) targets.Add(item.Target);
        }
        HashSet<ResourceId> threads = new();
        if (!ReferenceEquals(old.ThreadAssignments, next.ThreadAssignments))
        {
            HashSet<PrivateThreadTagAssignment> was = new(old.ThreadAssignments), now = new(next.ThreadAssignments);
            foreach (PrivateThreadTagAssignment item in next.ThreadAssignments) if (!was.Contains(item)) threads.Add(item.Thread);
            foreach (PrivateThreadTagAssignment item in old.ThreadAssignments) if (!now.Contains(item)) threads.Add(item.Thread);
        }
        return new MediaLibraryTagDelta(targets, threads);
    }

    // Same tags in the same order with the same ids and shown names, the same aliases and former ids.
    private static bool SameVocabulary(PrivateTagStoreSnapshot old, PrivateTagStoreSnapshot next)
    {
        if (old.Tags.Count != next.Tags.Count) return false;
        for (int i = 0; i < old.Tags.Count; i++)
            if (old.Tags[i].Id != next.Tags[i].Id || !string.Equals(old.Tags[i].Name.Display, next.Tags[i].Name.Display, StringComparison.Ordinal))
                return false;
        return old.Aliases.SequenceEqual(next.Aliases) && old.Formers.SequenceEqual(next.Formers);
    }
}

/// <summary>How a tag delta moved occurrences across the filter: those that passed before and no longer do, and those that newly pass.</summary>
internal sealed record MediaLibraryFilterPatch(IReadOnlySet<MediaLibraryEntry> Left, IReadOnlySet<MediaLibraryEntry> Joined, int Judged);

internal static partial class MediaLibraryFilterEngine
{
    /// <summary>Whether the own tags can decide if an occurrence passes <paramref name="filter"/> (a tag part, "without media tags", or a text that may hit a tag).</summary>
    internal static bool DependsOnTags(MediaLibraryFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Tags != null || filter.WithoutMediaTags || (filter.TextWords.Count > 0 && (filter.TextFields & MediaTextFields.Tag) != 0);
    }

    /// <summary>
    /// P-058: judges only the <paramref name="candidates"/> a tag delta touched, under the tag state before and after it, instead of the
    /// whole index. Null when the answer would not be exact: the filter has a text (its "where was it found" tally would change too), a
    /// store the filter needs is unavailable on either side, or a video's unknown sound would move in or out of the "could not judge" count.
    /// The caller falls back to the full evaluation then.
    /// </summary>
    internal static MediaLibraryFilterPatch? Patch(MediaLibraryFilter filter, MediaLibraryUserData before, MediaLibraryUserData after,
        IEnumerable<MediaLibraryEntry> candidates, MediaAudioMap? audio = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(candidates);
        if (filter.TextWords.Count > 0) return null;
        HashSet<MediaLibraryEntry> left = new(ReferenceEqualityComparer.Instance), joined = new(ReferenceEqualityComparer.Instance);
        if (filter.IsEmpty) return new MediaLibraryFilterPatch(left, joined, 0);
        try
        {
            Validate(filter, before);
            Validate(filter, after);
        }
        catch (MediaLibraryFilterException) { return null; }
        ArchiveTagFilter.Resolved? tagsBefore = filter.Tags is { } wanted && before.TagSnapshot is { } old ? wanted.Resolve(old) : null;
        ArchiveTagFilter.Resolved? tagsAfter = filter.Tags is { } wantedNow && after.TagSnapshot is { } currentTags
            ? wantedNow.Resolve(currentTags) : null;
        int judged = 0;
        HashSet<MediaLibraryEntry> seen = new(ReferenceEqualityComparer.Instance);
        try
        {
            foreach (MediaLibraryEntry entry in candidates)
            {
                if (!seen.Add(entry)) continue;
                if ((++judged & CancellationCheckMask) == 0) cancellationToken.ThrowIfCancellationRequested();
                Judgement was = Verdict(entry, filter, before, audio, null, tagsBefore, null);
                Judgement now = Verdict(entry, filter, after, audio, null, tagsAfter, null);
                if (was == now) continue;
                if (was == Judgement.SoundUnknown || now == Judgement.SoundUnknown) return null;
                if (was == Judgement.Pass) left.Add(entry); else joined.Add(entry);
            }
        }
        catch (MediaLibraryFilterException) { return null; }
        return new MediaLibraryFilterPatch(left, joined, judged);
    }
}
