using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

/// <summary>Profile-owned copy, reference switch and separately authorized source release.</summary>
internal sealed class StorageRelocationService : IAsyncDisposable
{
    private readonly ProfileLease _lease;
    private readonly DownloadQueue _queue;
    private readonly StorageRelocationJournal _journal;
    private readonly StorageRelocationOwnership _ownership;
    private readonly StorageRelocationReferences _references;
    private readonly StorageRelocationInventory _inventory;
    private readonly Func<string> _currentRoot;
    private readonly Func<DownloadRootBinding?>? _confirmedRoot;
    private readonly Func<long> _reserveBytes;
    private readonly Func<string, long> _freeBytes;
    private readonly Action<MediaPersonSnapshot>? _onPersonsSwitched;
    private readonly Action<PrivateTagStoreSnapshot>? _onPrivateTagsSwitched;
    private readonly Action<TagQueueSnapshot>? _onTagQueueSwitched;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lifetime = new();
    // Serializes the first checkpoint with a host change of the download root.
    internal object DestinationGate { get; } = new();
    private RelocationJournal? _status;
    private Task? _followUp;
    private CancellationTokenSource? _activeFollowUp;
    private bool _accepting = true;

    internal StorageRelocationService(ProfileLease lease, ArchiveCatalog archive, WorkStateStore work,
        BooruCatalogStore booru, ManualImportCatalogStore imports, DownloadQueue queue, Func<string> currentRoot,
        Func<long> reserveBytes, Func<string, long>? freeBytes = null, PrivateTagStore? privateTags = null,
        TagQueueStore? tagQueue = null, Action<PrivateTagStoreSnapshot>? onPrivateTagsSwitched = null,
        Action<TagQueueSnapshot>? onTagQueueSwitched = null, Func<DownloadRootBinding?>? confirmedRoot = null,
        Func<string, string?>? readTargetVolume = null, MediaPersonStore? persons = null, Action<MediaPersonSnapshot>? onPersonsSwitched = null)
    {
        _lease = lease;
        _queue = queue;
        _journal = new(lease, path => BeforeDirectoryFlushForTests?.Invoke(path));
        _ownership = new(lease);
        _references = new(lease, archive, work, booru, imports, privateTags, tagQueue, readTargetVolume, persons);
        _onPersonsSwitched = onPersonsSwitched;
        _inventory = new(lease, queue, _references, _ownership);
        _currentRoot = currentRoot;
        _confirmedRoot = confirmedRoot;
        _reserveBytes = reserveBytes;
        _freeBytes = freeBytes ?? ProfileSnapshot.FreeSpace;
        _onPrivateTagsSwitched = onPrivateTagsSwitched;
        _onTagQueueSwitched = onTagQueueSwitched;
    }

    // Test seams observe real filesystem/SQLite checkpoints. None can
    // authorize a switch or substitute a successful digest.
    internal Action<string>? BeforeDirectoryFlushForTests { get; set; }
    internal Action<string>? BeforePublishForTests { get; set; }
    internal Action? AfterSwitchMarkerForTests { get; set; }
    internal Action? AfterFirstSourceRemovalForTests { get; set; }
    internal Action<string>? BeforeAbandonVerifiedFileForTests { get; set; }

    internal Task<StorageRelocationPreview> PreviewAsync(StorageRelocationRequest request, CancellationToken token = default,
        long? reserveBytesOverride = null, DownloadRootBinding? verifiedRoot = null, string? expectedTargetIdentity = null) =>
        Task.Run(() =>
        {
            request = Normalize(request);
            long reserve = reserveBytesOverride ?? _reserveBytes();
            try
            {
                string identity = ValidateDestination(request.DestinationRoot, verifiedRoot, expectedTargetIdentity);
                RelocationInventory inventory = _inventory.Read(request, request.PreviousRoot ?? _currentRoot(), null, token,
                    includeRootEntries: true, fingerprintSources: true);
                long available = _freeBytes(request.DestinationRoot);
                StorageRelocationPaths.VerifyDirectory(request.DestinationRoot, identity);
                long bytes = inventory.Plans.Sum(plan => plan.Bytes);
                StorageRelocationIssue[] findings = inventory.Findings;
                if (available - reserve < bytes)
                    findings = [..findings, SpaceIssue(request.DestinationRoot)];
                return new StorageRelocationPreview(request.DestinationRoot, Array.AsReadOnly(inventory.Plans.Select(plan =>
                    new StorageRelocationCandidate(plan.Directory, Array.AsReadOnly(plan.Threads), plan.Files.Length, plan.Bytes,
                        plan.Waiting, plan.Booru.Length != 0, OperatingSystem.IsWindows() && plan.Ownership != null && !plan.Shared)).ToArray()),
                    Array.AsReadOnly(inventory.Roots),
                    bytes, available, reserve, Array.AsReadOnly(findings))
                {
                    TargetIdentity = identity, SourceFingerprint = inventory.SourceFingerprint,
                    BooruDirectories = inventory.BooruDirectories, BooruPosts = inventory.Selection.Booru
                };
            }
            catch (Exception error) when (ExpectedFailure(error))
            {
                return new(request.DestinationRoot, [], [], 0, null, reserve,
                    [Issue(error, request.DestinationRoot) with { BlocksStart = true }]);
            }
        }, token);

