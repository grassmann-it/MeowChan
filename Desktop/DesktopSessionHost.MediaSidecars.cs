using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Booru;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Ratings;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    internal bool AllowsMediaSidecar(ResourceId thread)
    {
        if (!BooruMediaIdentity.IsBooruThread(thread)) return true;
        return BooruMediaIdentity.TryGetPostKey(thread, out BooruPostKey post)
            && AllowsLocalMediaThread(thread)
            && CreateLocalBooruPreviewPolicy().For(post) == BooruPreviewTreatment.Show;
    }

    internal void PublishFavoriteOriginal(FavoriteExportAsset item, Action? publish)
    {
        if (!BooruMediaIdentity.IsBooruThread(item.Key.Thread))
        {
            publish?.Invoke();
            return;
        }

        // Keep the live profile and catalog check together with a final rename or the start of a fallback write.
        _profileLease.RunExclusive(() =>
        {
            if (!AllowsMediaSidecar(item.Key.Thread))
                throw new InvalidDataException("This medium is outside the current content boundary.");
            publish?.Invoke();
            return true;
        });
    }

    internal (IReadOnlyDictionary<FavoriteAssetKey, int> Ratings, IReadOnlyDictionary<FavoriteAssetKey, string> Labels) ReadSidecarExportRatings()
    {
        var (ratings, labels) = new MediaRatingStore(ProfileDirectory, _profileLease).ReadIndexes();
        return (ratings.ToDictionary(row => row.Key, row => row.Value), labels.ToDictionary(row => row.Key, row => row.Color));
    }

    internal (int? Rating, string? Color) ReadSidecarRating(FavoriteAssetKey key)
    {
        var (ratings, labels) = new MediaRatingStore(ProfileDirectory, _profileLease).ReadIndexes();
        return (ratings.FirstOrDefault(row => row.Key == key)?.Value, labels.FirstOrDefault(row => row.Key == key)?.Color);
    }

    internal async Task VerifySidecarTargetAsync(GalleryEntry entry, MediaTagSubject.Bound target, CancellationToken token)
    {
        if (!AllowsMediaSidecar(entry.Key.Thread)) throw new InvalidDataException("Media sidecar target is unavailable.");
        MediaAssetSnapshot manifest = await OpenMediaManifestAsync(entry.Manifest.Directory, token).ConfigureAwait(false);
        if (manifest.FindById(entry.Asset.AssetId) is not { } asset
            || asset.Length != entry.Asset.Length || asset.Sha256 != entry.Asset.Sha256
            || entry.Post is not { } post || entry.Attachment is not { } attachment
            || MediaAttachmentResolver.Resolve(manifest, entry.Key.Thread, post.PostId, attachment) is not { } binding
            || MediaTagSubjects.Of(entry with { Manifest = manifest, Asset = asset, AttachmentResolution = binding }) is not MediaTagSubject.Bound actual
            || actual != target)
            throw new InvalidDataException("Media sidecar target has changed.");
        await using Stream verified = await manifest.OpenVerifiedReadAsync(asset.AssetId, token).ConfigureAwait(false);
    }

    internal async Task<PrivateTagCommit> ImportSidecarTagsAsync(GalleryEntry entry, MediaTagSubject.Bound target,
        IReadOnlyList<string> names, long expectedRevision, CancellationToken token)
    {
        await VerifySidecarTargetAsync(entry, target, token).ConfigureAwait(false);
        return await DefineAndSetMediaSubjectTagBatchAsync(names, [target], expectedRevision, token,
            _ => AllowsMediaSidecar(entry.Key.Thread)).ConfigureAwait(false);
    }

    internal Task<bool> ImportSidecarRatingsAsync(GalleryEntry entry, MediaTagSubject.Bound target,
        (int? Rating, string? Color) expected, (int? Rating, string? Color) selected, CancellationToken token) =>
        RunInteractiveAsync(nameof(ImportSidecarRatingsAsync), "selected original",
            async () =>
            {
                await _commands.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    EnsureReady();
                    await VerifySidecarTargetAsync(entry, target, token).ConfigureAwait(false);
                    bool applied;
                    lock (_ratingsSync)
                    {
                        LoadMediaRatingsIfNeeded();
                        applied = _profileLease.RunExclusive(() =>
                        {
                            if (!AllowsMediaSidecar(entry.Key.Thread)) throw new InvalidDataException("Media sidecar target is unavailable.");
                            return _ratingsStore!.TryApplySidecar(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset), expected, selected, token);
                        });
                        if (applied) PublishMediaRatingIndexes(_ratingsStore!);
                    }
                    if (applied) SignalChanged();
                    return applied;
                }
                finally { _commands.Release(); }
            });
}
