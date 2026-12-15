using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan;

public partial class MainWindow
{
    private const int MaxSimilarDimensionsCacheEntries = 4096;

    private sealed record SimilarComparisonSource(
        MediaLibraryEntry DisplayEntry,
        GalleryEntry? FixedEntry,
        Func<bool> AllowsSource);

    private SimilarPhotosWindow? _similarPhotosWindow;
    private volatile bool _similarPhotosPreviewProtected;
    [SuppressMessage("Usage", "CA2213", Justification = "Non-owning reference to the active using scope in CompareSimilarMatchAsync; closed on boundary revocation and window close.")]
    private MediaComparisonDialog? _similarComparisonDialog;

    internal SimilarPhotosWindow? SimilarPhotosWindowForTests => _similarPhotosWindow;
    internal Func<MediaLibraryEntry, CancellationToken, Task>? AfterSimilarPhotoManifestForTests { get; set; }

    private void OpenSimilarPhotos(MediaLibraryEntry source) => OpenSimilarPhotos(source, null);

    private void OpenSimilarPhotos(MediaLibraryEntry source, Action? restoreFocus)
    {
        if (_isClosing || !IsSimilarEntryAllowed(source)) return;
        SimilarComparisonSource comparisonSource = new(
            DisplayEntry: source,
            FixedEntry: null,
            AllowsSource: () => IsSimilarEntryAllowed(source));
        OpenSimilarPhotosWindow(
            sourceName: source.Name ?? source.MediaId ?? source.AssetId,
            sourceIsVideo: source.Kind == SavedMediaKind.Video,
            searchAsync: token => _session.FindSimilarPhotosAsync(source, token),
            comparisonSource: comparisonSource,
            restoreFocus: restoreFocus);
    }

    private void OpenSimilarPhotos(GalleryEntry source) => OpenSimilarPhotos(source, null);

    private void OpenSimilarPhotos(GalleryEntry source, Action? restoreFocus)
    {
        if (_isClosing || !_session.AllowsLocalMediaThread(source.Key.Thread)) return;
        SimilarComparisonSource comparisonSource = new(
            DisplayEntry: DisplayEntryForSimilarSource(source),
            FixedEntry: source,
            AllowsSource: () => _session.AllowsLocalMediaThread(source.Key.Thread));
        OpenSimilarPhotosWindow(
            sourceName: source.Asset.OriginalFileName ?? source.Asset.RequestedFileName ?? source.Asset.AssetId,
            sourceIsVideo: source.Kind == SavedMediaKind.Video,
            searchAsync: token => _session.FindSimilarPhotosAsync(source, token),
            comparisonSource: comparisonSource,
            restoreFocus: restoreFocus);
    }

    private void OpenSimilarPhotosWindow(string? sourceName, bool sourceIsVideo,
        Func<CancellationToken, Task<PhotoHashSearchResult>> searchAsync, SimilarComparisonSource comparisonSource, Action? restoreFocus)
    {
        if (_isClosing) return;
        CloseSimilarPhotosWindow();
        var originPage = _selectedPage;
        var originGallery = _gallery;
        bool originReader = _largeReaderOpen;
        var dimensions = new ConcurrentDictionary<(string Sha256, long Length), PixelSize>();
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
            CreatePresentationPolicy: CreateSimilarPresentationPolicy,
            ReadDimensionsAsync: (entry, expectedGeneration, token) => ReadSimilarPhotoDimensionsAsync(entry, expectedGeneration, dimensions, token),
            PreviewParallelism: _config.GetPhotoHashOptions().Clamped().PreviewParallelism,
            CompareEntryAsync: (match, expectedGeneration, token) =>
                CompareSimilarMatchAsync(comparisonSource, match, expectedGeneration, token),
            EnableIndexAsync: EnablePhotoSimilarityIndexAsync,
            IsIndexEnabled: () => _config.PhotoHashEnabled,
            ReadIndexRevision: () => _session.PhotoIndexRevision);

