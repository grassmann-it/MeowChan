using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>Read-only access to an already published video poster. A miss never enters the poster generator.</summary>
internal sealed record SavedPhotoPoster(string FilePath, RegularProfileFileIdentity Identity)
{
    internal static string CacheDirectory(string profile) => Path.Combine(profile, "cache", VideoPosterCache.DirectoryName);

    internal static bool HasCacheDirectory(string profile) => Directory.Exists(CacheDirectory(profile));

    internal static SavedPhotoPoster? Probe(string profile, string videoSha)
    {
        // Callers supply a validated, normalized SHA, never an asset-supplied filename.
        string path = Path.Combine(CacheDirectory(profile), videoSha + ".png");
        return ReadIdentity(path) is { Size: > 0 and <= VideoPosterCache.MaximumPngBytes } identity
            ? new(path, identity) : null;
    }

    internal bool IsCurrent => ReadIdentity(FilePath) == Identity;

    private static RegularProfileFileIdentity? ReadIdentity(string path)
    {
        string directory = Path.GetDirectoryName(path)!;
        try
        {
            if (!RegularProfileFile.TryGetEntryAttributes(path, out FileAttributes attributes)
                || (attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0
                || FolderSources.FolderSourceEntries.NeedsRecall(attributes)
                || ProfileDirectoryIdentity.TryCapture(Path.GetDirectoryName(directory)!) == null
                || ProfileDirectoryIdentity.TryCapture(directory) == null) return null;
            return RegularProfileFile.TryGetIdentity(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal FileStream Open()
    {
        string directory = Path.GetDirectoryName(FilePath)!;
        if (!IsCurrent) throw new IOException("The saved video poster changed.");
        using var parent = ProfileDirectoryIdentity.Capture(directory).OpenMatchingDirectory(directory);
        FileStream file = RegularProfileFile.OpenReadRelative(parent, Path.GetFileName(FilePath), allowRecall: false, bufferSize: 1);
        if (RegularProfileFile.TryGetIdentity(file) == Identity && IsCurrent) return file;
        file.Dispose();
        throw new IOException("The saved video poster changed.");
    }

    internal async Task<byte[]> ReadAsync(FileStream file, Func<int, CancellationToken, Task> reserve, CancellationToken token)
    {
        byte[] bytes = GC.AllocateUninitializedArray<byte>(checked((int)Identity.Size));
        using BudgetedMediaReadStream input = new(file, reserve, token);
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (RegularProfileFile.TryGetIdentity(file) != Identity || !IsCurrent)
            throw new IOException("The saved video poster changed during the read.");
        return bytes;
    }
}
