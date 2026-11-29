using System;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Controls;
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
    private Task<bool> _lastSave = Task.FromResult(true);
    private bool _restoring;
    private bool _loadFailed;
    private bool _disposed;

    internal BooruTabPersistence(BooruWorkbenchView view, BooruSearchTabStore store, Config config)
    {
        _view = view;
        _store = store;
        _config = config;
        _observed = view.Model.Search.View;
        _lastSnapshot = _observedSnapshot = Capture(Config.BooruSavedTabsMaximum);
        _debounce = new QueryDebounce(Save, post: callback => view.Dispatcher.Post(callback));
        view.SearchTabs.Changed += Schedule;
        view.Model.Search.Changed += OnSearchChanged;
    }

    private BooruSearchTabState Capture(int tabLimit) =>
        _view.SearchTabs.CaptureTargets(tabLimit, _config.BooruSavedResultsPerTab);

    internal async Task RestoreAsync()
    {
        if (!_config.RestoreBooruSearchTabs) return;
        _restoring = true;
        _view.SetSearchTabsRestoring(true);
        BooruSearchTabState? snapshot = null;
        bool failed = false;
        try { snapshot = await _store.RestoreAsync().ConfigureAwait(false); }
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
                _view.RestoreSearchTabs(snapshot, _config.BooruSavedTabs, _config.BooruSavedResultsPerTab);
                _observed = _view.Model.Search.View;
                _lastSnapshot = _observedSnapshot = Capture(Config.BooruSavedTabsMaximum);
            }
            _restoring = false;
            _view.SetSearchTabsRestoring(false);
        });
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
        if (_loadFailed || _restoring || !_config.RestoreBooruSearchTabs) return;
        BooruSearchTabState current = Capture(Config.BooruSavedTabsMaximum);
        // Switching tabs can update the active index without discarding previously saved drafts.
        int tabLimit = current.HasSameTabs(_observedSnapshot)
            ? Math.Max(_config.BooruSavedTabs, _lastSnapshot.Tabs.Length)
            : _config.BooruSavedTabs;
        _observedSnapshot = current;
        BooruSearchTabState snapshot = current.Tabs.Length <= tabLimit ? current : Capture(tabLimit);
        if (snapshot.HasSameContent(_lastSnapshot) && (!_lastSave.IsCompleted || _lastSave.IsCompletedSuccessfully && _lastSave.Result))
            return;
        _lastSnapshot = snapshot;
        _lastSave = _store.Save(snapshot, inspectExisting: true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _view.SearchTabs.Changed -= Schedule;
        _view.Model.Search.Changed -= OnSearchChanged;
        _debounce.Dispose();
        Save();
    }
}
