using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Diagnostics;
using Serilog;

namespace MeowChan.Desktop.Booru;

/// <summary>Tracks one page's tab edits and snapshots them on the workspace dispatcher.</summary>
internal sealed class BooruTabPersistence : IDisposable
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(600);

    private readonly BooruWorkbenchView _view;
    private readonly BooruSearchTabStore _store;
    private readonly Config _config;
    private readonly QueryDebounce _debounce;
    private BooruSearchView _observed;
    private BooruSearchTabState _observedSnapshot;
    private BooruSearchTabState _lastSnapshot;
    private BooruSearchTabState? _lastSavedDocument;
    private Task<bool> _lastSave = Task.FromResult(true);
    private BooruSearchTabStore.PreviewBudget _lastBudget;
    private readonly ConcurrentQueue<BooruContentFilter> _pendingContentFilters = new();
    private int _catalogChanged;
    private bool _restoring;
    private bool _loadFailed;
    private bool _disposed;

    internal BooruTabPersistence(BooruWorkbenchView view, BooruSearchTabStore store, Config config)
    {
        _view = view;
        _store = store;
        _config = config;
        _lastBudget = BooruSearchTabStore.PreviewBudget.From(config);
        _observed = view.Model.Search.View;
        _lastSnapshot = _observedSnapshot = Capture(Config.BooruSavedTabsMaximum);
        _debounce = new QueryDebounce(Save, post: callback => view.Dispatcher.Post(callback));
        view.SearchTabs.Changed += Schedule;
        view.Model.Search.Changed += OnSearchChanged;
        view.Model.Search.ContentChanged += OnContentChanged;
        store.CatalogContentChanged += OnCatalogContentChanged;
    }

    private BooruSearchTabState Capture(int tabLimit) =>
        _view.SearchTabs.CaptureTargets(tabLimit, _config.BooruSavedResultsPerTab);

    internal async Task RestoreAsync()
    {
        if (!_config.RestoreBooruSearchTabs) return;
        long trace = PerformanceDiagnostics.Enabled ? PerformanceDiagnostics.NextId() : 0;
        if (trace != 0) _view.TrackSavedTabRestore(trace);
        using var restoreMeasurement = PerformanceDiagnostics.Measure("booru.tabs.restore", trace);
        _restoring = true;
        _view.SetSearchTabsRestoring(true);
        BooruSearchTabState? snapshot = null;
        bool failed = false;
        try { snapshot = await _store.RestoreAsync(trace).ConfigureAwait(false); }
        catch (Exception error) when (BooruSearchTabStore.IsStoreError(error))
        {
            failed = true;
            Log.Warning("Could not restore local Booru search tabs");
        }

        await _view.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            _loadFailed = failed;
            if (snapshot is not null && _config.RestoreBooruSearchTabs)
            {
                BooruSearchTabState redacted;
                using (PerformanceDiagnostics.Measure("booru.tabs.filter.view", trace))
                {
                    redacted = _view.Model.Search.RedactCachedRows(snapshot);
                    foreach (BooruContentFilter filter in _pendingContentFilters) redacted = redacted.RedactCachedRows(filter);
                }
                using (PerformanceDiagnostics.Measure("booru.tabs.restore.view", trace))
                    _view.RestoreSearchTabs(redacted, _config.BooruSavedTabs, _config.BooruSavedResultsPerTab);
                _observed = _view.Model.Search.View;
                _lastSnapshot = _observedSnapshot = Capture(Config.BooruSavedTabsMaximum);
                // Persist restrictions applied during restore in the full document, including rows outside the view limits.
                BooruSearchTabState restored = ApplyAIBooruRestrictions(redacted, _lastSnapshot);
                _lastSavedDocument = restored;
                if (!ReferenceEquals(snapshot, restored)) SaveDocument(restored, BooruSearchTabStore.PreviewBudget.From(_config));
            }
            _restoring = false;
            _view.SetSearchTabsRestoring(false);
            if (!_pendingContentFilters.IsEmpty || Volatile.Read(ref _catalogChanged) != 0) Schedule();
        });
    }

    private void OnContentChanged(BooruContentFilter filter)
    {
        _pendingContentFilters.Enqueue(filter);
        _view.Dispatcher.Post(() =>
        {
            if (!_disposed) Save();
        });
    }

    // A stored rating upgrade or an unconfirmed observation also concerns inactive and deferred tabs and tabs of a
    // disabled source. The store checks every saved row against the catalog; this rewrites the file with that check.
    private void OnCatalogContentChanged()
    {
        Interlocked.Exchange(ref _catalogChanged, 1);
        Schedule();
    }

    private void OnSearchChanged()
    {
        BooruSearchView current = _view.Model.Search.View;
        // The presentation clock raises Changed every second without replacing the view.
        if (!ReferenceEquals(Interlocked.Exchange(ref _observed, current), current)) Schedule();
    }

    private void Schedule() => _debounce.Request(SaveDelay);

    private void Save()
    {
        if (_restoring) return;
        bool contentChanged = false;
        bool catalogChanged = Interlocked.Exchange(ref _catalogChanged, 0) != 0;
        BooruSearchTabState? previous = _lastSavedDocument;
        while (_pendingContentFilters.TryDequeue(out BooruContentFilter? filter))
        {
            contentChanged = true;
            _view.SearchTabs.RedactCachedRows(filter);
            _lastSnapshot = _lastSnapshot.RedactCachedRows(filter);
            _observedSnapshot = _observedSnapshot.RedactCachedRows(filter);
            previous = previous?.RedactCachedRows(filter);
        }
        if (_loadFailed || !_config.RestoreBooruSearchTabs)
        {
            _lastSavedDocument = previous;
            return;
        }
        BooruSearchTabState current = Capture(Config.BooruSavedTabsMaximum);
        BooruSearchTabStore.PreviewBudget budget = BooruSearchTabStore.PreviewBudget.From(_config);
        // Switching tabs or changing the content rules preserves previously saved drafts.
        int tabLimit = contentChanged || current.HasSameTabs(_observedSnapshot)
            ? Math.Max(_config.BooruSavedTabs, previous?.Tabs.Length ?? _lastSnapshot.Tabs.Length)
            : _config.BooruSavedTabs;
        _observedSnapshot = current;
        BooruSearchTabState snapshot = current.Tabs.Length <= tabLimit ? current : Capture(tabLimit);
        // The content filter can also restrict the AIBooru browser link for an existing search.
        BooruSearchTabState baseline = contentChanged && previous is not null
            ? ApplyAIBooruRestrictions(_lastSnapshot, snapshot) : _lastSnapshot;
        if (snapshot.HasSameContent(baseline, ignoreHiddenRowOrder: contentChanged))
        {
            // A filter-only update keeps the full disk document and its row order.
            _lastSnapshot = snapshot;
            if (previous is not null)
            {
                if (contentChanged) previous = ApplyAIBooruRestrictions(previous, snapshot);
                snapshot = _view.Model.Search.RedactCachedRows(previous);
            }
            if (!catalogChanged && budget == _lastBudget && (previous is null || ReferenceEquals(snapshot, _lastSavedDocument))
                && (!_lastSave.IsCompleted || _lastSave.IsCompletedSuccessfully && _lastSave.Result)) return;
        }
        else _lastSnapshot = snapshot;
        _lastSavedDocument = snapshot;
        SaveDocument(snapshot, budget);
    }

    private void SaveDocument(BooruSearchTabState state, BooruSearchTabStore.PreviewBudget budget)
    {
        _lastBudget = budget;
        _lastSave = _store.Save(state, inspectExisting: true, budget: budget);
    }

    private static BooruSearchTabState ApplyAIBooruRestrictions(BooruSearchTabState saved, BooruSearchTabState projection)
    {
        if (saved.Tabs.Length != projection.Tabs.Length) return saved;
        BooruSearchTabTarget?[]? tabs = null;
        for (int index = 0; index < saved.Tabs.Length; index++)
        {
            if (projection.Tabs[index] is not { AIBooruGeneralOnly: true } restricted
                || saved.Tabs[index] is not { AIBooruGeneralOnly: false } target
                || target.Source != restricted.Source || target.Instance != restricted.Instance || target.Query != restricted.Query)
                continue;
            tabs ??= (BooruSearchTabTarget?[])saved.Tabs.Clone();
            tabs[index] = target with { AIBooruGeneralOnly = true };
        }
        return tabs is null ? saved : saved with { Tabs = tabs };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _view.SearchTabs.Changed -= Schedule;
        _view.Model.Search.Changed -= OnSearchChanged;
        _view.Model.Search.ContentChanged -= OnContentChanged;
        _store.CatalogContentChanged -= OnCatalogContentChanged;
        _debounce.Dispose();
        Save();
    }
}
