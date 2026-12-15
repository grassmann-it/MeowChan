namespace MeowChan.Downloader;

using MeowChan.Persistence;

/// <summary>A configured download root and the filesystem observed when it was confirmed.</summary>
public sealed record DownloadRootBinding(string Path, string Volume)
{
    internal static DownloadRootBinding? Capture(string path)
    {
        string root = ProfileLease.NormalizeDirectory(path);
        return DownloadVolumeIdentity.Read(root, requireExistingDirectory: true) is { } volume
            ? new(root, volume) : null;
    }
}
