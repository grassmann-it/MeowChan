using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using MeowChan.Persistence;

namespace MeowChan.Tags;

/// <summary>
/// P53-PERF-V8 / P-037: the first completion of every thread in a session asks which revision keys of that thread
/// carry media tags or persons. Before, each asked by reading and parsing the whole profile-wide tag and person
/// documents (148 threads → up to 296 global passes). Now one validated read per document state builds a
/// thread → keys index shared by every thread within the same profile lease. The state is the identity of the
/// primary document (device, inode, size, modification and change time); it is captured before and re-checked
/// after the read, so a writer, an external edit or a restored backup only ever causes a fresh read, never a stale answer.
/// </summary>
internal static partial class MediaTagKeyCarryOver
{
    internal enum TaggedKeyKind { Tags, Persons }

    private sealed record ThreadKeyIndex(RegularProfileFileIdentity Identity,
        FrozenDictionary<ResourceId, FrozenSet<string>> KeysByThread);

    private static readonly ConditionalWeakTable<ProfileLease, Dictionary<TaggedKeyKind, ThreadKeyIndex>> ThreadIndexes = new();

    /// <summary>Test seam: number of profile-wide document reads performed for the thread index on this thread.</summary>
    [ThreadStatic] internal static int ThreadIndexBuildsOnThread;

    /// <summary>
    /// Revision keys of <paramref name="thread"/> that carry media tags (or persons) in the current validated document.
    /// Empty when the thread has none, which lets the caller return without any manifest read.
    /// </summary>
    internal static IReadOnlySet<string> TaggedKeysOfThread(ProfileLease lease, TaggedKeyKind kind, ResourceId thread)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var index = lease.RunExclusive(() => ReadThreadIndex(lease, kind));
        return index.TryGetValue(thread, out var keys) ? keys : FrozenSet<string>.Empty;
    }

    internal static bool HasThreadIndexCacheForTests(ProfileLease lease) => ThreadIndexes.TryGetValue(lease, out _);

    private static FrozenDictionary<ResourceId, FrozenSet<string>> ReadThreadIndex(ProfileLease lease, TaggedKeyKind kind)
    {
        // Use the lease monitor for lookup, construction and publication, so a concurrent close cannot be followed by
        // late publication and parallel completions do not build duplicate indexes for an unchanged document.
        var indexes = ThreadIndexes.GetValue(lease, static owner =>
        {
            owner.Closing += () => ThreadIndexes.Remove(owner);
            return new();
        });
        string profile = lease.ProfileDirectory;
        string path = Path.Combine(profile, kind == TaggedKeyKind.Tags ? PrivateTagStore.FileName : MediaPersonStore.FileName);
        RegularProfileFileIdentity? before = RegularProfileFile.TryGetIdentity(path);
        if (before is { } current && indexes.TryGetValue(kind, out var cached) && cached.Identity == current)
            return cached.KeysByThread;
        indexes.Remove(kind);

        ThreadIndexBuildsOnThread++;
        IEnumerable<PrivateMediaTagTarget> targets = kind == TaggedKeyKind.Persons
            ? new MediaPersonStore(profile, lease).ReadSnapshot().Assignments.Select(a => a.Bound).OfType<PrivateMediaTagTarget>()
            : new PrivateTagStore(profile, lease).ReadSnapshot().MediaAssignments.Select(a => a.Target);
        Dictionary<ResourceId, HashSet<string>> keys = new();
        foreach (PrivateMediaTagTarget target in targets)
        {
            if (!keys.TryGetValue(target.Reference.Resource, out var set))
                keys.Add(target.Reference.Resource, set = new(StringComparer.Ordinal));
            set.Add(target.Reference.RevisionKey);
        }
        var index = keys.ToFrozenDictionary(pair => pair.Key, pair => pair.Value.ToFrozenSet(StringComparer.Ordinal));

        // Publish only when the document was present and did not change while it was read. A missing document has
        // no identity and is cheap to re-check (an absent primary and backup mean "no assignments").
        if (before is { } stable && RegularProfileFile.TryGetIdentity(path) == stable)
            indexes[kind] = new ThreadKeyIndex(stable, index);
        return index;
    }
}
