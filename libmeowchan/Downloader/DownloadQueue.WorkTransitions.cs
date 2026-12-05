namespace MeowChan.Downloader;

using System;
using System.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Diagnostics;

public partial class DownloadQueue
{
    // Deterministic admission interleaving seam; never invoked under a product lock.
    internal Func<DownloadItem, Task>? BeforeFinalAdmission { get; set; }
    private readonly Dictionary<DownloadItem, int> _transitionItems = new(ReferenceEqualityComparer.Instance);

    private Transition EnterDurable(DownloadItem item, ProfileAdmissionToken? admission = null, bool continuation = false)
    {
        Transition transition = BeginTransition(item, admission, executing: !continuation);
        try
        {
            IWorkStateStore? store = JournalFor(item);
            if (store != null)
            {
                string url = ResourceUrl(item);
                using (PerformanceDiagnostics.Measure("queue.resource.wait", request: item.WorkOperationId, watch: item.Thread.ThreadUri.AbsoluteUri,
                    asset: item.AcquisitionRevisionKey ?? item.MediaIdentifier + ":" + item.Variant, epoch: item.WorkGeneration ?? 0))
                    transition.Fence = WorkStateAccess.For(store).Enter(url);
            }
            return transition;
        }
        catch { transition.Dispose(); throw; }
    }

    private async ValueTask<Transition> EnterDurableAsync(DownloadItem item, ProfileAdmissionToken? admission = null,
        bool continuation = false, CancellationToken cancellationToken = default)
    {
        Transition transition = BeginTransition(item, admission, executing: !continuation);
        try
        {
            IWorkStateStore? store = JournalFor(item);
            if (store != null)
            {
                string url = ResourceUrl(item);
                using (PerformanceDiagnostics.Measure("queue.resource.wait", request: item.WorkOperationId, watch: item.Thread.ThreadUri.AbsoluteUri,
                    asset: item.AcquisitionRevisionKey ?? item.MediaIdentifier + ":" + item.Variant, epoch: item.WorkGeneration ?? 0))
                    transition.Fence = await WorkStateAccess.For(store).EnterAsync(url, cancellationToken).ConfigureAwait(false);
            }
            return transition;
        }
        catch { transition.Dispose(); throw; }
    }

    /// <summary>
    /// The chan work journal governing <paramref name="item"/>, or null when the queue is volatile or the
    /// item belongs to an <see cref="IExternalMediaWorkOwner"/> whose durability lives elsewhere.
    /// </summary>
    private IWorkStateStore? JournalFor(DownloadItem item)
        => item.Thread is IExternalMediaWorkOwner ? null : _workStore;

    private string ResourceUrl(DownloadItem item)
    {
        if (item.WorkResourceUrl != null) return item.WorkResourceUrl;
        string? url;
        lock (_stateLock) url = _workOwners.TryGetValue(item.Thread, out WorkResource? owner) ? owner.Url : null;
        return url ?? item.Thread.ThreadUri.AbsoluteUri;
    }

