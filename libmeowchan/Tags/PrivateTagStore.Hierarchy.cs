using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using MeowChan.Persistence;

namespace MeowChan.Tags;

internal sealed partial class PrivateTagStore
{
    // Topological traversal stays on the heap even for a hierarchy as deep as the tag catalog.
    private static bool HasParentCycle(IReadOnlyCollection<PrivateTagParentLink> links)
    {
        if (links.Count == 0) return false;

        Dictionary<TagId, List<TagId>> byChild = new();
        Dictionary<TagId, int> incoming = new();
        foreach (PrivateTagParentLink link in links)
        {
            if (!byChild.TryGetValue(link.Child, out List<TagId>? parents))
                byChild.Add(link.Child, parents = []);
            parents.Add(link.Parent);
            incoming.TryAdd(link.Child, 0);
            incoming[link.Parent] = incoming.GetValueOrDefault(link.Parent) + 1;
        }

        Queue<TagId> ready = new(incoming.Where(pair => pair.Value == 0).Select(pair => pair.Key));
        int visited = 0;
        while (ready.TryDequeue(out TagId child))
        {
            visited++;
            if (!byChild.TryGetValue(child, out List<TagId>? parents)) continue;
            foreach (TagId parent in parents)
                if (--incoming[parent] == 0) ready.Enqueue(parent);
        }
        return visited != incoming.Count;
    }

    /// <summary>Adds a parent link from <paramref name="child"/> to <paramref name="parent"/>, rejecting cycles and limits.</summary>
    internal PrivateTagCommit AddParent(TagId child, TagId parent, long? expectedRevision = null,
        CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        return AddParentAdmitted(child, parent, admission, expectedRevision, token);
    }

    internal PrivateTagCommit AddParentAdmitted(TagId child, TagId parent, ProfileAdmissionToken admission,
        long? expectedRevision = null, CancellationToken token = default)
    {
        if (child == parent) throw new PrivateTagStoreException(PrivateTagStoreError.InvalidTarget);
        return Mutate(admission, expectedRevision, token, model =>
        {
            RequireKnown(model, child);
            RequireKnown(model, parent);
            if (model.ParentLinks.Any(link => link.Child == child && link.Parent == parent)) return (false, child);
            if (model.ParentLinks.Count(link => link.Child == child) >= Limits.MaximumParentsPerTag)
                throw new PrivateTagStoreException(PrivateTagStoreError.ParentLimitReached);
            model.ParentLinks.Add(new PrivateTagParentLink(child, parent));
            if (HasParentCycle(model.ParentLinks))
                throw new PrivateTagStoreException(PrivateTagStoreError.ParentCycle);
            return (true, child);
        });
    }

    /// <summary>Removes a parent link, if it exists.</summary>
    internal PrivateTagCommit RemoveParent(TagId child, TagId parent, long? expectedRevision = null,
        CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        return RemoveParentAdmitted(child, parent, admission, expectedRevision, token);
    }

    internal PrivateTagCommit RemoveParentAdmitted(TagId child, TagId parent, ProfileAdmissionToken admission,
        long? expectedRevision = null, CancellationToken token = default)
    {
        return Mutate(admission, expectedRevision, token, model =>
        {
            int index = model.ParentLinks.FindIndex(link => link.Child == child && link.Parent == parent);
            if (index < 0) return (false, child);
            model.ParentLinks.RemoveAt(index);
            return (true, child);
        });
    }

    /// <summary>Replaces all parent links of <paramref name="child"/> with the given parents.</summary>
    internal PrivateTagCommit SetParents(TagId child, IReadOnlyCollection<TagId> parents, long? expectedRevision = null,
        CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        return SetParentsAdmitted(child, parents, admission, expectedRevision, token);
    }

    internal PrivateTagCommit SetParentsAdmitted(TagId child, IReadOnlyCollection<TagId> parents, ProfileAdmissionToken admission,
        long? expectedRevision = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(parents);
        if (parents.Any(parent => parent == child)) throw new PrivateTagStoreException(PrivateTagStoreError.InvalidTarget);
        return Mutate(admission, expectedRevision, token, model =>
        {
            RequireKnown(model, child);
            HashSet<TagId> existing = model.ParentLinks.Where(link => link.Child == child).Select(link => link.Parent).ToHashSet();
            TagId[] next = parents.Distinct().ToArray();
            foreach (TagId parent in next) RequireKnown(model, parent);
            if (existing.SetEquals(next)) return (false, child);
            if (next.Length > Limits.MaximumParentsPerTag && next.Any(parent => !existing.Contains(parent)))
                throw new PrivateTagStoreException(PrivateTagStoreError.ParentLimitReached);
            model.ParentLinks.RemoveAll(link => link.Child == child);
            foreach (TagId parent in next)
                model.ParentLinks.Add(new PrivateTagParentLink(child, parent));
            if (HasParentCycle(model.ParentLinks))
                throw new PrivateTagStoreException(PrivateTagStoreError.ParentCycle);
            return (true, child);
        });
    }
}
