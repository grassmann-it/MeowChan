using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;

namespace MeowChan.Desktop.Warmstart;

/// <summary>Coalesces Ready projections and runs captures and disk work on a worker.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The publication gate never allocates a native wait handle and remains usable while a delayed worker exits after terminal flush.")]
internal sealed class WarmstartWriter(WarmstartStore store, TimeProvider clock) : IWarmstartWriter
{
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumDelay = TimeSpan.FromSeconds(10);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _publication = new(1, 1);
    private readonly Dictionary<string, Checkpoint> _pending = new(StringComparer.Ordinal);
    private bool _workerRunning;
    private bool _terminal;

    private sealed record Checkpoint(string Section, int Schema, string Revision, long Generation,
        long FirstOffer, long LastOffer, Func<ReadOnlyMemory<byte>> Capture);

    public void Offer(string section, int schema, string sourceRevision, Func<ReadOnlyMemory<byte>> capture)
    {
        if (!WarmstartStore.ValidSection(section) || schema < 1 || !WarmstartEnvelope.ValidMetadata(sourceRevision))
            throw new ArgumentException("Invalid checkpoint metadata.");
        ArgumentNullException.ThrowIfNull(capture);
        lock (_gate)
        {
            if (_terminal || !store.TryGetPublication(section, out long generation)) return;
            long now = clock.GetTimestamp();
            long first = _pending.TryGetValue(section, out Checkpoint? previous) && previous.Generation == generation
                ? previous.FirstOffer : now;
            _pending[section] = new(section, schema, sourceRevision, generation, first, now, capture);
            if (_workerRunning) return;
            _workerRunning = true;
            _ = Task.Run(RunAsync);
        }
    }

    public void Invalidate(string section) => store.Invalidate(section);
    public void InvalidateAll() => store.Invalidate(null);

    internal void Discard(string? section)
    {
        lock (_gate)
        {
            if (section is null) _pending.Clear();
            else _pending.Remove(section);
        }
    }

    // Same worker path for a page switch, while continuing to accept Ready projections.
    internal Task FlushAsync(CancellationToken token) =>
        Task.Run(() => PublishPendingAsync(force: true, admission: null, token), token);

    public Task FlushTerminalAsync(CancellationToken token) => FlushTerminalAsync(null, token);

    // The host can lend its TerminalOpen admission after ordinary admission has been sealed.
    internal Task FlushTerminalAsync(ProfileAdmissionToken? admission, CancellationToken token)
    {
        lock (_gate) _terminal = true;
        return Task.Run(() => PublishPendingAsync(force: true, admission, token), token);
    }

    private async Task RunAsync()
    {
        while (true)
        {
            TimeSpan delay;
            lock (_gate)
            {
                if (_terminal || _pending.Count == 0 || !store.IsReady)
                {
                    _workerRunning = false;
                    return;
                }
                long now = clock.GetTimestamp();
                delay = _pending.Values.Min(item => Remaining(item, now));
            }

            if (delay > TimeSpan.Zero) await Task.Delay(delay, clock).ConfigureAwait(false);
            await PublishPendingAsync(force: false, admission: null, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task PublishPendingAsync(bool force, ProfileAdmissionToken? admission, CancellationToken token)
    {
        await _publication.WaitAsync(token).ConfigureAwait(false);
        try
        {
            List<Checkpoint> due = [];
            lock (_gate)
            {
                if (_terminal && !force) return;
                long now = clock.GetTimestamp();
                foreach (Checkpoint item in _pending.Values)
                    if (force || Remaining(item, now) <= TimeSpan.Zero)
                        due.Add(item);
                foreach (Checkpoint item in due) _pending.Remove(item.Section);
            }

            foreach (Checkpoint item in due)
            {
                token.ThrowIfCancellationRequested();
                if (!store.IsPublicationCurrent(item.Section, item.Generation)) continue;
                ProfileAdmissionToken? own = null;
                try
                {
                    if (admission is null)
                    {
                        try { own = store.EnterOrdinaryWriter(token); }
                        catch (InvalidOperationException) when (!store.IsReady)
                        {
                            // Host shutdown sealed ordinary entry before this item could start.
                            // The pending terminal writer can still publish it under its reserved token.
                            lock (_gate)
                                if (store.IsPublicationCurrent(item.Section, item.Generation))
                                    _pending.TryAdd(item.Section, item);
                            continue;
                        }
                    }
                    DateTimeOffset capturedAtUtc = clock.GetUtcNow();
                    store.Publish(item.Section, item.Schema, item.Revision, item.Generation, capturedAtUtc,
                        item.Capture(), (admission ?? own)!, token);
                }
                catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
                {
                    // Optional cache failures belong in diagnostics. Leave the last complete file in place.
                    Trace.TraceWarning("Warmstart checkpoint {0}: {1}", item.Section, error.GetType().Name);
                }
                finally { own?.Dispose(); }
            }
        }
        finally { _publication.Release(); }
    }

    private TimeSpan Remaining(Checkpoint item, long now)
    {
        TimeSpan quiet = QuietPeriod - clock.GetElapsedTime(item.LastOffer, now);
        TimeSpan ceiling = MaximumDelay - clock.GetElapsedTime(item.FirstOffer, now);
        return quiet < ceiling ? quiet : ceiling;
    }
}
