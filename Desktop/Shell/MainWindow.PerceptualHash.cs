using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using Avalonia.Media.Imaging;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private SimilarPhotosWindow? _similarPhotosWindow;

    internal SimilarPhotosWindow? SimilarPhotosWindowForTests => _similarPhotosWindow;
    internal Func<MediaLibraryEntry, CancellationToken, Task>? AfterSimilarPhotoManifestForTests { get; set; }

    private void OpenSimilarPhotos(MediaLibraryEntry source)
    {
        if (_isClosing || !IsSimilarEntryAllowed(source)) return;
        OpenSimilarPhotosWindow(
            sourceName: source.Name ?? source.MediaId ?? source.AssetId,
            sourceIsVideo: source.Kind == SavedMediaKind.Video,
            searchAsync: token => _session.FindSimilarPhotosAsync(source, token));
    }

    private void OpenSimilarPhotos(GalleryEntry source)
    {
        if (_isClosing || !_session.AllowsLocalMediaThread(source.Key.Thread)) return;
        OpenSimilarPhotosWindow(
            sourceName: source.Asset.OriginalFileName ?? source.Asset.RequestedFileName ?? source.Asset.AssetId,
            sourceIsVideo: source.Kind == SavedMediaKind.Video,
            searchAsync: token => _session.FindSimilarPhotosAsync(source, token));
    }

    private void OpenSimilarPhotosWindow(string? sourceName, bool sourceIsVideo, Func<CancellationToken, Task<PhotoHashSearchResult>> searchAsync)
    {
        if (_isClosing) return;
        CloseSimilarPhotosWindow();
        SimilarPhotosServices services = new(
            SearchAsync: searchAsync,
            ReadContentGeneration: () => _session.PhotoHashContentGeneration,
            SubscribeContentChanged: SubscribePhotoHashContentChanged,
            AllowsEntry: IsSimilarEntryAllowed,
            PreviewTreatment: null,
            DecodeThumbnailAsync: DecodeSimilarPhotoThumbnailAsync,
            ReleaseThumbnail: MediaTileThumbnails.Release,
            OpenEntryAsync: OpenSimilarMatchInGalleryAsync,
            ShowInThreadAsync: ShowSimilarMatchInThreadAsync,
            OpenSettings: () => OpenPhotoHashSettings(sourceIsVideo && _session.Config.PhotoHashEnabled),
            SourceName: sourceName,
            SourceIsVideo: sourceIsVideo,
            CreatePresentationPolicy: CreateSimilarPresentationPolicy);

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
            existing.Close();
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
        if (_isClosing) return false;
        if (entry.BooruPostId == null && !BooruMediaIdentity.IsBooruThread(entry.Thread)) return true;
        return entry.Kind == SavedMediaKind.Video ? _session.AllowsCurrentPhotoBooruOccurrence(entry) : _session.ReadLocalMediaBoundary().Allows(entry);
    }

    private SimilarPhotoPresentationPolicy CreateSimilarPresentationPolicy()
    {
        var inputs = new Lazy<(DesktopSessionHost.PhotoPreviewContent? Content, BooruContentProfileSnapshot? Profile, BooruCatalogSnapshot? Catalog)>(() =>
        {
            if (_session.ReadPhotoPreviewContent() is not { } content) return default;
            var profile = _session.ReadLocalMediaContentProfile();
            if (profile.State != BooruContentProfileState.Ready) return default;
            var catalog = _session.ReadBooruCatalog();
            return catalog != null && _session.ReadPhotoPreviewContent() == content ? (content, profile, catalog) : default;
        });

        bool IsCurrent() => inputs.IsValueCreated && inputs.Value.Content is { } content
            && _session.ReadPhotoPreviewContent() == content;

        BooruPreviewTreatment? ReadTreatment(MediaLibraryEntry entry)
        {
            if (!SimilarPhotoPresentationPolicy.IsBooru(entry)) return BooruPreviewTreatment.Show;
            var (_, profile, catalog) = inputs.Value;
            if (entry.BooruIdentity is not { } identity || profile == null || catalog?.TryGetPost(identity) is not { } post
                || post.LocalAssetId != entry.AssetId || BooruMediaProjection.DirectoryOf(post) != entry.Directory
                || !catalog.CheckContent(post.Post, profile.Filter).IsAllowed) return null;

            BooruPreviewTreatment treatment = post.Post.Rating == BooruPostClaimRating.General
                ? BooruPreviewTreatment.Show : profile.Settings.SensitivePreviewTreatment;
            return _session.LocalMediaContent.PreviewPrivacyEnabled && treatment == BooruPreviewTreatment.Show
                ? BooruPreviewTreatment.Blur : treatment;
        }

        return new(ReadTreatment, IsCurrent);
    }

    private Task<Bitmap?> DecodeSimilarPhotoThumbnailAsync(MediaLibraryEntry entry, long expectedGeneration, CancellationToken token) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        if (_isClosing || entry.Directory == null || entry.AssetId == null) return null;
        var policy = CreateSimilarPresentationPolicy();
        bool Permitted() => !token.IsCancellationRequested && !_isClosing
            && _session.PhotoHashContentGeneration == expectedGeneration
            && (!SimilarPhotoPresentationPolicy.IsBooru(entry) || policy.IsCurrent?.Invoke() == true);
        if (policy.ReadTreatment(entry) is not (BooruPreviewTreatment.Show or BooruPreviewTreatment.Blur) || !Permitted()) return null;

        Bitmap? bitmap = null;
        try
        {
            bitmap = await MediaTileThumbnails.LoadAuthorizedImageAsync(
                entry,
                async (directory, innerToken) =>
                {
                    MediaAssetSnapshot snapshot = await _session.OpenMediaManifestAsync(directory, innerToken).ConfigureAwait(false);
                    if (AfterSimilarPhotoManifestForTests is { } afterManifest)
                        await afterManifest(entry, innerToken).ConfigureAwait(false);
                    innerToken.ThrowIfCancellationRequested();
                    return snapshot;
                },
                Permitted,
                token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (bitmap == null || !Permitted()) return null;
            Bitmap leased = bitmap;
            bitmap = null;
            return leased;
        }
        finally
        {
            if (bitmap != null) MediaTileThumbnails.Release(bitmap);
        }
    }, token);

    internal static async Task<IReadOnlyList<GalleryEntry>> ResolveSimilarMatchGalleryAsync(
        MediaLibraryEntry entry,
        Func<bool> allowsOccurrence,
        Func<CancellationToken, Task<ArchiveReader>> openReader,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest,
        Func<BooruCatalogSnapshot?> readBooruCatalog,
        Func<ManualImportCatalogSnapshot?> readImportCatalog,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(allowsOccurrence);
        ArgumentNullException.ThrowIfNull(openReader);
        ArgumentNullException.ThrowIfNull(openManifest);
        ArgumentNullException.ThrowIfNull(readBooruCatalog);
        ArgumentNullException.ThrowIfNull(readImportCatalog);

        token.ThrowIfCancellationRequested();
        if (!allowsOccurrence()) return Array.Empty<GalleryEntry>();

        async Task<ArchiveReader> GuardedOpenReader(CancellationToken innerToken)
        {
            innerToken.ThrowIfCancellationRequested();
            if (!allowsOccurrence()) throw new OperationCanceledException(innerToken);
            ArchiveReader? reader = await openReader(innerToken).ConfigureAwait(false);
            try
            {
                innerToken.ThrowIfCancellationRequested();
                if (!allowsOccurrence()) throw new OperationCanceledException(innerToken);
                ArchiveReader leased = reader;
                reader = null;
                return leased;
            }
            finally
            {
                if (reader != null) await reader.DisposeAsync().ConfigureAwait(false);
            }
        }

        async Task<MediaAssetSnapshot> GuardedOpenManifest(string directory, CancellationToken innerToken)
        {
            innerToken.ThrowIfCancellationRequested();
            if (!allowsOccurrence()) throw new OperationCanceledException(innerToken);
            MediaAssetSnapshot snapshot = await openManifest(directory, innerToken).ConfigureAwait(false);
            innerToken.ThrowIfCancellationRequested();
            if (!allowsOccurrence()) throw new OperationCanceledException(innerToken);
            return snapshot;
        }

        BooruCatalogSnapshot? GuardedReadBooruCatalog()
        {
            token.ThrowIfCancellationRequested();
            if (!allowsOccurrence()) throw new OperationCanceledException(token);
            return readBooruCatalog();
        }

        ManualImportCatalogSnapshot? GuardedReadImportCatalog()
        {
            token.ThrowIfCancellationRequested();
            if (!allowsOccurrence()) throw new OperationCanceledException(token);
            return readImportCatalog();
        }

        IReadOnlyList<GalleryEntry> entries = await MediaLibraryGallery.ResolveAsync(
            new[] { entry },
            GuardedOpenReader,
            GuardedOpenManifest,
            token,
            readBooruCatalog: GuardedReadBooruCatalog,
            readImportCatalog: GuardedReadImportCatalog,
            folderStart: 0,
            folderHashWindow: 0).ConfigureAwait(false);

        token.ThrowIfCancellationRequested();
        return allowsOccurrence() ? entries : Array.Empty<GalleryEntry>();
    }

    private async Task OpenSimilarMatchInGalleryAsync(MediaLibraryEntry entry, long expectedGeneration, CancellationToken token)
    {
        if (_isClosing || token.IsCancellationRequested) return;
        bool Current() => !_isClosing
            && !token.IsCancellationRequested
            && _session.PhotoHashContentGeneration == expectedGeneration
            && IsSimilarEntryAllowed(entry);
        try
        {
            if (!Current()) throw new OperationCanceledException(token);
            IReadOnlyList<GalleryEntry> entries = await ResolveSimilarMatchGalleryAsync(
                entry,
                Current,
                _session.OpenArchiveReaderAsync,
                _session.OpenMediaManifestAsync,
                _session.ReadBooruCatalog,
                _session.ReadManualImportCatalog,
                token);
            if (!Current()) throw new OperationCanceledException(token);
            GalleryEntry? first = entries.FirstOrDefault(candidate => MediaMenuIdentity.Matches(entry, candidate));
            if (first == null)
            {
                ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Warning, operation: "phash.gallery");
                return;
            }
            var gallery = await OpenMediaGalleryAsync(entries, first.EntryKey, origin: _similarPhotosWindow, stillRequested: Current);
            if (!Current()) throw new OperationCanceledException(token);
            if (gallery != null) Activate();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || _isClosing)
        {
        }
        catch (ObjectDisposedException) when (_isClosing)
        {
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (!Current()) throw new OperationCanceledException(token);
            ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Error, operation: "phash.gallery");
        }
    }

    private async Task ShowSimilarMatchInThreadAsync(MediaLibraryEntry entry, long expectedGeneration, CancellationToken token)
    {
        if (_isClosing || token.IsCancellationRequested || entry.IsCatalogMedium || entry.PostId == null) return;
        bool Current() => !_isClosing
            && !token.IsCancellationRequested
            && _session.PhotoHashContentGeneration == expectedGeneration
            && IsSimilarEntryAllowed(entry);
        if (!Current()) return;
        if (_gallery != null) CloseGallery(restoreOrigin: false);
        if (_mediaPage != null && _selectedPage == WorkspacePage.Media)
        {
            await ShowMediaLibraryEntryInThreadAsync(entry);
            if (!_isClosing) Activate();
            return;
        }
        int request = ++_mediaJumpRequest;
        Func<bool> jumpCurrent = JumpStillRequested(request);
        if (!await ArchiveHoldsJumpTargetAsync(entry.Thread, () => jumpCurrent() && Current())) return;
        if (!Current()) return;
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        await ShowThreadPostInLargeReaderAsync(entry.Thread, entry.PostId, request);
        if (!_isClosing) Activate();
    }

    private void OpenPhotoHashSettings(bool video)
    {
        if (_isClosing) return;
        if (_gallery != null) CloseGallery(restoreOrigin: false);
        ShowSettingsAt(video ? SettingsFieldId.PhotoHashVideoPostersEnabled : SettingsFieldId.PhotoHashEnabled);
        Activate();
    }

    private sealed class PhotoHashContentSubscription(Action unsubscribe) : IDisposable
    {
        private Action? _unsubscribe = unsubscribe;

        public void Dispose() => Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
    }
}
