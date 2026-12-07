using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Booru;

namespace MeowChan.Desktop.Booru;

internal enum BooruWatcherListStatus { Loading, Ready, Empty, Failed }

/// <summary>One watcher row: the port's view plus the UI-only state of the running command.</summary>
internal sealed record BooruWatcherRowView(
    BooruWatcherView Watcher,
    bool Busy = false,
    BooruNotice? Message = null,
    bool ConfirmingRemoval = false)
{
    internal string WatcherId => Watcher.WatcherId;
}

internal sealed record BooruWatcherListView(
    BooruWatcherListStatus Status,
    ImmutableArray<BooruWatcherRowView> Rows,
    bool Creating,
    BooruNotice? Notice,
    string? Code,
    BooruCatalogUsageView? Storage = null,
    bool Resetting = false);

/// <summary>Why a command is unavailable; the view shows it as the disabled button's explanation.</summary>
internal enum BooruWatcherBlock { None, Busy, Removed, Paused, Checking, CoolingDown, NotPaused, SourceWithheld }

/// <summary>
/// Watcher list and commands, including the explicit host cooldown reset. Checks are refused locally during
/// a check or provider cooldown. A paused watcher can run one explicit check. Opening the list reads locally.
/// </summary>
internal sealed class BooruWatcherListModel : IDisposable
{
    private readonly object _gate = new();
    private readonly IBooruWatcherPort _port;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _lifetime = new();
    private long _refreshId;
    private BooruWatcherListView _view = new(BooruWatcherListStatus.Loading, ImmutableArray<BooruWatcherRowView>.Empty, false, null, null);
    private bool _portRefreshPending;
    private bool _portRefreshRunning;
    private bool _disposed;

    internal BooruWatcherListModel(IBooruWatcherPort port, TimeProvider clock)
    {
        _port = port;
        _clock = clock;
        _port.Changed += OnPortChanged;
        _port.FindingsChanged += OnFindingsChanged;
    }

    internal event Action? Changed;

    internal BooruWatcherListView View { get { lock (_gate) return _view; } }
    internal event Action<WatcherFindingInvalidation>? FindingInvalidated
    {
        add => _port.FindingInvalidated += value;
        remove => _port.FindingInvalidated -= value;
    }

    internal event Action? FindingsInvalidated;

    internal long FindingsRevision => _port.FindingsRevision;

    /// <summary>Watchers that still observe anything (everything but removed ones).</summary>
    internal int Count => View.Rows.Count(row => row.Watcher.Status != BooruWatcherStatus.Removed);

