using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using Avalonia.Media.Imaging;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private SimilarPhotosWindow? _similarPhotosWindow;

    internal SimilarPhotosWindow? SimilarPhotosWindowForTests => _similarPhotosWindow;

    private void OpenSimilarPhotos(MediaLibraryEntry source)
    {
        if (_isClosing || !IsSimilarEntryAllowed(source)) return;
        OpenSimilarPhotosWindow(
            sourceName: source.Name ?? source.MediaId ?? source.AssetId,
            searchAsync: token => _session.FindSimilarPhotosAsync(source, token));
    }

    private void OpenSimilarPhotos(GalleryEntry source)
    {
        if (_isClosing || !_session.AllowsLocalMediaThread(source.Key.Thread)) return;
        OpenSimilarPhotosWindow(
            sourceName: source.Asset.OriginalFileName ?? source.Asset.RequestedFileName ?? source.Asset.AssetId,
            searchAsync: token => _session.FindSimilarPhotosAsync(source, token));
    }

    private void OpenSimilarPhotosWindow(string? sourceName, Func<CancellationToken, Task<PhotoHashSearchResult>> searchAsync)
    {
        if (_isClosing) return;
        CloseSimilarPhotosWindow();
        SimilarPhotosServices services = new(
            SearchAsync: searchAsync,
            ReadContentGeneration: () => _session.PhotoHashContentGeneration,
            SubscribeContentChanged: SubscribePhotoHashContentChanged,
            AllowsEntry: IsSimilarEntryAllowed,
            PreviewTreatment: SimilarPreviewTreatment,
            DecodeThumbnailAsync: DecodeSimilarPhotoThumbnailAsync,
            ReleaseThumbnail: MediaTileThumbnails.Release,
            OpenEntryAsync: OpenSimilarMatchInGalleryAsync,
            ShowInThreadAsync: ShowSimilarMatchInThreadAsync,
            OpenSettings: OpenPhotoHashSettings,
            SourceName: sourceName);

        SimilarPhotosWindow? created = new(services);
        try
        {
            SimilarPhotosWindow window = created;
            _similarPhotosWindow = window;
            created = null;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_similarPhotosWindow, window)) _similarPhotosWindow = null;
            };
            window.Show(this);
        }
        finally
        {
            created?.Dispose();
        }
    }

    private void RefreshSimilarPhotosContentBoundary() => _similarPhotosWindow?.RefreshContentBoundary();

    private void RefreshSimilarPhotosPreviewPresentation() => _similarPhotosWindow?.RefreshPreviewPresentation();

    private void CloseSimilarPhotosWindow()
    {
        if (_similarPhotosWindow is not { } existing) return;
        _similarPhotosWindow = null;
        try
        {
            if (existing.IsVisible) existing.Close();
        }
        finally
        {
            existing.Dispose();
        }
    }

    private void DisposeSimilarPhotos() => CloseSimilarPhotosWindow();

    private IDisposable SubscribePhotoHashContentChanged(Action handler)
    {
        _session.PhotoHashContentChanged += handler;
        return new PhotoHashContentSubscription(() => _session.PhotoHashContentChanged -= handler);
    }

    private bool IsSimilarEntryAllowed(MediaLibraryEntry entry)
    {
        if (entry.BooruPostId == null && !BooruMediaIdentity.IsBooruThread(entry.Thread)) return true;
        return _session.ReadLocalMediaBoundary().Allows(entry);
    }

    private BooruPreviewTreatment SimilarPreviewTreatment(MediaLibraryEntry entry)
    {
        if (entry.BooruPostId == null && !BooruMediaIdentity.IsBooruThread(entry.Thread))
            return BooruPreviewTreatment.Show;
        BooruPostKey? identity = entry.BooruIdentity;
        if (identity == null && BooruMediaIdentity.TryGetPostKey(entry.Thread, out BooruPostKey key))
            identity = key;
        if (identity == null) return BooruPreviewTreatment.Hide;
        return _session.CreateLocalBooruPreviewPolicy().For(identity);
    }

    private bool IsSimilarPreviewPermitted(MediaLibraryEntry entry, long expectedGeneration) =>
        !_isClosing
        && _session.PhotoHashContentGeneration == expectedGeneration
        && IsSimilarEntryAllowed(entry)
        && SimilarPreviewTreatment(entry) != BooruPreviewTreatment.Hide;

    private async Task<Bitmap?> DecodeSimilarPhotoThumbnailAsync(MediaLibraryEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_isClosing || entry.Directory == null || entry.AssetId == null) return null;
        long generation = _session.PhotoHashContentGeneration;
        if (!IsSimilarPreviewPermitted(entry, generation)) return null;

        MediaLibraryTile tile = new(entry, new[] { entry });
        Bitmap? bitmap = null;
        try
        {
            bitmap = await Task.Run(() => MediaTileThumbnails.LoadAsync(
                tile,
                async (directory, innerToken) =>
                {
                    innerToken.ThrowIfCancellationRequested();
                    if (_isClosing || !IsSimilarPreviewPermitted(entry, generation))
                        throw new OperationCanceledException(innerToken);
                    MediaAssetSnapshot snapshot = await _session.OpenMediaManifestAsync(directory, innerToken).ConfigureAwait(false);
                    innerToken.ThrowIfCancellationRequested();
                    if (_isClosing || !IsSimilarPreviewPermitted(entry, generation))
                        throw new OperationCanceledException(innerToken);
                    return snapshot;
                },
                posterCacheDirectory: null,
                token), token);
            token.ThrowIfCancellationRequested();
            if (bitmap == null) return null;
            if (_isClosing || !IsSimilarPreviewPermitted(entry, generation)) return null;
            Bitmap leased = bitmap;
            bitmap = null;
            return leased;
        }
        finally
        {
            if (bitmap != null) MediaTileThumbnails.Release(bitmap);
        }
    }

    private async Task OpenSimilarMatchInGalleryAsync(MediaLibraryEntry entry)
    {
        if (_isClosing) return;
        long generation = _session.PhotoHashContentGeneration;
        bool Current() => !_isClosing && _session.PhotoHashContentGeneration == generation && IsSimilarEntryAllowed(entry);
        if (!Current()) return;
        try
        {
            IReadOnlyList<GalleryEntry> entries = await MediaLibraryGallery.ResolveAsync(
                new[] { entry },
                _session.OpenArchiveReaderAsync,
                _session.OpenMediaManifestAsync,
                CancellationToken.None,
                readBooruCatalog: _session.ReadBooruCatalog,
                readImportCatalog: _session.ReadManualImportCatalog,
                folderStart: 0,
                folderHashWindow: 0);
            if (!Current()) return;
            GalleryEntry? first = entries.FirstOrDefault(candidate => MediaMenuIdentity.Matches(entry, candidate));
            if (first == null)
            {
                ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Warning, operation: "phash.gallery");
                return;
            }
            if (await OpenMediaGalleryAsync(entries, first.EntryKey, origin: _similarPhotosWindow, stillRequested: Current) != null
                && !_isClosing)
                Activate();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (Current()) ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Error, operation: "phash.gallery");
        }
    }

    private async Task ShowSimilarMatchInThreadAsync(MediaLibraryEntry entry)
    {
        if (_isClosing || entry.IsCatalogMedium || entry.PostId == null) return;
        long generation = _session.PhotoHashContentGeneration;
        if (_session.PhotoHashContentGeneration != generation || !IsSimilarEntryAllowed(entry)) return;
        if (_gallery != null) CloseGallery(restoreOrigin: false);
        if (_mediaPage != null && _selectedPage == WorkspacePage.Media)
        {
            await ShowMediaLibraryEntryInThreadAsync(entry);
            if (!_isClosing) Activate();
            return;
        }
        int request = ++_mediaJumpRequest;
        if (!await ArchiveHoldsJumpTargetAsync(entry.Thread, JumpStillRequested(request))) return;
        if (_isClosing || _session.PhotoHashContentGeneration != generation || !IsSimilarEntryAllowed(entry)) return;
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        await ShowThreadPostInLargeReaderAsync(entry.Thread, entry.PostId, request);
        if (!_isClosing) Activate();
    }

    private void OpenPhotoHashSettings()
    {
        if (_isClosing) return;
        if (_gallery != null) CloseGallery(restoreOrigin: false);
        ShowSettingsAt(SettingsFieldId.PhotoHashEnabled);
        Activate();
    }

    private sealed class PhotoHashContentSubscription(Action unsubscribe) : IDisposable
    {
        private Action? _unsubscribe = unsubscribe;

        public void Dispose() => Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
    }
}
