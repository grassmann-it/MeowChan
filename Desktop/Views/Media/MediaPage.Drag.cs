using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly Button _albumDrop = new()
    {
        Name = "MediaAlbumDrop", IsVisible = false, Focusable = false, IsTabStop = false, HorizontalAlignment = HorizontalAlignment.Left
    };
    private sealed record AlbumDrag(MediaPage Page, MediaAlbumMemberKey[] Members);
    private sealed record TagDrag(MediaPage Page, TagId Tag);

    internal static bool LocalDragTile(MediaLibraryTile tile) => tile.Occurrences.Count > 0
        && tile.Occurrences.All(entry => entry.BooruPostId == null && !BooruMediaIdentity.IsProviderNamespace(entry.Thread));

    private void InitializeWorkspaceDrag()
    {
        bool Ready() => MatchProjectionReady && !_selectionBusy && !_lifetime.IsCancellationRequested
            && IsEffectivelyVisible && !OwnedWindowOpen();
        WorkspaceDrag.Source(_grid, (e, hit) =>
        {
            if (!Ready() || RowAt(hit) is not { } row || !LocalDragTile(row.Tile)) return null;
            long revision = _mediaMenuRevision;
            long boundary = _stampBoundaryVersion;
            bool Current() => Ready() && revision == _mediaMenuRevision && boundary == _stampBoundaryVersion;
            Button? button = WorkspaceDrag.Part<Button>(hit, _grid);
            if (e.KeyModifiers == KeyModifiers.None && button?.Name == "MediaTileTag" && button.Tag is PrivateTagDefinition tag && TagServices != null)
                return new(new TagDrag(this, tag.Id), Current);
            if (e.KeyModifiers != KeyModifiers.Shift || button != null || _albumStore == null) return null;

            var tiles = SelectedTiles;
            if (!tiles.Any(tile => ReferenceEquals(tile, row.Tile))) tiles = [row.Tile];
            if (!tiles.All(LocalDragTile)) return null;
            var memberKeys = tiles.Select(MediaAlbumMemberKey.Of).ToArray();
            if (memberKeys.Any(key => !key.HasValue)) return null;
            MediaAlbumMemberKey[] members = memberKeys.Select(key => key.GetValueOrDefault()).Distinct().ToArray();
            if (members.Length == 0) return null;
            return new(new AlbumDrag(this, members), Current, visible =>
            {
                _albumDrop.Content = Texts.T("drop.album.target");
                _albumDrop.IsVisible = visible;
            });
        });
        WorkspaceDrag.Target(_albumDrop, (value, _) => value is AlbumDrag source && source.Page == this && Ready()
            ? new(_albumDrop, () => OpenActions.Start(() => OpenAlbumsAsync(_more, fromSelection: false, dropped: source.Members), "media.albums.drop")) : null);
        WorkspaceDrag.Target(_grid, (value, hit) =>
        {
            if (value is not TagDrag source || source.Page != this || !Ready() || TagServices is not { } services
                || RowAt(hit) is not { } row || WorkspaceDrag.Part<MediaLibraryTileView>(hit, _grid) is not { } tile) return null;
            var selected = SelectedTiles;
            bool isSelection = selected.Any(item => ReferenceEquals(item, row.Tile));
            IReadOnlyList<MediaLibraryTile> tiles = isSelection ? SelectedTagTiles() : [MatchingTagTile(row.Tile)];
            if (!tiles.All(LocalDragTile) || !tiles.Any(item => item.Occurrences.Any(entry => MediaTagSubjects.Of(entry) != null
                || entry.FolderItemId != null && entry.Presence == MediaLibraryPresence.Present))) return null;
            var current = CaptureMediaPersonScope(trackSelection: isSelection);
            return new(tile, () => OpenActions.Start(() => OpenSelectionTagDialogAsync(tiles, services, current, returnTo: _grid,
                droppedTag: source.Tag), "media.tags.drop"));
        });
    }
}
