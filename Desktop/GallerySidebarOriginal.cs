using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal static class GallerySidebarOriginal
{
    internal static Task<Stream> OpenAsync(GalleryEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireManifestEntry(entry);
        VerifiedFileMemo memo = GalleryImageCache.Shared.VerifiedFiles;
        return OperatingSystem.IsWindows() ? OpenWindowsAsync(entry, memo, token)
            : entry.Manifest.OpenSessionVerifiedReadAsync(entry.Asset.AssetId, memo, token);
    }

    internal static Task<Stream> OpenBufferedAsync(GalleryEntry entry, long maximumBytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireManifestEntry(entry);
        return entry.Manifest.OpenBufferedVerifiedReadAsync(entry.Asset.AssetId, maximumBytes, token,
            GalleryImageCache.Shared.VerifiedFiles);
    }

    private static void RequireManifestEntry(GalleryEntry entry)
    {
        if (entry.Manifest.FindById(entry.Asset.AssetId) != entry.Asset)
            throw new InvalidDataException("The requested original does not belong to this manifest.");
    }

    private static async Task<Stream> OpenWindowsAsync(GalleryEntry entry, VerifiedFileMemo memo, CancellationToken token)
    {
        string path = entry.Asset.Path;
        // This regular-file handle denies writers and renames until the returned read handle is open.
        entry.Manifest.RequireReadableOriginal(path);
        using FileStream observation = RegularProfileFile.OpenRead(path);
        if (observation.Length != entry.Asset.Length) throw new InvalidDataException("The original changed length.");
        // On Windows timestamps alone can survive a same-length rewrite. Reuse the handle identity and
        // NTFS V2 / ReFS V3 change-journal sequence reader from RegularProfileFile.
        (RegularProfileFileIdentity Identity, long ChangeSequence)? stable =
            RegularProfileFile.TryGetStableWindowsHandleIdentity(observation, deniesWriters: true);
        if (stable is { } verified && memo.IsVerified(path, verified.Identity, entry.Asset.Sha256, verified.ChangeSequence))
        {
            entry.Manifest.RequireReadableOriginal(path);
            return RegularProfileFile.OpenRead(path);
        }
        Stream verifiedStream = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token).ConfigureAwait(false);
        if (stable is { } remembered) memo.Remember(path, remembered.Identity, entry.Asset.Sha256, remembered.ChangeSequence);
        return verifiedStream;
    }
}
