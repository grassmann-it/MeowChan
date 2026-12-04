using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.PluginHost.Secrets;

namespace MeowChan.Desktop.Booru;

internal enum DownloadsWatcherFilter { All, Waiting, Checking, Paused, Blocked }

internal readonly record struct DownloadsWatcherKey(string SourceId, string InstanceId, string WatcherId)
{
    internal static DownloadsWatcherKey From(IBooruSearchPort source, string watcherId) =>
        new(source.ProviderId, source.InstanceId, watcherId);
}

internal enum DownloadsWatcherFindingState { Found, Pending, Cancelled, Local, LocalUnavailable }

internal sealed record DownloadsWatcherFinding(BooruPostKey Post, DateTimeOffset FoundAtUtc, DownloadsWatcherFindingState State);

internal sealed record DownloadsWatcherFindings(DownloadsWatcherFinding[] Rows, int Pending, int Cancelled, int Local)
{
    internal int Hits => Rows.Length;
    internal DownloadsWatcherFinding? LatestLocal => Array.Find(Rows, row => row.State == DownloadsWatcherFindingState.Local);
}

internal static class DownloadsWatcherProjection
{
    internal static DownloadsWatcherFilter State(BooruWatcherView watcher, DateTimeOffset? retry,
        bool blocked) => watcher.Status switch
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

    internal static string? AccountProblem(BooruAccountStatus? status, string? errorCode)
    {
        if (status is { } account)
        {
            switch (account.State)
            {
                case BooruAccountState.StoreLocked:
                    return "booru.accounts.locked";
                case BooruAccountState.StoreUnavailable:
                case BooruAccountState.StoreDisabled:
                    return "booru.accounts.storeUnavailable";
                case BooruAccountState.ProfileUnavailable:
                    return "booru.accounts.unavailable";
                case BooruAccountState.Ready when account.Grants.HasFlag(BooruAccountGrant.Watcher):
                    break;
                default:
                    return "downloads.watcher.accountRequired";
            }
        }
        return errorCode switch
        {
            "account_required" => "downloads.watcher.accountRequired",
            BooruCodes.AccountUnavailable => "booru.failure.booru-account-unavailable",
            "http-401" or "http-403" => "booru.accounts.rejected",
            _ => null
        };
    }

    internal static DownloadsWatcherFindings? Findings(BooruCatalogSnapshot? catalog, DownloadsWatcherKey watcher,
        BooruContentFilter? filter = null, CancellationToken token = default, Storage.LegacyTrashReservations? reserved = null)
    {
        if (catalog is null) return null;
        int pending = 0, cancelled = 0, local = 0;
        List<DownloadsWatcherFinding> rows = new();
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
            if (catalog.ContentUnconfirmed?.Invoke(identity) == true || filter?.Evaluate(post.Post).IsAllowed == false) continue;
            DownloadsWatcherFindingState state = FindingState(post, reserved);
            if (state == DownloadsWatcherFindingState.Local) local++;
            if (state == DownloadsWatcherFindingState.Pending) pending++;
            if (state == DownloadsWatcherFindingState.Cancelled) cancelled++;
            rows.Add(new(identity, found.Value, state));
        }
        return new(rows.OrderByDescending(row => row.FoundAtUtc)
            .ThenBy(row => row.Post.PostId, StringComparer.Ordinal).ToArray(), pending, cancelled, local);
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
