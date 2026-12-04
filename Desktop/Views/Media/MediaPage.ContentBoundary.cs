using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Booru;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan
{
    public sealed partial class MediaPage
    {
        private BooruContentProfileSnapshot? _contentProfile;
        private int _boundaryHidden;
        private long _stampBoundaryVersion;
        private LocalBooruPreviewPolicy? _booruPreviewPolicy;

        internal Func<BooruContentProfileSnapshot>? ReadContentProfile { get; set; }
        internal Func<Func<bool>, bool?>? TryReadThumbnailBoundary { get; set; }
        internal Func<MediaLibraryTile, CancellationToken, Task<Bitmap?>>? TileThumbnailDecoder { get; set; }

        private BooruPreviewTreatment BooruPreviewTreatmentForTile(MediaLibraryTile tile) =>
            _booruPreviewPolicy?.ForTile(tile) ?? BooruPreviewTreatment.Show;

        internal void SetBooruPreviewPolicy(LocalBooruPreviewPolicy policy)
        {
            _tileHoverPreview.Clear();
            RevokeContactSheetForContentBoundary();
            _booruPreviewPolicy = policy;
            foreach (Avalonia.Controls.Control container in _grid.GetRealizedContainers())
                if (container is Avalonia.Controls.ContentControl { Presenter.Child: Desktop.MediaLibraryTileView tile })
                    tile.RefreshThumbnailTreatment();
            RefreshPanelBooruTreatment();
        }

        internal void RefreshContentBoundary(bool localRatingsChanged = false)
        {
            if (_lifetime.IsCancellationRequested || ReadContentProfile == null) return;
            BooruContentProfileSnapshot profile = ReadContentProfile();
            bool active = MediaContentBoundary.RatingFilter(profile) != null;
            if (MediaContentBoundary.SameCeiling(_contentProfile, profile) && !(active && localRatingsChanged)) return;
            _tileHoverPreview.Clear();
            _contentProfile = profile;
            _stampBoundaryVersion++;
            RevokeSelectionComparisonForContentBoundary();
            RevokeContactSheetForContentBoundary();
            if (_activeAlbumDialog?.HasOnlyLocalDraft != true) _albumLifetime?.Cancel();
            DismissStampAsk();
            _mediaStampWrite?.Cancel();
            _selectionTagPopover?.Close(QuickTagPopoverCloseReason.Stale);
            _selectionTag?.CloseForLifetime();
            _selectionTableDialog?.Close();
            _presentIndex = null;
            if (_providerEntries > 0)
            {
                InvalidateSizeOverview();
                Present(keepView: true, boundaryChanged: active);
            }
        }

        private MediaContentBoundary? ContentBoundaryForPresentation() =>
            _providerEntries > 0 && MediaContentBoundary.RatingFilter(_contentProfile) is { } filter
                ? new(filter, ReadBooruCatalog)
                : null;

        private bool? AllowsThumbnail(MediaLibraryTile tile, bool waitForProfile)
        {
            if (_lifetime.IsCancellationRequested) return false;
            if (!tile.Occurrences.Any(entry => entry.BooruPostId != null)) return true;
            return !waitForProfile && TryReadThumbnailBoundary is { } tryRead ? tryRead(Check) : Check();

            bool Check()
            {
                if (MediaContentBoundary.RatingFilter(ReadContentProfile?.Invoke()) is not { } filter) return true;
                MediaContentBoundary boundary = new(filter, ReadBooruCatalog);
                return tile.Occurrences.All(entry => boundary.Allows(entry.Thread));
            }
        }
    }
}

namespace MeowChan.Desktop
{
    internal sealed partial class DesktopSessionHost
    {
        internal Booru.BooruWorkspaceContent LocalMediaContent => Booru.BooruWorkspaceContent.ForProfile(_profileLease);
        internal BooruCatalogStore? LocalMediaCatalog => _registry.BooruCatalog;
        internal Booru.LocalBooruPreviewPolicy CreateLocalBooruPreviewPolicy() =>
            new(LocalMediaContent, ReadBooruCatalog, LocalMediaCatalog);
        internal BooruContentProfileSnapshot ReadLocalMediaContentProfile() => new BooruContentProfileStore(_profileLease).Load();

        internal bool? TryReadLocalThumbnailBoundary(Func<bool> read) =>
            _profileLease.TryRunExclusive(read, out bool allowed) ? allowed : null;

        private bool AllowsLocalMediaThread(ResourceId thread) =>
            MediaContentBoundary.RatingFilter(ReadLocalMediaContentProfile()) is not { } filter ||
            new MediaContentBoundary(filter, ReadBooruCatalog).Allows(thread);

        internal bool AllowsLocalMediaSubjects(IReadOnlyList<MediaTagSubject> subjects)
        {
            if (MediaContentBoundary.RatingFilter(ReadLocalMediaContentProfile()) is not { } filter) return true;
            MediaContentBoundary boundary = new(filter, ReadBooruCatalog);
            return subjects.All(subject => subject switch
            {
                MediaTagSubject.Local local => boundary.Allows(local.Observation.Locator.Thread),
                MediaTagSubject.Bound bound => boundary.Allows(bound.Target.Reference.Resource),
                _ => false
            });
        }
    }
}