    internal Task<StorageRelocationStatus> StartAsync(StorageRelocationRequest request, CancellationToken token = default,
        bool releaseSources = false, string? expectedTargetIdentity = null, string? expectedSourceFingerprint = null)
    {
        Guid operationId = Guid.NewGuid();
        return RunAsync((previous, admission, cancellation) =>
        {
            if (previous is { State: not StorageRelocationState.Completed })
                throw new InvalidOperationException("Resume the existing relocation before starting a new one.");
            request = Normalize(request);
            string identity = ValidateDestination(request.DestinationRoot, expectedTargetIdentity: expectedTargetIdentity);
            // Read the catalog and validate the confirmation in the same profile write
            // scope that records the initial selection. Process uses this exact inventory.
            RelocationJournal next;
            RelocationInventory inventory;
            lock (DestinationGate)
                (next, inventory) = _lease.RunStoreWrite(admission, Confirm);

            return next.State == StorageRelocationState.Blocked ? next : Process(next, admission, cancellation, inventory);

            (RelocationJournal, RelocationInventory) Confirm()
            {
                RequireCurrentDestination(request);
                RelocationInventory confirmed = _inventory.Read(request, request.PreviousRoot, null, cancellation,
                    fingerprintSources: expectedSourceFingerprint != null);
                if (expectedSourceFingerprint != null && confirmed.SourceFingerprint != expectedSourceFingerprint)
                    throw new StorageRelocationFileException(StorageRelocationIssueCode.InventoryChanged, request.DestinationRoot,
                        "The source inventory changed. Preview and confirm the transfer again.");
                StorageRelocationIssue[] issues = confirmed.Findings;
                if (_freeBytes(request.DestinationRoot) - _reserveBytes() < confirmed.Plans.Sum(plan => plan.Bytes))
                    issues = [..issues, SpaceIssue(request.DestinationRoot)];
                string volume = DownloadVolumeIdentity.Read(request.DestinationRoot, requireExistingDirectory: true)
                    ?? throw new StorageRelocationFileException(StorageRelocationIssueCode.DeviceChanged, request.DestinationRoot,
                        "The destination volume cannot be identified.");
                StorageRelocationPaths.VerifyDirectory(request.DestinationRoot, identity);
                cancellation.ThrowIfCancellationRequested();
                RelocationJournal started = Save(new RelocationJournal(1, operationId, request,
                    ProfileDirectoryIdentity.Capture(_lease.ProfileDirectory).RelocationToken,
                    identity, confirmed.Identities, confirmed.Selection, [], null,
                    issues.AnyBlocksStart() ? StorageRelocationState.Blocked : StorageRelocationState.Copying,
                    releaseSources, issues, volume, DownloadVolumeIdentity.Read(_lease.ProfileDirectory, true)), admission);
                return (started, confirmed);
            }
        }, token, newOperationId: operationId);
    }

    internal Task<StorageRelocationStatus?> GetStatusAsync(CancellationToken token = default) =>
        Task.Run(() =>
        {
            RelocationJournal? journal = Volatile.Read(ref _status) ?? _journal.Read();
            return journal == null ? null : ToStatus(journal);
        }, token);

    internal Task<StorageRelocationStatus> ResumeAsync(CancellationToken token = default)
        => RunAsync((journal, admission, cancellation) => Process(RequireJournal(journal), admission, cancellation), token);

