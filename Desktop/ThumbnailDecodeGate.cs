using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop;

/// <summary>
/// Who is waiting for a decode slot. Image previews are what the user is looking at, posters are the video previews next to them, and
/// <see cref="Prefetch"/> is speculative work for posts that are not on screen yet: it is served only when no image and no poster waits.
/// </summary>
internal enum ThumbnailDecodePriority { Image, Poster, Prefetch }

/// <summary>
/// Bounds the thumbnail decodes of one page. Only real decodes take a slot (a memory-cache hit never does), and image previews are
/// served before queued video posters so the extra poster work cannot starve them. A poster is not starved forever either: after
/// <see cref="MaximumConsecutiveImages"/> image grants in a row, a waiting poster goes next. Prefetch work comes strictly after both and
/// has no such boost: visible previews always come first. A running decode is never interrupted, so a visible preview waits at most
/// for the decode that is running. Waiting is asynchronous and cancellable.
/// </summary>
internal sealed class ThumbnailDecodeGate
{
    /// <summary>Fairness constant, not a user-visible limit: how many images may pass a waiting poster in a row.</summary>
    internal const int MaximumConsecutiveImages = 8;
    /// <summary>
    /// Technical limit, deliberately not a setting: parallel thumbnail decodes of the archive page. Decodes compete with
    /// the UI thread and the native poster decoder for CPU and memory; more slots do not show visible rows sooner, they
    /// only delay the one the user looks at. Documented here instead of being a hidden literal at the call site.
    /// </summary>
    internal const int ArchiveSlots = 2;
    /// <summary>MR-03: at most two panel-sized inspector previews (including the next-post preload) decode at once.</summary>
    internal const int InspectorPostMediaSlots = 2;

    internal sealed class Waiter
    {
        internal readonly TaskCompletionSource<bool> Signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LinkedListNode<Waiter>? Node;
        internal ThumbnailDecodePriority Priority;
    }

    private readonly object _lock = new();
    private readonly LinkedList<Waiter> _images = new(), _posters = new(), _prefetches = new();
    private int _free;
    private int _imagesInARow;

    internal ThumbnailDecodeGate(int slots)
    {
        if (slots < 1) throw new ArgumentOutOfRangeException(nameof(slots));
        _free = slots;
    }

    /// <summary>Slots currently free (diagnostic and test aid).</summary>
    internal int Free { get { lock (_lock) return _free; } }

    /// <summary>Runs <paramref name="work"/> once a slot is free and gives the slot back afterwards, also on failure or cancellation.</summary>
    internal Task<T> RunAsync<T>(ThumbnailDecodePriority priority, Func<Task<T>> work, CancellationToken token) =>
        RunAsync(priority, work, token, ticket: null);

