using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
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
        private LocalBooruPreviewPolicy? _preparedBooruPreviewPolicy;
        private LocalPreviewPolicy? _localPreviewPolicy;
        private IDisposable? _localPreviewAttachment;
        private bool _localPreviewConfigured;

        internal Func<BooruContentProfileSnapshot>? ReadContentProfile { get; set; }
        internal Func<BooruContentProfileSnapshot>? ReadPublishedContentProfile { get; set; }
        internal Func<MediaLibraryTile, CancellationToken, Task<Bitmap?>>? TileThumbnailDecoder { get; set; }

        private bool HasLocalPreviewSessionItem => _localPreviewPolicy?.Scope.IsConfigured(LocalPreviewArea.Media) == true;

        private MenuItem? CreateLocalPreviewSessionItem()
        {
            if (_localPreviewPolicy?.CreateSessionMenuItem() is not { } item) return null;
            AutomationProperties.SetAutomationId(item, "mediaPrivacy.session");
            return item;
        }

        internal void AttachLocalPreviewPrivacy(LocalPreviewScope? scope)
        {
            if (scope is null || _localPreviewAttachment is not null || _lifetime.IsCancellationRequested) return;
            _localPreviewPolicy = scope.For(LocalPreviewArea.Media);
            _localPreviewAttachment = _localPreviewPolicy.AttachTo(this);
            scope.Changed += RefreshLocalPreviewPrivacy;
            RefreshLocalPreviewPrivacy();
        }

        private void DetachLocalPreviewPrivacy()
        {
            if (_localPreviewPolicy is not { } policy) return;
            policy.Scope.Changed -= RefreshLocalPreviewPrivacy;
            _localPreviewPolicy = null;
            _localPreviewAttachment?.Dispose();
            _localPreviewAttachment = null;
            _localPreviewConfigured = false;
        }

        private void RefreshLocalPreviewPrivacy()
        {
            if (_lifetime.IsCancellationRequested) return;
            bool configured = HasLocalPreviewSessionItem;
            if (!configured && !_localPreviewConfigured) return;
            _localPreviewConfigured = configured;
            _tileHoverPreview.Clear();
            if (_more.Flyout?.IsOpen == true) _more.Flyout.Hide();
            RefreshWorkView();
            foreach (Control container in _grid.GetRealizedContainers())
                if (container is ContentControl { Presenter.Child: MediaLibraryTileView tile })
                    tile.RefreshLocalPreviewPrivacy();
        }

        private BooruPreviewTreatment BooruPreviewTreatmentForTile(MediaLibraryTile tile) =>
            // A prepared policy reads preview privacy live and rejects changed profile revisions or catalog ratings itself.
            (_preparedBooruPreviewPolicy ?? _booruPreviewPolicy)?.ForTile(tile, publishedOnly: true) ?? BooruPreviewTreatment.Show;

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
                try { await policy.PrepareAsync(); }
                finally
                {
                    if (ReferenceEquals(policy, _preparingBooruPolicy)) _preparingBooruPolicy = null;
                }
                if (!_lifetime.IsCancellationRequested && ReferenceEquals(policy, _booruPreviewPolicy))
                {
                    _preparedBooruPreviewPolicy = policy;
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
            RevokeProviderOccurrences();
            if (_providerEntries > 0)
            {
                _presentIndex = null;
                _filterAdd.Close();
                _sourceFilter.IsDropDownOpen = _boardFilter.IsDropDownOpen = false;
                InvalidateFilterOptions();
                ClearQueryHint();
                InvalidateSharedMediaMenu();
                _tagCounting?.Cancel();
                _tagCounting = null;
                TagCounts = null;
                _tagSidebar.SetCounts(null, counting: false);
            }
            RevokeSelectionComparisonForContentBoundary();
            RevokeContactSheetForContentBoundary();
            if (_activeAlbumDialog?.HasOnlyLocalDraft != true) _albumLifetime?.Cancel();
            DismissQueueAsk();
            DismissStampAsk();
            _mediaStampWrite?.Cancel();
            _selectionTagPopover?.Close(QuickTagPopoverCloseReason.Stale);
            _selectionTag?.CloseForLifetime();
            _selectionTableDialog?.Close();
            if (_providerEntries > 0)
            {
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

        private static bool IsProviderThumbnail(MediaLibraryEntry entry) =>
            entry.BooruPostId != null || BooruMediaIdentity.IsProviderNamespace(entry.Thread);

        private bool? AllowsThumbnail(MediaLibraryTile tile, bool waitForProfile)
        {
            if (_lifetime.IsCancellationRequested) return false;
            if (!tile.Occurrences.Any(IsProviderThumbnail)) return true;
            // The shell binds the saved profile reader directly to its session. The dispatcher can check the
            // prepared policy under that lease without waiting for a writer or reading the catalog on the UI thread.
            try
            {
                if (ReadContentProfile?.Target is DesktopSessionHost host)
                    return waitForProfile ? host.ReadMediaPreviewPermission(CheckSavedProfile)
                        : host.TryReadMediaPreviewPermission(() => BooruPreviewTreatmentForTile(tile) != BooruPreviewTreatment.Hide);
                if (!waitForProfile && ReadPublishedContentProfile != null)
                    return BooruPreviewTreatmentForTile(tile) != BooruPreviewTreatment.Hide;
                return CheckSavedProfile();
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
            { return false; }

            bool CheckSavedProfile()
            {
                if (_lifetime.IsCancellationRequested || BooruPreviewTreatmentForTile(tile) == BooruPreviewTreatment.Hide) return false;
                MediaContentBoundary boundary = new(ReadContentProfile?.Invoke()?.Filter, ReadBooruCatalog);
                return tile.Occurrences.All(entry => !IsProviderThumbnail(entry)
                    || BooruMediaIdentity.TryGetPostKey(entry.Thread, out _) && boundary.Allows(entry));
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

        internal bool ReadMediaPreviewPermission(Func<bool> check) => _profileLease.RunExclusive(check);

        internal bool? TryReadMediaPreviewPermission(Func<bool> check) =>
            _profileLease.TryRunExclusive(check, out bool allowed) ? allowed : null;

        internal bool InspectorProfileHeld => _profileLease.IsHeld;
        internal long InspectorProfileGeneration => BooruContentProfileStore.WriteGeneration(_profileLease);

        internal BooruPreviewTreatment ReadInspectorBooruTreatment(ResourceId thread,
            BooruContentProfileSnapshot? published, bool privacy, CancellationToken token) =>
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
                    || (published != null && !ReferenceEquals(profile, published) && !catalog.CheckContent(claim, published.Filter).IsAllowed))
                    return BooruPreviewTreatment.Hide;

                BooruPreviewTreatment treatment = claim.Rating == BooruPostClaimRating.General
                    ? BooruPreviewTreatment.Show : (published ?? profile).Settings.SensitivePreviewTreatment;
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
