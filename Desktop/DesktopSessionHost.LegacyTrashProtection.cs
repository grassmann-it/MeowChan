using System;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    // Called under the profile lease with a freshly resolved owner and manifest.
    private void RequireUnprotectedLegacyTrash(MediaLibraryEntry occurrence, LegacyTrashSelection selection,
        CancellationToken token)
    {
        if (MediaRejectStore.KeyOf(occurrence) is not { } key || MediaAlbumMemberKey.BytesOf(occurrence) is not { } member
            || selection.LocalTagObservation is not { } local)
            throw LegacyTrashSelection.Unavailable();

        bool Matches(FavoriteAssetKey stored) => stored.Thread == key.Thread && stored.MediaIdentifier == key.MediaIdentifier
            && stored.Variant == key.Variant && string.Equals(stored.Sha256, key.Sha256, StringComparison.OrdinalIgnoreCase);

        try
        {
            var favorites = ReadTrashProtection("media-favorites.json", ProfileStoreLimits.FavoriteFileCeilingBytes,
                FavoriteStore.ReadProtectionEntries, token);
            var ratings = ReadTrashProtection("media-ratings.json", ProfileStoreLimits.FavoriteFileCeilingBytes,
                bytes => MediaRatingStore.ReadCleanupIndexes(bytes).Ratings, token);
            var tags = ReadTrashProtection(PrivateTagStore.FileName, PrivateTagStore.MaximumBytes,
                PrivateTagStore.ReadProtectionSnapshot, token);
            var albums = ReadTrashProtection(MediaAlbumStore.FileName, MediaAlbumStore.MaximumFileBytes,
                MediaAlbumStore.ReadCleanupMembers, token, hasBackup: false);

            if (favorites?.Any(item => Matches(item.Key)) == true || ratings?.Any(item => Matches(item.Key)) == true
                || albums?.Contains(member) == true)
                throw LegacyTrashSelection.Unavailable();

            if (tags != null)
            {
                var registration = tags.ResolveLocal(local);
                if (registration.State == LocalMediaResolutionState.Conflict
                    || registration.Target is { } target && tags.TagsOf(target).Count != 0
                    || tags.MediaAssignments.Any(item => item.Target.Reference.Resource == key.Thread
                        && item.Target.MediaId == key.MediaIdentifier && item.Target.Variant == key.Variant
                        && item.Target.Sha256 == key.Sha256))
                    throw LegacyTrashSelection.Unavailable();
            }
        }
        catch (Exception error) when (CleanupEvidenceError(error))
        {
            // Diagnostics must not expose the selected media or private store values.
            throw LegacyTrashSelection.Unavailable();
        }
    }

    private T? ReadTrashProtection<T>(string name, int maximumBytes, Func<byte[], T> parse, CancellationToken token,
        bool hasBackup = true) where T : class
    {
        byte[]? primary = ReadCleanupOptionalFile(name, maximumBytes, token);
        byte[]? backup = ReadCleanupOptionalFile(name + ".bak", maximumBytes, token);
        if (backup != null)
        {
            if (primary == null || !hasBackup) throw new InvalidDataException("A protection index requires recovery.");
            _ = parse(backup);
        }
        return primary == null ? null : parse(primary);
    }
}