    /// <summary>
    /// Like <see cref="RunAsync{T}(ThumbnailDecodePriority, Func{Task{T}}, CancellationToken)"/>; while the work is queued, the
    /// <paramref name="ticket"/> can move it to a higher priority (a shared decode that a visible view joined, P-063).
    /// </summary>
    internal async Task<T> RunAsync<T>(ThumbnailDecodePriority priority, Func<Task<T>> work, CancellationToken token,
        ThumbnailDecodeTicket? ticket)
    {
        await WaitAsync(ticket?.Raise(priority) ?? priority, token, ticket).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested(); // Coverage can change while queued for a slot.
            return await work().ConfigureAwait(false);
        }
        finally { Release(); }
    }

    private async Task WaitAsync(ThumbnailDecodePriority priority, CancellationToken token, ThumbnailDecodeTicket? ticket)
    {
        token.ThrowIfCancellationRequested();
        Waiter waiter = new() { Priority = priority };
        lock (_lock)
        {
            if (_free > 0) { _free--; return; }
            LinkedList<Waiter> queue = QueueFor(priority);
            waiter.Node = queue.AddLast(waiter);
        }
        ticket?.Queued(this, waiter);
        using CancellationTokenRegistration registration = token.Register(() =>
        {
            lock (_lock)
            {
                if (waiter.Node?.List is not { } list) return; // Already granted: the owner releases the slot itself.
                list.Remove(waiter.Node);
                waiter.Node = null;
            }
            waiter.Signal.TrySetCanceled(token);
        });
        try { await waiter.Signal.Task.ConfigureAwait(false); }
        finally { ticket?.Queued(null, null); }
    }

    // Moves a still queued waiter to the end of a higher-priority queue; a granted or cancelled waiter is left alone.
    internal void Promote(Waiter waiter, ThumbnailDecodePriority priority)
    {
        lock (_lock)
        {
            if (priority >= waiter.Priority || waiter.Node?.List is not { } list) return;
            list.Remove(waiter.Node);
            waiter.Priority = priority;
            waiter.Node = QueueFor(priority).AddLast(waiter);
        }
    }

    private LinkedList<Waiter> QueueFor(ThumbnailDecodePriority priority) => priority switch
    {
        ThumbnailDecodePriority.Image => _images,
        ThumbnailDecodePriority.Poster => _posters,
        _ => _prefetches,
    };

    private void Release()
    {
        Waiter? next = null;
        lock (_lock)
        {
            bool posterTurn = _posters.Count > 0 && (_images.Count == 0 || _imagesInARow >= MaximumConsecutiveImages);
            // Prefetch work only gets a slot when no image and no poster waits; it never counts towards the poster boost.
            LinkedList<Waiter> queue = posterTurn ? _posters : _images.Count > 0 ? _images : _prefetches;
            if (queue.Count == 0) { _free++; return; }
            bool prefetchTurn = ReferenceEquals(queue, _prefetches);
            next = queue.First!.Value;
            queue.RemoveFirst();
            next.Node = null;
            if (!prefetchTurn) _imagesInARow = posterTurn ? 0 : _imagesInARow + (_posters.Count > 0 ? 1 : 0);
        }
        next.Signal.TrySetResult(true);
    }
}

/// <summary>
/// The priority of one shared decode (P-063). The decode starts at the priority of its first view; a view that joins it with a
/// higher priority (an image on screen joining a prefetch) raises it, and if the decode still waits for a gate slot it moves to
/// that queue at once. A decode that already runs is not affected.
/// </summary>
internal sealed class ThumbnailDecodeTicket
{
    private readonly object _lock = new();
    private ThumbnailDecodePriority _priority = ThumbnailDecodePriority.Prefetch;
    private ThumbnailDecodeGate? _gate;
    private ThumbnailDecodeGate.Waiter? _waiter;

    internal ThumbnailDecodePriority Priority { get { lock (_lock) return _priority; } }

    /// <summary>Raises the priority (lower enum value is more urgent) and moves a queued waiter.</summary>
    internal void Promote(ThumbnailDecodePriority priority)
    {
        ThumbnailDecodeGate? gate;
        ThumbnailDecodeGate.Waiter? waiter;
        lock (_lock)
        {
            if (priority >= _priority) return;
            _priority = priority;
            gate = _gate;
            waiter = _waiter;
        }
        if (gate != null && waiter != null) gate.Promote(waiter, priority);
    }

    // The more urgent of the requested and the already raised priority.
    internal ThumbnailDecodePriority Raise(ThumbnailDecodePriority requested)
    {
        Promote(requested);
        return Priority;
    }

    internal void Queued(ThumbnailDecodeGate? gate, ThumbnailDecodeGate.Waiter? waiter)
    {
        ThumbnailDecodePriority priority;
        lock (_lock) { _gate = gate; _waiter = waiter; priority = _priority; }
        // A view may have raised the priority between queueing and this registration.
        if (gate != null && waiter != null) gate.Promote(waiter, priority);
    }
}

