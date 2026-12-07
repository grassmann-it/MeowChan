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
        internal Func<BooruContentProfileSnapshot>? ReadPublishedContentProfile { get; set; }
        internal Func<MediaLibraryTile, CancellationToken, Task<Bitmap?>>? TileThumbnailDecoder { get; set; }

        private BooruPreviewTreatment BooruPreviewTreatmentForTile(MediaLibraryTile tile) =>
            _booruPreviewPolicy?.ForTile(tile, publishedOnly: true) ?? BooruPreviewTreatment.Show;

        internal void SetBooruPreviewPolicy(LocalBooruPreviewPolicy policy)
        {
            _tileHoverPreview.Clear();
            RevokeContactSheetForContentBoundary();
            _booruPreviewPolicy = policy;
            RefreshBooruPreviewTiles();
            PrepareBooruPreviews();
        }

        private LocalBooruPreviewPolicy? _preparingBooruPolicy;

        private void PrepareBooruPreviews()
        {
            if (_providerEntries == 0 || _booruPreviewPolicy is not { } policy
                || ReferenceEquals(policy, _preparingBooruPolicy)) return;
            _preparingBooruPolicy = policy;
            OpenActions.Start(async () =>
            {
                await policy.PrepareAsync();
                if (!_lifetime.IsCancellationRequested && ReferenceEquals(policy, _booruPreviewPolicy))
                {
                    _preparingBooruPolicy = null;
                    RefreshBooruPreviewTiles();
                }
            }, "media.preview.prepare");
        }

        private void RefreshBooruPreviewTiles()
        {
            foreach (Avalonia.Controls.Control container in _grid.GetRealizedContainers())
                if (container is Avalonia.Controls.ContentControl { Presenter.Child: Desktop.MediaLibraryTileView tile })
                    tile.RefreshThumbnailTreatment();
            RefreshPanelBooruTreatment();
        }

        internal void RefreshContentBoundary(bool localRatingsChanged = false)
        {
            if (_lifetime.IsCancellationRequested) return;
            BooruContentProfileSnapshot? profile = (ReadPublishedContentProfile ?? ReadContentProfile)?.Invoke();
            if (MediaContentBoundary.SameRules(_contentProfile, profile) && !localRatingsChanged) return;
            _tileHoverPreview.Clear();
            _contentProfile = profile;
            _booruMenuCatalog = null;
            _stampBoundaryVersion++;
            RevokeSelectionComparisonForContentBoundary();
            RevokeContactSheetForContentBoundary();
            if (_occurrences is { HasProviderEntries: true }) _occurrences.Close();
            if (_activeAlbumDialog?.HasOnlyLocalDraft != true) _albumLifetime?.Cancel();
            DismissStampAsk();
            _mediaStampWrite?.Cancel();
            _selectionTagPopover?.Close(QuickTagPopoverCloseReason.Stale);
            _selectionTag?.CloseForLifetime();
            _selectionTableDialog?.Close();
            _presentIndex = null;
            // Source and board choices carry provider identities; rebuild them for the new boundary before they are read.
            _optionsFor = null;
            if (_providerEntries > 0)
            {
                RenderSourceOptions();
                _sourceTagCache.Clear();
                _sourceArtistCache.Clear();
                InvalidateSizeOverview();
                RefreshAudioProbeForContentBoundary();
                Present(keepView: true, boundaryChanged: true);
            }
        }

        private MediaContentBoundary? ContentBoundaryForPresentation() =>
            _providerEntries > 0
                ? new(_contentProfile?.Filter, ReadBooruCatalog)
                : null;

        /// <summary>The index rows whose provider sources, boards and post IDs may be offered by filters and search suggestions.</summary>
        private IReadOnlyList<MediaLibraryEntry> BoundaryVisibleEntries(IReadOnlyList<MediaLibraryEntry> entries)
        {
            if (_providerEntries == 0) return entries;
            if (_presentIndex is { NeedsBoundaryRead: false } index && ReferenceEquals(index.Snapshot.Entries, entries))
                return index.Visible.Entries;
            // Presentation has not admitted this revision yet. Provider identities stay hidden until it does.
            return entries.Where(entry => !IsProviderThumbnail(entry)).ToArray();
        }

        private static bool IsProviderThumbnail(MediaLibraryEntry entry) =>
            entry.BooruPostId != null || BooruMediaIdentity.IsProviderNamespace(entry.Thread);

        private bool? AllowsThumbnail(MediaLibraryTile tile, bool waitForProfile)
        {
            if (_lifetime.IsCancellationRequested) return false;
            if (!tile.Occurrences.Any(IsProviderThumbnail)) return true;
            if (!waitForProfile && ReadPublishedContentProfile != null)
                return BooruPreviewTreatmentForTile(tile) != BooruPreviewTreatment.Hide;
            return Check();

            bool Check()
            {
                if (!waitForProfile && BooruPreviewTreatmentForTile(tile) == BooruPreviewTreatment.Hide) return false;
                MediaContentBoundary boundary = new(ReadContentProfile?.Invoke()?.Filter, ReadBooruCatalog);
                return tile.Occurrences.All(entry => !BooruMediaIdentity.IsProviderNamespace(entry.Thread)
                    ? boundary.Allows(entry)
                    : BooruMediaIdentity.TryGetPostKey(entry.Thread, out BooruPostKey post)
                        && boundary.ReasonFor(post) == BooruContentReason.Allowed && boundary.Allows(entry));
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
            new(LocalMediaContent, ReadBooruCatalog, LocalMediaCatalog, _profileLease);
        internal BooruContentProfileSnapshot ReadLocalMediaContentProfile() => new BooruContentProfileStore(_profileLease).Load();

        internal MediaContentBoundary ReadLocalMediaBoundary() =>
            new(ReadLocalMediaContentProfile().Filter, ReadBooruCatalog);

        internal bool InspectorProfileHeld => _profileLease.IsHeld;
        internal long InspectorProfileGeneration => BooruContentProfileStore.WriteGeneration(_profileLease);

        internal BooruPreviewTreatment ReadInspectorBooruTreatment(ResourceId thread,
            BooruContentProfileSnapshot published, bool privacy, CancellationToken token) =>
            _profileLease.RunExclusive(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!BooruMediaIdentity.TryGetPostKey(thread, out BooruPostKey post)
                    || LocalMediaCatalog is not { } store)
                    return BooruPreviewTreatment.Hide;

                BooruContentProfileSnapshot profile = ReadLocalMediaContentProfile();
                Interlocked.Increment(ref _booruCatalogReads);
                BooruCatalogSnapshot catalog = store.Read();
                if (catalog.TryGetPost(post)?.Post is not { } claim
                    || !catalog.CheckContent(claim, profile.Filter).IsAllowed
                    || (!ReferenceEquals(profile, published) && !catalog.CheckContent(claim, published.Filter).IsAllowed))
                    return BooruPreviewTreatment.Hide;

                BooruPreviewTreatment treatment = claim.Rating == BooruPostClaimRating.General
                    ? BooruPreviewTreatment.Show : published.Settings.SensitivePreviewTreatment;
                return privacy && treatment == BooruPreviewTreatment.Show ? BooruPreviewTreatment.Blur : treatment;
            });

        internal bool AllowsLocalMediaThread(ResourceId thread) =>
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
