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
    private readonly Lazy<BooruCatalogSnapshot?> _catalog;
    private readonly BooruCatalogStore? _catalogStore;
    private readonly long _ratingRevision;

    internal LocalBooruPreviewPolicy(BooruWorkspaceContent content, Func<BooruCatalogSnapshot?> readCatalog,
        BooruCatalogStore? catalogStore = null)
    {
        _content = content;
        _snapshot = content.Snapshot;
        _catalog = new(readCatalog);
        _catalogStore = catalogStore;
        _ratingRevision = catalogStore?.LocalRatingRevision ?? 0;
    }

    internal BooruPreviewTreatment For(BooruPostKey? identity)
    {
        if (identity is not { } key) return BooruPreviewTreatment.Show;
        if (!key.IsValid || !IsCurrent) return BooruPreviewTreatment.Hide;
        var catalog = _catalog.Value;
        if (catalog?.TryGetPost(key)?.Post is not { } claim
            || !catalog.CheckContent(claim, _snapshot.Filter).IsAllowed || !IsCurrent) return BooruPreviewTreatment.Hide;
        return _content.PreviewTreatmentForAllowed(claim.Rating != BooruPostClaimRating.General);
    }

    private bool IsCurrent => ReferenceEquals(_snapshot, _content.Snapshot)
        && (_catalogStore?.LocalRatingRevision ?? 0) == _ratingRevision;

    internal BooruPreviewTreatment ForTile(MediaLibraryTile tile)
    {
        BooruPreviewTreatment treatment = BooruPreviewTreatment.Show;
        foreach (MediaLibraryEntry occurrence in tile.Occurrences)
        {
            BooruPreviewTreatment next;
            if (occurrence.BooruPostId != null)
                next = occurrence.BooruIdentity is { } identity ? For(identity) : BooruPreviewTreatment.Hide;
            else if (BooruMediaIdentity.IsProviderNamespace(occurrence.Thread))
                next = BooruMediaIdentity.TryGetPostKey(occurrence.Thread, out BooruPostKey post)
                    ? For(post) : BooruPreviewTreatment.Hide;
            else continue;
            if (next == BooruPreviewTreatment.Hide) return next;
            if (next == BooruPreviewTreatment.Blur) treatment = next;
        }
        return treatment;
    }
}