/// <summary>
/// P-063: admits thumbnail decodes by the native pixel memory they need, not only by count. Each decode asks for its estimated
/// buffer bytes; decodes run together while their sum stays within the configured memory budget, in arrival order. A decode
/// larger than the whole budget is admitted alone, so nothing waits forever. Waiting is asynchronous and cancellable; the lease
/// is given back when the decode has published or dropped its buffers.
/// </summary>
internal sealed class PixelDecodeAdmission
{
    private sealed class Request(long bytes)
    {
        internal long Bytes { get; } = bytes;
        internal readonly TaskCompletionSource<IDisposable> Granted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LinkedListNode<Request>? Node;
    }

    private sealed class Lease(PixelDecodeAdmission owner, long bytes) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.Return(bytes);
        }
    }

    /// <summary>The admission shared by the archive, media and reader thumbnails; its budget follows the thumbnail memory budget.</summary>
    internal static PixelDecodeAdmission Shared { get; } = new(MediaThumbnailCache.DefaultBudgetBytes);

    private readonly object _lock = new();
    private readonly LinkedList<Request> _waiting = new();
    private long _budget;
    private long _inUse;
    private int _running;

    internal PixelDecodeAdmission(long budgetBytes) => _budget = Math.Max(1, budgetBytes);

    /// <summary>The budget in bytes; raising it admits waiting decodes at once, lowering it only affects new admissions.</summary>
    internal long BudgetBytes
    {
        get { lock (_lock) return _budget; }
        set
        {
            List<Request> granted;
            lock (_lock) { _budget = Math.Max(1, value); granted = Drain(); }
            Grant(granted);
        }
    }

    internal long BytesInUse { get { lock (_lock) return _inUse; } }
    internal int Waiting { get { lock (_lock) return _waiting.Count; } }

    /// <summary>Waits until <paramref name="bytes"/> fit into the budget next to the running decodes; dispose the result afterwards.</summary>
    internal async Task<IDisposable> AcquireAsync(long bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Request request;
        lock (_lock)
        {
            long weight = Math.Clamp(bytes, 0, _budget);
            if (_waiting.Count == 0 && Fits(weight)) return Take(weight);
            request = new Request(weight);
            request.Node = _waiting.AddLast(request);
        }
        using CancellationTokenRegistration registration = token.Register(() =>
        {
            List<Request> granted;
            lock (_lock)
            {
                if (request.Node?.List is null) return; // Already admitted: the caller disposes the lease.
                _waiting.Remove(request.Node);
                request.Node = null;
                granted = Drain(); // The head may have been the only one blocking smaller requests behind it.
            }
            request.Granted.TrySetCanceled(token);
            Grant(granted);
        });
        return await request.Granted.Task.ConfigureAwait(false);
    }

    private bool Fits(long weight) => _running == 0 || _inUse + weight <= _budget;

    private Lease Take(long weight)
    {
        _inUse += weight;
        _running++;
        return new Lease(this, weight);
    }

    private void Return(long bytes)
    {
        List<Request> granted;
        lock (_lock)
        {
            _inUse = Math.Max(0, _inUse - bytes);
            _running = Math.Max(0, _running - 1);
            granted = Drain();
        }
        Grant(granted);
    }

    // Under the lock: admits waiting requests in arrival order while they fit. A request keeps the weight it was queued with.
    private List<Request> Drain()
    {
        List<Request> granted = new();
        while (_waiting.First is { } head && Fits(head.Value.Bytes))
        {
            Request request = head.Value;
            _waiting.RemoveFirst();
            request.Node = null;
            granted.Add(request);
            _inUse += request.Bytes;
            _running++;
        }
        return granted;
    }

    // Outside the lock. A request is only granted after it left the queue, so a cancellation can no longer win.
    private void Grant(List<Request> granted)
    {
        foreach (Request request in granted)
        {
            Lease? lease = new(this, request.Bytes);
            try
            {
                if (request.Granted.TrySetResult(lease)) lease = null;
            }
            finally { lease?.Dispose(); }
        }
    }
}
