using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Interactivity;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private CancellationTokenSource? _activeDownloadStorageCommand;

    private async void OnDownloadStorageMenuClick(object? sender, RoutedEventArgs e)
    {
        if (!_restoreCompleted || _isClosing || WorkspaceCommandBusy) return;
        await OpenActions.RunAsync(async () =>
        {
            using var dialog = new DownloadStorageWindow(_config.DownloadPath, CreateDownloadStorageActions(),
                confirmedRoot: _session.ConfirmedDownloadRoot);
            await dialog.ShowDialog(this);
        }, "downloads.storage");
    }

    private DownloadStorageActions? CreateDownloadStorageActions(long? draftReserveBytes = null,
        DownloadRootBinding? verifiedRoot = null)
    {
        if (_session.StorageRelocation is not { } service) return null;
        string previousRoot = _session.Config.DownloadPath;
        return new(PreviewAsync, ReadStatusAsync,
            token => RunDownloadStorageCommandAsync(service.ResumeAsync, token), PauseAsync,
            (operation, token) => RunDownloadStorageCommandAsync(current => ReleaseAsync(operation, current), token),
            token => RunDownloadStorageCommandAsync(service.EndAsync, token))
        {
            SubscribeToContentChanges = SubscribeToStorageContentChanges
        };

        async Task<DownloadStoragePreview> PreviewAsync(DownloadStorageRequest selection, CancellationToken token)
        {
            bool all = selection.Scope == DownloadStorageScope.AllManaged;
            bool discovering = !all && selection.Threads.Count == 0;
            var active = _session.Projection.View.Threads.Select(row => row.Snapshot).Where(IsStorageTransferCandidate)
                .GroupBy(thread => thread.Id).ToDictionary(group => group.Key, group => group.First());
            string? effectivePrevious = string.Equals(
                System.IO.Path.TrimEndingDirectorySeparator(previousRoot),
                System.IO.Path.TrimEndingDirectorySeparator(selection.Destination),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                ? null : previousRoot;
            var request = new StorageRelocationRequest(selection.Destination,
                all ? StorageRelocationScope.AllManaged : StorageRelocationScope.SelectedThreads,
                all ? null : discovering ? active.Keys.ToArray() : selection.Threads, all && selection.IncludeBooru,
                PreviousRoot: effectivePrevious, PrivateDestination: selection.PrivateDestination);
            if (discovering && active.Count == 0)
                return new([], [], 0, 0, null, 0, [], null);
            StorageRelocationPreview preview = await service.PreviewAsync(request, token, draftReserveBytes, verifiedRoot);
            DownloadStorageThread[] candidates = discovering ? DiscoverStorageThreads(active.Values, preview) : [];
            var (roots, findings) = await DescribeStorageInventoryAsync(preview.SourceRoots, preview.Findings,
                preview.BooruDirectories, preview.BooruPosts, historical: false, token: token);
            bool eligible = all || selection.Threads.All(active.ContainsKey);
            bool hasWork = preview.Candidates.Count > 0 ||
                preview.Findings.Any(finding => finding.Code == StorageRelocationIssueCode.PendingTransfer);
            if (!eligible) findings = [.. findings, Texts.T("downloadStorage.selectionChanged")];
            if (!discovering && !hasWork) findings = [.. findings, Texts.T("downloadStorage.noFiles")];
            var result = new DownloadStoragePreview(candidates, roots,
                preview.Candidates.Sum(candidate => candidate.FileCount), preview.Bytes, preview.AvailableBytes, preview.ReserveBytes,
                Findings: findings, Start: null, CanMove: preview.Candidates.Any(candidate => candidate.MayRelease));
            return !discovering && eligible && preview.CanStart && hasWork
                ? result with { Start = StartConfirmedAsync } : result;

            Task StartConfirmedAsync(bool move, CancellationToken cancellation) => RunDownloadStorageCommandAsync(async currentToken =>
            {
                // The normal settings save may update the reserve or the inventory may have changed while the preview was open.
                StorageRelocationPreview current = await service.PreviewAsync(request, currentToken,
                    expectedTargetIdentity: preview.TargetIdentity);
                if (!SameStoragePreview(preview, current)) throw new DownloadStoragePreviewChangedException();
                StorageRelocationStatus? before = await service.GetStatusAsync(currentToken);
                StorageRelocationStatus started;
                try
                {
                    started = await service.StartAsync(request, currentToken, releaseSources: move,
                        expectedTargetIdentity: preview.TargetIdentity, expectedSourceFingerprint: preview.SourceFingerprint);
                }
                catch (StorageRelocationFileException error) when (error.Issue.Code is StorageRelocationIssueCode.DeviceChanged
                    or StorageRelocationIssueCode.InventoryChanged)
                {
                    throw new DownloadStoragePreviewChangedException();
                }
                if (started.OperationId == before?.OperationId || started.Request.DestinationRoot != current.DestinationRoot ||
                    started.Request.Scope != request.Scope || started.Request.IncludeBooru != request.IncludeBooru ||
                    started.Request.PrivateDestination != request.PrivateDestination || started.ReleaseRequested != move ||
                    !(started.Request.Threads ?? []).SequenceEqual(request.Threads ?? []))
                    throw new InvalidOperationException("The confirmed transfer was not recorded as a new operation.");
            }, cancellation);
        }

        async Task<DownloadStorageStatus?> ReadStatusAsync(CancellationToken token)
        {
            StorageRelocationStatus? status = await service.GetStatusAsync(token);
            if (status == null) return null;
            bool completed = status.State == StorageRelocationState.Completed;
            bool recoverable = status.State is StorageRelocationState.Paused or StorageRelocationState.Blocked or StorageRelocationState.WaitingForTransfers;
            bool retryRelease = completed && status.ReleaseRequested && status.CanReleaseSources;
            bool running = _activeDownloadStorageCommand != null;
            string phase = Texts.T("downloadStorage.phase." + status.State);
            string scope = status.Request.Scope == StorageRelocationScope.AllManaged
                ? Texts.T(status.Request.IncludeBooru ? "downloadStorage.allWithBooru" : "downloadStorage.all")
                : Texts.T("downloadStorage.selectedCount", status.Request.Threads?.Count ?? 0);
            var (_, findings) = await DescribeStorageInventoryAsync([], status.Findings, status.BooruDirectories,
                status.BooruPosts, historical: true, token: token);
            return new(status.OperationId, phase, status.Request.DestinationRoot, scope,
                status.CopiedBytes, status.SwitchedBytes, status.ReleasedBytes, status.ProtectedBytes, status.ReleaseRequested,
                findings, BlocksNewOperation: !completed || running,
                CanResume: !running && (recoverable || retryRelease),
                CanPause: _activeDownloadStorageCommand is { IsCancellationRequested: false } ||
                    !running && status.State is StorageRelocationState.WaitingForTransfers
                        or StorageRelocationState.Copying or StorageRelocationState.Switching,
                CanRelease: !running && !status.ReleaseRequested && status.CanReleaseSources,
                CanEnd: !running && recoverable);
        }

        async Task PauseAsync(CancellationToken token)
        {
            if (_activeDownloadStorageCommand is { } running) await running.CancelAsync();
            else await service.PauseAsync(token);
        }

        async Task ReleaseAsync(Guid operationId, CancellationToken token)
        {
            if ((await service.GetStatusAsync(token))?.OperationId != operationId)
                throw new InvalidOperationException("The transfer selected for release changed.");
            await service.ReleaseSourcesAsync(token);
        }
    }

    private async Task RunDownloadStorageCommandAsync(Func<CancellationToken, Task> execute, CancellationToken token)
    {
        if (_activeDownloadStorageCommand != null)
            throw new InvalidOperationException("A download storage request is already in progress.");
        using CancellationTokenSource command = CancellationTokenSource.CreateLinkedTokenSource(token);
        _activeDownloadStorageCommand = command;
        try { await execute(command.Token); }
        finally { _activeDownloadStorageCommand = null; }
    }

    private static bool IsStorageTransferCandidate(ThreadSnapshot thread) =>
        thread.Work?.Intent == WorkIntent.Watching || thread.Activity is ThreadActivity.Pending or ThreadActivity.Checking or ThreadActivity.Downloading;

    private static DownloadStorageThread[] DiscoverStorageThreads(IEnumerable<ThreadSnapshot> active, StorageRelocationPreview preview)
    {
        var candidatesByThread = preview.Candidates.SelectMany(candidate => candidate.Threads,
            (candidate, thread) => (Candidate: candidate, Thread: thread)).ToLookup(entry => entry.Thread, entry => entry.Candidate);
        return active.Select(thread => new DownloadStorageThread(thread.Id, thread.Title, thread.Url,
            candidatesByThread[thread.Id].Sum(candidate => candidate.FileCount),
            candidatesByThread[thread.Id].Sum(candidate => candidate.Bytes))).ToArray();
    }

    private static bool SameStoragePreview(StorageRelocationPreview expected, StorageRelocationPreview current) =>
        current.CanStart && expected.DestinationRoot == current.DestinationRoot && current.TargetIdentity == expected.TargetIdentity &&
        expected.SourceFingerprint == current.SourceFingerprint &&
        expected.Bytes == current.Bytes && expected.ReserveBytes == current.ReserveBytes &&
        expected.SourceRoots.SequenceEqual(current.SourceRoots) && expected.Findings.SequenceEqual(current.Findings) &&
        expected.Candidates.Count == current.Candidates.Count && expected.Candidates.Zip(current.Candidates).All(pair =>
            pair.First.Directory == pair.Second.Directory && pair.First.FileCount == pair.Second.FileCount &&
            pair.First.Bytes == pair.Second.Bytes && pair.First.WaitingForTransfers == pair.Second.WaitingForTransfers &&
            pair.First.IncludesBooru == pair.Second.IncludesBooru && pair.First.MayRelease == pair.Second.MayRelease &&
            pair.First.Threads.SequenceEqual(pair.Second.Threads));

    private Action SubscribeToStorageContentChanges(Action changed)
    {
        var content = _session.LocalMediaContent;
        var catalog = _session.LocalMediaCatalog;
        content.Changed += changed;
        if (catalog != null) catalog.LocalRatingChanged += changed;
        return () =>
        {
            content.Changed -= changed;
            if (catalog != null) catalog.LocalRatingChanged -= changed;
        };
    }

    private async Task<(string[] Roots, string[] Findings)> DescribeStorageInventoryAsync(IReadOnlyList<string> roots,
        IReadOnlyList<StorageRelocationIssue> findings, IReadOnlyList<StorageRelocationBooruDirectory>? directories,
        IReadOnlyList<BooruPostKey> selected, bool historical, CancellationToken token)
    {
        if (roots.Count == 0 && findings.Count == 0) return ([], []);
        var visibility = await _session.ReadStorageBooruVisibilityAsync(directories, selected, token);
        string[] reservations = findings.Where(finding => finding.Code == StorageRelocationIssueCode.LegacyTrashReservation)
            .Select(finding => finding.Path).Distinct(LegacyTrashStore.DirectoryComparer).ToArray();
        IReadOnlySet<string>? visible = reservations.Length == 0 ? null
            : await _session.ReadVisibleTrashReservationDirectoriesAsync(reservations, token);
        string[] visibleRoots = roots.Where(root => !HiddenPath(root)).ToArray();
        bool hidden = visibleRoots.Length != roots.Count;
        bool blocked = false;
        List<string> descriptions = [];
        foreach (StorageRelocationIssue finding in findings)
        {
            // An older checkpoint may retain a path after its Booru link has moved or been withdrawn.
            bool unresolved = visibility?.HiddenSelectedPost == true
                && (historical || finding.SourceDirectory == null && finding.Code is
                    (StorageRelocationIssueCode.PendingTransfer or StorageRelocationIssueCode.UnresolvedReference));
            if (HiddenPath(finding.Path) || finding.SourceDirectory is { } source && HiddenPath(source) || unresolved)
            {
                hidden = true;
                blocked |= finding.BlocksStart;
            }
            else descriptions.Add(DescribeStorageFinding(finding, visible?.Contains(finding.Path) == true));
        }
        if (hidden)
        {
            string message = Texts.T("downloadStorage.finding.contentHidden");
            descriptions.Add(blocked ? Texts.T("downloadStorage.finding.blocking", message) : message);
        }
        return (visibleRoots, descriptions.Distinct(StringComparer.Ordinal).ToArray());

        bool HiddenPath(string path)
        {
            if (visibility is not { } known || !Path.IsPathFullyQualified(path)) return true;
            for (string? ancestor = Path.TrimEndingDirectorySeparator(path); ancestor != null; ancestor = Path.GetDirectoryName(ancestor))
                if (known.HiddenDirectories.Contains(ancestor)) return true;
            return false;
        }
    }

    private static string DescribeStorageFinding(StorageRelocationIssue finding, bool showReservationPath)
    {
        if (finding.Code == StorageRelocationIssueCode.DeviceChanged && finding.Detail == StorageRelocationIssues.DestinationMismatchDetail)
            return Texts.T("downloadStorage.destinationBlocked", finding.Path);
        if (finding.Code == StorageRelocationIssueCode.LegacyTrashReservation)
            return showReservationPath ? Texts.T("downloadStorage.finding.LegacyTrashReservation", finding.Path)
                : Texts.T("downloadStorage.finding.LegacyTrashReservationHidden");
        string key = "downloadStorage.finding." + finding.Code;
        string label = Texts.T(key);
        if (label == key) label = Texts.T("downloadStorage.finding.other");
        if (finding.BlocksStart) label = Texts.T("downloadStorage.finding.blocking", label);
        string? detail = finding.Code switch
        {
            StorageRelocationIssueCode.InventoryChanged => null,
            StorageRelocationIssueCode.UnpublishedCopyRetained when
                finding.Detail == StorageRelocationIssues.UnpublishedCopyReleaseUnsupportedDetail =>
                Texts.T("downloadStorage.finding.UnpublishedCopyReleaseUnsupported"),
            _ => finding.Detail
        };
        return string.Join(" · ", new[] { label, finding.Path, detail }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }
}
