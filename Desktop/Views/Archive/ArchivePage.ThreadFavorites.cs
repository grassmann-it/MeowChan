using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;

namespace MeowChan;

public partial class ArchivePage
{
    private Func<ThreadFavoriteLoadSnapshot>? _loadThreadFavorites;
    private Func<ResourceId, bool, CancellationToken, Task<ThreadFavoriteCommit>>? _setThreadFavorite;
    private ThreadFavoriteSnapshot? _threadFavoriteSnapshot;
    private ThreadFavoriteLoadSnapshot? _lastThreadFavoriteLoad;
    private string? _threadFavoriteLoadLanguage;
    private int _threadFavoriteBinding;
    private HashSet<ResourceId> _threadFavoriteIds = new();
    private readonly Dictionary<ResourceId, int> _threadFavoritePending = new();
    private readonly Dictionary<ResourceId, string> _threadFavoriteErrors = new();
    private string? _threadFavoriteLoadError;
    private ArchiveThreadRow? _detailThreadFavoriteRow;
    private ThreadFavoriteAction? _inspectorThreadFavorite;
    private CommandRouter? _threadFavoriteCommands;

    private void InitializeThreadFavoriteCommands()
    {
        foreach (Control surface in new Control[] { ArchiveThreads,
            ArchiveThreadTable, ArchivePosts })
            surface.AddHandler(KeyDownEvent, OnThreadFavoriteKeyDown, RoutingStrategies.Tunnel);
        // This pane keeps ownership when it moves between the archive and large reader.
        // Route its command from toolbar focus as well as post-list focus, preserving
        // the shared router's native editor, selector and Enter/Space exclusions.
        Control pane = ArchiveReaderPane;
        pane.AttachedToVisualTree += (_, _) =>
        {
            _threadFavoriteCommands?.Dispose();
            _threadFavoriteCommands = new(pane);
            _threadFavoriteCommands.RegisterOwned(new("thread.favorite-toggle", pane,
                () => pane.IsEffectivelyVisible && !IsReaderDialogOpen,
                () => _thread != null && CanRequestThreadFavorite(),
                () => { if (_thread?.Summary.Id is ResourceId id) _ = RequestReaderThreadFavoriteAsync(id); }, Priority: 100));
        };
        pane.DetachedFromVisualTree += (_, _) =>
        { _threadFavoriteCommands?.Dispose(); _threadFavoriteCommands = null; };
        pane.KeyDown += (_, e) =>
        {
            using var context = EffectiveShortcutBindings.EnterKeyContext("reader");
            _threadFavoriteCommands?.Route(e);
        };
    }