    internal Task<StorageRelocationStatus> PauseAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        lock (_lifetime) _activeFollowUp?.Cancel();
        return RunAsync((journal, admission, _) =>
        {
            journal = RequireJournal(journal);
            return journal.State is StorageRelocationState.Completed or StorageRelocationState.Paused
                ? journal : Save(journal with { State = StorageRelocationState.Paused }, admission);
        }, token);
    }

    internal Task<StorageRelocationStatus> EndAsync(CancellationToken token = default)
        => RunAsync((journal, admission, cancellation) =>
        {
            journal = RequireJournal(journal);
            cancellation.ThrowIfCancellationRequested();
            if (journal.State == StorageRelocationState.Completed) return journal;
            if (journal.Current is { Switching: true } interrupted)
            {
                journal = FinishSwitch(journal, interrupted, admission, cancellation, reserveTransfer: true);
                if (journal.Current != null) return journal;
            }
            if (journal.Current is { } unswitched)
                journal = AbandonUnswitchedStage(journal, unswitched);
            return Save(journal with { Current = null, State = StorageRelocationState.Completed,
                Findings = [..journal.Findings, new(StorageRelocationIssueCode.StoppedByUser, journal.Request.DestinationRoot,
                    "The remaining selection was stopped. Previously switched copies stay in use.")] }, admission);
        }, token);

    internal Task<StorageRelocationStatus> ReleaseSourcesAsync(CancellationToken token = default)
        => RunAsync((journal, admission, cancellation) =>
        {
            journal = RequireJournal(journal);
            cancellation.ThrowIfCancellationRequested();
            journal = journal with { ReleaseRequested = true };
            Save(journal, admission);
            // Release already switched copies without resuming an explicit pause.
            return Release(journal, admission, cancellation);
        }, token);

    internal Task RecoverAtStartupAsync(ProfileAdmissionToken admission, CancellationToken token) => Task.Run(() =>
    {
        RelocationJournal? journal = _journal.Read();
        if (journal == null) return;
        RelocationJournal confirmed = _journal.ConfirmLegacyVolumes(journal);
        bool volumeMigrated = confirmed != journal;
        if (volumeMigrated && (journal.Current is { Switching: true }
            || journal.State is not (StorageRelocationState.Copying or StorageRelocationState.Switching)))
        {
            journal = Save(confirmed, admission, preservePrevious: true);
            volumeMigrated = false;
        }
        Volatile.Write(ref _status, journal);
        if (journal.Current is { Switching: true } stage)
        {
            // Complete partial metadata publication before opening producers or
            // catalog readers. A missing/replaced target leaves the startup fence in place.
            try
            {
                journal = FinishSwitch(journal, stage, admission, token);
            }
            catch (StorageRelocationFileException error) when (error.Issue.Code == StorageRelocationIssueCode.DeviceChanged)
            {
                throw new StorageRelocationTargetRecoveryException(journal.Request.DestinationRoot, error);
            }
            Save(journal with { State = StorageRelocationState.WaitingForTransfers }, admission);
        }
        else if (journal.State != StorageRelocationState.Completed && !_journal.IsOwner(journal))
        {
            // A mount can receive a new device number between process runs.
            // An unswitched stage needs no metadata replay. Keep the durable
            // checkpoint and its files intact until ownership can be proven.
            Volatile.Write(ref _status, journal with
            {
                State = StorageRelocationState.Paused,
                Findings = [..journal.Findings, new(StorageRelocationIssueCode.DeviceChanged, _lease.ProfileDirectory,
                    "The recorded profile identity could not be verified. The relocation files remain in place.")]
            });
        }
        else if (journal.State is StorageRelocationState.Copying or StorageRelocationState.Switching)
            Save((volumeMigrated ? confirmed : journal) with { State = StorageRelocationState.Paused },
                admission, preservePrevious: volumeMigrated);
    }, token);

    internal void StartFollowUp()
    {
        lock (_lifetime)
            if (_accepting) _followUp ??= Task.Run(FollowUpAsync);
    }

    public async ValueTask DisposeAsync()
    {
        Task? followUp;
        lock (_lifetime)
        {
            if (!_accepting) return;
            _accepting = false;
            followUp = _followUp;
        }
        try
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            if (followUp != null) await followUp.ConfigureAwait(false);
        }
        finally
        {
            await _operation.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            lock (_lifetime)
            {
                _activeFollowUp?.Dispose();
                _activeFollowUp = null;
            }
            _operation.Dispose();
            _stop.Dispose();
        }
    }

    private async Task FollowUpAsync()
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(4));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                await FollowUpOnceAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (!_accepting) { }
        catch (InvalidOperationException) when (_stop.IsCancellationRequested || _lease.Admission.Phase != ProfileAdmissionPhase.Ready) { }
    }

    internal async Task FollowUpOnceAsync()
    {
        CancellationTokenSource pause;
        CancellationToken pauseToken;
        Task<StorageRelocationStatus> operation;
        lock (_lifetime)
        {
            if (!_accepting || _activeFollowUp != null || _operation.CurrentCount == 0 ||
                Volatile.Read(ref _status)?.State != StorageRelocationState.WaitingForTransfers) return;
            // Publish the pause handle and take the operation slot together.
            _activeFollowUp = pause = new();
            pauseToken = pause.Token;
            operation = RunAsync((journal, admission, token) => journal is { State: StorageRelocationState.WaitingForTransfers }
                ? Process(journal, admission, token) : RequireJournal(journal), pauseToken, background: true);
        }
        try { await operation.ConfigureAwait(false); }
        catch (OperationCanceledException) when (pauseToken.IsCancellationRequested) { } // Paused before admission.
        catch (Exception error) when (!_stop.IsCancellationRequested && error is not OutOfMemoryException)
        {
            // Admission may be temporarily reserved, or even the blocked checkpoint may be unwritable.
            Serilog.Log.Warning(error, "Storage relocation follow-up could not access its checkpoint");
        }
        finally
        {
            lock (_lifetime)
            {
                if (ReferenceEquals(_activeFollowUp, pause))
                {
                    _activeFollowUp.Dispose();
                    _activeFollowUp = null;
                }
            }
        }
    }

    private async Task<StorageRelocationStatus> RunAsync(
        Func<RelocationJournal?, ProfileAdmissionToken, CancellationToken, RelocationJournal> action, CancellationToken token,
        Guid? newOperationId = null, bool background = false)
    {
        CancellationTokenSource? created = null;
        Task wait;
        try
        {
            lock (_lifetime)
            {
                ObjectDisposedException.ThrowIf(!_accepting, this);
                created = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
                wait = _operation.WaitAsync(created.Token);
            }
        }
        catch
        {
            created?.Dispose();
            throw;
        }
        using CancellationTokenSource linked = created;
        await wait.ConfigureAwait(false);
        return await Task.Run(() =>
        {
            try
            {
                using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(linked.Token);
                RelocationJournal? current = _journal.Read();
                if (current is { State: not StorageRelocationState.Completed })
                    _journal.EnsureOwner(current);
                try { return ToStatus(action(current, admission, linked.Token)); }
                catch (OperationCanceledException) when (linked.IsCancellationRequested)
                {
                    RelocationJournal? checkpoint = Volatile.Read(ref _status);
                    if (checkpoint == null || newOperationId != null && checkpoint.Id != newOperationId) throw;
                    RelocationJournal paused = checkpoint.State == StorageRelocationState.Completed
                        ? checkpoint : checkpoint with { State = StorageRelocationState.Paused };
                    Save(paused, admission);
                    return ToStatus(paused);
                }
                catch (Exception exception) when (ExpectedFailure(exception) || background && exception is not OutOfMemoryException)
                {
                    RelocationJournal? checkpoint = Volatile.Read(ref _status);
                    if (checkpoint == null || newOperationId != null && checkpoint.Id != newOperationId) throw;
                    var blocked = checkpoint with
                    {
                        State = StorageRelocationState.Blocked,
                        Findings = checkpoint.Findings.Append(Issue(exception, checkpoint.Request.DestinationRoot)).Distinct().ToArray()
                    };
                    Save(blocked, admission);
                    return ToStatus(blocked);
                }
            }
            finally { _operation.Release(); }
        }, CancellationToken.None).ConfigureAwait(false);
    }

    private RelocationJournal Process(RelocationJournal journal, ProfileAdmissionToken admission, CancellationToken token,
        RelocationInventory? initial = null)
    {
        StorageRelocationRequest request = journal.Request;
        RequireCurrentDestination(request);
        StorageRelocationPaths.VerifyDirectory(request.DestinationRoot, journal.TargetIdentity, journal.TargetVolume);
        RelocationJournal confirmed = _journal.ConfirmLegacyVolumes(journal);
        if (confirmed != journal) journal = Save(confirmed, admission, preservePrevious: true);
        if (journal.Current is { Switching: true } interrupted)
        {
            journal = FinishSwitch(journal, interrupted, admission, token, reserveTransfer: true);
            if (journal.Current != null) return journal;
        }
        if (journal.State == StorageRelocationState.Completed)
            return journal.ReleaseRequested ? Release(journal, admission, token) : journal;
        if (journal.Selection.Directories is not { } confirmedDirectories)
        {
            StorageRelocationIssue issue = new(StorageRelocationIssueCode.InventoryChanged, request.DestinationRoot,
                "This checkpoint has no confirmed directory list. End the transfer, then preview and confirm the remaining files again.");
            return Save(journal with { State = StorageRelocationState.Blocked, Findings = [..journal.Findings.Except([issue]), issue] }, admission);
        }

        RelocationInventory inventory = initial ?? _inventory.Read(request, request.PreviousRoot, journal.SourceIdentities, token, journal.Selection);
        StorageRelocationIssue[] findings = inventory.Findings.Concat(journal.Findings.Where(issue =>
            issue.Code == StorageRelocationIssueCode.UnpublishedCopyRetained
            || issue.Code == StorageRelocationIssueCode.LegacyTrashReservation
            && !confirmedDirectories.Contains(issue.Path, StorageRelocationPaths.Comparer))).Distinct().ToArray();
        if (inventory.Findings.AnyBlocksStart())
            return Save(journal with { State = StorageRelocationState.Blocked, Findings = findings }, admission);
        var identities = new Dictionary<string, string>(journal.SourceIdentities, StorageRelocationPaths.Comparer);
        foreach (var pair in inventory.Identities) identities.TryAdd(pair.Key, pair.Value);
        journal = Save(journal with { SourceIdentities = identities, Findings = findings,
            State = StorageRelocationState.Copying }, admission);
        bool waiting = inventory.Waiting;
        if (journal.Current is { } stage)
        {
            RelocationPlan? same = inventory.Plans.FirstOrDefault(plan => StorageRelocationPaths.Equal(plan.Directory, stage.Source));
            if (same is { Waiting: true }) waiting = true;
            else if (same == null || !Matches(stage, same))
            {
                journal = DiscardUnswitchedStage(journal, stage, admission);
            }
            else
            {
                journal = CopyAndSwitch(journal, stage, admission, token);
                waiting |= journal.Current != null || journal.State == StorageRelocationState.WaitingForTransfers;
            }
        }

        HashSet<string> switchedNow = journal.Completed.Select(stage => stage.Source).ToHashSet(StorageRelocationPaths.Comparer);
        var pendingPlans = inventory.Plans.Where(plan => !plan.Waiting && !switchedNow.Contains(plan.Directory)).ToArray();
        if (journal.Current == null && pendingPlans.Length != 0)
        {
            CheckSpace(request.DestinationRoot, pendingPlans.Sum(plan => plan.Bytes));
            foreach (RelocationPlan plan in pendingPlans)
            {
                token.ThrowIfCancellationRequested();
                var next = new RelocationStage(Guid.NewGuid(), plan.Directory, plan.Identity, "",
                    plan.Threads, plan.WorkUrls, plan.Booru, plan.Imports, plan.Files, plan.RequestedNames,
                    SourceOwnership: plan.Shared ? null : plan.Ownership);
                journal = CopyAndSwitch(journal, next, admission, token, begin: true);
                if (journal.Current == null && journal.State != StorageRelocationState.WaitingForTransfers) continue;
                waiting = true;
                break;
            }
        }
        StorageRelocationState state = waiting ? StorageRelocationState.WaitingForTransfers : StorageRelocationState.Completed;
        journal = Save(journal with { State = state }, admission);
        return journal.ReleaseRequested ? Release(journal, admission, token) : journal;
    }

    private RelocationStage BeginStage(RelocationJournal journal, RelocationStage stage, ProfileAdmissionToken admission)
    {
        string root = journal.Request.DestinationRoot;
        StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
        VerifySource(journal, stage.Source, stage.SourceIdentity);
        string part = stage.Part(root);
        if (StorageRelocationPaths.Exists(part) || StorageRelocationPaths.Exists(stage.Target(root)))
            throw new StorageRelocationFileException(StorageRelocationIssueCode.Collision, part, "The relocation output name is occupied.");
        if (journal.Request.PrivateDestination && stage.Files.Any(file =>
            string.Equals(file.Name, StorageRelocationOwnership.ReceiptName, StringComparison.OrdinalIgnoreCase)))
            throw new StorageRelocationFileException(StorageRelocationIssueCode.Collision, stage.Source,
                "A manifest member occupies the private receipt name. Copy without the exclusive assignment instead.");
        if (journal.Request.PrivateDestination)
            stage = stage with { PublishedOwnership = _ownership.OpenPrivateEpoch(admission) };
        Directory.CreateDirectory(part);
        stage = stage with { TargetIdentity = StorageRelocationPaths.DirectoryIdentity(part).RelocationToken };
        if (stage.PublishedOwnership is not null)
            StorageRelocationOwnership.MarkPrivateTarget(journal, stage);
        return stage;
    }

    private RelocationJournal CopyAndSwitch(RelocationJournal journal, RelocationStage stage,
        ProfileAdmissionToken admission, CancellationToken token, bool begin = false)
    {
        string root = journal.Request.DestinationRoot;
        string part = stage.Part(root);
        string target = stage.Target(root);
        // A park can begin after inventory. Reserve the exact directories before touching any bytes.
        using IDisposable? trashReservation = TryReserveCopyDirectories([stage.Source, part, target], out string? reservedDirectory);
        if (reservedDirectory != null)
        {
            journal = journal with { Findings = [..journal.Findings, StorageRelocationIssues.LegacyTrashReservation(reservedDirectory)] };
            return begin ? Save(journal, admission) : DiscardUnswitchedStage(journal, stage, admission);
        }
        if (begin)
        {
            stage = BeginStage(journal, stage, admission);
            journal = Save(journal with { Current = stage }, admission);
        }
        StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
        VerifySource(journal, stage.Source, stage.SourceIdentity);
        if (StorageRelocationPaths.Exists(part))
        {
            StorageRelocationPaths.VerifyDirectory(part, stage.TargetIdentity, journal.TargetVolume);
            RequireNoInterruptedCopies(part, stage);
            CopyFiles(journal, stage, part, token);
            BeforePublishForTests?.Invoke(target);
            token.ThrowIfCancellationRequested();
            StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
            StorageRelocationPaths.VerifyDirectory(part, stage.TargetIdentity, journal.TargetVolume);
            RequireNoInterruptedCopies(part, stage);
            if (StorageRelocationPaths.Exists(target))
                throw new StorageRelocationFileException(StorageRelocationIssueCode.Collision, target, "A foreign entry occupies the relocation target.");
            Directory.Move(part, target);
        }
        VerifyTarget(journal, stage, token);
        RequireNoInterruptedCopies(target, stage);
        FlushPublishedDirectories(journal, stage);
        stage = stage with { Copied = true };
        journal = Save(journal with { Current = stage }, admission);

        // A path-scoped reservation includes admissions, scheduled retries and
        // physical publications. Unrelated paths and watches stay dispatchable.
        using IDisposable? reservation = _queue.TryReserveStorageRelocation(stage.Source);
        if (reservation == null) return journal;
        RelocationSwitchUpdates? updates = null;
        RelocationJournal result = _lease.RunStoreWrite(admission, () =>
        {
            RelocationInventory fresh = _inventory.Read(journal.Request, null, journal.SourceIdentities, token, journal.Selection, stage.Source);
            RelocationPlan? plan = fresh.Plans.FirstOrDefault(item => StorageRelocationPaths.Equal(item.Directory, stage.Source));
            if (fresh.Findings.AnyBlocksStart() || plan == null || plan.Waiting || !Matches(stage, plan))
            {
                if (plan is { Waiting: true }) return journal;
                journal = AbandonUnswitchedStage(journal with { Findings = [..journal.Findings, ..fresh.Findings] }, stage, destinationReserved: true);
                return Save(journal with { Current = null,
                    State = StorageRelocationState.WaitingForTransfers }, admission);
            }
            token.ThrowIfCancellationRequested();
            stage = stage with { Switching = true, SourceOwnership = plan.Shared ? null : stage.SourceOwnership };
            return FinishSwitchLocked(journal, stage, admission, out updates, () =>
            {
                token.ThrowIfCancellationRequested();
                VerifySource(journal, stage.Source, stage.SourceIdentity);
                StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
                StorageRelocationPaths.VerifyDirectory(target, stage.TargetIdentity, journal.TargetVolume);
                Save(journal with { Current = stage, State = StorageRelocationState.Switching }, admission);
                AfterSwitchMarkerForTests?.Invoke();
            });
        });
        NotifySwitched(updates);
        return result;
    }

    private IDisposable? TryReserveCopyDirectories(IReadOnlyCollection<string> directories, out string? reservedDirectory)
    {
        reservedDirectory = null;
        try { return LegacyTrashStore.ReserveDirectories(_lease, directories); }
        catch (LegacyTrashDirectoryReservedException error) when (error.IsLegacyReservation)
        {
            reservedDirectory = error.Directory;
            return null;
        }
    }

    private void CopyFiles(RelocationJournal journal, RelocationStage stage, string part, CancellationToken token)
    {
        string root = journal.Request.DestinationRoot;
        var operation = new ProfileCopyOperation(null, null, token);
        foreach (RelocationFile file in stage.Files)
        {
            token.ThrowIfCancellationRequested();
            StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
            StorageRelocationPaths.VerifyDirectory(part, stage.TargetIdentity, journal.TargetVolume);
            VerifySource(journal, stage.Source, stage.SourceIdentity);
            string source = Path.Combine(stage.Source, file.Name);
            string output = Path.Combine(part, file.Name);
            ProfileSnapshot.CheckProfileEntry(source);
            ProfileSnapshot.CheckProfileEntry(output);
            if (StorageRelocationPaths.Exists(output))
            {
                VerifyFile(operation, output, file);
                continue;
            }

            CheckSpace(root, file.Length);
            string temporary = Path.Combine(part, ".copy-" + Guid.NewGuid().ToString("N"));
            if (StorageRelocationPaths.Exists(temporary))
                throw new StorageRelocationFileException(StorageRelocationIssueCode.Collision, temporary, "A staging file name is occupied.");
            try
            {
                if (operation.Copy(source, temporary, file.Length) != file.Sha256)
                    throw new InvalidDataException($"The source and its manifest digest disagree for '{source}'.");
                token.ThrowIfCancellationRequested();
                StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
                StorageRelocationPaths.VerifyDirectory(part, stage.TargetIdentity, journal.TargetVolume);
                File.Move(temporary, output, overwrite: false);
            }
            finally
            {
                // In particular, do not clean a similarly named file on a replacement volume.
                if ((journal.TargetVolume == null || DownloadVolumeIdentity.Read(part, requireExistingDirectory: true) == journal.TargetVolume)
                    && ProfileDirectoryIdentity.TryCapture(part)?.MatchesRelocationToken(stage.TargetIdentity,
                        confirmedVolume: journal.TargetVolume != null) == true)
                    File.Delete(temporary);
            }
        }
    }

    private static void RequireNoInterruptedCopies(string directory, RelocationStage stage)
    {
        const string prefix = ".copy-";
        foreach (string path in Directory.EnumerateFileSystemEntries(directory, prefix + "*"))
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _)
                && !stage.Files.Any(file => StorageRelocationPaths.Equal(file.Name, name)))
                throw new StorageRelocationFileException(StorageRelocationIssueCode.Collision, path,
                    "An interrupted copy remains here. End the transfer and confirm it again to copy into a new staging folder.");
        }
    }

    private RelocationJournal FinishSwitch(RelocationJournal journal, RelocationStage stage, ProfileAdmissionToken admission,
        CancellationToken token, bool reserveTransfer = false)
    {
        string root = journal.Request.DestinationRoot;
        using IDisposable trashReservation = LegacyTrashStore.ReserveDirectories(_lease, [stage.Source, stage.Target(root)]);
        StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
        VerifyTarget(journal, stage, token);
        FlushPublishedDirectories(journal, stage);
        // Replay can see a rename whose directory flush was interrupted.
        if (!OperatingSystem.IsWindows())
        {
            using var profile = ProfileDirectoryIdentity.OpenDirectory(_lease.ProfileDirectory);
            _lease.EnsureDirectoryIdentity(profile);
            ProfileDirectoryIdentity.FlushPosixDirectory(profile);
        }
        using IDisposable? transfer = reserveTransfer ? _queue.TryReserveStorageRelocation(stage.Source) : null;
        if (reserveTransfer && transfer == null)
            return Save(journal with { State = StorageRelocationState.WaitingForTransfers }, admission);
        RelocationSwitchUpdates? updates = null;
        RelocationJournal result = _lease.RunStoreWrite(admission, () => FinishSwitchLocked(journal, stage, admission, out updates));
        NotifySwitched(updates);
        return result;
    }

    private void FlushPublishedDirectories(RelocationJournal journal, RelocationStage stage)
    {
        if (OperatingSystem.IsWindows()) return;
        string root = journal.Request.DestinationRoot;
        Flush(stage.Target(root), stage.TargetIdentity);
        Flush(root, journal.TargetIdentity);

        void Flush(string path, string token)
        {
            var identity = StorageRelocationPaths.VerifyDirectory(path, token, journal.TargetVolume);
            using var handle = identity.OpenMatchingDirectory(path);
            BeforeDirectoryFlushForTests?.Invoke(path);
            ProfileDirectoryIdentity.FlushPosixDirectory(handle);
            identity.EnsureMatches(path);
        }
    }

    private RelocationJournal FinishSwitchLocked(RelocationJournal journal, RelocationStage stage,
        ProfileAdmissionToken admission, out RelocationSwitchUpdates updates, Action? markSwitching = null)
    {
        string root = journal.Request.DestinationRoot;
        string target = stage.Target(root);
        using IDisposable databases = _lease.DrainDatabaseSessions();
        // Downstream handle-relative opens use the kernel identity from this mount.
        var mounted = StorageRelocationPaths.VerifyDirectory(target, stage.TargetIdentity, journal.TargetVolume);
        updates = _references.Switch(admission, stage with { TargetIdentity = mounted.RelocationToken }, target, () =>
        {
            markSwitching?.Invoke();
            StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
            StorageRelocationPaths.VerifyDirectory(target, stage.TargetIdentity, journal.TargetVolume);
        }, recovering: markSwitching is null);
        return Save(journal with
        {
            Completed = [..journal.Completed, stage with
            {
                GalleryMetadataRecoveryIssue = updates.GalleryMetadataRecoveryIssue,
                CatalogRecoveryIssue = updates.CatalogRecoveryIssue
            }],
            Current = null,
            State = StorageRelocationState.Copying
        }, admission);
    }

    private void NotifySwitched(RelocationSwitchUpdates? updates)
    {
        if (updates is null) return;
        if (updates.Persons is { } persons) _onPersonsSwitched?.Invoke(persons);
        if (updates.PrivateTags is { } tags) _onPrivateTagsSwitched?.Invoke(tags);
        if (updates.TagQueue is { } queue) _onTagQueueSwitched?.Invoke(queue);
    }

    private RelocationJournal Release(RelocationJournal journal, ProfileAdmissionToken admission, CancellationToken token)
    {
        string root = journal.Request.DestinationRoot;
        List<StorageRelocationIssue> findings = journal.Findings.Where(issue => issue.Code != StorageRelocationIssueCode.ProtectedSource).ToList();
        for (int i = 0; i < journal.Completed.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            RelocationStage stage = journal.Completed[i];
            if (stage.Released) continue;
            try
            {
                using IDisposable trashReservation = LegacyTrashStore.ReserveDirectories(_lease, [stage.Source, stage.Target(root)]);
                StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
                VerifySource(journal, stage.Source, stage.SourceIdentity);
                VerifyTarget(journal, stage, token);
                using IDisposable? reservation = _queue.TryReserveStorageRelocation(stage.Source);
                if (reservation == null) { Protect("A transfer still uses this directory."); continue; }
                journal = _lease.RunStoreWrite(admission, () =>
                {
                    _journal.EnsureOwner(journal);
                    if (stage.GalleryMetadataRecoveryIssue != null || stage.CatalogRecoveryIssue != null) return journal;
                    if (_references.FindProtection(stage, token) is { } reason) { Protect(reason); return journal; }
                    VerifySource(journal, stage.Source, stage.SourceIdentity);
                    if (stage.SourceOwnership is not { } proof ||
                        _ownership.Find(stage.Source, stage.SourceIdentity, stage.Files) != proof)
                    {
                        Protect("No current exclusive assignment for these files (legacy, shared, or revoked by a profile backup).");
                        return journal;
                    }
                    if (!OperatingSystem.IsWindows())
                    {
                        findings.Add(StorageRelocationIssues.SourceReleaseUnsupported(stage.Source));
                        return journal;
                    }
                    return ReleaseVerifiedWindowsFiles(ref journal, stage, i, admission, token);
                });
            }
            catch (LegacyTrashDirectoryReservedException error) when (error.IsLegacyReservation)
            {
                findings.Add(StorageRelocationIssues.LegacyTrashReservation(error.Directory));
            }
            catch (Exception error) when (ExpectedFailure(error)) { Protect(error.Message); }

            void Protect(string reason) => findings.Add(new(StorageRelocationIssueCode.ProtectedSource, stage.Source, reason));
        }
        return Save(journal with { Findings = findings.ToArray() }, admission);
    }

    [SupportedOSPlatform("windows")]
    private RelocationJournal ReleaseVerifiedWindowsFiles(ref RelocationJournal journal, RelocationStage stage, int index,
        ProfileAdmissionToken admission, CancellationToken token)
    {
        string root = journal.Request.DestinationRoot;
        string target = stage.Target(root);
        using var sourceDirectory = LegacyMediaWindowsFile.OpenRelocationDirectory(stage.Source, stage.SourceIdentity);
        using var targetDirectory = LegacyMediaWindowsFile.OpenRelocationDirectory(target, stage.TargetIdentity);
        ProfileCopyOperation operation = new(null, null, token);
        bool replaying = stage.Releasing;
        Dictionary<string, RelocationReleaseEvidence>? verified = stage.ReleaseEvidence;
        if (verified == null)
        {
            if (replaying)
                throw new InvalidDataException("An older release checkpoint has no verified file identities. The remaining sources were kept.");
            verified = new(StringComparer.Ordinal);
            foreach (RelocationFile file in stage.Files)
            {
                string path = Path.Combine(stage.Source, file.Name);
                string targetPath = Path.Combine(target, file.Name);
                RegularProfileFileIdentity sourceVersion = ReadReleaseIdentity(operation, sourceDirectory, path, file);
                RegularProfileFileIdentity targetVersion = ReadReleaseIdentity(operation, targetDirectory, targetPath, file);
                verified.Add(file.Name, new(sourceVersion, targetVersion));
            }
            token.ThrowIfCancellationRequested();
            stage = stage with { Releasing = true, ReleaseEvidence = verified };
            journal = ReplaceCompleted(journal, stage, index, admission);
        }

        // Keep the manifest until last, and keep the ownership receipt for replay.
        bool firstRemoval = true;
        foreach (RelocationFile file in stage.Files.OrderBy(file =>
            file.Name is MediaStore.ManifestFileName or ".ochan-manifest.json"))
        {
            string path = Path.Combine(stage.Source, file.Name);
            if (replaying && !StorageRelocationPaths.Exists(path)) continue;
            DeleteVerifiedWindowsFile(journal, stage, sourceDirectory, targetDirectory, operation, file, verified[file.Name], token);
            if (firstRemoval) AfterFirstSourceRemovalForTests?.Invoke();
            firstRemoval = false;
        }
        return ReplaceCompleted(journal, stage with { Released = true }, index, admission);
    }

    [SupportedOSPlatform("windows")]
    private void DeleteVerifiedWindowsFile(RelocationJournal journal, RelocationStage stage, SafeFileHandle sourceDirectory,
        SafeFileHandle targetDirectory, ProfileCopyOperation operation, RelocationFile file, RelocationReleaseEvidence expected,
        CancellationToken token)
    {
        string root = journal.Request.DestinationRoot;
        string target = stage.Target(root);
        string path = Path.Combine(stage.Source, file.Name);
        string targetPath = Path.Combine(target, file.Name);
        using FileStream sourceFile = OpenReleaseFile(sourceDirectory, path, forDeletion: true);
        using FileStream targetFile = OpenReleaseFile(targetDirectory, targetPath);
        if (VerifyFileIdentity(operation, targetPath, targetFile, file) != expected.Target) throw VerifiedFileChanged(targetPath);
        if (VerifyFileIdentity(operation, path, sourceFile, file) != expected.Source) throw VerifiedFileChanged(path);
        StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
        StorageRelocationPaths.VerifyDirectory(target, stage.TargetIdentity, journal.TargetVolume);
        VerifySource(journal, stage.Source, stage.SourceIdentity);
        _journal.EnsureOwner(journal);
        token.ThrowIfCancellationRequested();
        if (RegularProfileFile.TryGetIdentity(targetFile) != expected.Target) throw VerifiedFileChanged(targetPath);
        if (RegularProfileFile.TryGetIdentity(sourceFile) != expected.Source) throw VerifiedFileChanged(path);
        LegacyMediaWindowsFile.DeleteVerifiedHandle(sourceFile.SafeFileHandle, token);
    }

    private static RegularProfileFileIdentity ReadReleaseIdentity(ProfileCopyOperation operation, SafeFileHandle directory,
        string path, RelocationFile file)
    {
        FileStream? input = null;
        try
        {
            input = OpenReleaseFile(directory, path);
            return VerifyFileIdentity(operation, path, input, file);
        }
        finally { input?.Dispose(); }
    }

    private static FileStream OpenReleaseFile(SafeFileHandle directory, string path, bool forDeletion = false)
    {
        try { return RegularProfileFile.OpenReadRelative(directory, Path.GetFileName(path), forRename: forDeletion, pinName: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { throw new IOException($"The file '{path}' could not be opened for source release.", error); }
    }

    private static RegularProfileFileIdentity VerifyFileIdentity(ProfileCopyOperation operation, string path, FileStream input, RelocationFile file)
    {
        if (RegularProfileFile.TryGetIdentity(input) is not { } identity || identity.Size != file.Length
            || operation.Hash(path, input) != file.Sha256 || RegularProfileFile.TryGetIdentity(input) != identity)
            throw VerifiedFileChanged(path);
        return identity;
    }

    private static InvalidDataException VerifiedFileChanged(string path) =>
        new($"The file '{path}' changed or could not be verified immediately before deletion.");

    private RelocationJournal ReplaceCompleted(RelocationJournal journal, RelocationStage stage, int index,
        ProfileAdmissionToken admission)
    {
        RelocationStage[] completed = (RelocationStage[])journal.Completed.Clone();
        completed[index] = stage;
        return Save(journal with { Completed = completed }, admission);
    }

    private static void VerifyTarget(RelocationJournal journal, RelocationStage stage, CancellationToken token)
    {
        string target = stage.Target(journal.Request.DestinationRoot);
        StorageRelocationPaths.VerifyDirectory(target, stage.TargetIdentity, journal.TargetVolume);
        ProfileCopyOperation operation = new(null, null, token);
        foreach (RelocationFile file in stage.Files) VerifyFile(operation, Path.Combine(target, file.Name), file);
        StorageRelocationPaths.VerifyDirectory(target, stage.TargetIdentity, journal.TargetVolume);
    }

    private static void VerifyFile(ProfileCopyOperation operation, string path, RelocationFile file)
    {
        ProfileSnapshot.CheckProfileEntry(path);
        operation.Verify(path, new ProfileSnapshotFile(file.Name, file.Length, file.Sha256));
    }

    private static void VerifySource(RelocationJournal journal, string source, string identity)
    {
        StorageRelocationPaths.VerifyDirectory(source, identity);
        foreach (var pair in journal.SourceIdentities)
            if (!StorageRelocationPaths.Equal(source, pair.Key) && StorageRelocationPaths.Inside(pair.Key, source))
                StorageRelocationPaths.VerifyDirectory(pair.Key, pair.Value);
    }

    private RelocationJournal DiscardUnswitchedStage(RelocationJournal journal, RelocationStage stage, ProfileAdmissionToken admission)
    {
        journal = AbandonUnswitchedStage(journal, stage);
        return Save(journal with { Current = null }, admission);
    }

    private RelocationJournal AbandonUnswitchedStage(RelocationJournal journal, RelocationStage stage, bool destinationReserved = false)
    {
        string root = journal.Request.DestinationRoot;
        string part = stage.Part(root);
        string target = stage.Target(root);
        string directory = part;
        try
        {
            using IDisposable? trashReservation = destinationReserved ? null : LegacyTrashStore.ReserveDirectories(_lease, [part, target]);
            StorageRelocationPaths.VerifyDirectory(root, journal.TargetIdentity, journal.TargetVolume);
            directory = StorageRelocationPaths.Exists(part) ? part : target;
            if (!StorageRelocationPaths.Exists(directory)) return journal;
            StorageRelocationPaths.VerifyDirectory(directory, stage.TargetIdentity, journal.TargetVolume);
            if (!OperatingSystem.IsWindows())
                return WithFinding(new(StorageRelocationIssueCode.UnpublishedCopyRetained, directory,
                    StorageRelocationIssues.UnpublishedCopyReleaseUnsupportedDetail));

            DeleteUnpublishedWindowsCopy(journal, stage, directory);
            return journal;
        }
        catch (LegacyTrashDirectoryReservedException error) when (error.IsLegacyReservation)
        { return WithFinding(StorageRelocationIssues.LegacyTrashReservation(error.Directory)); }
        catch (Exception error) when (ExpectedFailure(error))
        {
            StorageRelocationIssue issue = Issue(error, directory);
            return WithFinding(issue with { Code = StorageRelocationIssueCode.UnpublishedCopyRetained });
        }

        RelocationJournal WithFinding(StorageRelocationIssue issue) => journal with { Findings = [..journal.Findings, issue] };
    }

    [SupportedOSPlatform("windows")]
    private void DeleteUnpublishedWindowsCopy(RelocationJournal journal, RelocationStage stage, string directory)
    {
        using var root = LegacyMediaWindowsFile.OpenRelocationDirectory(directory, stage.TargetIdentity, forDeletion: true);
        ProfileCopyOperation operation = new(null, null, CancellationToken.None);
        foreach (RelocationFile file in stage.Files) Delete(file);
        if (StorageRelocationOwnership.UnpublishedReceipt(journal, stage) is { } receipt) Delete(receipt);
        LegacyMediaWindowsFile.DeleteEmptyRelocationDirectory(root);

        void Delete(RelocationFile file)
        {
            string path = Path.Combine(directory, file.Name);
            try
            {
                if (!StorageRelocationPaths.Exists(path)) return;
                using FileStream verified = RegularProfileFile.OpenReadRelative(root, file.Name, allowRecall: false);
                RegularProfileFileIdentity identity = VerifyFileIdentity(operation, path, verified, file);
                BeforeAbandonVerifiedFileForTests?.Invoke(path);
                // Reopen for deletion with renames denied and match the actual verified
                // object. Even an exchange with equal bytes cannot authorize deletion.
                using FileStream deletion = RegularProfileFile.OpenReadRelative(root, file.Name, allowRecall: false, pinName: true, forDelete: true);
                if (RegularProfileFile.TryGetIdentity(deletion) != identity || RegularProfileFile.TryGetIdentity(verified) != identity)
                    throw VerifiedFileChanged(path);
                StorageRelocationPaths.VerifyDirectory(journal.Request.DestinationRoot, journal.TargetIdentity, journal.TargetVolume);
                StorageRelocationPaths.VerifyDirectory(directory, stage.TargetIdentity, journal.TargetVolume);
                LegacyMediaWindowsFile.DeleteVerifiedHandle(deletion.SafeFileHandle);
            }
            catch (Exception error) when (ExpectedFailure(error))
            {
                throw new StorageRelocationFileException(StorageRelocationIssueCode.UnpublishedCopyRetained, path, error.Message);
            }
        }
    }

    private void CheckSpace(string root, long length)
    {
        if (_freeBytes(root) - _reserveBytes() < length)
            throw new StorageRelocationFileException(StorageRelocationIssueCode.InsufficientSpace, root, SpaceIssue(root).Detail);
    }

    private RelocationJournal Save(RelocationJournal journal, ProfileAdmissionToken admission, bool preservePrevious = false)
    {
        _journal.Write(journal, admission, preservePrevious);
        Volatile.Write(ref _status, journal);
        return journal;
    }

    private string ValidateDestination(string destination, DownloadRootBinding? verifiedRoot = null, string? expectedTargetIdentity = null)
    {
        if (StorageRelocationReferences.Overlap(_lease.ProfileDirectory, destination))
            throw new StorageRelocationFileException(StorageRelocationIssueCode.UnsafePath, destination, "The destination overlaps the profile directory.");
        if (verifiedRoot == null && _confirmedRoot?.Invoke() is { } confirmed && StorageRelocationPaths.Equal(confirmed.Path, destination))
            verifiedRoot = confirmed;

        string identity = StorageRelocationPaths.DirectoryIdentity(destination).RelocationToken;
        if ((expectedTargetIdentity != null && identity != expectedTargetIdentity) || (verifiedRoot != null &&
            (!StorageRelocationPaths.Equal(verifiedRoot.Path, destination) ||
                DownloadVolumeIdentity.Read(destination, requireExistingDirectory: true) != verifiedRoot.Volume)))
            throw new StorageRelocationFileException(StorageRelocationIssueCode.DeviceChanged, destination,
                "The confirmed destination is unavailable or changed.");
        StorageRelocationPaths.VerifyDirectory(destination, identity);
        return identity;
    }

    private void RequireCurrentDestination(StorageRelocationRequest request)
    {
        if (!StorageRelocationPaths.Equal(StorageRelocationPaths.Normalize(_currentRoot()), request.DestinationRoot))
            throw new StorageRelocationFileException(StorageRelocationIssueCode.DeviceChanged, request.DestinationRoot,
                StorageRelocationIssues.DestinationMismatchDetail);
    }

    private static StorageRelocationRequest Normalize(StorageRelocationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ResourceId[] threads = (request.Threads ?? []).Distinct().ToArray();
        if (!Enum.IsDefined(request.Scope) || request.Scope == StorageRelocationScope.SelectedThreads
                && (threads.Length == 0 || request.IncludeBooru)
            || threads.Any(id => id == null || id.Thread == null))
            throw new ArgumentException("Select concrete threads or the managed inventory.", nameof(request));
        return request with
        {
            DestinationRoot = StorageRelocationPaths.Normalize(request.DestinationRoot),
            Threads = Array.AsReadOnly(threads),
            PreviousRoot = request.PreviousRoot == null ? null : StorageRelocationPaths.Normalize(request.PreviousRoot)
        };
    }

    private static bool Matches(RelocationStage stage, RelocationPlan plan) => stage.SourceIdentity == plan.Identity
        && stage.Files.SequenceEqual(plan.Files) && stage.Threads.ToHashSet().SetEquals(plan.Threads)
        && stage.WorkUrls.ToHashSet(StringComparer.Ordinal).SetEquals(plan.WorkUrls)
        && stage.Booru.ToHashSet().SetEquals(plan.Booru) && stage.Imports.ToHashSet().SetEquals(plan.Imports);

    private static bool ExpectedFailure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or SqliteException or ManualImportException or PrivateTagStoreException or TagQueueNewerVersionException
        or ProfileBackupBlockedException or System.Text.Json.JsonException;

    private static RelocationJournal RequireJournal(RelocationJournal? journal) =>
        journal ?? throw new InvalidOperationException("There is no confirmed relocation.");

    private static StorageRelocationIssue Issue(Exception error, string path) =>
        error is StorageRelocationFileException typed ? typed.Issue
        : error is LegacyTrashDirectoryReservedException reserved && reserved.IsLegacyReservation
            ? StorageRelocationIssues.LegacyTrashReservation(reserved.Directory)
        : error is ProfileLinkedEntryException linked ? new(StorageRelocationIssueCode.UnsafePath, linked.Path, linked.Message)
        : new(StorageRelocationIssueCode.IoFailure, path, error.Message);

    private static StorageRelocationIssue SpaceIssue(string path) =>
        new(StorageRelocationIssueCode.InsufficientSpace, path, "The verified copies and configured free-space reserve do not fit.", true);

    private StorageRelocationStatus ToStatus(RelocationJournal journal)
    {
        long switched = journal.Completed.Sum(stage => stage.Bytes);
        long released = journal.Completed.Where(stage => stage.Released).Sum(stage => stage.Bytes);
        Guid? epoch = _journal.IsOwner(journal) ? _ownership.CurrentEpoch() : null;
        bool IsOwned(RelocationStage stage) => epoch != null && stage.SourceOwnership == epoch;
        bool canRelease = OperatingSystem.IsWindows() && journal.Completed.Any(stage => !stage.Released
            && stage.GalleryMetadataRecoveryIssue == null && stage.CatalogRecoveryIssue == null && IsOwned(stage));
        StorageRelocationIssue[] findings = journal.Findings.Concat(journal.Completed
            .Where(stage => !stage.Released && !IsOwned(stage))
            .Select(stage => new StorageRelocationIssue(StorageRelocationIssueCode.UnownedSource, stage.Source, "")))
            .Concat(journal.Completed.Where(stage => stage.GalleryMetadataRecoveryIssue != null).Select(stage =>
                new StorageRelocationIssue(StorageRelocationIssueCode.ProtectedSource, stage.Source,
                    stage.GalleryMetadataRecoveryIssue + " The gallery metadata and source files were kept in place.")))
            .Concat(journal.Completed.Where(stage => stage.CatalogRecoveryIssue != null).Select(stage =>
                new StorageRelocationIssue(StorageRelocationIssueCode.ProtectedSource, stage.Source,
                    stage.CatalogRecoveryIssue + " The affected catalog references and source files were kept in place.")))
            .Distinct().ToArray();
        return new(journal.Id, journal.Request, journal.State, switched + (journal.Current is { Copied: true } stage ? stage.Bytes : 0),
            switched, released, switched - released, journal.ReleaseRequested, Array.AsReadOnly(findings), canRelease)
        {
            BooruPosts = journal.Selection.Booru,
            BooruDirectories = (journal.Current is { } current ? journal.Completed.Append(current) : journal.Completed)
                .SelectMany(stage => stage.Booru.SelectMany(post => new StorageRelocationBooruDirectory[]
                {
                    new(stage.Source, post), new(stage.Part(journal.Request.DestinationRoot), post),
                    new(stage.Target(journal.Request.DestinationRoot), post)
                })).ToArray()
        };
    }
}
