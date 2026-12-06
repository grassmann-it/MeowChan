using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using Ursa.Controls;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly Button _openTrash = new() { Name = "OpenMediaTrash", IsVisible = false };
    private readonly Button _selTrash = new() { Name = "MediaSelectionTrash", IsVisible = false };
    private Func<IReadOnlyList<MediaLibraryEntry>, Func<bool>, CancellationToken, Task>? _moveTrash;

    internal void AttachMediaTrash(Func<Task> open, Func<IReadOnlyList<MediaLibraryEntry>, Func<bool>, CancellationToken, Task> move)
    {
        _moveTrash = move;
        LocalizeMediaTrash();
        _openTrash.Click += (_, _) =>
        {
            if (_available && !_lifetime.IsCancellationRequested) OpenActions.Start(open, "media-trash.open");
        };
        _selTrash.Click += (_, _) => StartTrashSelection();
        _openTrash.IsVisible = true;
        UpdateSelectionBar();
    }

    private void BuildMediaTrashHeader()
    {
        _mediaHeaderActions.Items.Add(_openTrash);
        ToolBar.SetOverflowMode(_openTrash, OverflowMode.AsNeeded);
        AutomationProperties.SetAutomationId(_openTrash, _openTrash.Name);
        AutomationProperties.SetAutomationId(_selTrash, _selTrash.Name);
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
        if (_moveTrash == null || _grid.Selection.Count == 0 || !MediaTrashKeys.Matches(e, OperatingSystem.IsMacOS()))
            return false;
        e.Handled = true;
        StartTrashSelection();
        return true;
    }

    private void StartTrashSelection()
    {
        if (!_available || !_selTrash.IsEnabled || _moveTrash is not { } move) return;
        var entries = SelectedTiles.Select(tile => tile.Entry).ToArray();
        if (entries.Length == 0) return;
        long revision = _queryVersion;
        bool Current() => _available && !_lifetime.IsCancellationRequested && revision == _queryVersion;
        OpenActions.Start(() => move(entries, Current, _lifetime.Token), "media-trash.move");
    }

    private void AddMediaTrashMenuItem(List<Control> items, MediaMenuSession session, MediaLibraryEntry entry,
        IReadOnlyList<MediaLibraryTile>? selection, Func<Func<Task>, Task> run)
    {
        if (_moveTrash is not { } move) return;
        MediaLibraryEntry[] entries = selection?.Select(tile => tile.Entry).ToArray() ?? [entry];
        if (!entries.All(LegacyTrashSelection.CanOffer)) return;
        items.Add(MediaMenuBuilder.ContextItem(session, "media.trash.move", Texts.T("existingMediaTrash.action"),
            () => RunOwnedMediaMenuActionAsync(session, token => move(entries, () => session.IsCurrent, token)),
            () => _available && _building == null, run, MediaMenuReasons.Unavailable, "trash-2"));
    }
}
