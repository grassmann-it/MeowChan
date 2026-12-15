using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using Ursa.Controls;

namespace MeowChan;

public partial class PluginsPage
{
    private readonly object _catalogWatchSync = new();
    private readonly List<FileSystemWatcher> _catalogWatchers = new();
    private readonly DispatcherTimer _catalogRefreshTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private CatalogWatchBatch? _catalogWatchBatch;
    private sealed class CatalogWatchBatch
    {
        internal int Signals;
        internal bool Stopped;
    }
    private IReadOnlyDictionary<string, DateTimeOffset> _fileLastWriteUtc = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
    private const int CatalogChangedSignal = 1;
    private const int CatalogRebindSignal = 2;
    private long _catalogInvalidation;
    private long _catalogReadAt;
    private long? _catalogReadFailedAt;
    private Task? _catalogRead;
    private long? _catalogReadOperation;
    private long _catalogContextGeneration;
    private bool CatalogInvalidated => Volatile.Read(ref _catalogInvalidation) != _catalogReadAt;
    private IReadOnlyList<PluginProductionWorkerSnapshot> _allWorkers = Array.Empty<PluginProductionWorkerSnapshot>();
    private ILookup<string, PluginProductionWorkerSnapshot> _workers = Array.Empty<PluginProductionWorkerSnapshot>().ToLookup(worker => worker.PluginId);
    private Dictionary<(string Owner, PluginWorkerIdentity Identity), (string State, string? Code, string? Message, int? ProcessId, string? SharingGroup, int SlotCapacity, bool IsCrashIsolated)> _workerStates = new();
    private HashSet<string> _sdkProblems = new(StringComparer.Ordinal);
    private string? _pluginOverviewWorkersSignature;
    private readonly Dictionary<string, PluginEntryPresentation> _listPresentations = new(StringComparer.Ordinal);
    internal event EventHandler? RowStatusChanged;

    private void AbandonCatalogRead()
    {
        _refreshGeneration++;
        _catalogRead = null;
        _catalogReadOperation = null;
    }

    private void InvalidateCatalogContext()
    {
        _catalogContextGeneration++;
        _activeActivation = null;
        _catalogReadFailedAt = null;
        AbandonCatalogRead();
    }

    private void ResetCatalog()
    {
        StopCatalogWatchers();
        _catalogRefreshTimer.Stop();
        CloseBundledRepairPreview(); ClosePluginActionMenu(); CancelDiscardConfirmation();
        _catalog = null;
        _entries.Clear();
        _groups = Array.Empty<PluginCatalogEntry>().ToLookup(GroupId, StringComparer.Ordinal);
        _drafts.Clear(); _editors.Clear(); _settingsGroups.Clear();
        C<StackPanel>("PluginSettings").Children.Clear();
        C<StackPanel>("PluginInformation").Children.Clear();
        C<StackPanel>("PluginGrants").Children.Clear();
        C<WrapPanel>("PluginAccounts").Children.Clear();
        _accountSignature = null;
        _pluginExpansionStates.Clear(); _pluginToolStates.Clear(); _pluginToolKey = null; _tested = null; _editorOptionsLoaded = false;
        _selectedKey = _renderedKey = _settingsEntryKey = _renderedGrantsKey = _savedNoticeKey = _filesSignature = _olderBuildsGroup = null;
        _bulkMarks.Clear(); _bulkMode = false; _listSelection.Clear(); _selectionGroup = null;
        _pluginRows = null;
        _fileLastWriteUtc = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        _listPresentations.Clear(); _workerStates.Clear(); _sdkProblems.Clear();
        _allWorkers = Array.Empty<PluginProductionWorkerSnapshot>();
        _workers = Array.Empty<PluginProductionWorkerSnapshot>().ToLookup(worker => worker.PluginId);
        _pluginOverviewWorkersSignature = null;
        _showDetails = false;
        Error(null); SetTestStatus(null);
        ResetListFilters();
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        RenderList(); RenderDetails();
    }

