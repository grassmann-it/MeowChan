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
            if (_lifetime.IsCancellationRequested) return;
            BooruContentProfileSnapshot? profile = ReadContentProfile?.Invoke();
            if (MediaContentBoundary.SameCeiling(_contentProfile, profile) && !localRatingsChanged) return;
            _tileHoverPreview.Clear();
            _contentProfile = profile;
            _stampBoundaryVersion++;
            RevokeSelectionComparisonForContentBoundary();
            RevokeContactSheetForContentBoundary();
            if (_occurrences is { IncludesBooru: true }) _occurrences.Close();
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
                Present(keepView: true, boundaryChanged: true);
            }
        }

        private MediaContentBoundary? ContentBoundaryForPresentation() =>
            _providerEntries > 0
                ? new(MediaContentBoundary.RatingFilter(_contentProfile), ReadBooruCatalog)
                : null;

        private bool? AllowsThumbnail(MediaLibraryTile tile, bool waitForProfile)
        {
            if (_lifetime.IsCancellationRequested) return false;
            if (!tile.Occurrences.Any(entry => entry.BooruPostId != null)) return true;
            return !waitForProfile && TryReadThumbnailBoundary is { } tryRead ? tryRead(Check) : Check();

            bool Check()
            {
                MediaContentBoundary boundary = new(MediaContentBoundary.RatingFilter(ReadContentProfile?.Invoke()), ReadBooruCatalog);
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

        internal MediaContentBoundary ReadLocalMediaBoundary() =>
            new(MediaContentBoundary.RatingFilter(ReadLocalMediaContentProfile()), ReadBooruCatalog);

        internal bool? TryReadLocalThumbnailBoundary(Func<bool> read) =>
            _profileLease.TryRunExclusive(read, out bool allowed) ? allowed : null;

        private bool AllowsLocalMediaThread(ResourceId thread) =>
            !BooruMediaIdentity.IsBooruThread(thread) || ReadLocalMediaBoundary().Allows(thread);

        internal bool AllowsLocalMediaSubjects(IReadOnlyList<MediaTagSubject> subjects)
        {
            MediaContentBoundary boundary = ReadLocalMediaBoundary();
            return subjects.All(subject => subject switch
            {
                MediaTagSubject.Local local => boundary.Allows(local.Observation.Locator.Thread),
                MediaTagSubject.Bound bound => boundary.Allows(bound.Target.Reference.Resource),
                _ => false
            });
        }
    }
}
