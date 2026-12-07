using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Booru;

internal enum DownloadsWatcherFilter { All, Waiting, Checking, Paused, Blocked }

internal readonly record struct DownloadsWatcherKey(string SourceId, string InstanceId, string WatcherId)
{
    internal static DownloadsWatcherKey From(IBooruSearchPort source, string watcherId) =>
        new(source.ProviderId, source.InstanceId, watcherId);
}

internal enum DownloadsWatcherFindingState { Found, Pending, Cancelled, Local, LocalUnavailable }

internal sealed record DownloadsWatcherFinding(BooruPostKey Post, DateTimeOffset FoundAtUtc, DownloadsWatcherFindingState State);

internal sealed record DownloadsWatcherFindingProblem(DownloadsWatcherFinding Finding, string Name, string CauseKey,
    bool CanRetry, string? Source, string? AssetId, string? LocalPath, FailureInfo? Failure = null,
    string? Detail = null, int? Attempts = null, DateTimeOffset? FailedAt = null);

internal sealed record DownloadsWatcherFindings(DownloadsWatcherFinding[] Rows, int[] StateCounts)
{
    internal int HiddenCount { get; init; }
    internal DownloadsWatcherFindingProblem[] Problems { get; init; } = [];
    internal int Hits => Rows.Length;
    internal int Count(DownloadsWatcherFindingState state) => StateCounts[(int)state];
    internal DownloadsWatcherFinding? LatestLocal => Array.Find(Rows, row => row.State == DownloadsWatcherFindingState.Local);
}

internal static class DownloadsWatcherProjection
{
    internal static DownloadsWatcherFilter State(BooruWatcherView watcher, DateTimeOffset? retry,
        bool blocked, bool sessionPaused = false) => BooruWatcherPresentation.Status(watcher.Status, blocked, sessionPaused) switch
    {
        BooruWatcherStatus.Checking => DownloadsWatcherFilter.Checking,
        BooruWatcherStatus.Paused => DownloadsWatcherFilter.Paused,
        BooruWatcherStatus.Error => DownloadsWatcherFilter.Blocked,
        _ when retry.HasValue || blocked => DownloadsWatcherFilter.Blocked,
        _ => DownloadsWatcherFilter.Waiting
    };

    internal static int VisibleNewPosts(DanbooruWatcherCheckSummary check) =>
        Math.Max(0, check.NewPosts - check.HiddenCount);

    internal static string? CheckNotice(BooruWatcherView watcher, BooruWatcherCheckReportView? report, DateTimeOffset now)
    {
        DanbooruWatcherCheckSummary? check = watcher.LastCheck;
        if (check is null && watcher.CooldownUntil > now && watcher.ErrorCode is not null
            && watcher.LastCheckedAt is { } last && (report is null || last > report.FinishedAtUtc))
            return "downloads.watcher.check.deferred";
        if (report is not null && (check is null || report.FinishedAtUtc == check.FinishedAtUtc && report.Kind == check.Kind))
            return Notice(report.Kind, report.Rows.Count);
        if (check is not null) return Notice(check.Kind, VisibleNewPosts(check));
        return null;

        static string? Notice(DanbooruWatcherCheckKind kind, int visibleNew) => kind switch
        {
            DanbooruWatcherCheckKind.Completed when visibleNew == 0 => "downloads.watcher.check.noNewFindings",
            DanbooruWatcherCheckKind.Deferred => "downloads.watcher.check.deferred",
            _ => null
        };
    }

    internal static DateTimeOffset? RetryAt(BooruWatcherView watcher, DateTimeOffset now)
    {
        DateTimeOffset? unavailable = watcher.LastCheck is { Kind: DanbooruWatcherCheckKind.SourceUnavailable } check
            ? check.RetryAtUtc : null;
        DateTimeOffset? cooldown = watcher.CooldownUntil;
        DateTimeOffset? retry = cooldown > unavailable ? cooldown : unavailable ?? cooldown;
        return retry > now ? retry : null;
    }