    private static string? TryGetProfileStorePath(IPluginProfileStore store) => store switch
    {
        PluginProfileStore profileStore => profileStore.StorePath,
        MeowChan.Desktop.PluginSession.FencedPluginProfileStore fenced => fenced.StorePath,
        _ => null
    };

    private void StartCatalogWatchers()
    {
        if (_ended || _catalogWatchBatch != null || _services is not { } services) return;
        var batch = _catalogWatchBatch = new CatalogWatchBatch();
        string pluginDirectory = services.PluginDirectory;
        string? storePath = TryGetProfileStorePath(services.ProfileStore);
        // F11: perform Directory.Exists probing and FileSystemWatcher creation off the UI thread.
        _ = Task.Run(() => InstallCatalogWatchersCore(batch, pluginDirectory, storePath));
    }

    private void InstallCatalogWatchersCore(CatalogWatchBatch batch, string pluginDirectory, string? storePath)
    {
        List<FileSystemWatcher> created = new();
        try
        {
            if (IsBatchStopped(batch)) return;
            WatchDirectory(pluginDirectory, "*");
            if (storePath != null && Path.GetDirectoryName(storePath) is { } directory)
                WatchDirectory(directory, Path.GetFileName(storePath));

            lock (_catalogWatchSync)
            {
                if (batch.Stopped || !ReferenceEquals(batch, _catalogWatchBatch) || _ended)
                {
                    DisposeWatchers(created);
                    return;
                }
                _catalogWatchers.AddRange(created);
                created.Clear();
            }
        }
        finally
        {
            DisposeWatchers(created);
        }

        void WatchDirectory(string directory, string filter)
        {
            if (IsBatchStopped(batch)) return;
            directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            string child = directory;
            string? parent = Path.GetDirectoryName(child);
            while (parent != null && !Directory.Exists(parent))
            {
                if (IsBatchStopped(batch)) return;
                child = parent;
                parent = Path.GetDirectoryName(child);
            }
            // Observe the directory entry even when its contents already have their own watcher.
            if (parent != null) Watch(parent, Path.GetFileName(child), topology: true);
            if (Directory.Exists(directory)) Watch(directory, filter, topology: false);
            // A missing ancestor may have appeared while the parent watcher was being installed.
            if (child != directory && Directory.Exists(child)) Signal(CatalogRebindSignal);
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "Watchers are added to created and either transferred to _catalogWatchers or disposed in finally.")]
        void Watch(string directory, string filter, bool topology)
        {
            if (IsBatchStopped(batch)) return;
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(directory, filter)
                {
                    NotifyFilter = topology ? NotifyFilters.FileName | NotifyFilters.DirectoryName
                        : NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                int signal = topology ? CatalogRebindSignal : CatalogChangedSignal;
                if (!topology) watcher.Changed += (_, _) => Signal(signal);
                watcher.Created += (_, _) => Signal(signal);
                watcher.Deleted += (_, _) => Signal(signal);
                watcher.Renamed += (_, _) => Signal(signal);
                watcher.Error += (_, _) => Signal(CatalogRebindSignal);
                watcher.EnableRaisingEvents = true;
                created.Add(watcher);
                watcher = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException)
            {
                Serilog.Log.Debug(error, "Could not watch plugin inventory or profile changes.");
            }
            finally
            {
                watcher?.Dispose();
            }
        }

