using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly Button _albums = new() { Name = "MediaAlbumsOverflow", IsVisible = false };
    private readonly Button _selAddToAlbum = new() { Name = "MediaSelectionAddToAlbum", IsVisible = false };
    private MediaAlbumStore? _albumStore;
    private CancellationTokenSource? _albumLifetime;
    private Func<IReadOnlyList<MediaLibraryEntry>, int, Func<bool>, CancellationToken, Task>? _openAlbumGallery;
    private Action? _showAlbumGalleryUnavailable;

    internal void AttachAlbums(MediaAlbumStore store,
        Func<IReadOnlyList<MediaLibraryEntry>, int, Func<bool>, CancellationToken, Task> openGallery, Action showGalleryUnavailable)
    {
        _albumStore = store;
        _openAlbumGallery = openGallery;
        _showAlbumGalleryUnavailable = showGalleryUnavailable;
        RefreshWorkView();
    }

    private bool CanCaptureAlbumSelection => _grid.Selection.Count > 0 && MatchProjectionReady
        && !_selectionBusy && !_lifetime.IsCancellationRequested;

    private void LocalizeAlbumActions()
    {
        _albums.Content = Texts.T("media.albums.openManager");
        _selAddToAlbum.Content = Texts.T("media.albums.addToAlbum");
        IconButtons.Record(_albums, "layers");
        IconButtons.Record(_selAddToAlbum, "plus");
        AutomationProperties.SetName(_albums, (string)_albums.Content);
        AutomationProperties.SetName(_selAddToAlbum, (string)_selAddToAlbum.Content);
    }

    private void RequestAlbums(bool fromSelection)
    {
        Button origin = fromSelection ? _selMore : _more;
        origin.Flyout?.Hide();
        OpenActions.Start(() => OpenAlbumsAsync(origin, fromSelection), "media.albums.open");
    }

    private async Task OpenAlbumsAsync(Button origin, bool fromSelection)
    {
        if (_lifetime.IsCancellationRequested || _albumLifetime != null || _albumStore is not { } store
            || TopLevel.GetTopLevel(this) is not Window owner || !IsEffectivelyVisible) return;
        MediaAlbumMemberKey[] selection = [];
        if (fromSelection)
        {
            RefreshContentBoundary();
            if (!CanCaptureAlbumSelection) return;
            selection = SelectedTiles.Select(MediaAlbumMemberKey.Of).Where(key => key.HasValue)
                .Select(key => key.GetValueOrDefault()).Distinct().ToArray();
            if (selection.Length == 0)
            {
                ShowSelectionNote(Texts.T("media.selection.note.noneSaved"));
                return;
            }
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _albumLifetime = lifetime;
        bool Current() => !lifetime.IsCancellationRequested && IsEffectivelyVisible;
        try
        {
            var dialog = new MediaAlbumsDialog(store, selection, ResolveAlbumAsync, lifetime.Token);
            using CancellationTokenRegistration close = lifetime.Token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }, DispatcherPriority.Send));
            MediaAlbumGalleryRequest? request = await DialogWindow.ShowActiveDialogAsync<MediaAlbumGalleryRequest?>(dialog, owner);
            if (request is not null && Current() && _openAlbumGallery is { } open)
            {
                // Recheck local availability and content policy after the dialog, before handing anything to the gallery.
                IReadOnlyList<MediaAlbumResolvedMember> members = await ResolveAlbumAsync(request.Album, lifetime.Token);
                if (!Current()) return;
                MediaAlbumResolvedMember[] available = members.Where(member => member.Tile is not null).ToArray();
                if (available.Length == 0) _showAlbumGalleryUnavailable?.Invoke();
                else
                {
                    int start = Array.FindIndex(available, member => member.Key == request.StartMember);
                    _ = PausePanelVideo();
                    await open(available.Select(member => member.Tile!.Entry).ToArray(), Math.Max(0, start), Current, lifetime.Token);
                    return;
                }
            }
            if (Current() && (!origin.IsEffectivelyVisible || !origin.Focus())) FocusGrid();
        }
        finally { _albumLifetime = null; }
    }

    internal async Task<IReadOnlyList<MediaAlbumResolvedMember>> ResolveAlbumAsync(SavedMediaAlbum album, CancellationToken token)
    {
        if (album.Members.Count == 0) return [];
        if (_snapshot is null && _building != null) await BuildTask.WaitAsync(token);
        IReadOnlyList<MediaLibraryEntry> entries = _snapshot?.Entries ?? [];
        var readProfile = ReadContentProfile;
        var readBooru = ReadBooruCatalog;
        var readFolders = ReadFolderSources;
        return await Task.Run(async () =>
        {
            // Fixed membership is independent of the current text, chips and Library sort. The content ceiling still applies.
            if (entries.Any(entry => entry.BooruPostId != null)
                && MediaContentBoundary.RatingFilter(readProfile?.Invoke()) is { } filter)
                entries = new MediaContentBoundary(filter, readBooru).Apply(entries).Entries;
            IReadOnlyList<MediaAlbumResolvedMember> members = MediaAlbumResolver.Resolve(album, entries, token: token);
            return await MediaAlbumAvailability.CheckAsync(members, _openManifest, readFolders, token).ConfigureAwait(false);
        }, token);
    }
}

