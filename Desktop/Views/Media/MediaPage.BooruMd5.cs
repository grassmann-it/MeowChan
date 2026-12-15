using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.MediaActions;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Http;
using MeowChan.Storage;

namespace MeowChan;

public sealed partial class MediaPage
{
    private Task<string?> ReadMediaMenuMd5Async(MediaLibraryEntry entry, CancellationToken token) => Task.Run(async () =>
    {
        MediaAssetReference? asset = await MediaSourceMenu.ReadAssetAsync(entry, OpenManifestAsync, token).ConfigureAwait(false);
        if (MediaSourceMenu.Md5(asset) is { } digest) return digest;
        return entry.Presence == MediaLibraryPresence.Missing
            ? MediaSourceMenu.Md5(null, await ReadMediaAttachmentAsync(entry, token).ConfigureAwait(false)) : null;
    }, token);

    private static bool IsMd5Original(MediaLibraryEntry entry) =>
        entry is { Presence: MediaLibraryPresence.Present, Variant: "original", Directory: not null, AssetId: not null };

    private async Task<string?> ReadBatchMd5Async(MediaLibraryEntry entry, CancellationToken token)
    {
        if (entry is not { Directory: { } directory, AssetId: not null }) return null;
        try
        {
            MediaAssetSnapshot manifest = await _openManifest(directory, token).ConfigureAwait(false);
            if (MediaTileThumbnails.Matching(manifest, entry) is not { } asset) return null;
            using IntegrityReadMeter.Scope? readBudget = MeasureBackgroundReads?.Invoke();
            await using Stream stream = await manifest.OpenVerifiedReadAsync(asset.AssetId, token).ConfigureAwait(false);
            if (MediaSourceMenu.Md5(asset) is { } md5) return md5;
            // MD5 is the provider's exact-file search key. The manifest read above verifies the file with SHA-256.
            return Convert.ToBase64String(await HashBatchMd5Async(stream, token).ConfigureAwait(false));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return null;
        }
    }

    internal static async Task<byte[]> HashBatchMd5Async(Stream stream, CancellationToken token)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        SourceCounters? counters = stream is FileStream ? TransferMeter.For(TransferMeter.LocalKey) : null;
        BandwidthLimiter? readLimit = IntegrityReadMeter.ReadLimit;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        long total = 0;
        try
        {
            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, 64 * 1024), token).ConfigureAwait(false);
                if (read == 0) break;
                if (counters != null) Interlocked.Add(ref counters.DiskRead, read);
                total += read;
                hash.AppendData(buffer, 0, read);
                if (readLimit != null) await readLimit.ThrottleAsync(read, token).ConfigureAwait(false);
            }
            return hash.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            if (stream is FileStream file) PageCacheAdvice.ReleaseRead(file);
            IntegrityReadMeter.Add(total);
        }
    }

    private void AddMd5BatchItems(List<Control> items, MediaMenuSession session, IReadOnlyList<MediaLibraryEntry> selection,
        Func<Func<Task>, Task> run, bool includeAll = true)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow { CanOfferMd5Batch: true } window || _filterOptions is not { } options) return;
        long revision = _filterOptionsRevision;
        bool Current() => _filterOptions != null && revision == _filterOptionsRevision && window.CanOfferMd5Batch;
        void Add(string key, Func<Task<IReadOnlyList<MediaLibraryEntry>>> originals)
        {
            items.Add(MediaMenuBuilder.ContextItem(session, key, async () =>
            {
                if (!Current()) return;
                IReadOnlyList<MediaLibraryEntry> entries = await originals();
                if (Current() && session.IsCurrent) await window.OpenMd5BatchAsync(entries, ReadBatchMd5Async, _lifetime);
            }, Current, run, icon: "search"));
        }

        if (selection.Any(IsMd5Original))
            Add("booru.md5.batch.selected", () => Task.Run<IReadOnlyList<MediaLibraryEntry>>(
                () => selection.Where(IsMd5Original).ToArray(), _lifetime));
        if (includeAll && options.Md5Originals.Count > 0)
            Add("booru.md5.batch.all", () => Task.FromResult(_filterOptions!.Md5Originals));
    }
}
