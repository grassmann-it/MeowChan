namespace MeowChan;

using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;

public sealed partial class Registry
{
    private bool SupportsArchiveOnce(Resource resource) =>
        _contentRuntime != null && resource.Thread is BaseThread { SupportsContent: true };

    private static bool HasUnfinishedArchive(WorkResource? work) =>
        work is { ArchiveOnce: true, Intent: WorkIntent.Watching or WorkIntent.Repairing };

    private async Task CommitArchiveOnceProgressAsync(ResourceKey key, IThread thread,
        CapturedThreadSnapshot? snapshot, FailureInfo? failure, bool settled, ProfileAdmissionToken? admission,
        CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!_watches.TryGetValue(key, out Watch? watch) || !ReferenceEquals(watch.Thread, thread) || watch.Stopping
                || !_workResources.TryGetValue(key, out WorkResource? current) || !current.ArchiveOnce || !current.CapturePending)
                throw new InvalidOperationException("The one-time archive no longer owns the thread.");
            WorkResource updated = current with
            {
                CapturePending = !settled,
                FinalSnapshotJson = current.FinalSnapshotJson ?? (snapshot == null ? null : JsonSerializer.Serialize(snapshot)),
                ArchiveOnceFailure = failure == null
                    ? null : new FailureInfo(failure.Kind, failure.Message, failure.HttpStatusCode) { DiagnosticCode = failure.DiagnosticCode }
            };
            WorkResource committed = CommitWorkState(updated, admission)
                ?? throw new InvalidOperationException("The one-time archive generation changed.");
            _workResources[key] = committed.RuntimeCopy();
            _queue.UpdateWorkOwner(thread, committed);
        }
        finally { _gate.Release(); }
        SignalChanged();
    }
}