    private async void OnThreadFavoriteKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _ended || ShortcutService.IsCapturing || sender is not Control surface || IsReaderDialogOpen
            || !MainWindow.IsListCommandSource(e.Source, surface)) return;
        bool posts = ReferenceEquals(surface, ArchivePosts);
        if (!ShortcutService.Current.Matches(e, "thread.favorite-toggle", posts ? "reader" : "archive")) return;
        ResourceId? id = posts ? ReaderShowsPosts ? _thread?.Summary.Id : null
            : _largeReader ? null : ArchiveLead?.Summary.Id;
        if (id == null || !(posts ? CanRequestThreadFavorite() : CanToggleThreadFavorite(id))) return;
        e.Handled = true;
        if (posts) await RequestReaderThreadFavoriteAsync(id);
        else await ToggleThreadFavoriteAsync(id);
    }

    internal void AttachThreadFavorites(DesktopSessionHost host)
    {
        if (_ended) return;
        ++_threadFavoriteBinding;
        _lastThreadFavoriteLoad = null;
        _threadFavoriteSnapshot = null;
        _threadFavoriteIds.Clear();
        _threadFavoritePending.Clear();
        _threadFavoriteErrors.Clear();
        ClearOperationError("thread-favorites-save");
        _loadThreadFavorites = host.GetPublishedThreadFavoriteSnapshot;
        _setThreadFavorite = host.SetThreadFavoriteAsync;
        UpdateThreadFavoriteActions();
    }

    private void ConfigureThreadFavoriteRows(IEnumerable<ArchiveThreadRow> rows)
    {
        ReloadThreadFavorites();
        foreach (ArchiveThreadRow row in rows)
        {
            ResourceId id = row.Summary.Id;
            row.ToggleThreadFavoriteAsync = () => ToggleThreadFavoriteAsync(id);
            UpdateThreadFavoriteRow(row);
        }
    }

    private void ReloadThreadFavorites()
    {
        if (_ended || _loadThreadFavorites == null) return;
        // Published immutable state only: action/availability refresh must never read the disk.
        ThreadFavoriteLoadSnapshot loaded = _loadThreadFavorites();
        bool changed = !ReferenceEquals(loaded, _lastThreadFavoriteLoad);
        if (!changed && _threadFavoriteLoadLanguage == Texts.Language) return;
        _lastThreadFavoriteLoad = loaded;
        _threadFavoriteLoadLanguage = Texts.Language;
        if (changed)
        {
            // This is the host's current publication, not an asynchronous command acknowledgement.
            // Preserve authoritative revalidation (including repaired stores), not a UI-owned cache.
            _threadFavoriteSnapshot = loaded.State == ThreadFavoriteLoadState.Ready ? loaded.Snapshot : null;
            _threadFavoriteIds = _threadFavoriteSnapshot?.Threads.ToHashSet() ?? new();
        }
        _threadFavoriteLoadError = _threadFavoriteSnapshot == null && loaded.State == ThreadFavoriteLoadState.Unavailable
            ? ThreadFavoriteText.LoadError(loaded.Error ?? string.Empty) : null;
        if (_threadFavoriteLoadError != null) OperationMessage("thread-favorites-load", _threadFavoriteLoadError, true);
        else ClearOperationError("thread-favorites-load");
    }

    private bool CanRequestThreadFavorite() => _available && !_ended && !_busy
        && _threadFavoriteSnapshot != null && _setThreadFavorite != null;

    private bool CanToggleThreadFavorite(ResourceId id) => CanRequestThreadFavorite()
        && !_threadFavoritePending.ContainsKey(id);

    private void UpdateThreadFavoriteRow(ArchiveThreadRow row) => row.SetThreadFavorite(
        _threadFavoriteSnapshot == null ? null : _threadFavoriteIds.Contains(row.Summary.Id),
        CanToggleThreadFavorite(row.Summary.Id),
        _threadFavoriteErrors.GetValueOrDefault(row.Summary.Id) ?? _threadFavoriteLoadError);

    private void UpdateThreadFavoriteActions()
    {
        if (_ended) return;
        ReloadThreadFavorites();
        foreach (ArchiveThreadRow row in ArchiveVisibleRows) UpdateThreadFavoriteRow(row);
        UpdateReaderThreadFavorite();
        UpdateInspectorThreadFavorite();
    }

    internal void RefreshPublishedThreadFavorites()
    {
        if (_loadThreadFavorites != null && !ReferenceEquals(_loadThreadFavorites(), _lastThreadFavoriteLoad))
            UpdateThreadFavoriteActions();
    }

    private void UpdateReaderThreadFavorite()
    {
        ResourceId? id = _thread?.Summary.Id;
        ArchiveReaderTitleFavorite.IsVisible = _largeReader && id != null;
        if (id == null) _detailThreadFavoriteRow = null;
        else if (_detailThreadFavoriteRow?.Summary.Id != id)
        {
            _detailThreadFavoriteRow = new ArchiveThreadRow(_thread!.Summary)
            { ToggleThreadFavoriteAsync = () => ToggleThreadFavoriteAsync(id) };
        }
        ArchiveCurrentThreadFavorite.DataContext = ArchiveReaderTitleFavorite.DataContext = _detailThreadFavoriteRow;
        if (_detailThreadFavoriteRow != null) UpdateThreadFavoriteRow(_detailThreadFavoriteRow);
    }

    internal void BindInspectorThreadFavorite(ThreadFavoriteAction? action)
    {
        _inspectorThreadFavorite = action;
        UpdateInspectorThreadFavorite();
    }

    private void UpdateInspectorThreadFavorite()
    {
        if (_inspectorThreadFavorite is not { } action) return;
        action.SetState(_threadFavoriteSnapshot == null ? null : _threadFavoriteIds.Contains(action.Id),
            CanToggleThreadFavorite(action.Id), _threadFavoriteErrors.GetValueOrDefault(action.Id) ?? _threadFavoriteLoadError);
    }

    private Task RequestReaderThreadFavoriteAsync(ResourceId id)
    {
        if (!_threadFavoritePending.TryGetValue(id, out int queued)) return ToggleThreadFavoriteAsync(id);
        // The persisted mark is readable while the previous command still publishes its projection.
        // Keep each Reader shortcut and let the existing host command finish before sending the next one.
        _threadFavoritePending[id] = queued + 1;
        return Task.CompletedTask;
    }

    internal async Task ToggleThreadFavoriteAsync(ResourceId id)
    {
        ReloadThreadFavorites();
        if (!CanToggleThreadFavorite(id)) return;
        int binding = _threadFavoriteBinding;
        var setFavorite = _setThreadFavorite!;
        _threadFavoritePending.Add(id, 0);
        _threadFavoriteErrors.Remove(id);
        ClearOperationError("thread-favorites-save");
        UpdateThreadFavoriteActions();
        try
        {
            while (true)
            {
                bool favorite = !_threadFavoriteIds.Contains(id);
                ThreadFavoriteCommit committed = await setFavorite(id, favorite, _lifetime.Token);
                if (_ended || binding != _threadFavoriteBinding) return;
                // Independent thread commands may finish their dispatcher continuations out of order.
                // An older acknowledgement must not hide a newer successfully committed mark.
                if (_threadFavoriteSnapshot == null || committed.Snapshot.Revision >= _threadFavoriteSnapshot.Revision)
                {
                    _threadFavoriteSnapshot = committed.Snapshot;
                    _threadFavoriteIds = committed.Snapshot.Threads.ToHashSet();
                }
                _threadFavoriteLoadError = null;
                if (_threadFavoritePending[id] == 0) break;
                // Also take newer host publications before deriving the next mark.
                ReloadThreadFavorites();
                if (_threadFavoriteSnapshot == null) break;
                _threadFavoritePending[id]--;
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (_ended || binding != _threadFavoriteBinding) return;
            string message = ThreadFavoriteText.SaveError(id, error.Message);
            _threadFavoriteErrors[id] = message;
            OperationMessage("thread-favorites-save", message, true);
        }
        finally
        {
            if (binding == _threadFavoriteBinding)
            {
                _threadFavoritePending.Remove(id);
                if (!_ended) UpdateThreadFavoriteActions();
            }
        }
    }
}
