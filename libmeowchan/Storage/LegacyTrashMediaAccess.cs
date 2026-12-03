using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MeowChan.Downloader;

namespace MeowChan.Storage;

// A recorded source name stays reserved throughout physical mutation, recovery and a confirmed purge.
// Only a completed restore releases the name. The retained manifest continues to identify the original.
internal sealed class LegacyTrashMediaUnavailableException(string path) : FileNotFoundException(
    "This original is reserved by the media trash. Restore a parked original there. Its previous download location stays reserved after a purge.", path);

internal static class LegacyTrashMediaAccess
{
    internal static bool IsReserved(string? profileDirectory, string path) =>
        profileDirectory != null && LegacyTrashService.FindByOriginalPath(profileDirectory, Path.GetFullPath(path)) != null;

    internal static void RequireAvailable(string? profileDirectory, string path)
    {
        if (IsReserved(profileDirectory, path))
            throw new LegacyTrashMediaUnavailableException(path);
    }

    internal static string? ReservedDownloadPath(string? profileDirectory, DownloadItem item)
    {
        if (profileDirectory == null) return null;
        string target = Path.GetFullPath(item.DestinationPath);
        string directory = Path.GetDirectoryName(target)!;
        IReadOnlySet<string> reserved = LegacyTrashService.ReadReservedPaths(profileDirectory, directory);
        if (reserved.Contains(target)) return target;
        if (!string.IsNullOrWhiteSpace(item.LegacyPath))
        {
            string legacy = Path.GetFullPath(item.LegacyPath);
            if (reserved.Contains(legacy) || !string.Equals(directory, Path.GetDirectoryName(legacy), StringComparison.Ordinal)
                && LegacyTrashService.FindByOriginalPath(profileDirectory, legacy) != null) return legacy;
        }
        if (reserved.Count == 0) return null;
        // A conflict may have published this acquisition under a different physical name. Resolve the
        // actual bindings before enqueueing, without looking at or adopting files found on the volume.
        MediaAssetSnapshot manifest = MediaAssetReader.OpenAsync(directory, CancellationToken.None).GetAwaiter().GetResult();
        foreach (var reference in item.AttachmentReferences)
            if (manifest.FindAttachmentBinding(reference.RevisionKey) is { } binding
                && manifest.FindById(binding.AssetId) is { } asset && reserved.Contains(asset.Path)) return asset.Path;
        if (item.AttachmentReferences.Count != 0) return null;
        for (int offset = 0; offset < manifest.Count; offset += 500)
            foreach (var asset in manifest.GetPage(offset, 500))
                if (reserved.Contains(asset.Path) && asset.RequestedFileName == Path.GetFileName(target)
                    && MediaStore.MatchesLegacyRestore(item, asset)) return asset.Path;
        return null;
    }
}
