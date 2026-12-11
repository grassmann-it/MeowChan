using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
    private readonly Button _collectionDrop = new() { Name = "MediaCollectionDrop", Focusable = false, IsTabStop = false };
    private readonly WrapPanel _dropDestinations = new() { Orientation = Orientation.Horizontal, IsVisible = false };
    private sealed record MembersDrag(MediaPage Page, MediaAlbumMemberKey[] Members);
    private sealed record TagDrag(MediaPage Page, TagId Tag);

    internal static bool LocalDragTile(MediaLibraryTile tile) => tile.Occurrences.Count > 0
        && tile.Occurrences.All(entry => entry.BooruPostId == null && !BooruMediaIdentity.IsProviderNamespace(entry.Thread));

    private bool ReadyForWorkspaceDrag() => MatchProjectionReady && !_selectionBusy && !_lifetime.IsCancellationRequested
        && IsEffectivelyVisible && !OwnedWindowOpen();

    private static MediaAlbumMemberKey[] DragMembers(IReadOnlyList<MediaLibraryTile> tiles)
    {
        if (!tiles.All(LocalDragTile)) return [];
        var keys = tiles.Select(MediaAlbumMemberKey.Of).ToArray();
        return keys.Any(key => !key.HasValue) ? [] : keys.Select(key => key.GetValueOrDefault()).Distinct().ToArray();
    }

    private async Task CheckMediaInCollectionAsync(MediaAlbumMemberKey[] members)
    {
        if (!ReadyForWorkspaceDrag() || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (members.Length == 0)
        {
            ShowSelectionNote(Texts.T("menu.unavailable.selection"));
            return;
        }
        long boundary = _stampBoundaryVersion;
        ShowSelectionNote(null);
        MediaCollectionDefinition? collection = await ChooseCollectionAsync(owner, _lifetime, checkingDrop: true);
        if (collection is not null && !_lifetime.IsCancellationRequested && IsEffectivelyVisible && boundary == _stampBoundaryVersion)
            ApplyCollection(collection, members);
        if (!_lifetime.IsCancellationRequested && IsEffectivelyVisible) FocusGrid();
    }

    private void InitializeWorkspaceDrag()
    {
        _checkCollection.Click += (_, _) =>
        {
            _selMore.Flyout?.Hide();
            OpenActions.Start(() => CheckMediaInCollectionAsync(DragMembers(SelectedTiles)), "media.collections.check");
        };
        WorkspaceDrag.Source(_grid, (e, hit) =>
        {
            if (!ReadyForWorkspaceDrag() || RowAt(hit) is not { } row || !LocalDragTile(row.Tile)) return null;
            long revision = _mediaMenuRevision;
            long boundary = _stampBoundaryVersion;
            bool Current() => ReadyForWorkspaceDrag() && revision == _mediaMenuRevision && boundary == _stampBoundaryVersion;
            Button? button = WorkspaceDrag.Part<Button>(hit, _grid);
            if (e.KeyModifiers == KeyModifiers.None && button?.Name == "MediaTileTag" && button.Tag is PrivateTagDefinition tag && TagServices != null)
                return new(new TagDrag(this, tag.Id), Current);
            if (e.KeyModifiers != KeyModifiers.Shift || button != null || (_albumStore == null && _collectionStore == null)) return null;

            var tiles = SelectedTiles;
            if (!tiles.Any(tile => ReferenceEquals(tile, row.Tile))) tiles = [row.Tile];
            MediaAlbumMemberKey[] members = DragMembers(tiles);
            if (members.Length == 0) return null;
            return new(new MembersDrag(this, members), Current, visible =>
            {
                if (visible) MountDropDestinations();
                _albumDrop.Content = Texts.T("drop.album.target");
                _collectionDrop.Content = Texts.T("drop.collection.target");
                _albumDrop.IsVisible = visible && _albumStore != null;
                _collectionDrop.IsVisible = visible && _collectionStore != null;
                _dropDestinations.IsVisible = visible;
            });
        });
        WorkspaceDrag.Source(_tagSidebar.List, (e, hit) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || !ReadyForWorkspaceDrag() || TagServices == null
                || MediaTagSidebar.RowAt(hit)?.Term is not { Field: MediaFilterField.Tag } term
                || !Guid.TryParse(term.Value, out Guid tag)) return null;
            long revision = _mediaMenuRevision, boundary = _stampBoundaryVersion;
            return new(new TagDrag(this, new TagId(tag)), () => ReadyForWorkspaceDrag()
                && _tagSidebar.IsEffectivelyVisible && revision == _mediaMenuRevision && boundary == _stampBoundaryVersion);
        });
        WorkspaceDrag.Target(_grid, (value, hit) =>
        {
            if (value is not TagDrag source || source.Page != this || !ReadyForWorkspaceDrag() || TagServices is not { } services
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

    private void MountDropDestinations()
    {
        if (_dropDestinations.Parent != null) return;
        _dropDestinations.Children.Add(_albumDrop);
        _dropDestinations.Children.Add(_collectionDrop);
        WorkspaceDrag.Target(_albumDrop, (value, _) => value is MembersDrag source && source.Page == this && ReadyForWorkspaceDrag()
            ? new(_albumDrop, () => OpenActions.Start(() => OpenAlbumsAsync(_more, fromSelection: false, dropped: source.Members), "media.albums.drop")) : null);
        WorkspaceDrag.Target(_collectionDrop, (value, _) => value is MembersDrag source && source.Page == this && ReadyForWorkspaceDrag()
            ? new(_collectionDrop, () => OpenActions.Start(() => CheckMediaInCollectionAsync(source.Members), "media.collections.drop")) : null);
        _pageHeader.Children.Insert(_pageHeader.Children.IndexOf(_selectionNote) + 1, _dropDestinations);
    }
}
