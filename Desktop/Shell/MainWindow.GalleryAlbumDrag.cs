using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    private bool _galleryAlbumOpen;

    private async Task OpenCollectionForGalleryDragAsync(GalleryViewer viewer, GalleryEntry entry)
    {
        bool Current() => !_isClosing && ReferenceEquals(_gallery, viewer) && ReferenceEquals(viewer.CurrentEntry, entry)
            && _session.State == DesktopSessionState.Ready;
        if (!Current() || _galleryCancellation is not { IsCancellationRequested: false } navigation
            || GalleryViewer.AlbumDragKey(entry) is not { } member) return;

        EnsureMediaPage();
        if (_mediaPage is not { } page) return;
        MediaCollectionDefinition? collection = await page.ChooseCollectionAsync(this, navigation.Token, checkingDrop: true);
        if (collection is null || navigation.IsCancellationRequested || !Current()) return;

        CloseGallery(restoreOrigin: false);
        if (_selectedPage == WorkspacePage.Archive) CloseLargeReader(restoreOrigin: false);
        if (NavigateWorkspace(WorkspacePage.Media) && ReferenceEquals(page, _mediaPage))
            page.ApplyCollection(collection, [member]);
    }

    private async Task OpenAlbumForGalleryDragAsync(GalleryViewer viewer, GalleryEntry entry)
    {
        if (_galleryAlbumOpen || _isClosing || !ReferenceEquals(_gallery, viewer) || !ReferenceEquals(viewer.CurrentEntry, entry)
            || _galleryCancellation is not { IsCancellationRequested: false } navigation || _session.State != DesktopSessionState.Ready
            || GalleryViewer.AlbumDragKey(entry) is not { } member) return;

        EnsureMediaPage();
        if (_mediaPage is not { } page) return;
        _galleryAlbumOpen = true;
        try
        {
            var dialog = new MediaAlbumsDialog(_session.MediaAlbums, [member], page.ResolveAlbumAsync, navigation.Token,
                membershipOnly: true, readThreadTitle: ReadMediaDialogThreadTitleAsync, tileAppearance: page.TileAppearance,
                thumbnail: page.LoadAlbumThumbnailAsync);
            using IDisposable? privacy = LocalPreviewPolicy.Get(page)?.AttachTo(dialog);
            using CancellationTokenRegistration close = navigation.Token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            await DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(dialog, this);
            // A media grid filtered by an album must not keep members this dialog just removed (the same refresh as the page's own dialog).
            if (!_isClosing && ReferenceEquals(page, _mediaPage)) page.RefreshAlbumScope(dialog.LoadedAlbums);
        }
        finally { _galleryAlbumOpen = false; }
    }
}
