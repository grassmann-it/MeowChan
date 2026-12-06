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

    private async Task OpenAlbumForGalleryDragAsync(GalleryViewer viewer, GalleryEntry entry)
    {
        if (_galleryAlbumOpen || _isClosing || !ReferenceEquals(_gallery, viewer) || !ReferenceEquals(viewer.CurrentEntry, entry)
            || _galleryCancellation is not { IsCancellationRequested: false } navigation || _session.State != DesktopSessionState.Ready
            || BooruMediaIdentity.IsProviderNamespace(entry.Key.Thread) || entry.Asset.PreviewOnly || entry.Asset.Variant != "original"
            || MediaAlbumMemberKey.BytesOf(entry.Asset.Sha256, entry.Asset.Length) is not { } member) return;

        EnsureMediaPage();
        if (_mediaPage is not { } page) return;
        _galleryAlbumOpen = true;
        try
        {
            var dialog = new MediaAlbumsDialog(_session.MediaAlbums, [member], page.ResolveAlbumAsync, navigation.Token, membershipOnly: true);
            using CancellationTokenRegistration close = navigation.Token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            await DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(dialog, this);
        }
        finally { _galleryAlbumOpen = false; }
    }
}
