using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    private static async Task<RegularProfileFileIdentity?> ReadPublishedManifestProofAsync(string path, byte[] expected,
        CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return null;
        // Rename changes the USN. Do not bless a fresh USN on the strength of the file id,
        // size and mtime of a staging file whose writer has already closed.
        using FileStream? file = MediaReceiptFile.TryOpen(path);
        if (file == null || MediaReceiptFile.Capture(file) is not { } before || before.Size != expected.Length) return null;
        try
        {
            byte[] bytes = await ReadManifestBytesAsync(file, token).ConfigureAwait(false);
            return bytes.AsSpan().SequenceEqual(expected) && MediaReceiptFile.StillNames(path, file, before) ? before : null;
        }
        catch (IOException) { return null; }
    }

    private async Task<RegularProfileFileIdentity?> ReadPublishedOriginalProofAsync(string path, FileDigest expected, SourceCounters? counters)
    {
        try
        {
            FileDigest? measured = await FindSameContentAsync(path, expected, CancellationToken.None, counters,
                captureIdentity: true).ConfigureAwait(false);
            return measured?.ReceiptIdentity;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { return null; }
    }
}
