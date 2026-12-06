using System;

namespace MeowChan.Booru;

internal sealed partial class DanbooruWatcherScheduler
{
    // A finished successful watcher check is passive evidence of reachability only within a fixed
    // freshness window. The fetch interval (the profile's cadence setting) must not stretch it: at
    // 10,080 minutes a 2 x interval window would keep observations of up to fourteen days fresh.
    internal static readonly TimeSpan ReachabilityFreshness = TimeSpan.FromHours(2);

    // Unlike GetSnapshot/GetStatus, this query cannot persist a corrected cooldown. A recent
    // successful watcher request is our passive evidence of reachability; never probe the source.
    internal bool CanPeriodicallyVerifyOriginal(string watcherId)
    {
        lock (_sync)
        {
            DateTimeOffset now = _time.GetUtcNow();
            if (_lifetime == null || !_loaded || _stopping || _sessionPaused || _fault != null || _backoffUntil > now
                || !_watchers.TryGetValue(watcherId, out DanbooruWatcher? watcher)
                || !_lastChecks.TryGetValue(watcherId, out DanbooruWatcherCheckSummary? last)) return false;
            if (!IsRecentReachableWatch(watcher.State, last, now)) return false;
            try { return !(_search.GetProviderCooldownUntilUtc() > now); }
            catch (Exception error) when (error is not OutOfMemoryException) { return false; }
        }
    }

    internal static bool IsRecentReachableWatch(DanbooruWatcherState state, DanbooruWatcherCheckSummary last,
        DateTimeOffset now) =>
        state is DanbooruWatcherState.Active or DanbooruWatcherState.Checking
        && last.PagesRead > 0
        && last.Kind is DanbooruWatcherCheckKind.Completed or DanbooruWatcherCheckKind.BaselineEstablished
            or DanbooruWatcherCheckKind.PartialBudgetLimited
        && last.FinishedAtUtc <= now && now - last.FinishedAtUtc <= ReachabilityFreshness;
}
