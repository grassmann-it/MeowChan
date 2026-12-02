using System;
using System.Collections.Generic;
using System.Linq;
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

internal sealed record DownloadsWatcherFindings(int Hits, int Pending, int Cancelled, BooruPostKey[] Originals);

internal static class DownloadsWatcherProjection
{
    internal static DownloadsWatcherFilter State(BooruWatcherView watcher, DateTimeOffset? retry,
        bool accountBlocked, bool sessionPaused) => watcher.Status switch
    {
        BooruWatcherStatus.Checking => DownloadsWatcherFilter.Checking,
        BooruWatcherStatus.Paused => DownloadsWatcherFilter.Paused,
        BooruWatcherStatus.Error => DownloadsWatcherFilter.Blocked,
        _ when retry.HasValue || accountBlocked || sessionPaused => DownloadsWatcherFilter.Blocked,
        _ => DownloadsWatcherFilter.Waiting
    };

    internal static int VisibleNewPosts(DanbooruWatcherCheckSummary check) =>
        Math.Max(0, check.NewPosts - check.HiddenCount);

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
        BooruContentFilter? filter = null)
    {
        if (catalog is null) return null;
        int hits = 0, pending = 0, cancelled = 0;
        List<BooruPostKey> originals = new();
        foreach (BooruPostRecord post in catalog.Posts)
        {
            if (post.Identity.SourceId != watcher.SourceId || post.Identity.InstanceId != watcher.InstanceId
                || !post.Findings.Any(finding => finding.Kind == BooruFindingKind.Watcher && finding.WatcherId == watcher.WatcherId)) continue;
            if (filter?.Evaluate(post.Post).IsAllowed == false) continue;
            hits++;
            if (post.LocalAssetId is { Length: > 0 }) originals.Add(post.Identity);
            else if (post.HasPendingOriginal) pending++;
            else if (post.OriginalIntent == BooruOriginalIntent.Cancelled) cancelled++;
        }
        return new(hits, pending, cancelled, originals.ToArray());
    }
}