        SimilarPhotosWindow? created = new(services);
        try
        {
            SimilarPhotosWindow window = created;
            _similarPhotosWindow = window;
            created = null;
            window.Closed += (_, _) =>
            {
                if (!ReferenceEquals(_similarPhotosWindow, window)) return;
                _similarPhotosWindow = null;
                _session.SetPhotoIndexRequested(false);
                if (window.IsOpeningSettings || restoreFocus == null) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_isClosing && IsVisible && IsEnabled && !HasVisibleShellDialog()
                        && _selectedPage == originPage && _largeReaderOpen == originReader
                        && ReferenceEquals(_gallery, originGallery))
                        restoreFocus();
                }, DispatcherPriority.Loaded);
            };
            window.PropertyChanged += (_, change) =>
            {
                if (ReferenceEquals(_similarPhotosWindow, window)
                    && (change.Property == IsVisibleProperty || change.Property == WindowStateProperty))
                    _session.SetPhotoIndexRequested(window.IsVisible && window.WindowState != WindowState.Minimized);
            };
            window.Show(this);
        }
        finally
        {
            created?.Dispose();
        }
    }

    private async Task EnablePhotoSimilarityIndexAsync()
    {
        await _session.SaveViewPreferencesAsync(config => config.PhotoHashEnabled = true);
        if (!_isClosing) _settingsEditor?.RefreshConfirmedSettings([SettingsFieldId.PhotoHashEnabled]);
    }

    private void RefreshSimilarPhotosContentBoundary()
    {
        CloseSimilarComparisonDialog();
        _similarPhotosWindow?.RefreshContentBoundary();
    }

    private void RefreshSimilarPhotosLocalPreviewPrivacy()
    {
        bool active = LocalMediaPreviewPrivacy.IsActive(LocalPreviewArea.Media);
        if (active == _similarPhotosPreviewProtected) return;
        _similarPhotosPreviewProtected = active;
        RefreshSimilarPhotosPreviewPresentation();
    }

    private void RefreshSimilarPhotosPreviewPresentation()
    {
        CloseSimilarComparisonDialog();
        _similarPhotosWindow?.RefreshPreviewPresentation();
    }

    private void CloseSimilarComparisonDialog()
    {
        if (_similarComparisonDialog is { IsVisible: true } active)
            active.Close();
    }

    private void CloseSimilarPhotosWindow()
    {
        CloseSimilarComparisonDialog();
        if (_similarPhotosWindow is not { } existing) return;
        _similarPhotosWindow = null;
        _session.SetPhotoIndexRequested(false);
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
        if (!SimilarPhotoPresentationPolicy.IsBooru(entry)) return true;
        if (entry.BooruIdentity == null) return false;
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
            if (!SimilarPhotoPresentationPolicy.IsBooru(entry))
                return _similarPhotosPreviewProtected ? BooruPreviewTreatment.Blur : BooruPreviewTreatment.Show;
            var (_, profile, catalog) = inputs.Value;
            if (entry.BooruIdentity is not { } identity || profile == null || catalog?.TryGetPost(identity) is not { } post
                || post.LocalAssetId != entry.AssetId || BooruMediaProjection.DirectoryOf(post) != entry.Directory
                || !catalog.CheckContent(post.Post, profile.Filter).IsAllowed) return null;

            BooruPreviewTreatment treatment = post.Post.Rating == BooruPostClaimRating.General
                ? BooruPreviewTreatment.Show : profile.Settings.SensitivePreviewTreatment;
            return (_similarPhotosPreviewProtected || _session.LocalMediaContent.PreviewPrivacyEnabled) && treatment == BooruPreviewTreatment.Show
                ? BooruPreviewTreatment.Blur : treatment;
        }

        return new(ReadTreatment, IsCurrent);
    }

    private Task<Bitmap?> DecodeSimilarPhotoThumbnailAsync(MediaLibraryEntry entry, long expectedGeneration, CancellationToken token) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        if (_isClosing || entry.Directory == null || entry.AssetId == null) return null;
        var policy = CreateSimilarPresentationPolicy();
        bool Permitted() => !token.IsCancellationRequested && IsSimilarPreviewPermitted(entry, expectedGeneration, policy);
        if (!Permitted()) return null;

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

    private bool IsSimilarPreviewPermitted(MediaLibraryEntry entry, long expectedGeneration, SimilarPhotoPresentationPolicy policy) =>
        !_isClosing && _session.PhotoHashContentGeneration == expectedGeneration
        && policy.ReadTreatment(entry) is BooruPreviewTreatment.Show or BooruPreviewTreatment.Blur
        && (!SimilarPhotoPresentationPolicy.IsBooru(entry) || policy.IsCurrent?.Invoke() == true);

    private Task<PixelSize?> ReadSimilarPhotoDimensionsAsync(MediaLibraryEntry entry, long expectedGeneration,
        ConcurrentDictionary<(string Sha256, long Length), PixelSize> dimensions, CancellationToken token)
    {
        if (_isClosing || token.IsCancellationRequested || entry.Directory == null || entry.AssetId == null)
            return Task.FromResult<PixelSize?>(null);
        return Task.Run(() =>
        {
            SimilarPhotoPresentationPolicy policy = CreateSimilarPresentationPolicy();
            bool Permitted() => !token.IsCancellationRequested && IsSimilarPreviewPermitted(entry, expectedGeneration, policy);
            return ReadSimilarPhotoDimensionsCoreAsync(entry, _session.OpenMediaManifestAsync, Permitted, dimensions, token);
        }, token);
    }

    private static bool TryGetCachedSimilarDimensions(
        MediaLibraryEntry entry,
        ConcurrentDictionary<(string Sha256, long Length), PixelSize>? cache,
        out PixelSize dimensions)
    {
        if (cache != null
            && !string.IsNullOrEmpty(entry.Sha256)
            && entry.Length is > 0 and long byteLength
            && cache.TryGetValue((entry.Sha256.ToLowerInvariant(), byteLength), out dimensions))
            return true;
        dimensions = default;
        return false;
    }

    internal static async Task<PixelSize?> ReadSimilarPhotoDimensionsCoreAsync(
        MediaLibraryEntry entry,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest,
        Func<bool> permitted,
        ConcurrentDictionary<(string Sha256, long Length), PixelSize>? cache,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(openManifest);
        ArgumentNullException.ThrowIfNull(permitted);

        if (token.IsCancellationRequested || entry.Directory == null || entry.AssetId == null || !permitted())
            return null;

        if (TryGetCachedSimilarDimensions(entry, cache, out PixelSize cached))
            return permitted() && !token.IsCancellationRequested ? cached : null;

        try
        {
            token.ThrowIfCancellationRequested();
            if (!permitted()) return null;

            MediaAssetSnapshot manifest = await openManifest(entry.Directory, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!permitted() || manifest.Status != MediaManifestStatus.Available)
                return null;

            MediaAssetReference? asset = MediaTileThumbnails.Matching(manifest, entry);
            if (asset == null || asset.PreviewOnly
                || SavedMediaTypes.Classify(asset.PreviewFileName) != SavedMediaKind.Image
                || ((entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread))
                    && (entry.BooruIdentity is not { } booruIdentity
                        || !BooruMediaProjection.IsTheOriginalOf(asset, booruIdentity)
                        || asset.IsCurrent == entry.Historical)))
                return null;

            if (!permitted()) return null;
            manifest.RequireReadableOriginal(asset.Path);
            using FileStream stream = RegularProfileFile.OpenRead(asset.Path);
            manifest.RequireReadableOriginal(asset.Path);
            if (stream.Length != asset.Length || !permitted() || token.IsCancellationRequested)
                return null;

            using ReaderPreviewHeaderProbe.HeaderWindowStream header = new(stream, ReaderPreviewReservation.HeaderReadCeilingBytes);
            using SKCodec? codec = ImageOrientation.CreateCodec(header, token);
            if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
                return null;

            PixelSize size = ImageOrientation.DisplaySize(codec);
            if (size.Width <= 0 || size.Height <= 0 || !permitted() || token.IsCancellationRequested)
                return null;

            if (cache != null && !string.IsNullOrEmpty(entry.Sha256) && entry.Length is > 0 and long byteLength)
            {
                if (cache.Count >= MaxSimilarDimensionsCacheEntries)
                    cache.Clear();
                cache[(entry.Sha256.ToLowerInvariant(), byteLength)] = size;
            }
            return size;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return null;
        }
    }

    internal static MediaLibraryEntry DisplayEntryForSimilarSource(GalleryEntry source)
    {
        ArgumentNullException.ThrowIfNull(source);
        string? booruPostId = BooruMediaIdentity.TryGetPostKey(source.Key.Thread, out BooruPostKey booruPost)
            ? booruPost.PostId
            : null;
        return new MediaLibraryEntry(
            source.Key.Thread,
            string.Empty,
            0,
            DateTimeOffset.MinValue,
            null,
            source.Post?.PostId,
            null,
            null,
            source.Attachment?.Position,
            source.AttachmentResolution?.Binding?.Reference.RevisionKey,
            source.Manifest.Directory,
            source.Asset.AssetId,
            source.Asset.Sha256,
            source.Asset.Length,
            source.Attachment?.MediaId,
            source.Asset.Variant,
            source.Asset.OriginalFileName ?? source.Asset.RequestedFileName ?? source.Asset.AssetId,
            SavedMediaKind.Image,
            MediaLibraryPresence.Present,
            source.Post == null,
            !source.Asset.IsCurrent)
        {
            BooruPostId = booruPostId
        };
    }

    internal static MediaLibraryEntry[] BuildSimilarComparisonPair(MediaLibraryEntry source, MediaLibraryEntry match)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(match);
        return [source, match];
    }

    internal static IReadOnlyList<GalleryEntry> BuildSimilarComparisonGalleryPair(GalleryEntry? source, GalleryEntry? match) =>
        source != null && match != null ? [source, match] : Array.Empty<GalleryEntry>();

    internal static async Task<IReadOnlyList<GalleryEntry>> ResolveSimilarComparisonPairAsync(
        MediaLibraryEntry sourceEntry,
        GalleryEntry? fixedSourceEntry,
        MediaLibraryEntry matchEntry,
        Func<bool> allowsPair,
        Func<CancellationToken, Task<ArchiveReader>> openReader,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest,
        Func<BooruCatalogSnapshot?> readBooruCatalog,
        Func<ManualImportCatalogSnapshot?> readImportCatalog,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(sourceEntry);
        ArgumentNullException.ThrowIfNull(matchEntry);
        ArgumentNullException.ThrowIfNull(allowsPair);

        if (!allowsPair() || token.IsCancellationRequested)
            return Array.Empty<GalleryEntry>();

        GalleryEntry? leftEntry = fixedSourceEntry;
        if (leftEntry == null)
        {
            IReadOnlyList<GalleryEntry> leftEntries = await ResolveSimilarMatchGalleryAsync(
                sourceEntry,
                allowsPair,
                openReader,
                openManifest,
                readBooruCatalog,
                readImportCatalog,
                token).ConfigureAwait(false);
            if (!allowsPair() || token.IsCancellationRequested)
                return Array.Empty<GalleryEntry>();
            leftEntry = leftEntries.FirstOrDefault(candidate => MediaMenuIdentity.Matches(sourceEntry, candidate));
        }
        if (leftEntry == null || !allowsPair() || token.IsCancellationRequested)
            return Array.Empty<GalleryEntry>();

        IReadOnlyList<GalleryEntry> rightEntries = await ResolveSimilarMatchGalleryAsync(
            matchEntry,
            allowsPair,
            openReader,
            openManifest,
            readBooruCatalog,
            readImportCatalog,
            token).ConfigureAwait(false);
        if (!allowsPair() || token.IsCancellationRequested)
            return Array.Empty<GalleryEntry>();
        GalleryEntry? rightEntry = rightEntries.FirstOrDefault(candidate => MediaMenuIdentity.Matches(matchEntry, candidate));
        if (rightEntry == null || !allowsPair() || token.IsCancellationRequested)
            return Array.Empty<GalleryEntry>();

        return BuildSimilarComparisonGalleryPair(leftEntry, rightEntry);
    }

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

    private async Task CompareSimilarMatchAsync(
        SimilarComparisonSource source,
        MediaLibraryEntry match,
        long expectedGeneration,
        CancellationToken token)
    {
        if (_isClosing || token.IsCancellationRequested || _similarComparisonDialog != null)
            return;

        bool ContentIsCurrent() => !_isClosing
            && !token.IsCancellationRequested
            && _session.PhotoHashContentGeneration == expectedGeneration
            && source.AllowsSource()
            && IsSimilarEntryAllowed(match);
        if (!ContentIsCurrent()) return;

        MediaLibraryEntry[] pair = BuildSimilarComparisonPair(source.DisplayEntry, match);
        SimilarPhotoPresentationPolicy policy = CreateSimilarPresentationPolicy();
        bool ClearPreviewsAllowed() => !_similarPhotosPreviewProtected && pair.All(entry => policy.ReadTreatment(entry) == BooruPreviewTreatment.Show
            && (!SimilarPhotoPresentationPolicy.IsBooru(entry) || policy.IsCurrent?.Invoke() == true));
        bool Current() => ContentIsCurrent() && ClearPreviewsAllowed();
        bool allowed = await Task.Run(ClearPreviewsAllowed, token);
        if (!ContentIsCurrent() || _similarComparisonDialog != null) return;
        if (!allowed)
        {
            _similarPhotosWindow?.ShowComparisonPreviewHidden();
            return;
        }

        async Task<IReadOnlyList<GalleryEntry>> ResolvePairAsync(CancellationToken dialogToken)
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, dialogToken);
            CancellationToken resolveToken = linked.Token;
            try
            {
                return await ResolveSimilarComparisonPairAsync(
                    source.DisplayEntry,
                    source.FixedEntry,
                    match,
                    Current,
                    _session.OpenArchiveReaderAsync,
                    _session.OpenMediaManifestAsync,
                    _session.ReadBooruCatalog,
                    _session.ReadManualImportCatalog,
                    resolveToken);
            }
            catch (OperationCanceledException) when (!dialogToken.IsCancellationRequested)
            {
                return Array.Empty<GalleryEntry>();
            }
        }

        Window owner = _similarPhotosWindow is { IsVisible: true } sim ? sim : this;
        using MediaComparisonDialog dialog = new(pair, ResolvePairAsync, Current);
        _similarComparisonDialog = dialog;
        try
        {
            using CancellationTokenRegistration cancelClose = token.Register(() =>
                Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }, DispatcherPriority.Send));
            await DialogWindow.ShowActiveDialogAsync<object?>(dialog, owner);
        }
        finally
        {
            if (ReferenceEquals(_similarComparisonDialog, dialog))
                _similarComparisonDialog = null;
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
        ShowReaderSettingsAt(video ? SettingsFieldId.PhotoHashVideoPostersEnabled : SettingsFieldId.PhotoHashEnabled);
        Activate();
    }

    private sealed class PhotoHashContentSubscription(Action unsubscribe) : IDisposable
    {
        private Action? _unsubscribe = unsubscribe;

        public void Dispose() => Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
    }
}