    internal async Task<bool> CanOpenFindingAsync(string watcherId, BooruPostKey post)
    {
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed) return false;
            token = _lifetime.Token;
        }
        try { return await _port.CanOpenFindingAsync(watcherId, post, token).ConfigureAwait(false) && !token.IsCancellationRequested; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
    }

    /// <summary>Cooldown that is still in force at this moment, or null (a passed cooldown is simply over).</summary>
    internal DateTimeOffset? ActiveCooldown(BooruWatcherView watcher) =>
        watcher.CooldownUntil is { } until && _clock.GetUtcNow() < until
            ? until : null;

    /// <summary>The source's plugin withholds automatic watchers; stored ones are kept but cannot be changed or run.</summary>
    internal bool SourceWithheld => _port.IsWithheld;

    internal BooruWatcherBlock CheckBlock(BooruWatcherRowView row) => row.Busy ? BooruWatcherBlock.Busy
        : SourceWithheld ? BooruWatcherBlock.SourceWithheld
        : row.Watcher.Status switch
        {
            BooruWatcherStatus.Removed => BooruWatcherBlock.Removed,
            // A paused watcher may be checked once on explicit request; it stays paused afterwards.
            BooruWatcherStatus.Checking => BooruWatcherBlock.Checking,
            _ when ActiveCooldown(row.Watcher) is not null => BooruWatcherBlock.CoolingDown,
            _ => BooruWatcherBlock.None
        };

    internal BooruWatcherBlock PauseBlock(BooruWatcherRowView row) => row.Busy ? BooruWatcherBlock.Busy
        : SourceWithheld ? BooruWatcherBlock.SourceWithheld
        : row.Watcher.Status switch
        {
            BooruWatcherStatus.Removed => BooruWatcherBlock.Removed,
            BooruWatcherStatus.Paused => BooruWatcherBlock.Paused,
            _ => BooruWatcherBlock.None
        };

    internal BooruWatcherBlock ResumeBlock(BooruWatcherRowView row) => row.Busy ? BooruWatcherBlock.Busy
        : SourceWithheld ? BooruWatcherBlock.SourceWithheld
        : row.Watcher.Status switch
        {
            BooruWatcherStatus.Paused => BooruWatcherBlock.None,
            BooruWatcherStatus.Removed => BooruWatcherBlock.Removed,
            _ => BooruWatcherBlock.NotPaused
        };

    internal BooruWatcherBlock RemoveBlock(BooruWatcherRowView row) => row.Busy ? BooruWatcherBlock.Busy
        : SourceWithheld ? BooruWatcherBlock.SourceWithheld
        : row.Watcher.Status == BooruWatcherStatus.Removed ? BooruWatcherBlock.Removed : BooruWatcherBlock.None;

    /// <summary>"Restart from now" is offered only while the remaining new posts cannot be reached.</summary>
    internal static bool CanRestartFromNow(BooruWatcherView watcher) =>
        watcher.Status != BooruWatcherStatus.Removed && watcher.ErrorCode == BooruCodes.ContinuationBlocked;

    internal BooruWatcherBlock RestartBlock(BooruWatcherRowView row) => row.Busy ? BooruWatcherBlock.Busy
        : SourceWithheld ? BooruWatcherBlock.SourceWithheld
        : row.Watcher.Status == BooruWatcherStatus.Removed ? BooruWatcherBlock.Removed : BooruWatcherBlock.None;

    // ---- list ----------------------------------------------------------------------------

    internal async Task RefreshAsync()
    {
        long id;
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed) return;
            id = ++_refreshId;
            token = _lifetime.Token;
        }
        IReadOnlyList<BooruWatcherView> list;
        try { list = await _port.ListAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            lock (_gate)
            {
                if (id != _refreshId || _disposed) return;
                _view = _view with
                {
                    Status = BooruWatcherListStatus.Failed,
                    Code = exception is BooruPortException port ? port.Code : BooruCodes.Exception
                };
            }
            RaiseChanged();
            return;
        }
        // The catalog size is a convenience next to the list: a failed read only hides the warning.
        BooruCatalogUsageView? storage;
        try { storage = await _port.GetCatalogUsageAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        catch (Exception exception) when (exception is not OutOfMemoryException) { storage = null; }
        lock (_gate)
        {
            if (id != _refreshId || _disposed) return;
            // Keep the UI-only state (busy, message, open confirmation) of rows that still exist.
            Dictionary<string, BooruWatcherRowView> previous = _view.Rows.ToDictionary(row => row.WatcherId, StringComparer.Ordinal);
            ImmutableArray<BooruWatcherRowView> rows = list
                .Where(watcher => watcher.Status != BooruWatcherStatus.Removed)
                .Select(watcher => previous.TryGetValue(watcher.WatcherId, out BooruWatcherRowView? old)
                    ? old with { Watcher = watcher } : new BooruWatcherRowView(watcher))
                .ToImmutableArray();
            _view = _view with
            {
                Rows = rows, Code = null, Storage = storage,
                Status = rows.IsEmpty ? BooruWatcherListStatus.Empty : BooruWatcherListStatus.Ready
            };
        }
        RaiseChanged();
    }

    private void OnFindingsChanged()
    {
        OnPortChanged();
        // A locked catalog can delay the read. Invalidate the identification shown by the preceding read now.
        FindingsInvalidated?.Invoke();
        RaiseChanged();
    }

    private void OnPortChanged()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _portRefreshPending = true;
            if (_portRefreshRunning) return;
            _portRefreshRunning = true;
        }
        _ = Task.Run(RefreshPortChangesAsync);
    }

    private async Task RefreshPortChangesAsync()
    {
        try
        {
            while (true)
            {
                lock (_gate)
                {
                    if (_disposed || !_portRefreshPending) return;
                    _portRefreshPending = false;
                }
                await RefreshAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            bool again;
            lock (_gate)
            {
                _portRefreshRunning = false;
                again = !_disposed && _portRefreshPending;
            }
            if (again) OnPortChanged();
        }
    }

    internal void Tick() => RaiseChanged();

    internal void DismissNotice()
    {
        lock (_gate)
        {
            if (_view.Notice is null) return;
            _view = _view with { Notice = null };
        }
        RaiseChanged();
    }

    // ---- create (from the search tab) ----------------------------------------------------------

    /// <summary>True when a live watcher for exactly this canonical query already exists.</summary>
    internal bool HasWatcherFor(string canonicalQuery) => View.Rows.Any(row =>
        row.Watcher.Status != BooruWatcherStatus.Removed
        && string.Equals(row.Watcher.Query, canonicalQuery, StringComparison.Ordinal));

    internal async Task<BooruWatcherCommandResult> CreateAsync(string canonicalQuery)
    {
        if (SourceWithheld) return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, BooruCodes.SourceWithheld);
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed) return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, "closed");
            if (_view.Creating) return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, "busy");
            _view = _view with { Creating = true };
            token = _lifetime.Token;
        }
        RaiseChanged();
        BooruWatcherCommandResult result = await RunAsync(() => _port.CreateAsync(canonicalQuery, token)).ConfigureAwait(false);
        lock (_gate) _view = _view with { Creating = false };
        RaiseChanged();
        if (result.Status == BooruWatcherCommandStatus.Done) await RefreshAsync().ConfigureAwait(false);
        return result;
    }

    // ---- row commands ----------------------------------------------------------------------

    internal Task<BooruWatcherCommandResult?> CheckNowAsync(string watcherId)
    {
        bool paused = View.Rows.Any(row => row.WatcherId == watcherId && row.Watcher.Status == BooruWatcherStatus.Paused);
        return CommandAsync(watcherId, CheckBlock, (id, token) => _port.CheckNowAsync(id, token),
            result => CheckMessage(result, paused), refreshAfter: true);
    }

    internal Task<BooruWatcherCommandResult?> PauseAsync(string watcherId) => CommandAsync(watcherId, PauseBlock,
        (id, token) => _port.PauseAsync(id, token), _ => new BooruNotice(BooruNoticeKind.Info, "booru.ui.watcher.msg.paused"), refreshAfter: true);

    internal Task<BooruWatcherCommandResult?> PauseForOneHourAsync(string watcherId) => CommandAsync(watcherId, PauseBlock,
        _port.PauseForOneHourAsync, _ => null, refreshAfter: true);

    internal Task<BooruWatcherCommandResult?> PauseUntilTomorrowAsync(string watcherId) => CommandAsync(watcherId, PauseBlock,
        _port.PauseUntilTomorrowAsync, _ => null, refreshAfter: true);

    internal Task<BooruWatcherCommandResult?> ResumeAsync(string watcherId) => CommandAsync(watcherId, ResumeBlock,
        (id, token) => _port.ResumeAsync(id, token), _ => new BooruNotice(BooruNoticeKind.Info, "booru.ui.watcher.msg.resumed"), refreshAfter: true);

    /// <summary>Accepts the gap: the watcher restarts from now under the same query (local media stay).</summary>
    internal Task<BooruWatcherCommandResult?> RestartFromNowAsync(string watcherId) => CommandAsync(watcherId, RestartBlock,
        (id, token) => _port.RestartFromNowAsync(id, token), _ => new BooruNotice(BooruNoticeKind.Success, "booru.ui.watcher.msg.restarted"),
        refreshAfter: true);

    /// <summary>Clears only the Danbooru host/provider cooldown; it never starts a check or queues an original.</summary>
    internal async Task<BooruWatcherCommandResult> ResetProviderCooldownAsync()
    {
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed) return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, "closed");
            if (_view.Resetting) return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, "busy");
            _view = _view with { Resetting = true, Notice = null };
            token = _lifetime.Token;
        }
        RaiseChanged();
        BooruWatcherCommandResult result = await RunAsync(() => _port.ResetProviderCooldownAsync(token)).ConfigureAwait(false);
        lock (_gate)
        {
            _view = _view with
            {
                Resetting = false,
                Notice = result.Status == BooruWatcherCommandStatus.Done
                    ? new BooruNotice(BooruNoticeKind.Success, "booru.ui.watcher.msg.cooldownReset")
                    : result.Status == BooruWatcherCommandStatus.Cooldown && result.RetryAt is { } until
                        && !string.IsNullOrEmpty(result.RemainingCooldownSource)
                        ? new BooruNotice(BooruNoticeKind.Warning, "booru.ui.status.cooldown",
                            new object?[] { until.ToLocalTime(), result.RemainingCooldownSource })
                        : FailureMessage(result)
            };
        }
        RaiseChanged();
        // Refresh after both success and failure: a failed persistence/admission path must not leave
        // a false success state in the list, and the notice remains while the read converges.
        await RefreshAsync().ConfigureAwait(false);
        return result;
    }

    /// <summary>First step of removal: only opens the inline confirmation; nothing is removed yet.</summary>
    internal void RequestRemoval(string watcherId)
    {
        lock (_gate)
        {
            int index = _view.Rows.IndexWhere(row => row.WatcherId == watcherId);
            if (_disposed || index < 0 || RemoveBlock(_view.Rows[index]) != BooruWatcherBlock.None) return;
            // One open confirmation at a time.
            _view = _view with
            {
                Rows = _view.Rows.Select(row => row with { ConfirmingRemoval = row.WatcherId == watcherId }).ToImmutableArray()
            };
        }
        RaiseChanged();
    }

    internal void CancelRemoval(string watcherId)
    {
        lock (_gate)
        {
            int index = _view.Rows.IndexWhere(row => row.WatcherId == watcherId);
            if (index < 0 || !_view.Rows[index].ConfirmingRemoval) return;
            _view = _view with { Rows = _view.Rows.SetItem(index, _view.Rows[index] with { ConfirmingRemoval = false }) };
        }
        RaiseChanged();
    }

    /// <summary>Second step: removes the observation only. Local media, source tags and your tags stay.</summary>
    internal async Task<BooruWatcherCommandResult?> ConfirmRemovalAsync(string watcherId)
    {
        lock (_gate)
        {
            int index = _view.Rows.IndexWhere(row => row.WatcherId == watcherId);
            if (_disposed || index < 0 || !_view.Rows[index].ConfirmingRemoval) return null;
        }
        BooruWatcherCommandResult? result = await CommandAsync(watcherId, RemoveBlock,
            (id, token) => _port.RemoveAsync(id, token), _ => null, refreshAfter: false).ConfigureAwait(false);
        if (result is { Status: BooruWatcherCommandStatus.Done })
        {
            lock (_gate)
            {
                _view = _view with
                {
                    Rows = _view.Rows.Where(row => row.WatcherId != watcherId).ToImmutableArray(),
                    Notice = new BooruNotice(BooruNoticeKind.Success, "booru.ui.watcher.msg.removed")
                };
                if (_view.Rows.IsEmpty) _view = _view with { Status = BooruWatcherListStatus.Empty };
            }
            RaiseChanged();
        }
        else
        {
            lock (_gate)
            {
                int index = _view.Rows.IndexWhere(row => row.WatcherId == watcherId);
                if (index >= 0) _view = _view with { Rows = _view.Rows.SetItem(index, _view.Rows[index] with { ConfirmingRemoval = false }) };
            }
            RaiseChanged();
        }
        return result;
    }

    private async Task<BooruWatcherCommandResult?> CommandAsync(string watcherId, Func<BooruWatcherRowView, BooruWatcherBlock> block,
        Func<string, CancellationToken, Task<BooruWatcherCommandResult>> call,
        Func<BooruWatcherCommandResult, BooruNotice?> success, bool refreshAfter)
    {
        CancellationToken token;
        lock (_gate)
        {
            int index = _view.Rows.IndexWhere(row => row.WatcherId == watcherId);
            // The decision uses the latest known state, never a stale button: a paused, cooling,
            // checking or removed watcher never reaches the port.
            if (_disposed || index < 0 || block(_view.Rows[index]) != BooruWatcherBlock.None) return null;
            _view = _view with { Rows = _view.Rows.SetItem(index, _view.Rows[index] with { Busy = true, Message = null }) };
            token = _lifetime.Token;
        }
        RaiseChanged();
        BooruWatcherCommandResult result = await RunAsync(() => call(watcherId, token)).ConfigureAwait(false);
        lock (_gate)
        {
            int index = _view.Rows.IndexWhere(row => row.WatcherId == watcherId);
            if (index >= 0)
            {
                BooruNotice? message = result.Status == BooruWatcherCommandStatus.Done ? success(result) : FailureMessage(result);
                _view = _view with { Rows = _view.Rows.SetItem(index, _view.Rows[index] with { Busy = false, Message = message }) };
            }
        }
        RaiseChanged();
        if (refreshAfter) await RefreshAsync().ConfigureAwait(false);
        return result;
    }

    private static async Task<BooruWatcherCommandResult> RunAsync(Func<Task<BooruWatcherCommandResult>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (OperationCanceledException) { return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, "canceled"); }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, "exception");
        }
    }

    /// <summary>A check of a paused watcher says that it was one-time and that the watcher is still paused.</summary>
    private static BooruNotice CheckMessage(BooruWatcherCommandResult result, bool wasPaused)
    {
        if (wasPaused)
            return new BooruNotice(BooruNoticeKind.Success, "booru.ui.watcher.msg.checkedPaused", new object?[] { result.NewPosts, result.Queued });
        return result.NewPosts == 0
            ? new BooruNotice(BooruNoticeKind.Success, "booru.ui.watcher.msg.checkedNone")
            : new BooruNotice(BooruNoticeKind.Success, "booru.ui.watcher.msg.checked", new object?[] { result.NewPosts, result.Queued });
    }

    private static BooruNotice FailureMessage(BooruWatcherCommandResult result) => result.Status switch
    {
        BooruWatcherCommandStatus.Rejected => new BooruNotice(BooruNoticeKind.Warning, "booru.ui.watcher.reject", new object?[] { result.Code ?? string.Empty }),
        BooruWatcherCommandStatus.RateLimited => new BooruNotice(BooruNoticeKind.Warning, "booru.ui.watcher.msg.rateLimited",
            new object?[] { result.RetryAt?.ToLocalTime() }),
        BooruWatcherCommandStatus.Cooldown => new BooruNotice(BooruNoticeKind.Warning, "booru.ui.watcher.msg.cooldown",
            new object?[] { result.RetryAt?.ToLocalTime() }),
        BooruWatcherCommandStatus.Offline => new BooruNotice(BooruNoticeKind.Warning, "booru.ui.watcher.msg.offline"),
        _ => new BooruNotice(BooruNoticeKind.Error, "booru.ui.watcher.msg.failed", new object?[] { result.Code ?? "error" })
    };

    private void RaiseChanged() => Changed?.Invoke();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _refreshId++;
        }
        _port.Changed -= OnPortChanged;
        _port.FindingsChanged -= OnFindingsChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
        Changed = null;
    }
}
