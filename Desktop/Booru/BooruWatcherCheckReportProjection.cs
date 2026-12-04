using System;
using System.Collections.Generic;
using System.IO;
using MeowChan.Archive;
using MeowChan.Booru;

namespace MeowChan.Desktop.Booru;

internal enum BooruWatcherCheckRowState
{
    Queued,
    AlreadyQueued,
    AlreadyLocal,
    Saved,
    AlreadyQueuedSaved,
    LocalUnavailable,
    OriginalUnavailable,
    NotAdmitted,
    KeptCancelled,
    CancelledAfterQueue,
    TargetUnconfirmed,
    InMediaTrash
}

internal sealed record BooruWatcherCheckRowView(string PostId, BooruWatcherCheckRowState State);

internal sealed record BooruWatcherCheckReportView(DateTimeOffset FinishedAtUtc, DanbooruWatcherCheckKind Kind,
    IReadOnlyList<BooruWatcherCheckRowView> Rows);

internal static class BooruWatcherCheckReportProjection
{
    internal static BooruWatcherCheckReportView? Read(BooruCatalogSnapshot catalog, BooruWatcherRecord watcher,
        BooruContentFilter? filter)
    {
        if (filter is null || watcher.LastCheckReport is not { } report) return null;
        List<BooruWatcherCheckRowView> rows = new();
        foreach (BooruWatcherCheckPost item in report.Posts)
        {
            BooruPostKey identity = new(watcher.SourceId, BooruPostKey.DefaultInstance, item.PostId);
            if (catalog.TryGetPost(identity) is not { } post || catalog.ContentUnconfirmed?.Invoke(identity) == true
                || !filter.Evaluate(post.Post).IsAllowed) continue;
            BooruWatcherCheckRowState? state = item.Admission switch
            {
                DanbooruWatcherAdmissionResult.Queued or DanbooruWatcherAdmissionResult.AlreadyQueued =>
                    QueuedState(item.Admission, post),
                DanbooruWatcherAdmissionResult.AlreadyLinked => HasLocalFile(post)
                    ? BooruWatcherCheckRowState.AlreadyLocal : BooruWatcherCheckRowState.LocalUnavailable,
                DanbooruWatcherAdmissionResult.Unavailable => BooruWatcherCheckRowState.OriginalUnavailable,
                DanbooruWatcherAdmissionResult.NotAdmitted => BooruWatcherCheckRowState.NotAdmitted,
                DanbooruWatcherAdmissionResult.KeptCancelled => BooruWatcherCheckRowState.KeptCancelled,
                DanbooruWatcherAdmissionResult.TargetUnconfirmed => BooruWatcherCheckRowState.TargetUnconfirmed,
                DanbooruWatcherAdmissionResult.InMediaTrash => BooruWatcherCheckRowState.InMediaTrash,
                _ => null
            };
            if (state.HasValue) rows.Add(new(item.PostId, state.Value));
        }
        return new(report.FinishedAtUtc, report.Kind, rows.AsReadOnly());
    }

    private static BooruWatcherCheckRowState QueuedState(DanbooruWatcherAdmissionResult admission, BooruPostRecord post)
    {
        bool newlyQueued = admission == DanbooruWatcherAdmissionResult.Queued;
        if (post.OriginalIntent == BooruOriginalIntent.Cancelled) return BooruWatcherCheckRowState.CancelledAfterQueue;
        if (post.LocalAssetId is not null)
        {
            if (!HasLocalFile(post)) return BooruWatcherCheckRowState.LocalUnavailable;
            return newlyQueued ? BooruWatcherCheckRowState.Saved : BooruWatcherCheckRowState.AlreadyQueuedSaved;
        }
        return newlyQueued ? BooruWatcherCheckRowState.Queued : BooruWatcherCheckRowState.AlreadyQueued;
    }

    // Only the original queue's committed catalog link can establish storage for this post.
    private static bool HasLocalFile(BooruPostRecord post) => post.LocalAssetId is { Length: > 0 }
        && post.LocalPath is { } path && Path.IsPathFullyQualified(path) && File.Exists(path);
}