    internal static DownloadsWatcherFindings? Findings(BooruCatalogSnapshot? catalog, DownloadsWatcherKey watcher,
        BooruContentFilter? filter = null, CancellationToken token = default, Storage.LegacyTrashReservations? reserved = null,
        IBooruQueuePort? queue = null, BooruWatcherCheckReportView? report = null, bool hideSensitive = false)
    {
        if (catalog is null) return null;
        int[] counts = new int[Enum.GetValues<DownloadsWatcherFindingState>().Length];
        List<DownloadsWatcherFinding> rows = new();
        int hidden = 0;
        foreach (BooruPostRecord post in catalog.Posts)
        {
            token.ThrowIfCancellationRequested();
            BooruPostKey identity = post.Identity;
            if (identity.SourceId != watcher.SourceId || identity.InstanceId != watcher.InstanceId) continue;
            DateTimeOffset? found = null;
            foreach (BooruFinding finding in post.Findings)
                if (finding.Kind == BooruFindingKind.Watcher && finding.WatcherId == watcher.WatcherId
                    && (found is null || finding.FoundAtUtc > found.Value)) found = finding.FoundAtUtc;
            if (found is null) continue;
            if (!catalog.CheckContent(post.Post, filter).IsAllowed
                || hideSensitive && post.Post.Rating != BooruPostClaimRating.General)
            {
                hidden++;
                continue;
            }
            DownloadsWatcherFindingState state = FindingState(post, reserved);
            counts[(int)state]++;
            rows.Add(new(identity, found.Value, state));
        }
        DownloadsWatcherFinding[] ordered = rows.OrderByDescending(row => row.FoundAtUtc)
            .ThenBy(row => row.Post.PostId, StringComparer.Ordinal).ToArray();
        var outcomes = queue?.GetFindingOutcomes(ordered.Where(row => row.State is DownloadsWatcherFindingState.Pending or DownloadsWatcherFindingState.Found)
            .Select(row => row.Post.PostId));
        Dictionary<string, BooruWatcherCheckRowState> reportStates = new(StringComparer.Ordinal);
        if (report != null)
            foreach (BooruWatcherCheckRowView row in report.Rows) reportStates[row.PostId] = row.State;
        List<DownloadsWatcherFindingProblem> problems = new();
        foreach (DownloadsWatcherFinding finding in ordered)
        {
            token.ThrowIfCancellationRequested();
            if (finding.State is DownloadsWatcherFindingState.Local or DownloadsWatcherFindingState.Cancelled) continue;
            BooruPostRecord post = catalog.TryGetPost(finding.Post)!;
            var problem = FindingProblem(post, finding, outcomes?.GetValueOrDefault(finding.Post.PostId),
                reportStates.TryGetValue(finding.Post.PostId, out var state) ? state : null, report?.FinishedAtUtc);
            if (problem != null) problems.Add(problem);
        }
        return new(ordered, counts) { HiddenCount = hidden, Problems = problems.ToArray() };
    }

    private static DownloadsWatcherFindingProblem? FindingProblem(BooruPostRecord post, DownloadsWatcherFinding finding,
        BooruOriginalDownloadOutcome? outcome, BooruWatcherCheckRowState? report, DateTimeOffset? reportTime)
    {
        const string reportKey = "booru.ui.watcher.checkReport.state";
        (string? cause, bool canRetry) = (finding.State, post.OriginalIntent, outcome?.State, report) switch
        {
            (DownloadsWatcherFindingState.LocalUnavailable, _, _, _) => ("downloads.watcher.finding.LocalUnavailable", false),
            (_, _, BooruOriginalDownloadState.Queued or BooruOriginalDownloadState.Linked
                or BooruOriginalDownloadState.ContentBlocked or BooruOriginalDownloadState.Cancelled, _) => (null, false),
            (_, _, BooruOriginalDownloadState.LinkFailed, _) => ("booru.ui.load.LinkFailed", true),
            (_, _, BooruOriginalDownloadState.DownloadFailed, _) => ("work.transferFailure", true),
            (_, _, _, BooruWatcherCheckRowState.TargetUnconfirmed) => (reportKey + "TargetUnconfirmed", true),
            (_, _, _, BooruWatcherCheckRowState.InMediaTrash) => (reportKey + "InMediaTrash", false),
            (_, BooruOriginalIntent.Unavailable, _, _) or (_, _, BooruOriginalDownloadState.Unavailable, _)
                or (_, _, null, BooruWatcherCheckRowState.OriginalUnavailable) =>
                (reportKey + "OriginalUnavailable", false),
            (_, BooruOriginalIntent.NotAdmitted, _, _) or (_, _, BooruOriginalDownloadState.NotAdmitted
                or BooruOriginalDownloadState.RefusalPending or BooruOriginalDownloadState.Interrupted, _)
                or (_, _, null, BooruWatcherCheckRowState.NotAdmitted) =>
                (reportKey + "NotAdmitted", true),
            _ => (null, false)
        };
        if (cause is null) return null;
        Uri? original = ReaderExternalLink.Parse(post.Post.Media.FirstOrDefault(media => media.Role == BooruPostClaimMediaRole.Original)?.Url);
        string? filename = Path.GetFileName(outcome?.LocalPath ?? post.LocalPath ?? original?.AbsolutePath);
        bool hasReportTime = report is BooruWatcherCheckRowState.TargetUnconfirmed or BooruWatcherCheckRowState.InMediaTrash
            or BooruWatcherCheckRowState.NotAdmitted or BooruWatcherCheckRowState.OriginalUnavailable;
        return new(finding, string.IsNullOrWhiteSpace(filename) ? "#" + post.PostId : filename, cause,
            canRetry, BooruMediaIdentity.PostUrl(post.Identity, post.Post.PostUrl)?.AbsoluteUri,
            outcome?.AssetId, outcome?.LocalPath, outcome?.TransferFailure, outcome?.Failure,
            outcome is { FailedAttempts: > 0 } ? outcome.FailedAttempts : null,
            outcome?.FailedAtUtc ?? (hasReportTime ? reportTime : null));
    }

    // The catalog link is a committed receipt. Its path must still exist to offer local media navigation,
    // which checks the exact original again against the media index.
    private static DownloadsWatcherFindingState FindingState(BooruPostRecord post, Storage.LegacyTrashReservations? reserved) => post switch
    {
        { LocalAssetId.Length: > 0 } => post.LocalPath is { } path && Path.IsPathFullyQualified(path) && reserved?.Contains(path) != true && File.Exists(path)
            ? DownloadsWatcherFindingState.Local : DownloadsWatcherFindingState.LocalUnavailable,
        { HasPendingOriginal: true } => DownloadsWatcherFindingState.Pending,
        { OriginalIntent: BooruOriginalIntent.Cancelled } => DownloadsWatcherFindingState.Cancelled,
        _ => DownloadsWatcherFindingState.Found
    };
}
