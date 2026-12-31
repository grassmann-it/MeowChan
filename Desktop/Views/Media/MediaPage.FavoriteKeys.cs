using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan;

// The favourite keys of the Media page (Tom's decision of 15.11.2026, defaults revision 20): M adds, U removes, a custom key toggles (FavoriteKeys). In the grid they
// write every selected tile (U only the selected favourites, M only the others, F removes all when all are favourites and otherwise adds the rest); in the
// panel they write the medium it shows. A grouped tile, a file that is not saved and a tile whose state is not known yet are left alone. Each write is an
// EXPLICIT target (M sets, U clears, F sets or clears relative to the effective value: the pending target when a write is pending, else the saved state) through
// the shared media actions "favorites.add" / "favorites.remove", never a flip of a possibly stale row state, so a repeated or held key cannot undo itself.
// A held key acts once (HeldKeyLatch, released by the key-up or a lost activation) and a key pressed while the last key write runs is ignored.
public partial class MediaPage
{
    /// <summary>The last favourite key's writes (tests and smokes wait for it).</summary>
    internal Task FavoriteKeyTask { get; private set; } = Task.CompletedTask;

    /// <summary>The target of a favourite write that is pending for this tile (the host's queue); null when none is. The keys read it before the row's saved state.</summary>
    internal Func<MediaLibraryEntry, bool?>? PendingFavorite { get; set; }

    private readonly HeldKeyLatch _favoriteKeyLatch = new();

    /// <summary>A favourite key in the grid: true when it was one (handled, even when nothing changes).</summary>
    private bool TryRouteGridFavoriteKey(KeyEventArgs e)
    {
        FavoriteKeyAction action = FavoriteKeys.Classify(id => CommandBindings.Matches(e, id));
        if (action == FavoriteKeyAction.None) return false;
        e.Handled = true;
        if (FavoriteKeyIsRepeat(e)) return true;
        if (_lifetime.IsCancellationRequested || IndexActionsBlocked || _selectionBusy || ExecuteMediaMenuActionAsync == null)
        {
            ExplainSelectionUnavailable();
            return true;
        }
        MediaLibraryTileRow[] rows = _grid.Selection.SelectedItems.OfType<MediaLibraryTileRow>().ToArray();
        FavoriteKeyTask = OpenActions.StartObserved(() => WriteFavoriteKeyAsync(action, rows), "media.favorite-key");
        return true;
    }

    /// <summary>A favourite key with the focus in the media panel: the medium the panel shows.</summary>
    private bool TryRoutePanelFavoriteKey(KeyEventArgs e)
    {
        FavoriteKeyAction action = FavoriteKeys.Classify(id => CommandBindings.Matches(e, id));
        if (action == FavoriteKeyAction.None || CommandRouter.IsNativeInput(e.Source, e.Key) || _panelRow is not { } row) return false;
        e.Handled = true;
        if (FavoriteKeyIsRepeat(e)) return true;
        if (_panel?.CanUseMediaActions == true && PanelFavoriteAvailable())
            FavoriteKeyTask = OpenActions.StartObserved(() => WriteFavoriteKeyAsync(action, new[] { row }, displayedOccurrence: true), "media.favorite-key");
        return true;
    }

    /// <summary>
    /// True when this key press must not act: the key is held (a repeat of a press that already acted) or the last favourite key's write is still running.
    /// The latch is taken even then, so a key held through the write does not act when it ends.
    /// </summary>
    private bool FavoriteKeyIsRepeat(KeyEventArgs e)
    {
        _favoriteKeyLatch.Observe(this);
        return _favoriteKeyLatch.IsRepeat(e.Key) || !FavoriteKeyTask.IsCompleted;
    }

    /// <summary>
    /// The favourite state of a tile as the keys see it: null when it cannot be written (group, not saved, unknown); otherwise the effective value, the
    /// pending target when <paramref name="pending"/> knows one, else the row's saved state (which is stale until the page refreshes).
    /// </summary>
    internal static bool? FavoriteKeyState(MediaLibraryTileRow row, Func<MediaLibraryEntry, bool?>? pending = null, bool displayedOccurrence = false)
    {
        bool? saved = row.Tile.IsGroup && !displayedOccurrence || row.Entry.Presence != MediaLibraryPresence.Present ? null
            : row.State?.Favorite switch { MediaLibraryFlag.Yes => true, MediaLibraryFlag.No => false, _ => null };
        return saved == null ? null : pending?.Invoke(row.Entry) ?? saved;
    }

    private async Task WriteFavoriteKeyAsync(FavoriteKeyAction action, IReadOnlyList<MediaLibraryTileRow> rows, bool displayedOccurrence = false)
    {
        bool?[] effective = rows.Select(row => FavoriteKeyState(row, PendingFavorite, displayedOccurrence)).ToArray();
        IReadOnlyList<(int Index, bool Selected)> writes = FavoriteKeys.Writes(action, effective);
        if (writes.Count == 0) return;
        // User-data refreshes between batch writes replace _grid.ItemsSource via Present(keepView: true) without
        // changing the query, content boundary or snapshot; guard on those so tiles 2..N are not silently aborted.
        long query = _queryVersion, boundary = _stampBoundaryVersion;
        MediaLibrarySnapshot? snapshot = _snapshot;
        bool Current() => !_lifetime.IsCancellationRequested && _queryVersion == query
            && _stampBoundaryVersion == boundary && ReferenceEquals(_snapshot, snapshot);
        foreach ((int index, bool selected) in writes)
        {
            if (!Current()) return;
            await SetTileFavoriteAsync(rows[index].Entry, selected, Current);
        }
    }

    /// <summary>What a single tile's favourite menu entry writes: add where its label says "add", remove where it says "remove"; null when the state is unknown (then it toggles).</summary>
    internal static bool? FavoriteMenuTarget(MediaMenuFavorite shown) => shown switch
    {
        MediaMenuFavorite.Off => true,
        MediaMenuFavorite.On => false,
        _ => null
    };

    /// <summary>The explicit favourite write of a key: the shared media action "favorites.add" or "favorites.remove" for the shown occurrence.</summary>
    private Task SetTileFavoriteAsync(MediaLibraryEntry entry, bool selected, Func<bool> current)
    {
        if (ExecuteMediaMenuActionAsync is not { } execute || !current()) return Task.CompletedTask;
        return execute(selected ? FavoriteKeys.AddId : FavoriteKeys.RemoveId, entry, current);
    }
}
