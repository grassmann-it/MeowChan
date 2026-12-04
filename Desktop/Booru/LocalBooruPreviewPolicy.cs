using System;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Booru;

/// <summary>Presentation of local Booru previews through the existing local rating ceiling.</summary>
internal sealed class LocalBooruPreviewPolicy
{
    private readonly BooruWorkspaceContent _content;
    private readonly BooruContentProfileSnapshot _snapshot;
    private readonly BooruContentFilter? _ratingFilter;
    private readonly Lazy<BooruCatalogSnapshot?> _catalog;
    private readonly BooruCatalogStore? _catalogStore;
    private readonly long _ratingRevision;

    internal LocalBooruPreviewPolicy(BooruWorkspaceContent content, Func<BooruCatalogSnapshot?> readCatalog,
        BooruCatalogStore? catalogStore = null)
    {
        _content = content;
        _snapshot = content.Snapshot;
        _ratingFilter = MediaContentBoundary.RatingFilter(_snapshot);
        _catalog = new(readCatalog);
        _catalogStore = catalogStore;
        _ratingRevision = catalogStore?.LocalRatingRevision ?? 0;
    }

    internal BooruPreviewTreatment For(BooruPostKey? identity)
    {
        if (identity is not { } key) return BooruPreviewTreatment.Show;
        if (!key.IsValid || !IsCurrent) return BooruPreviewTreatment.Hide;
        if (_ratingFilter is null) return _content.PreviewTreatmentForAllowed(sensitive: true);

        if (_catalogStore?.IsLocalRatingUnconfirmed(key) == true) return BooruPreviewTreatment.Hide;
        BooruPostClaim? claim = _catalog.Value?.TryGetPost(key)?.Post;
        if (claim is null || !_ratingFilter.Evaluate(claim).IsAllowed || !IsCurrent) return BooruPreviewTreatment.Hide;
        return _content.PreviewTreatmentForAllowed(claim.Rating != BooruPostClaimRating.General);
    }

    private bool IsCurrent => ReferenceEquals(_snapshot, _content.Snapshot)
        && (_catalogStore?.LocalRatingRevision ?? 0) == _ratingRevision;

    internal BooruPreviewTreatment ForTile(MediaLibraryTile tile)
    {
        BooruPreviewTreatment treatment = BooruPreviewTreatment.Show;
        foreach (MediaLibraryEntry occurrence in tile.Occurrences)
        {
            if (occurrence.BooruPostId is null) continue;
            BooruPreviewTreatment next = occurrence.BooruIdentity is { } identity ? For(identity) : BooruPreviewTreatment.Hide;
            if (next == BooruPreviewTreatment.Hide) return next;
            if (next == BooruPreviewTreatment.Blur) treatment = next;
        }
        return treatment;
    }
}
