using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    internal const string DeleteMediaMenuId = "media.trash.delete-permanently";
    private readonly Button _openTrash = new() { Name = "OpenMediaTrash", IsVisible = false };
    private readonly Button _selTrash = new() { Name = "MediaSelectionTrash", IsVisible = false };
    private Func<Task>? _showTrash;
    private Func<IReadOnlyList<MediaLibraryEntry>, Func<bool>, CancellationToken, Task>? _moveTrash;
    private Func<MediaLibraryEntry, Func<bool>, CancellationToken, Task>? _deleteMedia;
    private event Action? TrashSelectionChanged;
    private readonly HeldKeyLatch _trashKeyLatch = new();

    internal void AttachMediaTrash(Func<Task> open, Func<IReadOnlyList<MediaLibraryEntry>, Func<bool>, CancellationToken, Task> move,
        Func<MediaLibraryEntry, Func<bool>, CancellationToken, Task>? delete)
    {
        _showTrash = open;
        _moveTrash = move;
        _deleteMedia = delete;
        LocalizeMediaTrash();
        _openTrash.Click += (_, _) =>
        {
            if (_available && !_lifetime.IsCancellationRequested && _showTrash is { } show)
                OpenActions.Start(show, "media-trash.open");
        };
        _selTrash.Click += (_, _) => StartTrashSelection();
        _openTrash.IsEnabled = _available;
        UpdateSelectionBar();
    }

    private void BuildMediaTrashHeader()
    {
        AutomationProperties.SetAutomationId(_openTrash, _openTrash.Name);
        AutomationProperties.SetAutomationId(_selTrash, _selTrash.Name);
        _selTrash.AddHandler(KeyDownEvent, (_, e) => TryTrashSelectionKey(e), RoutingStrategies.Tunnel);
    }

    private void LocalizeMediaTrash()
    {
        _openTrash.Content = Texts.T("legacyTrash.title");
        _selTrash.Content = Texts.T("existingMediaTrash.action");
        AutomationProperties.SetName(_openTrash, (string)_openTrash.Content);
        AutomationProperties.SetName(_selTrash, (string)_selTrash.Content);
        CommandBindings.EnsureIconBeforeText(_openTrash, "trash-2");
        CommandBindings.EnsureIconBeforeText(_selTrash, "trash-2");
    }

    private bool TryTrashSelectionKey(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || _grid.Selection.Count == 0
            || !ShortcutService.Current.Matches(e, CommandCatalog.MoveMediaToTrash, "media"))
            return false;
        e.Handled = true;
        _trashKeyLatch.Observe(this);
        if (!_trashKeyLatch.IsRepeat(e.Key)) StartTrashSelection();
        return true;
    }

    private void StartTrashSelection()
    {
        if (_lifetime.IsCancellationRequested) return;
        if (!_available || !_selTrash.IsEnabled || _moveTrash is not { } move)
        {
            ShowSelectionNote(_selTrash.Tag is string { Length: > 0 } reason && _moveTrash != null
                ? reason : MediaMenuReasons.Unavailable);
            return;
        }
        var entries = SelectedTiles.Select(tile => tile.Entry).ToArray();
        if (entries.Length == 0) return;
        long query = _queryVersion, boundary = _stampBoundaryVersion, selection = _selectionStamp;
        bool Current() => _available && SingleTagScopeIsCurrent(query, boundary) && selection == _selectionStamp;
        OpenActions.Start(() => move(entries, Current, _lifetime), "media-trash.move");
    }

    private void AddMediaTrashMenuItem(List<Control> items, MediaMenuSession session, MediaLibraryEntry entry,
        IReadOnlyList<MediaLibraryTile>? selection, Func<Func<Task>, Task> run)
    {
        if (_moveTrash is not { } move) return;
        MediaLibraryEntry[] entries = selection?.Select(tile => tile.Entry).ToArray() ?? [entry];
        if (!entries.All(LegacyTrashSelection.CanOffer)) return;
        bool Available() => _available && !IndexActionsBlocked && !_selectionBusy;
        items.Add(MediaMenuBuilder.ContextItem(session, CommandCatalog.MoveMediaToTrash, Texts.T("existingMediaTrash.action"),
            () => RunOwnedMediaMenuActionAsync(session, token => move(entries, () => session.IsCurrent, token)),
            Available, run, MediaMenuReasons.Unavailable, "trash-2"));
        if (entries.Length == 1 && _deleteMedia is { } delete)
            items.Add(MediaMenuBuilder.ContextItem(session, DeleteMediaMenuId, Texts.T("mediaTrash.deleteAction"),
                () => RunOwnedMediaMenuActionAsync(session, token => delete(entries[0], () => session.IsCurrent, token),
                    cancelOnSelectionChange: true),
                Available, run, MediaMenuReasons.Unavailable, "trash-2"));
    }
}
