using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public partial class ArchivePage
{
    private ArchiveAssetRow? _savedMediaSidebarRow;
    private (ArchivedThreadView Thread, IReadOnlyList<ArchiveAssetRow> Assets, Task<ILookup<GalleryAssetKey, GalleryEntry>> Entries)? _savedSidebarTags;
    internal Func<GalleryEntry, GalleryDecodeRequest.Fit, CancellationToken, Task<ReaderMediaSidebarContent.Picture>>? SavedSidebarImageLoaderForTests { get; set; }

    private ArchiveAssetRow? SavedMediaSidebarRow => ArchiveMediaTab.IsSelected && _shownMediaThread == _selectedThread
        && ReferenceEquals(_savedMediaSidebarRow, SelectedMediaRow()) ? _savedMediaSidebarRow : null;

    private ArchiveAssetRow? ActionableSavedMediaSidebarRow => !_ended && _available && _mediaSidebarShown
        && _mediaSidebar is { IsEffectivelyVisible: true } && !_obscuredByGallery && !IsReaderDialogOpen
        && _thread != null && _thread.Summary.Id == _selectedThread ? SavedMediaSidebarRow : null;

    private void FollowSavedMediaSelection()
    {
        if (ArchiveMediaTab.IsSelected) OnMediaSidebarSelectionChanged();
    }

    private static GalleryEntry SavedSidebarEntry(ArchivedThreadView thread, ArchiveAssetRow row) =>
        new(new(thread.Summary.Id, row.Manifest.Directory, row.Asset.AssetId), row.Manifest, row.Asset,
            null, null, !row.Asset.IsCurrent, true) { ThreadUrl = thread.Summary.Url };

    private static string SavedSidebarKey(ArchivedThreadView thread, ArchiveAssetRow row) =>
        $"saved\n{thread.Summary.Id}\n{row.Manifest.Directory}\n{row.Asset.AssetId}\n{row.Asset.Sha256}";

    private void RefreshMediaSidebarDecisions()
    {
        if (ArchiveMediaTab.IsSelected)
        {
            if (!_ended && _mediaSidebarShown && _mediaSidebar is { } sidebar && _thread is { } thread
                && SavedMediaSidebarRow is { } row)
                ConfigureSavedMediaSidebarDecisions(sidebar, thread, row);
        }
        else RefreshPostMediaSidebarDecisions();
    }

    private void ConfigureSavedMediaSidebarDecisions(ReaderMediaSidebar sidebar, ArchivedThreadView thread, ArchiveAssetRow row)
    {
        bool Current() => !_ended && _available && _mediaSidebarShown && !_obscuredByGallery && ReferenceEquals(_thread, thread)
            && ReferenceEquals(SavedMediaSidebarRow, row);
        FavoriteAssetKey key = FavoriteAssetKey.From(thread.Summary.Id, row.Asset);
        bool ratingKnown = !row.RatingUnavailable && _mediaRatingError == null && GetMediaRating != null;
        PrivateTagStoreSnapshot? tags = _privateTags;
        Task<ILookup<GalleryAssetKey, GalleryEntry>>? entries = tags != null || sidebar.IsBottomDock ? SavedSidebarEntries(thread) : null;
        sidebar.LoadMetadata(async token =>
        {
            if (entries == null) return new SavedSidebarMetadata(null, null, MediaMenuReasons.TagsUnknown, null);
            ILookup<GalleryAssetKey, GalleryEntry> lookup = await entries.WaitAsync(token).ConfigureAwait(false);
            GalleryAssetKey asset = new(thread.Summary.Id, row.Manifest.Directory, row.Asset.AssetId);
            GalleryEntry[] candidates = lookup[asset].ToArray();
            var (subject, blocked) = SidebarTagSubject(candidates);
            string?[] posts = candidates.Select(entry => entry.Post?.PostId).Distinct().ToArray();
            token.ThrowIfCancellationRequested();
            return new SavedSidebarMetadata(posts.Length == 1 ? posts[0] : null,
                subject == null || tags == null ? null : tags.TagsOf(subject).Select(tag => tag.Name.Display).ToArray(),
                tags == null ? MediaMenuReasons.TagsUnknown : blocked, subject);
        }, result => ratingKnown && result.Tags != null, Current, result =>
        {
            sidebar.ConfigureFavorite(() => Current() && row.FavoriteAvailable?.Invoke() == true, row.IsFavorite,
                () => Current() ? row.ToggleFavoriteAsync?.Invoke() ?? Task.CompletedTask : Task.CompletedTask,
                row.FavoriteError, row.FavoriteHold);
            sidebar.SetSourceFacts($"{thread.Summary.Id.Source} /{thread.Summary.Id.Board}/ · {thread.Summary.Id.Thread}",
                null, null, row.Asset.Length, null, null,
                provenance: MediaProvenanceText.Summary(null, row.Asset), hash: row.Asset.Sha256, previewOnly: row.Asset.PreviewOnly);
            sidebar.ConfigureRating(() => Current() && ratingKnown && SetMediaRatingAsync != null && CanChangeMediaRating?.Invoke(key) == true,
                () => ratingKnown ? row.Rating : null, value => Current() ? SetMediaRatingAsync?.Invoke(key, value) ?? Task.CompletedTask : Task.CompletedTask,
                readFailed: !ratingKnown);
            sidebar.SetTags(result?.Tags, result == null ? MediaMenuReasons.TagsUnknown : result.TagsBlocked);
            PresentSidebarSectionTags(sidebar, result?.Subject, row, thread.Summary.Id, Current);
            ConfigureArchiveBottomMedia(sidebar, thread, result?.PostId, row.Asset, Current);
            _savedStagePost = (row, result?.PostId);
            PresentSidebarOriginLinks(sidebar);
        }, _lifetime.Token);
    }

    private sealed record SavedSidebarMetadata(string? PostId, string[]? Tags, string? TagsBlocked, MediaTagSubject? Subject);

    private Task<ILookup<GalleryAssetKey, GalleryEntry>> SavedSidebarEntries(ArchivedThreadView thread)
    {
        IReadOnlyList<ArchiveAssetRow> assets = _assets;
        if (_savedSidebarTags is not { } lookup || !ReferenceEquals(lookup.Thread, thread) || !ReferenceEquals(lookup.Assets, assets)
            || lookup.Entries.IsFaulted || lookup.Entries.IsCanceled)
        {
            // The immutable inventory is shared by requests for different rows of this thread.
            lookup = (thread, assets, Task.Run(() => GallerySelection.Build(thread, assets.Select(asset => asset.Manifest)
                .DistinctBy(manifest => manifest.Directory), allSavedVersions: true, includeOtherMedia: true)
                .Entries.ToLookup(entry => entry.Key), _lifetime.Token));
            _savedSidebarTags = lookup;
        }
        return lookup.Entries;
    }

    private static (MediaTagSubject? Subject, string? Blocked) SidebarTagSubject(GalleryEntry[] candidates)
    {
        MediaTagSubject[] subjects = candidates.Select(MediaTagSubjects.Of).OfType<MediaTagSubject>().Distinct().ToArray();
        if (subjects.Length == 1) return (subjects[0], null);
        MediaTagSubjects.Of(candidates.FirstOrDefault(), out GalleryMediaTagUnavailable reason);
        return (null, MediaMenuReasons.Tags(reason, ambiguous: subjects.Length > 1));
    }

    private void RefreshSavedMediaSidebar(ReaderMediaSidebar sidebar)
    {
        ArchiveAssetRow? next = _shownMediaThread == _selectedThread ? SelectedMediaRow() : null;
        if (!ReferenceEquals(_savedMediaSidebarRow, next)) InvalidateSidebarMediaMenu();
        _savedMediaSidebarRow = next;
        CancelSidebarStripLoad();
        sidebar.ClearStrip();
        if (_thread is not { } thread || _savedMediaSidebarRow is not { } row)
        {
            OfferSidebarVideo(null, null);
            sidebar.ShowEmpty("media.panel.empty", "emptyState.media.noPicture");
            sidebar.BindLocalPicture(null);
            ScheduleSidebarAnnouncement(Texts.T("media.panel.empty"));
            return;
        }

        GalleryEntry entry = SavedSidebarEntry(thread, row);
        string key = SavedSidebarKey(thread, row);
        if (LocalPreviewPolicy.Get(sidebar)?.IsActive == true && sidebar.Load.HasPicture && sidebar.Load.ShownKey != key)
            sidebar.ShowPlaceholder(Texts.T("reader.sidebar.loading"));
        (double Width, double Height) target = MediaSidebarTarget(sidebar);
        ReaderMediaLoadTicket ticket = sidebar.Load.Begin(key, target);
        sidebar.BeginMetadataLoad();
        if (!ticket.UpToDate && !ticket.SameMedium) sidebar.SetImageVerification(entry.Kind == SavedMediaKind.Image ? null : true);
        sidebar.Describe(row.Version, row.Name, ticket.SameMedium ? _sidebarShownDetail : string.Empty, OpenMediaGallery != null, mediumKey: key);
        if (!ticket.SameMedium)
            sidebar.BindLocalPicture(new(LocalPreviewIdentity.FromEntry(entry), BooruPreviewTreatment.Show,
                () => sidebar.DescribedMediumKey == key && !sidebar.IsShowingStalePicture
                    && ReferenceEquals(ActionableSavedMediaSidebarRow, row)), _sidebarVideo);
        ConfigureSavedMediaSidebarDecisions(sidebar, thread, row);
        OfferSavedSidebarVideo(entry, key);
        ScheduleSidebarAnnouncement(row.Name + " · " + row.Version);
        if (ticket.UpToDate)
        {
            if (sidebar.Load.ShownSource is { } source)
                sidebar.LimitPicture(ReaderMediaSidebarRules.MaximumDisplay(source.Width, _sidebarFit),
                    ReaderMediaSidebarRules.MaximumDisplay(source.Height, _sidebarFit));
            ScheduleSidebarVideoAutoplay();
            MediaSidebarTask = sidebar.MetadataTask;
            return;
        }

        CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _sidebarLoading = loading;
        MediaSidebarTask = Task.WhenAll(sidebar.MetadataTask, RunMediaSidebarLoadAsync(loading, token =>
        {
            ReaderMediaSidebarImageLoad load = new(sidebar, key, ticket, _sidebarFit, () => IsCurrentSidebarRequest(ticket.Request), token);
            return load.RunAsync(async ct =>
            {
                if (entry.Kind == SavedMediaKind.Image)
                {
                    GalleryDecodeRequest.Fit fit = new(target.Width, target.Height);
                    if (SavedSidebarImageLoaderForTests is not { } decode) return await load.ReadImageAsync(entry, fit, ct);
                    ReaderMediaSidebarContent.Picture picture = await decode(entry, fit, ct);
                    if (IsCurrentSidebarRequest(ticket.Request) && !ct.IsCancellationRequested) sidebar.SetImageVerification(true, entry);
                    return picture;
                }
                if (entry.Kind == SavedMediaKind.Video)
                {
                    int width = (int)target.Width, height = (int)target.Height;
                    Bitmap? poster = await MediaTileThumbnails.LoadPosterAsync(row.Manifest, row.Asset,
                        posterCacheDirectory: null,
                        width, height, MediaTileThumbnails.PosterKey(row.Asset, width, height), ct,
                        useFailureBackoff: false, prioritizeInput: true);
                    if (IsCurrentSidebarRequest(ticket.Request) && !ct.IsCancellationRequested)
                    {
                        sidebar.SetBottomVideoEntry(key, entry);
                        ScheduleSidebarVideoAutoplay();
                    }
                    if (poster != null) return new ReaderMediaSidebarContent.Picture(poster, MediaTileThumbnails.Release, Playable: true);
                }
                return new ReaderMediaSidebarContent.Unavailable("reader.sidebar.unavailable");
            }, picture =>
            {
                _sidebarShownDetail = picture.Source is { } source ? MediaFactGrid.FormatDimensions(source.Width, source.Height) : string.Empty;
                sidebar.SetDetail(_sidebarShownDetail);
            });
        }));
    }

    private void OfferSavedSidebarVideo(GalleryEntry entry, string key)
    {
        bool offered = _inlineVideo.Options.Enabled && entry.Kind == SavedMediaKind.Video;
        OfferSidebarVideo(offered ? key : null, _ => Task.FromResult<GalleryEntry?>(entry),
            entry.Asset.OriginalFileName ?? entry.Asset.RequestedFileName, OpenMediaSidebarMedia);
    }
}
