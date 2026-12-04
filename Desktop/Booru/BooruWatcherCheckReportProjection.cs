using System;
using System.Collections.Generic;
using System.IO;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Storage;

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
        BooruContentFilter? filter, Func<BooruPostRecord, MediaAssetSnapshot?>? openManifest = null)
    {
        if (filter is null || watcher.LastCheckReport is not { } report) return null;
        openManifest ??= post => MediaAssetReader.OpenAsync(Path.GetDirectoryName(post.LocalPath!)!).GetAwaiter().GetResult();
        List<BooruWatcherCheckRowView> rows = new();
        foreach (BooruWatcherCheckPost item in report.Posts)
        {
            BooruPostKey identity = new(watcher.SourceId, BooruPostKey.DefaultInstance, item.PostId);
            if (catalog.TryGetPost(identity) is not { } post || catalog.ContentUnconfirmed?.Invoke(identity) == true
                || !filter.Evaluate(post.Post).IsAllowed) continue;
            BooruWatcherCheckRowState? state = item.Admission switch
            {
                DanbooruWatcherAdmissionResult.Queued or DanbooruWatcherAdmissionResult.AlreadyQueued =>
                    QueuedState(item.Admission, post, openManifest),
                DanbooruWatcherAdmissionResult.AlreadyLinked => HasLocalFile(post, openManifest)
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

    private static BooruWatcherCheckRowState QueuedState(DanbooruWatcherAdmissionResult admission, BooruPostRecord post,
        Func<BooruPostRecord, MediaAssetSnapshot?> openManifest)
    {
        bool newlyQueued = admission == DanbooruWatcherAdmissionResult.Queued;
        if (post.OriginalIntent == BooruOriginalIntent.Cancelled) return BooruWatcherCheckRowState.CancelledAfterQueue;
        if (post.LocalAssetId is not null)
        {
            if (!HasLocalFile(post, openManifest)) return BooruWatcherCheckRowState.LocalUnavailable;
            return newlyQueued ? BooruWatcherCheckRowState.Saved : BooruWatcherCheckRowState.AlreadyQueuedSaved;
        }
        return newlyQueued ? BooruWatcherCheckRowState.Queued : BooruWatcherCheckRowState.AlreadyQueued;
    }

    // Resolve each report candidate in report order against the current manifest. An existing newest
    // file is not evidence: the exact catalog asset must still be this post's secured original identity.
    private static bool HasLocalFile(BooruPostRecord post, Func<BooruPostRecord, MediaAssetSnapshot?> openManifest)
    {
        if (post.LocalAssetId is not { Length: > 0 } assetId || post.LocalPath is not { } path
            || !Path.IsPathFullyQualified(path) || Path.GetDirectoryName(path) is not { } directory) return false;
        try
        {
            return openManifest(post) is { Status: MediaManifestStatus.Available } manifest
                && manifest.FindById(assetId) is { } asset
                && BooruMediaProjection.IsTheOriginalOf(asset, post.Identity)
                && File.Exists(asset.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException) { return false; }
    }
}
