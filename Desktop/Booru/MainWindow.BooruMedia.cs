using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

/// <summary>Host-only adapters for the local Booru ↔ media cross-links. No provider action is issued here.</summary>
public partial class MainWindow
{
    private void InitializeBooruMedia()
    {
        if (_mediaPage is { } page) AttachBooruOverflow(page);
    }

    // Called at MediaPage's actual creation point and kept idempotent for the late Booru
    // composition hook. No MediaPage implementation or toolbar layout is changed here.
    private void AttachBooruOverflow(MediaPage page) =>
        page.AttachBooruOverflow(() => CanOpenBooru, ShowBooruWorkbench);

    private void ConfigureBooruMediaLinks(BooruPage page) => ConfigureBooruMediaLinks(page.View);

    private void ConfigureBooruMediaLinks(BooruWorkbenchView view)
    {
        Config.FeedbackLimitOptions feedback = _session.Config.GetFeedbackLimitOptions().Clamped();
        view.PlaybackConfig = () => _session.Config;
        view.PlaybackGate = _playbackGate;
        view.ConfigureTileHoverPreview(_session.Config.TileHoverPreview, feedback.TileHoverDelayMilliseconds, feedback.TileHoverMaximumEdgePixels);
        view.ConfigureGridArrowDebounce(_session.Config.ClampedGridArrowDebounceMilliseconds);
        view.ShowInMedia = (identity, isCurrent) => ShowBooruPostInMediaAsync(view, identity, isCurrent);
        view.DecodeSavedOriginal = async (identity, limits, token) =>
        {
            try
            {
                if (await ResolveBooruMenuOriginalAsync(identity, token).ConfigureAwait(false) is not { Kind: SavedMediaKind.Image } entry)
                    return null;
                var fit = new GalleryDecodeRequest.Fit(limits.MaximumWidth, limits.MaximumWidth);
                var (bitmap, _) = await GalleryImageDecoder.DecodeBackgroundPreviewAsync(entry, fit, limits.MaximumPixels, token)
                    .ConfigureAwait(false);
                return bitmap;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return null;
            }
        };
        view.IsPostSavedInMedia = IsSavedBooruPost;
        view.CanFindSimilar = CanFindSimilarBooruPost;
        view.FindSimilar = (identity, isCurrent) => FindSimilarBooruPostAsync(view, identity, isCurrent);
        view.ResultTagsShown = () => _session.Config.BooruResultTagsShown;
        view.SearchTabsLimit = () => _session.Config.BooruSearchTabs;
        view.ClosedTabsDepth = () => _session.Config.BooruClosedTabsDepth;
        view.Model.Search.ReadPagerLimits = () => new(_session.Config.BooruSearchPages, _session.Config.BooruSearchPostsPerPage);
        view.Model.Search.ReadPreviewRetryLimits = () => new(_session.Config.BooruPreviewRetries, _session.Config.BooruPreviewBackoffSeconds);
        view.GallerySampleMiB = () => _session.Config.BooruGallerySampleMiB;
        view.GalleryCacheMiB = () => _session.Config.BooruGalleryCacheMiB;
        view.GalleryMaximumPixels = () => _session.Config.BooruGalleryMaximumPixels;
        view.GalleryMaximumWidth = () => _session.Config.BooruGalleryMaximumWidth;
        view.GalleryTimeoutSeconds = () => _session.Config.BooruGalleryTimeoutSeconds;
    }

