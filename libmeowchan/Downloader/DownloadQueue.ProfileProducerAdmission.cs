using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using MeowChan.Interfaces;

namespace MeowChan.Downloader;

public partial class DownloadQueue
{
    // Independent consumer identity, not an epoch/token-derived identity. Never
    // clear it when a producer generation is detached, replaced or drained.
    private ProfileLease? _boundProfileLease;
    private bool _profileBindingClosed;
    private ProfileProducerEpoch? _producerEpoch;
    private bool _ownsProducerEpoch;
    private bool _producerSuspended;
    private bool _producerClosed;
    private TaskCompletionSource _producerResumed = CreateCompletedSource();

    // Preflight has no binding effects. A competing startup claim must leave a
    // previously unbound queue available to its Registry's later valid startup.
    internal void ValidateProfileLeaseBinding(ProfileLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.RunExclusive(() => true);
        lock (_stateLock) ValidateProfileLeaseBindingLocked(lease);
    }

    internal void BindProfileLease(ProfileLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        // Live lease check outside the queue lock. Binding itself performs only
        // reference checks under _stateLock, never a token pin or consumer I/O.
        lease.RunExclusive(() => true);
        lock (_stateLock)
        {
            ValidateProfileLeaseBindingLocked(lease);
            _boundProfileLease ??= lease;
        }
    }

    private void ValidateProfileLeaseBindingLocked(ProfileLease lease)
    {
        if (_workStore is WorkStateStore sqlite && !ReferenceEquals(sqlite.ProfileLease, lease))
            throw new InvalidOperationException("The queue work store belongs to a different profile lease.");
        if (_boundProfileLease != null)
        {
            if (!ReferenceEquals(_boundProfileLease, lease))
                throw new InvalidOperationException("The queue profile lease cannot be rebound.");
            return;
        }
        if (_profileBindingClosed || _stopping || _producerClosed)
            throw new InvalidOperationException("Bind the queue profile lease before its first producer epoch or job.");
    }

    private ProfileLease? ResolveExecutionProfileLease(DownloadItem item)
    {
        if (GetExecutionProfileError(item, out ProfileLease? expected) is { } error)
            throw new InvalidOperationException(error);
        return expected;
    }

    private string? GetExecutionProfileError(DownloadItem? item, out ProfileLease? expected, ProfileLease? targetProfile = null)
    {
        ProfileLease? bound, store;
        lock (_stateLock)
        {
            bound = _boundProfileLease;
            store = (_workStore as WorkStateStore)?.ProfileLease;
        }
        ProfileLease? content = item?.ContentProfileLease ?? targetProfile;
        expected = bound ?? store ?? content;
        if (store != null && !ReferenceEquals(store, expected))
            return "The queue work store belongs to a different profile lease.";
        if (content != null && !ReferenceEquals(content, expected))
            return "The queue media item belongs to a different profile lease.";
        return null;
    }

    private string? GetQueueProfileError(DownloadItem? item, ProfileAdmissionToken? admission,
        out ProfileLease? expected, bool requireToken, ProfileLease? targetProfile = null)
    {
        if (GetExecutionProfileError(item, out expected, targetProfile) is { } error) return error;
        if (expected is { IsHeld: false }) return "The queue profile lease is no longer held.";
        // A paused compatibility queue can observe reservations without a producer
        // token. Actual workers still require the job's token for profile media.
        if (admission == null)
            return requireToken && expected != null
                ? "Profile media execution requires the queue job's producer admission." : null;
        if (expected == null)
            return "Profile queue execution has no expected lease. Root must call BindProfileLease before installing the first producer epoch.";
        try
        {
            // The producer Use owns the token's lifetime. Reuse the kernel's
            // membership and role checks; actual writers pin their own I/O.
            expected.Admission.RunWithToken(admission, static () => true, ProfileAdmissionKind.Ordinary);
            return null;
        }
        catch (InvalidOperationException failure) { return failure.Message; }
    }

    private bool PrepareQueueProfile(ref DownloadItem item, ProfileAdmissionToken? admission, out ProfileLease? lease,
        bool scheduled = false)
    {
        bool external = item.Thread is IExternalMediaWorkOwner;
        string? error = GetQueueProfileError(item, admission, out lease, requireToken: external || JournalFor(item) != null);
        if (error == null || item.QueueProfileFailure != null) return true;
        // A saved retry is not a new user admission. Without authority it must
        // leave its journal row (and any successor) alone.
        if (scheduled) throw new ScheduledProfileAdmissionException();
        // External owners require a durable admission receipt before queue publication.
        if (external) return false;
        item = item.WithQueueProfileFailure(error);
        return true;
    }

    internal void PrepareProfileProducers()
    {
        lock (_stateLock)
        {
            if (_producerClosed || _stopping) throw new InvalidOperationException("Queue is stopping.");
            if (_producerEpoch != null) throw new InvalidOperationException("Queue producers already activated.");
            _producerSuspended = true;
            _producerResumed = CreateCompletionSource();
        }
    }

