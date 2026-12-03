using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private readonly WorkStateStore? _booruWatcherVisits;

    internal BooruWatcherVisitBaseline? ReadBooruWatcherVisit(BooruWatcherVisitKey watcher, CancellationToken token) =>
        _booruWatcherVisits?.ReadBooruWatcherVisit(watcher, token);

    internal Task RecordBooruWatcherVisitAsync(BooruWatcherVisitKey watcher, IReadOnlyList<string> postIds) =>
        RunInteractiveWithAdmissionAsync(nameof(RecordBooruWatcherVisitAsync), "profile", admission =>
        {
            WorkStateStore store = _booruWatcherVisits ?? throw new InvalidOperationException("The Booru visit history is unavailable.");
            store.RecordBooruWatcherVisitAdmitted(watcher, postIds, admission);
            return Task.CompletedTask;
        }, captureAfter: false);
}
