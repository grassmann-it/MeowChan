using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using Ursa.Controls;

namespace MeowChan;

public partial class PluginsPage
{
    private readonly List<FileSystemWatcher> _catalogWatchers = new();
    private long _catalogInvalidation;
    private long _catalogReadAt;
    private long? _catalogReadFailedAt;
    private Task? _catalogRead;
    private bool CatalogInvalidated => Volatile.Read(ref _catalogInvalidation) != _catalogReadAt;
    private ILookup<string, PluginProductionWorkerSnapshot> _workers = Array.Empty<PluginProductionWorkerSnapshot>().ToLookup(worker => worker.PluginId);
    private Dictionary<(string Owner, PluginWorkerIdentity Identity), (string State, string? Code, string? Message)> _workerStates = new();
    private HashSet<string> _sdkProblems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PluginEntryPresentation> _listPresentations = new(StringComparer.Ordinal);
    internal event EventHandler? RowStatusChanged;

    private void ResetCatalog()
    {
        StopCatalogWatchers();
        _refreshGeneration++;
        _catalogRead = null;
        _catalogReadFailedAt = null;
        CancelOperation();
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
        _selectedKey = _renderedKey = _settingsEntryKey = _renderedGrantsKey = _savedNoticeKey = null;
        _bulkMarks.Clear(); _bulkMode = false; _listSelection.Clear(); _selectionGroup = null;
        _pluginRows = null;
        _listPresentations.Clear(); _workerStates.Clear(); _sdkProblems.Clear();
        _workers = Array.Empty<PluginProductionWorkerSnapshot>().ToLookup(worker => worker.PluginId);
        _showDetails = false;
        Error(null); SetTestStatus(null);
        ResetListFilters();
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        RenderList(); RenderDetails();
    }

    private void StartCatalogWatchers()
    {
        if (_catalogWatchers.Count != 0 || _services is not { } services) return;
        Watch(services.PluginDirectory, "*");
        if (services.ProfileStore is PluginProfileStore store && Path.GetDirectoryName(store.StorePath) is { } directory)
            Watch(directory, Path.GetFileName(store.StorePath));

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The page owns and disposes the watchers in StopCatalogWatchers.")]
        void Watch(string directory, string filter)
        {
            if (!Directory.Exists(directory)) return;
            try
            {
                var watcher = new FileSystemWatcher(directory, filter)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                _catalogWatchers.Add(watcher);
                watcher.Changed += (_, _) => InvalidateCatalog();
                watcher.Created += (_, _) => InvalidateCatalog();
                watcher.Deleted += (_, _) => InvalidateCatalog();
                watcher.Renamed += (_, _) => InvalidateCatalog();
                watcher.Error += (_, _) => InvalidateCatalog();
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            { Serilog.Log.Debug(error, "Could not watch plugin inventory or profile changes."); }
        }
    }

    internal void InvalidateCatalog() => Interlocked.Increment(ref _catalogInvalidation);

    private void StopCatalogWatchers()
    {
        foreach (var watcher in _catalogWatchers) watcher.Dispose();
        _catalogWatchers.Clear();
    }

    internal Task RefreshAsync()
    {
        InvalidateCatalog();
        return EnsureCatalogAsync();
    }

    private async Task EnsureCatalogAsync()
    {
        if (_ended || _services is not { } services) { if (!_ended) ErrorLocalized("plugins.unavailable"); return; }
        long requested = Volatile.Read(ref _catalogInvalidation);
        while (_catalogRead is { IsCompleted: false } reading)
        {
            await reading;
            if (_ended || !ReferenceEquals(services, _services) || _catalogReadAt >= requested) return;
        }
        _catalogRead = ReadCatalogAsync(services, ++_refreshGeneration);
        await _catalogRead;
    }

    private async Task ReadCatalogAsync(PluginManagementServices services, long generation)
    {
        long invalidation = Volatile.Read(ref _catalogInvalidation);
        try
        {
            PluginCatalogSnapshot catalog = await services.ReadCatalogAsync(_lifetime.Token);
            if (CanApplyCatalogSnapshot(services, generation, catalog)) ApplyCatalogSnapshot(catalog, invalidation);
        }
        catch (OperationCanceledException) when (_ended) { }
        catch (Exception exception)
        {
            if (!_ended && generation == _refreshGeneration && ReferenceEquals(services, _services))
            {
                _catalogReadFailedAt = invalidation;
                ErrorFailure("plugins.error.refresh", exception);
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

    private void OnStatusTick(object? sender, EventArgs e)
    {
        if (_ended || _busy || _sourceOperationBusy || !IsEffectivelyVisible || IsDiscardConfirmationOpen || _catalogRead is { IsCompleted: false }) return;
        long invalidation = Volatile.Read(ref _catalogInvalidation);
        if (invalidation != _catalogReadAt && invalidation != _catalogReadFailedAt)
            MeowChan.Desktop.OpenActions.Start(EnsureCatalogAsync, "plugins.catalog.refresh");
        else UpdateLiveStatus();
    }

    private IReadOnlyList<PluginProductionWorkerSnapshot>? WorkersFor(PluginCatalogEntry entry) =>
        entry.PluginId is { } id ? _workers[id].ToArray() : null;

    private PluginEntryPresentation ListPresentation(PluginCatalogEntry entry)
    {
        if (!_listPresentations.TryGetValue(entry.Key, out var view))
        {
            view = PluginEntryPresentation.Create(entry, WorkersFor(entry), sdkMismatch: _services?.HasSdkMismatch);
            _listPresentations.Add(entry.Key, view);
        }
        return view;
    }

    private void UpdateLiveStatus(bool project = true)
    {
        var snapshot = _services?.GetProductionWorkerSnapshots?.Invoke() ?? Array.Empty<PluginProductionWorkerSnapshot>();
        var states = new Dictionary<(string Owner, PluginWorkerIdentity Identity), (string State, string? Code, string? Message)>();
        foreach (var (owner, worker) in snapshot) states[(owner, worker.Identity)] = (worker.State, worker.FailureCode, worker.FailureMessage);
        var sdk = _groups.Select(group => group.First()).Where(entry => entry.PluginId != null && entry.Activation is { Enabled: true, Active: { } active }
            && _services?.HasSdkMismatch?.Invoke(entry.PluginId, active.ExecutionRevision) == true).Select(entry => entry.PluginId!).ToHashSet(StringComparer.Ordinal);
        var changed = _workerStates.Where(pair => !states.TryGetValue(pair.Key, out var state) || state != pair.Value).Select(pair => pair.Key.Owner)
            .Concat(states.Where(pair => !_workerStates.TryGetValue(pair.Key, out var state) || state != pair.Value).Select(pair => pair.Key.Owner))
            .Concat(_sdkProblems.Except(sdk)).Concat(sdk.Except(_sdkProblems)).ToHashSet(StringComparer.Ordinal);
        _workers = snapshot.ToLookup(worker => worker.PluginId, StringComparer.Ordinal);
        _workerStates = states;
        _sdkProblems = sdk;
        if (changed.Count == 0) return;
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
        RowStatusChanged?.Invoke(this, EventArgs.Empty);
    }
}