    internal void InstallProfileEpoch(ProfileProducerEpoch epoch)
    {
        ArgumentNullException.ThrowIfNull(epoch);
        lock (_stateLock)
        {
            if (_stopping || _producerClosed) throw new InvalidOperationException("Queue is stopping.");
            if (_producerEpoch != null && !ReferenceEquals(_producerEpoch, epoch))
                throw new InvalidOperationException("The old queue epoch must drain first.");
            _profileBindingClosed = true;
            bool changed = !ReferenceEquals(_producerEpoch, epoch);
            _producerEpoch = epoch;
            if (changed && _scheduleTask != null) SignalScheduleLocked();
        }
    }

    internal void RevalidateProfileWork()
    {
        KeyValuePair<MeowChan.Interfaces.IThread, WorkResource>[] owners;
        lock (_stateLock) owners = new List<KeyValuePair<MeowChan.Interfaces.IThread, WorkResource>>(_workOwners).ToArray();
        foreach (var owner in owners) BindWork(owner.Key, owner.Value);
    }

    internal void ResumeProfileProducers()
    {
        List<QueuedDownload> ready;
        lock (_stateLock)
        {
            if (_stopping || _producerClosed) throw new InvalidOperationException("Queue is stopping.");
            _producerSuspended = false;
            _transferEpoch = new CancellationTokenSource();
            _producerResumed.TrySetResult();
            SignalTargetPollLocked();
            PulseCapacityLocked();
            SignalScheduleLocked();
            if (_targetPolling == null && _targetPollingFailures < MaxLoopFailures && _targets.NextCheckAt != null)
                _targetPolling = Task.Run(() => SuperviseLoopAsync(PollTargetsAsync, schedule: false));
            ready = ReserveWorkersLocked();
        }
        StartWorkers(ready);
    }

    // Close execution atomically with worker/scheduler reservation. Cancellation and
    // monitor drain happen outside state locks. Logical capacity waiters stay parked.
    internal void CloseProfileProducerIngress()
    {
        lock (_stateLock)
        {
            _producerClosed = true; // Permanent Host/Registry close must win a late activation.
            if (!_producerSuspended) _producerResumed = CreateCompletionSource();
            _producerSuspended = true;
            _scheduleChanged.TrySetResult();
            _targetChanged.TrySetResult();
            PulseCapacityLocked();
        }
    }

    internal async Task SuspendProfileProducersAsync()
    {
        Transition suspension;
        lock (_stateLock)
        {
            if (_stopping) return;
            suspension = BeginTransition(executing: false);
        }
        using Transition suspensionLifetime = suspension;
        await _pauseTransitions.WaitAsync().ConfigureAwait(false);
        try
        {
            CancellationTokenSource? transfer;
            lock (_stateLock)
            {
                if (!_producerSuspended) _producerResumed = CreateCompletionSource();
                _producerSuspended = true;
                transfer = _paused ? null : _transferEpoch;
                _scheduleChanged.TrySetResult();
                _targetChanged.TrySetResult();
                PulseCapacityLocked();
            }
            if (transfer != null) await transfer.CancelAsync().ConfigureAwait(false);
        }
        finally { _pauseTransitions.Release(); }
        // The shared epoch drain, NOT _durableDrained/_workersDrained, includes
        // physical-worker finally/notifications and excludes parked enqueue callers.
    }

    internal void DetachProfileEpoch(ProfileProducerEpoch epoch)
    {
        lock (_stateLock)
        {
            if (!ReferenceEquals(_producerEpoch, epoch)) throw new InvalidOperationException("Queue epoch mismatch.");
            _producerEpoch = null;
        }
    }

    private ProfileProducerEpoch.Use? EnterProducerLocked()
    {
        if (_producerSuspended || _producerClosed || _stopping) throw new ProducerSuspendedException();
        if (_producerEpoch == null && _workStore is WorkStateStore sqlite)
        {
            _producerEpoch = new(sqlite.ProfileLease.Admission.EnterOrdinaryWriter());
            _ownsProducerEpoch = true;
        }
        ProfileProducerEpoch.Use? use = _producerEpoch?.Enter();
        _profileBindingClosed = true;
        return use;
    }

    // Deterministic park observations; never invoked under the queue state lock.
    internal Action? BeforeProducerPark { get; set; }
    internal Action? BeforeThreadProducerPark { get; set; }

    private async Task<bool> WaitForProducerAsync(CancellationToken token, IThread? thread = null)
    {
        while (true)
        {
            // The first enqueue park has no AdmissionWaiter/Closed token yet.
            // Observe instance closure and its capacity pulse under the same lock;
            // no executing epoch use or durable admission is held across the park.
            if (thread != null) token.ThrowIfCancellationRequested();
            Task resumed;
            Task? changed;
            lock (_stateLock)
            {
                if (_stopping) throw new QueueStoppingException(token);
                if (thread != null && _cancelledThreads.TryGetValue(thread, out _)) return false;
                if (!_producerSuspended) return true;
                resumed = _producerResumed.Task;
                changed = thread != null ? _capacityChanged.Task : null;
            }
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, StoppingToken);
            BeforeProducerPark?.Invoke();
            if (thread != null) BeforeThreadProducerPark?.Invoke();
            await (changed == null ? resumed : Task.WhenAny(resumed, changed)).WaitAsync(linked.Token).ConfigureAwait(false);
        }
    }
    private sealed class ProducerSuspendedException() : InvalidOperationException("Queue producer execution is suspended.");
    private sealed class ScheduledProfileAdmissionException : Exception { }
}
