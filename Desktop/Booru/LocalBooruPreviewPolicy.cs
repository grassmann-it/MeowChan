using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.Desktop.Booru;

/// <summary>Presentation of local Booru previews through the existing local rating ceiling.</summary>
internal sealed class LocalBooruPreviewPolicy
{
    private readonly BooruWorkspaceContent _content;
    private readonly BooruContentProfileSnapshot _snapshot;
    private readonly Lazy<BooruCatalogSnapshot?> _catalog;
    private readonly Func<BooruCatalogSnapshot?> _readCatalog;
    private volatile BooruCatalogSnapshot? _publishedCatalog;
    private readonly BooruCatalogStore? _catalogStore;
    private readonly long _ratingRevision;
    private readonly ProfileLease? _profile;
    private readonly long _profileGeneration;

    internal LocalBooruPreviewPolicy(BooruWorkspaceContent content, Func<BooruCatalogSnapshot?> readCatalog,
        BooruCatalogStore? catalogStore = null, ProfileLease? profile = null)
    {
        _content = content;
        _snapshot = content.Snapshot;
        _readCatalog = readCatalog;
        _catalog = new(ReadCatalog);
        _catalogStore = catalogStore;
        _ratingRevision = catalogStore?.LocalRatingRevision ?? 0;
        _profile = profile;
        _profileGeneration = profile == null ? 0 : BooruContentProfileStore.WriteGeneration(profile);
    }

    private BooruCatalogSnapshot? ReadCatalog()
    {
        try { return _readCatalog(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        { return null; }
    }

    internal Task PrepareAsync() => Task.Run(() =>
    {
        if (!IsCurrent) return;
        BooruCatalogSnapshot? catalog = ReadCatalog();
        if (catalog?.SourceStore is { } store)
        {
            HashSet<(string Source, string Instance)> scopes = new();
            foreach (BooruPostRecord post in catalog.Posts)
            {
                BooruPostKey key = post.Identity;
                if (scopes.Add((key.SourceId, key.InstanceId))) _ = store.NeedsContentConfirmation(key);
            }
        }
        if (IsCurrent) _publishedCatalog = catalog;
    });

    internal BooruPostClaim? PublishedPost(BooruPostKey identity)
    {
        if (!IsCurrent || _publishedCatalog is not { } catalog
            || catalog.TryGetPost(identity)?.Post is not { } claim) return null;
        // A catalog snapshot's usual check may load pending-content fences. On the UI
        // a missing or revoked in-memory decision is withheld until the worker has checked it.
        bool unconfirmed = catalog.SourceStore is { } store
            && (store.LocalRatingRevision != catalog.ContentRevision || !store.IsContentKnownClear(identity));
        var pending = catalog.SourceStore?.ObservationsInProgress(identity);
        return BooruContentFilter.Check(claim, _snapshot.Filter, unconfirmed, inProgress: pending).IsAllowed
            && (catalog.PresentationFilter == null || BooruContentFilter.Check(claim, catalog.PresentationFilter, unconfirmed, inProgress: pending).IsAllowed)
            && IsCurrent ? claim : null;
    }

    internal BooruPreviewTreatment For(BooruPostKey? identity, bool publishedOnly = false)
    {
        if (identity is not { } key) return BooruPreviewTreatment.Show;
        if (!key.IsValid || !IsCurrent) return BooruPreviewTreatment.Hide;
        if (publishedOnly)
            return PublishedPost(key) is { } published
                ? _content.PreviewTreatmentForAllowed(published.Rating != BooruPostClaimRating.General)
                : BooruPreviewTreatment.Hide;

        var catalog = _catalog.Value;
        if (catalog?.TryGetPost(key)?.Post is not { } claim
            || !catalog.CheckContent(claim, _snapshot.Filter).IsAllowed || !IsCurrent) return BooruPreviewTreatment.Hide;
        return _content.PreviewTreatmentForAllowed(claim.Rating != BooruPostClaimRating.General);
    }

    private bool IsCurrent => ReferenceEquals(_snapshot, _content.Snapshot)
        && (_catalogStore?.LocalRatingRevision ?? 0) == _ratingRevision
        && (_profile == null || _profile.IsHeld && BooruContentProfileStore.WriteGeneration(_profile) == _profileGeneration);

    internal BooruPreviewTreatment ForTile(MediaLibraryTile tile, bool publishedOnly = false)
    {
        BooruPreviewTreatment treatment = BooruPreviewTreatment.Show;
        foreach (MediaLibraryEntry occurrence in tile.Occurrences)
        {
            BooruPreviewTreatment next;
            if (occurrence.BooruPostId != null)
                next = occurrence.BooruIdentity is { } identity ? For(identity, publishedOnly) : BooruPreviewTreatment.Hide;
            else if (BooruMediaIdentity.IsProviderNamespace(occurrence.Thread))
                next = BooruMediaIdentity.TryGetPostKey(occurrence.Thread, out BooruPostKey post)
                    ? For(post, publishedOnly) : BooruPreviewTreatment.Hide;
            else continue;
            if (next == BooruPreviewTreatment.Hide) return next;
            if (next == BooruPreviewTreatment.Blur) treatment = next;
        }
        return treatment;
    }
}
