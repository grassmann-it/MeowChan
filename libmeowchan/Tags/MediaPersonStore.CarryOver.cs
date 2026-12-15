using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Persistence;

namespace MeowChan.Tags;

internal sealed partial class MediaPersonStore
{
    internal bool CarryAssignments(IReadOnlyCollection<MediaTagKeyHandover> handovers,
        ProfileAdmissionToken admission, CancellationToken token) => _lease.RunStoreWrite(admission, () =>
    {
        MediaPersonSnapshot current = Read();
        var bySource = handovers.ToLookup(handover => handover.FromRevisionKey, StringComparer.Ordinal);
        HashSet<MediaPersonAssignment> assignments = current.Assignments.ToHashSet();
        foreach (var assignment in current.Assignments)
        {
            token.ThrowIfCancellationRequested();
            if (assignment.Bound is not { } old) continue;
            foreach (var next in bySource[old.Reference.RevisionKey])
            {
                if (old.Reference.Resource != next.To.Resource || old.Reference.PostId != next.To.PostId
                    || old.Reference.Position != next.To.Position || old.Sha256 != next.Sha256
                    || old.MediaId != next.MediaId || old.Variant != next.Variant) continue;
                if (PrivateMediaTagTarget.TryCreate(next.To, old.MediaId, old.Variant, old.Role, old.Sha256,
                    out var moved, out _))
                    assignments.Add(assignment with { Bound = moved });
            }
        }
        if (assignments.Count == current.Assignments.Count) return false;
        CommitChanges(current, current.Persons, assignments, current.LocalRegistry, token);
        return true;
    });
}
