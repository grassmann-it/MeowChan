using System;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Persistence;

namespace MeowChan;

public sealed partial class Registry
{
    private Task? _standaloneStartup;
    private ProfileLease? _standaloneStartupLease;
    private TaskCompletionSource? _standaloneStartupSettled;
    private CancellationTokenSource? _standaloneStartupCancellation;
    private bool _standaloneStartupSucceeded;
    private (string Url, long Generation)[]? _startupPruneGenerations;
    private Task? _startupJournalPrune;

    internal Task ScheduleStartupJournalPrune()
    {
        lock (_state)
        {
            if (_startupJournalPrune != null) return _startupJournalPrune;
            if (_workStore is not WorkStateStore journal || _startupPruneGenerations is not { Length: > 0 } generations)
                return Task.CompletedTask;
            TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Track(admission =>
            {
                if (journal.PruneSupersededMedia(admission, generations).Warning is { } warning)
                    Warn(warning, scheduleCompletion: false);
                return Task.CompletedTask;
            }, completion: completion)) return Task.CompletedTask;
            _startupPruneGenerations = null;
            return _startupJournalPrune = completion.Task;
        }
    }

    /// <summary>Shared journal payload budget in MiB. Set before restoring or starting the registry.</summary>
    internal int JournalStartupCacheMiB
    {
        get => _journalStartupCacheMiB;
        init
        {
            if (value is < WorkStateStore.JournalStartupCacheMinMiB or > WorkStateStore.JournalStartupCacheMaxMiB)
                throw new ArgumentOutOfRangeException(nameof(JournalStartupCacheMiB));
            _journalStartupCacheMiB = value;
        }
    }
    private int _journalStartupCacheMiB = WorkStateStore.JournalStartupCacheDefaultMiB;

    // Observe real work outside monitors; these hooks cannot supply authority.
    internal Func<Task>? BeforeStandaloneStartupReadyForTests { get; set; }
    internal Func<Task>? BeforeStandaloneStartupActivationForTests { get; set; }
    internal Action? BeforeStandaloneStartupCancellationForTests { get; set; }

    /// <summary>
    /// Starts a new profile-bound session: verifies transfer recovery, restores with
    /// producers suspended, then activates them. Call after provider/store setup.
    /// The first accepted call owns cancellation; repeated calls for the same lease
    /// return its task. Failure after claiming startup is terminal for this instance.
    /// The caller retains ownership of the lease and supplied stores/runtime.
    /// </summary>
    /// <remarks>
    /// For a freshly acquired profile lease, await this method instead of
    /// <see cref="RestoreAsync"/> before accepting user commands, even when
    /// session persistence is disabled. It initializes an attached content runtime
    /// and performs restore itself; a subsequent RestoreAsync is unnecessary.
    /// All profile-bound components must use this exact lease instance. Complete
    /// provider/store setup before calling; stop/dispose this registry before
    /// disposing the borrowed runtime, provider resources or lease.
    /// An unbound, in-memory registry does not require profile startup.
    /// </remarks>
    public Task StartAsync(ProfileLease lease, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        TaskCompletionSource completion;
        ProfileAdmissionToken? startup = null;
        Exception? preparationError = null;
        CancellationTokenSource cancellation;
        lock (_state)
        {
            if (_standaloneStartup != null)
            {
                if (!ReferenceEquals(lease, _standaloneStartupLease))
                    throw new InvalidOperationException("The startup belongs to a different profile lease.");
                return _standaloneStartup;
            }
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_producerStopRequested || _stopping, this);
            if (_producerPrepared || _producerEpoch != null || _restored || _hasMutations || _watches.Count != 0)
                throw new InvalidOperationException("Start a new standalone Registry before restoring or admitting watches.");
            ValidateStartupComposition(lease);
            // No queue mutation before the claim. A rejected competitor must stay
            // reusable, and a known identity mismatch must not seal this profile.
            _queue.ValidateProfileLeaseBinding(lease);
            lease.ClaimStartupOwner(this);
            _standaloneStartupLease = lease;
            _standaloneStartupCancellation = cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _standaloneStartupSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _standaloneStartup = completion.Task;
            try
            {
                PrepareProfileProducers(lease);
                startup = lease.Admission.EnterStartupWriter(CancellationToken.None);
            }
            catch (Exception error) { preparationError = error; }
        }
        // Registration/async work never runs under the Registry state monitor.
        // The core must settle the claimed startup even when its linked token is already cancelled.
        _ = Task.Run(() => StartStandaloneCoreAsync(lease, startup, cancellation, preparationError, completion), CancellationToken.None);
        return completion.Task;
    }

    private void ValidateStartupComposition(ProfileLease lease)
    {
        lease.RunExclusive(() => true);
        foreach (ProfileLease? bound in new[] { _producerLease,
                     (_workStore as WorkStateStore)?.ProfileLease,
                     (_sessionStore as SessionStore)?.ProfileLease,
                     _boardAdmission?.ProfileLease, _contentRuntime?.ProfileLease })
            if (bound != null && !ReferenceEquals(bound, lease))
                throw new InvalidOperationException("Registry components must use the exact same profile lease.");
    }

    private async Task StartStandaloneCoreAsync(ProfileLease lease, ProfileAdmissionToken? startup,
        CancellationTokenSource cancellation, Exception? preparationError, TaskCompletionSource completion)
    {
        Exception? failure = null;
        using CancellationTokenRegistration registration = cancellation.Token.Register(SealStandaloneStartup);
        // P-029: restore, the first work-cache build and activation read the same journal rows; share validated
        // records for identical payloads until activation has returned. Nothing is retained afterwards.
        IDisposable? sharedJournal = null;
        try
        {
            if (preparationError != null) throw preparationError;
            sharedJournal = (_workStore as WorkStateStore)?.ShareValidatedPayloads(JournalStartupCacheMiB);
            CancellationToken token = cancellation.Token;
            token.ThrowIfCancellationRequested();
            if (_contentRuntime != null)
            {
                await _contentRuntime.InitializeAdmittedAsync(startup!, token).ConfigureAwait(false);
                await _contentRuntime.Catalog.EnsureNativeMediaRecoveryClearAsync(token).ConfigureAwait(false);
            }
            else
            {
                // Recovery applies even to media-only consumers. Deliberately open
                // and migrate archive.db, without attaching content capture.
                await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAdmittedAsync(
                    lease.ProfileDirectory, lease, startup!, token).ConfigureAwait(false);
                await catalog.EnsureNativeMediaRecoveryClearAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            await RestoreAdmittedAsync(startup, token).ConfigureAwait(false);
            if (BeforeStandaloneStartupReadyForTests is { } beforeReady)
                await beforeReady().ConfigureAwait(false);
            lock (_state)
            {
                ThrowIfStandaloneStartupStopped(token);
                startup!.Dispose();
                startup = null;
                lease.Admission.CompleteStartup();
                InstallReadyProfileEpoch();
            }
            if (BeforeStandaloneStartupActivationForTests is { } beforeActivation)
                await beforeActivation().ConfigureAwait(false);
            lock (_state) ThrowIfStandaloneStartupStopped(token);
            await ActivatePreparedProfileProducersAsync(SealStandaloneStartup).ConfigureAwait(false);
            sharedJournal?.Dispose();
            lock (_state)
            {
                ThrowIfStandaloneStartupStopped(token);
                _standaloneStartupSucceeded = true;
                completion.TrySetResult();
                _ = ScheduleStartupJournalPrune();
            }
        }
        catch (Exception error)
        {
            failure = error;
            SealStandaloneStartup();
        }
        finally
        {
            // Actual initialization/restore/activation has returned; only now may
            // Stop take its watch snapshot and release producer ownership.
            startup?.Dispose();
            sharedJournal?.Dispose();
            _standaloneStartupSettled!.TrySetResult();
        }
        if (failure != null)
        {
            try { await StopAsync().ConfigureAwait(false); }
            catch (Exception cleanupError)
            {
                failure = new AggregateException("Standalone startup and cleanup failed.", failure, cleanupError);
            }
            if (failure is OperationCanceledException canceled)
                completion.TrySetCanceled(canceled.CancellationToken);
            else
                completion.TrySetException(failure);
        }
    }

    private void ThrowIfStandaloneStartupStopped(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_producerStopRequested || _stopping)
            throw new OperationCanceledException("The Registry was stopped during startup.", token);
    }

    private void SealStandaloneStartup()
    {
        lock (_state)
        {
            if (_standaloneStartupLease == null || _standaloneStartupSucceeded) return;
            ProfileAdmission admission = _standaloneStartupLease.Admission;
            try
            {
                if (admission.Phase == ProfileAdmissionPhase.Starting) admission.FailStartup();
                else if (admission.Phase == ProfileAdmissionPhase.Ready) admission.BeginShutdown();
            }
            catch (InvalidOperationException) when (admission.Phase != ProfileAdmissionPhase.Starting)
            {
                // A caller may dispose/seal its lease concurrently. Never let
                // that monotonic close escape a cancellation callback or skip drain.
                admission.BeginShutdown();
            }
            _producerStopRequested = true;
            _producerIngress = false;
            _producerSuspended = true;
        }
        _queue.CloseProfileProducerIngress();
    }

    private void RequestStandaloneStartupStop()
    {
        CancellationTokenSource? cancellation;
        lock (_state)
            cancellation = _standaloneStartupSucceeded ? null : _standaloneStartupCancellation;
        if (cancellation == null) return;
        SealStandaloneStartup();
        BeforeStandaloneStartupCancellationForTests?.Invoke();
        try { cancellation.Cancel(); }
        catch (ObjectDisposedException) when (IsStandaloneStartupCancellationRetired(cancellation))
        {
            // Another DisposeAsync already joined Stop and retired this owned
            // source. Preserve Stop's cached outcome rather than a late CTS race.
        }
    }

    private bool IsStandaloneStartupCancellationRetired(CancellationTokenSource cancellation)
    {
        lock (_state) return !ReferenceEquals(_standaloneStartupCancellation, cancellation);
    }

    private Task WaitForStandaloneStartupWorkAsync()
    {
        lock (_state) return _standaloneStartupSettled?.Task ?? Task.CompletedTask;
    }
}
