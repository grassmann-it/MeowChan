namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Session-local bounded FIFO admission, rotating sources and both work classes.</summary>
internal sealed class MetadataAdmission
{
    private const int MaximumWaiters = 256;
    private readonly object _sync = new();
    private readonly LinkedList<Waiter> _waiting = new();
    private readonly Dictionary<string, Source> _sources = new(StringComparer.Ordinal);
    private TaskCompletionSource? _overflowChanged;
    private int _active;
    private long _round;
    private bool _preferManual = true;
    private bool _closed;
    private bool _paused;

    public (int Active, int Waiting) Snapshot { get { lock (_sync) return (_active, _waiting.Count); } }

    public async Task<IDisposable> AcquireAsync(string sourceId, DownloadPriority priority, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        if (!Enum.IsDefined(priority)) throw new ArgumentOutOfRangeException(nameof(priority));
        LinkedListNode<Waiter> node;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task overflowChanged;
            lock (_sync)
            {
                if (_closed) throw new QueueStoppingException(token);
                if (_waiting.Count < MaximumWaiters)
                {
                    if (!_sources.TryGetValue(sourceId, out Source? source))
                        _sources.Add(sourceId, source = new Source { LastDispatch = _round });
                    if (_waiting.Count == 0 && !_paused && _active < 4 && !source.Active)
                        return GrantLocked(sourceId, source, priority);

                    source.Waiters++;
                    node = _waiting.AddLast(new Waiter(sourceId, source, priority, token));
                    if (!source.Active) DispatchLocked();
                    break;
                }
                // Only overflow callers share a signal, and only while registration is full.
                overflowChanged = (_overflowChanged ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
            await overflowChanged.WaitAsync(token).ConfigureAwait(false);
        }

        using CancellationTokenRegistration cancellation = token.UnsafeRegister(_ => Cancel(node), null);
        return await node.Value.Admitted.Task.ConfigureAwait(false);
    }

    public void SetPaused(bool paused)
    {
        lock (_sync)
        {
            _paused = paused;
            if (!paused) DispatchLocked();
        }
    }

    public void Close()
    {
        lock (_sync)
        {
            _closed = true;
            while (_waiting.First is { } node)
            {
                Waiter waiter = RemoveLocked(node);
                RetireLocked(waiter.Id, waiter.Source);
                waiter.Admitted.SetException(new QueueStoppingException(waiter.Token));
            }
        }
    }

    private void DispatchLocked()
    {
        while (!_closed && !_paused && _active < 4 && ChooseLocked() is { } node)
        {
            Waiter waiter = RemoveLocked(node);
            if (waiter.Token.IsCancellationRequested)
            {
                RetireLocked(waiter.Id, waiter.Source);
                waiter.Admitted.SetCanceled(waiter.Token);
                continue;
            }
            Lease? lease = null;
            try
            {
                lease = GrantLocked(waiter.Id, waiter.Source, waiter.Priority);
                waiter.Admitted.SetResult(lease);
                lease = null; // AcquireAsync delivers the lease to the admitted caller.
            }
            finally { lease?.Dispose(); }
        }
    }

    private Lease GrantLocked(string id, Source source, DownloadPriority priority)
    {
        source.Active = true;
        source.LastDispatch = ++_round;
        _active++;
        _preferManual = priority != DownloadPriority.Manual;
        return new Lease(this, id, source);
    }

    private void Cancel(LinkedListNode<Waiter> node)
    {
        lock (_sync)
        {
            // A granted lease belongs to the acquire call. Cancelling a queued
            // request cannot take a slot back from its new owner.
            if (node.List == null) return;
            Waiter waiter = RemoveLocked(node);
            RetireLocked(waiter.Id, waiter.Source);
            waiter.Admitted.SetCanceled(waiter.Token);
        }
    }

    private Waiter RemoveLocked(LinkedListNode<Waiter> node)
    {
        _waiting.Remove(node);
        TaskCompletionSource? overflowChanged = _overflowChanged;
        _overflowChanged = null;
        overflowChanged?.SetResult();
        node.Value.Source.Waiters--;
        return node.Value;
    }

    private LinkedListNode<Waiter>? ChooseLocked()
    {
        DownloadPriority preferred = _preferManual ? DownloadPriority.Manual : DownloadPriority.BoardDiscovery;
        LinkedListNode<Waiter>? chosen = null;
        for (LinkedListNode<Waiter>? node = _waiting.First; node != null; node = node.Next)
        {
            if (node.Value.Source.Active) continue;
            bool matches = node.Value.Priority == preferred;
            bool chosenMatches = chosen?.Value.Priority == preferred;
            if (chosen == null || matches && !chosenMatches || matches == chosenMatches
                && node.Value.Source.LastDispatch < chosen.Value.Source.LastDispatch) chosen = node;
        }
        return chosen;
    }

    private void Release(string id, Source source)
    {
        lock (_sync)
        {
            source.Active = false;
            _active--;
            RetireLocked(id, source);
            DispatchLocked();
        }
    }
    private void RetireLocked(string id, Source source)
    {
        if (!source.Active && source.Waiters == 0) _sources.Remove(id);
    }
    private sealed class Source { public bool Active; public int Waiters; public long LastDispatch; }
    private sealed record Waiter(string Id, Source Source, DownloadPriority Priority, CancellationToken Token)
    {
        public TaskCompletionSource<IDisposable> Admitted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Lease(MetadataAdmission owner, string id, Source source) : IDisposable
    {
        private MetadataAdmission? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(id, source);
    }
}
