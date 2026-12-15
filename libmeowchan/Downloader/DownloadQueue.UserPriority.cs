namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;

public partial class DownloadQueue
{
    private sealed record UserPriorityState(long Generation, string Url, UserDownloadPriority Priority);
    private readonly ConditionalWeakTable<IThread, UserPriorityState> _userPriorities = new();
    private int _userHighDispatchStreak;
    private int _userHighAdmissionStreak;
    private AdaptiveRecheckSettings? _adaptiveRecheck;

    internal AdaptiveRecheckSettings? AdaptiveRecheck
    {
        get => Volatile.Read(ref _adaptiveRecheck);
        set => Volatile.Write(ref _adaptiveRecheck, value);
    }

    // Host must resolve the exact frozen watch ID to this IThread + WorkResource.
    // A stale generation cannot alter its successor, even if IThread is reused.
    internal bool SetUserPriority(IThread thread, WorkResource owner, UserDownloadPriority priority)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(owner);
        if (!Enum.IsDefined(priority)) throw new ArgumentOutOfRangeException(nameof(priority));
        List<QueuedDownload> ready;
        lock (_stateLock)
        {
            if (!OwnerStillCurrentLocked(thread, owner)) return false;
            _userPriorities.Remove(thread);
            _userPriorities.Add(thread, new(owner.Generation, owner.Url, priority));
            PulseCapacityLocked();
            // ReserveWorkersLocked retains pause/stop/target/filter gates. This
            // does not enqueue, retry, cancel or touch any active worker.
            ready = ReserveWorkersLocked();
        }
        StartWorkers(ready);
        _changes.Signal();
        return true;
    }

    internal bool SetCurrentUserPriority(IThread thread, UserDownloadPriority priority)
    {
        WorkResource? owner;
        lock (_stateLock) _workOwners.TryGetValue(thread, out owner);
        return owner != null && SetUserPriority(thread, owner, priority);
    }

    internal UserDownloadPriority GetUserPriority(IThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        lock (_stateLock) return GetUserPriorityLocked(thread);
    }

    /// <summary>
    /// P-055: the watch IDs whose thread has the user priority High, read under one lock for the whole projection
    /// instead of one lock per watch. Ascending, like the per-thread reads it replaces.
    /// </summary>
    internal long[] GetHighUserPriorityWatches(IReadOnlyList<KeyValuePair<long, IThread>> handles)
    {
        ArgumentNullException.ThrowIfNull(handles);
        List<long>? high = null;
        lock (_stateLock)
        {
            foreach (KeyValuePair<long, IThread> pair in handles)
                if (GetUserPriorityLocked(pair.Value) == UserDownloadPriority.High) (high ??= new()).Add(pair.Key);
        }
        if (high == null) return Array.Empty<long>();
        high.Sort();
        return high.ToArray();
    }

    private UserDownloadPriority GetUserPriorityLocked(IThread thread) =>
        GetPriorityOverrideLocked(thread) ?? UserDownloadPriority.Normal;

    private UserDownloadPriority? GetPriorityOverrideLocked(IThread thread)
        => _userPriorities.TryGetValue(thread, out UserPriorityState? state)
            && _workOwners.TryGetValue(thread, out WorkResource? owner)
            && state.Generation == owner.Generation && StringComparer.Ordinal.Equals(state.Url, owner.Url)
            && OwnerStillCurrentLocked(thread, owner)
                ? state.Priority : null;

    // Endgame shares the existing bounded burst with manual high priority, and never changes
    // either the user-visible priority or an explicitly chosen normal priority.
    private UserDownloadPriority GetDispatchPriorityLocked(IThread thread) => GetPriorityOverrideLocked(thread)
        ?? (AdaptiveRecheck != null && thread is BaseThread { IsInCatalogEndgame: true }
            ? UserDownloadPriority.High : UserDownloadPriority.Normal);

    // Pure peeks: NextWaiterLocked can be called repeatedly before acceptance.
    private UserDownloadPriority? PreferredUserGroupLocked(bool high, bool normal, bool admission)
        => UserPriorityPolicy.Preferred(high, normal, admission ? _userHighAdmissionStreak : _userHighDispatchStreak);

    private void RecordUserAdmissionLocked(IThread thread)
        => _userHighAdmissionStreak = UserPriorityPolicy.Advance(_userHighAdmissionStreak, GetUserPriorityLocked(thread));
}