    private async Task CancelWaitersAsync(AdmissionWaiter[] waiters)
    {
        foreach (AdmissionWaiter waiter in waiters)
        {
            try { await waiter.Closed.CancelAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { /* The waiter already completed and detached its link. */ }
            catch (Exception exception) { _logger.Error(exception, "Error in media admission cancellation callback"); }
        }
    }

    private Transition BeginTransition(DownloadItem? item = null, ProfileAdmissionToken? admission = null, bool executing = true)
    {
        lock (_stateLock)
        {
            Transition? transition = new(this, item, admission, executing && admission == null);
            try
            {
                transition.RegisterLocked();
                Transition result = transition;
                transition = null;
                return result;
            }
            finally { transition?.Dispose(); }
        }
    }

    private sealed class Transition : IDisposable
    {
        private readonly DownloadQueue _owner;
        private readonly DownloadItem? _item;
        private readonly ProfileProducerEpoch.Use? _use;
        private bool _registered;
        internal ProfileAdmissionToken? Admission { get; }
        internal IDisposable? Fence;
        internal PerformanceDiagnostics.Measurement Measurement;
        private int _released;

        internal Transition(DownloadQueue owner, DownloadItem? item, ProfileAdmissionToken? admission, bool enterProducer)
        {
            _owner = owner;
            _item = item;
            _use = enterProducer ? owner.EnterProducerLocked() : null;
            Admission = admission ?? _use?.Admission;
        }

        internal void RegisterLocked()
        {
            if (_item != null) _owner._transitionItems[_item] = _owner._transitionItems.GetValueOrDefault(_item) + 1;
            if (_owner._durableTransitions++ == 0) _owner._durableDrained = CreateCompletionSource();
            _registered = true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            Measurement.Dispose();
            Fence?.Dispose();
            if (_registered)
            {
                lock (_owner._stateLock)
                {
                    if (_item != null)
                    {
                        if (_owner._transitionItems[_item] == 1) _owner._transitionItems.Remove(_item);
                        else _owner._transitionItems[_item]--;
                    }
                    if (--_owner._durableTransitions == 0) _owner._durableDrained.TrySetResult();
                }
            }
            _use?.Dispose();
        }
    }

    private static MediaWork? FindMedia(IWorkStateStore store, WorkResource owner, DownloadItem item)
        => WorkStateAccess.For(store).FindMedia(new(owner.Url, owner.Generation, item.MediaIdentifier, item.Variant, item.DestinationPath));

    private bool ItemOwnerCurrentLocked(DownloadItem item, WorkResource owner)
        => OwnerStillCurrentLocked(item.Thread, owner)
            && (item.WorkGeneration == null || item.WorkGeneration == owner.Generation && item.WorkResourceUrl == owner.Url);

    internal void RetireWorkOwner(IThread thread)
    {
        // Admission closes immediately, without waiting on I/O or cancelling callbacks under a lock.
        lock (_stateLock) _retiringThreads.GetValue(thread, static _ => new object());
    }

    internal bool IsWorkOwnerRetiring(IThread thread)
    {
        lock (_stateLock) return _retiringThreads.TryGetValue(thread, out _);
    }

    internal void RestoreWorkOwner(IThread thread)
    {
        lock (_stateLock) _retiringThreads.Remove(thread);
    }

    private async ValueTask<IDisposable> AcquirePublicationAsync(DownloadItem item, CancellationToken token, ProfileAdmissionToken? admission)
    {
        Transition transition = BeginTransition(item, admission, executing: false);
        try
        {
            if (JournalFor(item) is IWorkStateStore journal)
            {
                using (PerformanceDiagnostics.Measure("queue.publication.wait", request: item.WorkOperationId, watch: item.Thread.ThreadUri.AbsoluteUri,
                    asset: item.AcquisitionRevisionKey ?? item.MediaIdentifier + ":" + item.Variant, epoch: item.WorkGeneration ?? 0))
                    transition.Fence = await WorkStateAccess.For(journal).EnterAsync(
                        item.WorkResourceUrl ?? item.Thread.ThreadUri.AbsoluteUri, token).ConfigureAwait(false);
            }
            else if (item.Thread is IExternalMediaWorkOwner && item.AcquirePublicationFence is { } acquireOwnerFence)
                transition.Fence = await acquireOwnerFence(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool current;
            lock (_stateLock) current = !_stopping && !_cancelledThreads.TryGetValue(item.Thread, out _);
            if (!current || !CanRunDurableLocked(item, transition.Admission))
                throw new StaleMediaWorkException();
            token.ThrowIfCancellationRequested();
            transition.Measurement = PerformanceDiagnostics.Measure("queue.publication", request: item.WorkOperationId,
                watch: item.Thread.ThreadUri.AbsoluteUri, asset: item.AcquisitionRevisionKey ?? item.MediaIdentifier + ":" + item.Variant,
                epoch: item.WorkGeneration ?? 0);
            PerformanceDiagnostics.Record("queue.publication.authority", "authorized", request: item.WorkOperationId, watch: item.Thread.ThreadUri.AbsoluteUri,
                asset: item.AcquisitionRevisionKey ?? item.MediaIdentifier + ":" + item.Variant, epoch: item.WorkGeneration ?? 0);
            return transition;
        }
        catch { transition.Dispose(); throw; }
    }
}

// Superseded work is not a failed current attempt and must not increment retries or quarantine its successor.
internal sealed class StaleMediaWorkException() : OperationCanceledException("The media acquisition is no longer current work.");