        void Signal(int signal)
        {
            if (Interlocked.Or(ref batch.Signals, signal) != 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                int signals = Interlocked.Exchange(ref batch.Signals, 0);
                if (!ReferenceEquals(batch, _catalogWatchBatch)) return;
                if ((signals & CatalogRebindSignal) != 0)
                {
                    StopCatalogWatchers();
                    StartCatalogWatchers();
                }
                InvalidateCatalog();
            }, DispatcherPriority.Background);
        }
    }

    private bool IsBatchStopped(CatalogWatchBatch batch)
    {
        lock (_catalogWatchSync)
            return batch.Stopped || !ReferenceEquals(batch, _catalogWatchBatch) || _ended;
    }

    private static void DisposeWatchers(List<FileSystemWatcher> watchers)
    {
        foreach (FileSystemWatcher watcher in watchers)
        {
            try { watcher.Dispose(); }
            catch (ObjectDisposedException) { }
        }
        watchers.Clear();
    }

    internal void InvalidateCatalog()
    {
        Interlocked.Increment(ref _catalogInvalidation);
        ScheduleCatalogRefresh();
    }

    private void ScheduleCatalogRefresh()
    {
        long invalidation = Volatile.Read(ref _catalogInvalidation);
        if (!_ended && _statusTimer.IsEnabled && invalidation != _catalogReadAt && invalidation != _catalogReadFailedAt)
            _catalogRefreshTimer.Start();
    }

    private void OnCatalogRefreshTick(object? sender, EventArgs e)
    {
        _catalogRefreshTimer.Stop();
        if (!_statusTimer.IsEnabled || !CanUpdateCatalog() || !CatalogInvalidated
            || Volatile.Read(ref _catalogInvalidation) == _catalogReadFailedAt) return;
        MeowChan.Desktop.OpenActions.Start(() => EnsureCatalogAsync(), "plugins.catalog.refresh");
    }

    private void StopCatalogWatchers()
    {
        List<FileSystemWatcher> toDispose;
        lock (_catalogWatchSync)
        {
            if (_catalogWatchBatch is { } active) active.Stopped = true;
            _catalogWatchBatch = null;
            toDispose = new List<FileSystemWatcher>(_catalogWatchers);
            _catalogWatchers.Clear();
        }
        DisposeWatchers(toDispose);
    }

    internal Task RefreshAsync() => RefreshAsync(operationGeneration: null);

    private Task RefreshAsync(long? operationGeneration)
    {
        InvalidateCatalog();
        return EnsureCatalogAsync(operationGeneration);
    }

    // A toggle-owned read can outlive the toggle without invalidating unrelated catalog reads.
    private bool IsCatalogOperationCurrent(long? operationGeneration) =>
        operationGeneration is null || operationGeneration == _operationGeneration;

    private async Task EnsureCatalogAsync(long? operationGeneration = null)
    {
        if (!IsCatalogOperationCurrent(operationGeneration)) return;
        if (_ended || _services is not { } services) { if (!_ended) ErrorLocalized("plugins.unavailable"); return; }
        long context = _catalogContextGeneration;
        long requested = Volatile.Read(ref _catalogInvalidation);
        while (_catalogRead is { IsCompleted: false } reading)
        {
            await reading;
            if (_ended || context != _catalogContextGeneration || !IsCatalogOperationCurrent(operationGeneration)
                || _catalogReadAt >= requested) return;
        }
        CancellationToken token = operationGeneration is not null && _operation is { } operation
            ? operation.Token : _lifetime.Token;
        _catalogReadOperation = operationGeneration;
        _catalogRead = ReadCatalogAsync(services, ++_refreshGeneration, operationGeneration, token);
        await _catalogRead;
    }

    private async Task ReadCatalogAsync(PluginManagementServices services, long generation, long? operationGeneration, CancellationToken token)
    {
        long invalidation = Volatile.Read(ref _catalogInvalidation);
        try
        {
            PluginCatalogSnapshot catalog = await services.ReadCatalogAsync(token);
            // F11: collect file timestamps off the UI thread so RenderDetails/BuildFactsText perform zero disk I/O.
            IReadOnlyDictionary<string, DateTimeOffset> fileLastWriteUtc = await Task.Run(
                () => CollectFileLastWriteTimesUtc(catalog), token);
            if (IsCatalogOperationCurrent(operationGeneration) && CanApplyCatalogSnapshot(services, generation, catalog))
            {
                _fileLastWriteUtc = fileLastWriteUtc;
                if (_errorState?.Key == "plugins.error.refresh") Error(null);
                ApplyCatalogSnapshot(catalog, invalidation);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!_ended && IsCatalogOperationCurrent(operationGeneration)
                && generation == _refreshGeneration && ReferenceEquals(services, _services))
            {
                _catalogReadFailedAt = invalidation;
                ErrorFailure("plugins.error.refresh", exception);
            }
        }
        finally
        {
            if (generation == _refreshGeneration && invalidation != Volatile.Read(ref _catalogInvalidation))
                ScheduleCatalogRefresh();
        }
    }

    private static IReadOnlyDictionary<string, DateTimeOffset> CollectFileLastWriteTimesUtc(PluginCatalogSnapshot catalog)
    {
        Dictionary<string, DateTimeOffset> timestamps = new(StringComparer.Ordinal);
        foreach (PluginCatalogEntry entry in catalog.Entries)
        {
            Record(entry.LoaderPath);
            Record(entry.Candidate?.Artifact?.AssemblyPath);
            Record(entry.EditableRelease?.Artifact.AssemblyPath);
            Record(entry.Activation?.Active?.Artifact.AssemblyPath);
            Record(entry.Activation?.Pending?.Artifact.AssemblyPath);
        }
        return timestamps;

        void Record(string? path)
        {
            if (string.IsNullOrEmpty(path) || timestamps.ContainsKey(path)) return;
            try
            {
                if (File.Exists(path))
                    timestamps[path] = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
            }
        }
    }

    private bool CanApplyCatalogSnapshot(PluginManagementServices services, long generation, PluginCatalogSnapshot catalog) =>
        !_ended && generation == _refreshGeneration && ReferenceEquals(services, _services)
        && (_catalog == null || catalog.Profile.Revision >= _catalog.Profile.Revision);

    private void ApplyCatalogSnapshot(PluginCatalogSnapshot catalog, long invalidation, string? discardedDraftKey = null)
    {
        var entries = catalog.Entries.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
        var groups = catalog.Entries.ToLookup(GroupId, StringComparer.Ordinal);
        _catalog = catalog;
        _entries = entries;
        _groups = groups;
        _catalogReadAt = invalidation;
        _catalogReadFailedAt = null;
        _listPresentations.Clear();
        _pluginRows = null;
        if (discardedDraftKey != null && _renderedKey == discardedDraftKey) _renderedKey = null;
        if (_selectedKey != null && !_entries.ContainsKey(_selectedKey))
        {
            // Recover a replacement candidate under the same plugin when its previous file disappeared.
            _selectedKey = _selectionGroup is { } group ? _groups[group].FirstOrDefault(Included)?.Key : null;
            _renderedKey = null;
        }
        foreach (string key in _drafts.Where(pair => pair.Key == discardedDraftKey
            || !pair.Value.HasDiscardableChanges && pair.Value.ExpectedRevision != catalog.Profile.Revision).Select(pair => pair.Key).ToArray())
        {
            _drafts.Remove(key);
            if (key == _settingsEntryKey) _settingsEntryKey = null;
        }
        UpdateLiveStatus(project: false);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        RenderInventory(); RenderList(); RenderDetails();
    }

    private void RenderInventory()
    {
        int count = _catalog?.Diagnostics.Count ?? 0;
        C<Expander>("PluginInventoryProblems").IsVisible = count > 0;
        C<Badge>("PluginInventoryBadge").Header = count;
        AutomationProperties.SetName(C<Expander>("PluginInventoryProblems"), Texts.T("plugins.inventoryCount", count));
        C<TextBlock>("PluginInventoryDiagnostics").Text = string.Join("\n", _catalog?.Diagnostics.Select(diagnostic =>
            diagnostic.Code + ": " + diagnostic.Message + "\n" + diagnostic.FilePath) ?? Array.Empty<string>());
    }

    private bool CanUpdateCatalog() =>
        CanUseLists() && IsEffectivelyVisible && _catalogRead is not { IsCompleted: false };

    private void OnStatusTick(object? sender, EventArgs e)
    {
        if (CanUpdateCatalog()) UpdateLiveStatus();
    }

    private IReadOnlyList<PluginProductionWorkerSnapshot>? WorkersFor(PluginCatalogEntry entry) =>
        entry.PluginId is { } id ? _workers[id].ToArray() : null;

    private PluginEntryPresentation ListPresentation(PluginCatalogEntry entry)
    {
        if (!_listPresentations.TryGetValue(entry.Key, out var view))
        {
            view = PluginEntryPresentation.Create(entry, WorkersFor(entry), profileRevision: _catalog?.Profile.Revision,
                sdkMismatch: _services?.HasSdkMismatch);
            _listPresentations.Add(entry.Key, view);
        }
        return view;
    }

    internal int EffectiveSharedPluginsPerWorker =>
        _services?.GetSharedPluginsPerWorker?.Invoke() ?? PluginWorkerOptions.SharedPluginsPerWorkerDefault;

    internal IReadOnlyList<PluginWorkerHostGroup> CurrentWorkerHostGroups() =>
        PluginWorkerHostPresentation.Group(_allWorkers, CatalogEntries, _services?.GetSourceSiteEnabled);

    internal string? WorkerHostSummaryFor(PluginCatalogEntry entry) =>
        PluginWorkerHostPresentation.DescribeForPlugin(CurrentWorkerHostGroups(), entry.PluginId);

    internal string? WorkerHostSummaryForSource(string? pluginId, string sourceId) =>
        PluginWorkerHostPresentation.DescribeForSource(CurrentWorkerHostGroups(), pluginId, sourceId);

    private void UpdateLiveStatus(bool project = true)
    {
        var previousWorkers = _allWorkers;
        var snapshot = _services?.GetProductionWorkerSnapshots?.Invoke() ?? Array.Empty<PluginProductionWorkerSnapshot>();
        var states = new Dictionary<(string Owner, PluginWorkerIdentity Identity), (string State, string? Code, string? Message, int? ProcessId, string? SharingGroup, int SlotCapacity, bool IsCrashIsolated)>();
        foreach (var (owner, worker) in snapshot)
            states[(owner, worker.Identity)] = (worker.State, worker.FailureCode, worker.FailureMessage, worker.ProcessId, worker.SharingGroup, worker.SlotCapacity, worker.IsCrashIsolated);
        var sdk = _groups.Select(group => group.First()).Where(entry => entry.PluginId != null && entry.Activation is { Enabled: true, Active: { } active }
            && _services?.HasSdkMismatch?.Invoke(entry.PluginId, active.ExecutionRevision) == true).Select(entry => entry.PluginId!).ToHashSet(StringComparer.Ordinal);
        var changed = _workerStates.Where(pair => !states.TryGetValue(pair.Key, out var state) || state != pair.Value).Select(pair => pair.Key.Owner)
            .Concat(states.Where(pair => !_workerStates.TryGetValue(pair.Key, out var state) || state != pair.Value).Select(pair => pair.Key.Owner))
            .Concat(_sdkProblems.Except(sdk)).Concat(sdk.Except(_sdkProblems)).ToHashSet(StringComparer.Ordinal);
        _allWorkers = snapshot.ToArray();
        _workers = _allWorkers.ToLookup(worker => worker.PluginId, StringComparer.Ordinal);
        _workerStates = states;
        _sdkProblems = sdk;
        if (changed.Count == 0) return;
        // Any plugin sharing a worker PID with a changed slot also gets its peer list refreshed.
        HashSet<int> affectedPids = previousWorkers.Concat(_allWorkers)
            .Where(item => changed.Contains(item.PluginId) && item.Worker.ProcessId is > 0)
            .Select(item => item.Worker.ProcessId!.Value)
            .ToHashSet();
        if (affectedPids.Count > 0)
        {
            foreach (var item in previousWorkers.Concat(_allWorkers))
                if (item.Worker.ProcessId is int pid && affectedPids.Contains(pid)) changed.Add(item.PluginId);
        }
        foreach (string owner in changed)
            foreach (var entry in _groups["plugin:" + owner]) _listPresentations.Remove(entry.Key);
        if (!project) return;
        InvalidatePluginRows(changed);
        RenderList();
        if (Selected?.PluginId is { } plugin && changed.Contains(plugin))
        {
            _technicalEntry = null;
            RenderDetails();
        }
        else if (C<Border>("PluginOverviewPanel").IsVisible)
        {
            RenderPluginOverviewWorkers();
        }
        RowStatusChanged?.Invoke(this, EventArgs.Empty);
        PresentationChanged?.Invoke(this, EventArgs.Empty);
    }
}