/// <summary>Checks only the member occurrences needed by the album, including a removed original in a still-current index.</summary>
internal static class MediaAlbumAvailability
{
    internal static async Task<IReadOnlyList<MediaAlbumResolvedMember>> CheckAsync(IReadOnlyList<MediaAlbumResolvedMember> members,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest,
        Func<FolderSourceCatalogSnapshot?>? readFolders, CancellationToken token)
    {
        Dictionary<string, MediaAssetSnapshot?> manifests = new(StringComparer.Ordinal);
        Lazy<FolderSourceCatalogSnapshot?> folders = new(() => readFolders?.Invoke());
        List<MediaAlbumResolvedMember> checkedMembers = new(members.Count);
        foreach (MediaAlbumResolvedMember member in members)
        {
            token.ThrowIfCancellationRequested();
            MediaLibraryTile? tile = null;
            if (member.Tile is { } candidates)
            {
                foreach (MediaLibraryEntry entry in candidates.Occurrences)
                {
                    token.ThrowIfCancellationRequested();
                    if (!await IsAvailableAsync(entry).ConfigureAwait(false)) continue;
                    tile = candidates with { Entry = entry };
                    break;
                }
            }
            checkedMembers.Add(member with { Tile = tile });
        }
        return checkedMembers;

        async Task<bool> IsAvailableAsync(MediaLibraryEntry entry)
        {
            try
            {
                // Hashing an entire folder on opening the manager is unnecessary. The gallery will verify the
                // requested version before it gives the reader bytes, using the ordinary virtual-manifest path.
                if (entry.FolderItemId is not null && entry.Sha256 is null)
                {
                    return FolderSourceIdentity.TryParseId(entry.FolderItemId, out Guid id)
                        && folders.Value is { } catalog && catalog.Item(id) is { } item
                        && item.State != FolderSourceItemState.Missing && item.Length == entry.Length
                        && item.ModifiedTicks == entry.LastCapturedAt?.UtcTicks && catalog.Root(item.RootId) is { } root
                        && FileMatches(FolderSourceIdentity.AbsolutePath(root.Path, item.RelativePath), item.Length, item.ModifiedTicks);
                }
                if (entry.Directory is not { } directory || string.IsNullOrEmpty(entry.AssetId)) return false;
                if (!manifests.TryGetValue(directory, out MediaAssetSnapshot? manifest))
                {
                    try { manifest = await openManifest(directory, token).ConfigureAwait(false); }
                    catch (Exception error) when (IsReadFailure(error)) { manifest = null; }
                    manifests.Add(directory, manifest);
                }
                return manifest is not null && MediaTileThumbnails.Matching(manifest, entry) is { } asset
                    && asset.MediaIdentifier == entry.MediaId && asset.Variant == entry.Variant && FileMatches(asset.Path, asset.Length);
            }
            catch (Exception error) when (IsReadFailure(error)) { return false; }
        }
    }

    private static bool FileMatches(string path, long length, long? modifiedTicks = null)
    {
        FileInfo file = new(path);
        return file.Exists && file.LinkTarget is null && file.Length == length
            && (modifiedTicks == null || file.LastWriteTimeUtc.Ticks == modifiedTicks);
    }

    private static bool IsReadFailure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or ObjectDisposedException or FolderSourceException or Microsoft.Data.Sqlite.SqliteException;
}
