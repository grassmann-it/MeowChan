using System;

namespace MeowChan.Booru;

internal sealed partial class DanbooruWatcherScheduler
{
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
            if (!IsRecentReachableWatch(watcher.State, last, now, _options.Interval)) return false;
            try { return !(_search.GetProviderCooldownUntilUtc() > now); }
            catch (Exception error) when (error is not OutOfMemoryException) { return false; }
        }
    }

    internal static bool IsRecentReachableWatch(DanbooruWatcherState state, DanbooruWatcherCheckSummary last,
        DateTimeOffset now, TimeSpan interval) =>
        state is DanbooruWatcherState.Active or DanbooruWatcherState.Checking
        && last.PagesRead > 0
        && last.Kind is DanbooruWatcherCheckKind.Completed or DanbooruWatcherCheckKind.BaselineEstablished
            or DanbooruWatcherCheckKind.PartialBudgetLimited
        && last.FinishedAtUtc <= now && (now - last.FinishedAtUtc).Ticks / 2 <= interval.Ticks;
}
