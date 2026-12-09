using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Gallery;
using MeowChan.PluginHost.Http;
using MeowChan.Storage;

namespace MeowChan.Desktop.Booru;

internal interface IBooruPlaybackPort
{
    Task<BooruPlaybackDownload> LoadPlaybackAsync(BooruPostView post, long autoplayBytes, bool manual,
        long? confirmedLength, CancellationToken cancellationToken);
}

internal static class BooruPlaybackEntry
{
    internal static GalleryEntry Create(BooruPostView post, BooruPlaybackFile file)
    {
        string directory = Path.GetDirectoryName(file.Path)!;
        string name = Path.GetFileName(file.Path);
        var asset = new MediaAssetReference(post.PostId, post.PostId, "playback", name, file.Path, file.Length,
            file.Sha256, "", name, IsCurrent: true);
        var snapshot = new MediaAssetSnapshot(directory, MediaManifestStatus.Available, null, null, [asset]);
        return new(new(new ResourceId(post.SourceId, "playback:" + post.Identity.InstanceId, post.PostId),
            directory, asset.AssetId), snapshot, asset, null, null, Historical: false, Unassigned: true);
    }
}
