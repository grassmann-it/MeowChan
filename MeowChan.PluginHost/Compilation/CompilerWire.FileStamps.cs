using Microsoft.Win32.SafeHandles;

namespace MeowChan.PluginHost.Compilation;

internal static partial class CompilerWire
{
    internal static async Task<(byte[] Bytes, FileStamp Stamp)> ReadBoundedWithStampAsync(string path, int maximum,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SafeFileHandle handle = OpenRead(path);
        FileStamp before = FileStamp.OfExclusive(handle, path);
        byte[] bytes = await ReadBoundedAsync(handle, path, maximum, cancellationToken).ConfigureAwait(false);
        FileStamp after = FileStamp.OfExclusive(handle, path);
        return (bytes, before.Native && before == after && before.Length == bytes.Length ? before : default);
    }

    internal static async Task<(long Length, string Sha256, FileStamp Stamp)> HashBoundedWithStampAsync(string path, int maximum,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SafeFileHandle handle = OpenRead(path);
        FileStamp before = FileStamp.OfExclusive(handle, path);
        (long length, string sha256) = await HashBoundedAsync(handle, path, maximum, cancellationToken).ConfigureAwait(false);
        FileStamp after = FileStamp.OfExclusive(handle, path);
        return (length, sha256, before.Native && before == after && before.Length == length ? before : default);
    }
}