    // E1: the result view (list or tiles) and the tile size are view preferences of the profile, restored when the page is built and saved when
    // the person changes them (the same path as the tagging page's view).
    private void ConfigureBooruViewPreferences(BooruPage page)
    {
        BooruWorkbenchView view = page.View;
        view.SaveResultView = mode => OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.BooruPageView = mode.ToString()), "booru.saveResultView");
        view.ConfigureWideSidebar(_session.Config, (narrowOpen, closedWide) => OpenActions.Start(
            () => _session.SaveViewPreferencesAsync(config =>
            {
                config.BooruMediaSidebar = narrowOpen;
                config.BooruMediaSidebarClosedWide = closedWide;
            }), "booru.saveMediaSidebar"));
        view.SaveMediaSidebarDock = (placement, height, manual) => OpenActions.Start(() => _session.SaveViewPreferencesAsync(config =>
        {
            config.BooruMediaSidebarPlacement = placement;
            config.BooruMediaSidebarDockHeight = height;
            config.BooruMediaSidebarDockHeightManual = manual;
        }), "booru.saveMediaSidebarDock");
        view.SaveMediaSidebarLayoutLock = locked => OpenActions.Start(
            () => _session.SaveViewPreferencesAsync(config => config.BooruMediaSidebarLayoutLocked = locked), "booru.saveMediaSidebarLayoutLock");
        view.SavePreviewPrivacy = enabled => OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.BooruPreviewPrivacy = enabled), "booru.savePreviewPrivacy");
        view.MediaSidebarSettings = CreateQuickSettingsHost();
        view.ConfigureMediaSidebarStageWidth(
            () => _session.Config.BooruMediaStageWidth is > 0 and var width ? width : null,
            width => _session.SaveViewPreferencesAsync(config => config.BooruMediaStageWidth = (int)(width ?? 0)));
        // booru-design-final 3: confirmations of the page (a load queued, a tab notice of kind info) are toasts, not lines under the results.
        view.ShowInfoNotice = message => ShowNotification(Texts.T("nav.booru"), message,
            Avalonia.Controls.Notifications.NotificationType.Information, operation: "booru.notice");
        view.ShowTabSettings = ShowTabSettings;
        view.ReadMediaDockHeightPercent = () => _session.Config.MediaDockAutoHeightPercent;
        view.ReadResponsiveMediaSidebarWidth = width => CurrentMediaLayout().PanelWidthAt(width, _session.Config.MediaPanelAutoWidthPercent);
        view.ReadAutomaticMediaSidebarWidth = () => CurrentMediaLayout().UsesAutomaticPanelWidth;
        view.RestoreAutomaticMediaSidebarWidth = () => ChooseSharedPanelWidth(Config.MediaPanelWidthDefault, automatic: true);
        view.ConfigureMediaSidebarDetails(Config.GetBooruDetailOptions(_session.Config));
        view.SaveMediaSidebarWidth = ChooseSharedPanelWidth;
        view.SaveTileSize = size => OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.BooruTileSize = size.ToString()), "booru.saveTileSize");
        view.SaveTileFit = fit => OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.BooruTileFit = fit.ToString()), "booru.saveTileFit");
        view.SaveTileInfo = info => OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.BooruTileInfo = info.ToString()), "booru.saveTileInfo");
        view.RestoreViewerBounds = () => _session.Config.ReadBooruViewerBounds();
        view.SaveViewerBounds = bounds =>
        {
            if (!_isClosing)
                OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.WriteBooruViewerBounds(bounds)),
                    "booru.saveViewerBounds");
        };
        view.RestoreResultView(BooruResultViews.Parse(_session.Config.BooruPageView), MediaTileSizes.Parse(_session.Config.BooruTileSize),
            BooruTilePreferences.ParseFit(_session.Config.BooruTileFit), BooruTilePreferences.ParseInfo(_session.Config.BooruTileInfo));
        view.RestoreMediaSidebarDock(_session.Config.BooruMediaSidebarPlacement, _session.Config.BooruMediaSidebarDockHeight,
            _session.Config.BooruMediaSidebarDockHeightManual);
        view.SetMediaSidebarLayoutLock(_session.Config.BooruMediaSidebarLayoutLocked, save: false);
        view.RestoreMediaSidebar(_session.Config.BooruMediaSidebar);
    }

    /// <summary>Exact local catalog admission for a saved Danbooru original; pending/other-source records do not qualify.</summary>
    internal static bool CatalogHasSavedBooruPost(BooruCatalogSnapshot? catalog, string postId)
    {
        return CatalogHasSavedBooruPost(catalog, BooruPostKey.FromLegacy(DanbooruPostReference.ProviderId, postId));
    }

    // The passive button-visibility probe may fail closed, but an invoked navigation must
    // distinguish a readable catalog with no saved post from an unavailable/failed catalog.
    internal static bool CatalogHasSavedBooruPostForNavigation(Func<BooruCatalogSnapshot?> readCatalog, string postId) =>
        CatalogHasSavedBooruPost(readCatalog() ?? throw new InvalidOperationException("The local Booru catalog is unavailable."), postId);

    private static bool CatalogHasSavedBooruPost(BooruCatalogSnapshot? catalog, BooruPostKey identity) =>
        identity.IsValid && catalog?.VisiblePost(identity) is { LocalAssetId.Length: > 0 };

    private bool IsSavedBooruPost(BooruPostKey identity)
    {
        if (_isClosing || !CatalogHasSavedBooruPost(SafeReadBooruCatalog(), identity)) return false;
        // LocalAssetId is the catalog's durable saved-original link. The media page performs the second,
        // manifest-backed Presence check when the action is invoked, so a stale link is reported honestly.
        return true;
    }

    private BooruCatalogSnapshot? SafeReadBooruCatalog()
    {
        try { return _session.ReadBooruCatalog(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        { return null; }
    }

    private async Task<bool> ShowBooruPostInMediaAsync(BooruWorkbenchView origin, BooruPostKey identity, Func<bool> isCurrent)
    {
        Action cancelNotice = origin.CaptureLinkActionCancellation();
        bool Cancelled() { cancelNotice(); return false; }
        if (!CanOpenBooru || _mediaPage is not { } page || _booruPage is not { } sourcePage
            || !ReferenceEquals(sourcePage.View, origin)) return Cancelled();
        // Only an admitted, current click may report that its saved original is missing.
        BooruCatalogSnapshot catalog = _session.ReadBooruCatalog()
            ?? throw new InvalidOperationException("The local Booru catalog is unavailable.");
        if (!CatalogHasSavedBooruPost(catalog, identity)) return false;
        BooruWorkbenchServices services = sourcePage.Services;
        if (!ReferenceEquals(_session.BooruServices, services) || !NavigateWorkspace(WorkspacePage.Media)) return Cancelled();
        Func<bool> navigationCurrent = CaptureMediaPageMenuGuard();
        Func<bool> interactionCurrent = page.CaptureBooruHandoffInteraction();
        bool Current() => navigationCurrent() && CanOpenBooru
            && ReferenceEquals(_booruPage, sourcePage) && ReferenceEquals(_session.BooruServices, services)
            && isCurrent();
        // This is a local page-to-page handoff. If navigation or source composition changes
        // while Media activates, the old click must not reset the user's new filters or focus.
        try
        {
            Activate();
            if (page.IsIndexBlockingActions
                || MediaPage.SavedBooruOriginalAvailability(page.Snapshot, identity) != MediaPage.BooruOriginalAvailability.Present)
                await page.ActivateAsync().ConfigureAwait(true);
            else
                OpenActions.Start(() => page.ActivateAsync(), "booru.showInMedia.activate");
            // User edits win even when the old workbench remains alive behind the Media page.
            if (!Current() || !interactionCurrent()) return Cancelled();
            bool shown = await page.ShowBooruPostAsync(identity, Current, cancelNotice).ConfigureAwait(true);
            if (!Current() || !interactionCurrent()) return Cancelled();
            return shown;
        }
        catch (Exception error) when (error is not OutOfMemoryException && (!Current() || !interactionCurrent()))
        {
            // A retired navigation has no authority to publish either a missing-file or an error
            // notice. A current failure still propagates to the view's honest navigationFailed path.
            return Cancelled();
        }
    }

    private (bool Available, string? Reason) CanFindSimilarBooruPost(BooruPostKey identity)
    {
        if (_isClosing || !identity.IsValid) return (false, MediaMenuReasons.Unavailable);
        BooruCatalogSnapshot? catalog = SafeReadBooruCatalog();
        BooruPostRecord? record = catalog?.VisiblePost(identity);
        if (record is not { LocalAssetId.Length: > 0 }) return (false, MediaMenuReasons.NotSaved);
        return BooruOriginalQueuePort.ClassifySavedMedia(record) switch
        {
            BooruResultMediaStatus.SavedPhoto => (true, null),
            BooruResultMediaStatus.SavedNotPhoto => (false, Texts.T("phash.menu.reason.notPhoto")),
            _ => (false, MediaMenuReasons.NotSaved)
        };
    }

    private async Task<bool> FindSimilarBooruPostAsync(BooruWorkbenchView origin, BooruPostKey identity, Func<bool> isCurrent)
    {
        Action cancelNotice = origin.CaptureLinkActionCancellation();
        bool Cancelled() { cancelNotice(); return false; }
        if (_isClosing || !CanOpenBooru || _booruPage is not { } sourcePage
            || !ReferenceEquals(sourcePage.View, origin) || !isCurrent()) return Cancelled();
        BooruCatalogSnapshot catalog = _session.ReadBooruCatalog()
            ?? throw new InvalidOperationException("The local Booru catalog is unavailable.");
        if (catalog.VisiblePost(identity) is not { LocalAssetId: { Length: > 0 } assetId } record
            || !catalog.CheckContent(record.Post).IsAllowed
            || BooruMediaProjection.DirectoryOf(record) is not { } directory)
            return false;
        BooruWorkbenchServices services = sourcePage.Services;
        if (!ReferenceEquals(_session.BooruServices, services)) return Cancelled();
        MediaAssetSnapshot manifest;
        try { manifest = await _session.OpenMediaManifestAsync(directory, default).ConfigureAwait(true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
        if (_isClosing || !CanOpenBooru || !ReferenceEquals(_booruPage, sourcePage)
            || !ReferenceEquals(_session.BooruServices, services) || !isCurrent())
            return Cancelled();
        if (manifest.Status != MediaManifestStatus.Available
            || manifest.FindById(assetId) is not { } asset
            || !BooruMediaProjection.IsTheOriginalOf(asset, identity))
            return false;
        string name = asset.OriginalFileName ?? Path.GetFileName(asset.Path);
        ResourceId thread = BooruMediaIdentity.Thread(identity);
        string title = (record.SourceId == BooruMediaIdentity.Source ? "Danbooru" : record.SourceId) + " #" + record.PostId;
        MediaLibraryEntry entry = new(thread, title, 0, record.FirstSeenAtUtc, record.LastSeenAtUtc, null, null, null, null, null,
            directory, asset.AssetId, asset.Sha256.ToLowerInvariant(), asset.Length, asset.MediaIdentifier, asset.Variant, name,
            SavedMediaTypes.Classify(name), MediaLibraryPresence.Present, Unassigned: true, Historical: !asset.IsCurrent,
            LocalSlot: asset.RequestedFileName) { BooruPostId = record.PostId };
        if (!IsSimilarEntryAllowed(entry)) return Cancelled();
        (bool available, _) = PhotoSimilarityMenu.Evaluate(entry, several: false, wired: true);
        if (!available) return Cancelled();
        OpenSimilarPhotos(entry);
        return true;
    }
}
