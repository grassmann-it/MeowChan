using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    private static async Task<RegularProfileFileIdentity?> ReadPublishedManifestProofAsync(string path, string generation,
        long length, CancellationToken token)
    {
        // Rename changes the USN (and, on the usual Unix filesystems, the status-change time). Do not bless a fresh version on the
        // strength of the file id, size and mtime of a staging file whose writer has already closed.
        using FileStream? file = MediaReceiptFile.TryOpen(path);
        if (file == null || MediaReceiptFile.Capture(file) is not { } before || before.Size != length) return null;
        try
        {
            string measured = await HashManifestAsync(file, token).ConfigureAwait(false);
            return measured == generation && MediaReceiptFile.StillNames(path, file, before) ? before : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException) { return null; }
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
