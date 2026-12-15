using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using Serilog;

namespace MeowChan.Desktop;

/// <summary>
/// P-042: decoded image tiles persisted as small PNGs, so a later start shows the tiles of a large library without decoding the
/// originals again. A tile is stored atomically under the content (SHA-256 and length of the original), the decoder variant
/// (directory version) and the requested size; it is derived data and only ever used after the caller verified the current
/// original (<see cref="MediaAssetSnapshot.OpenSessionVerifiedReadAsync"/>): a deleted, replaced or blocked original never shows
/// its old tile, because the original check and the media gate run before the lookup. A damaged, truncated or oversized file is
/// deleted and decoded again. The directory is kept within the configured disk budget (Settings, Storage and limits), oldest use
/// first; a budget of 0 turns the cache off and removes its files. Originals are never touched.
/// </summary>
internal static class ImageTileDiskCache
{
    /// <summary>Directory name below the profile cache; the version changes when the decode of a tile changes.</summary>
    internal const string DirectoryName = "image-tiles-v1";
    /// <summary>Technical bounds of a stored tile (the decode boxes of tiles, lists and the reader strip are far smaller).</summary>
    internal const int MaximumTileWidth = 1024, MaximumTileHeight = 1024;
    internal const int MaximumPngBytes = 2 * 1024 * 1024;
    private const int MaximumTrackedDirectories = 32;
    private const string Extension = ".png";

    private static long _budgetBytes = (long)Config.ImageTileDiskCacheMiBDefault * 1024 * 1024;
    private static readonly object LedgerLock = new();
    private static readonly Dictionary<string, long> EstimatedBytes = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Cleared = new(StringComparer.Ordinal);

    /// <summary>The disk budget in bytes; 0 means off.</summary>
    internal static long BudgetBytes => Interlocked.Read(ref _budgetBytes);

    /// <summary>The configured budget in MiB (0 turns the cache off). A lower budget is applied at the next save.</summary>
    internal static void Configure(int mebibytes)
    {
        Interlocked.Exchange(ref _budgetBytes, Math.Max(0, (long)mebibytes) * 1024 * 1024);
        lock (LedgerLock) { EstimatedBytes.Clear(); Cleared.Clear(); }
    }

    /// <summary>The tile directory of the profile that owns <paramref name="manifest"/>.</summary>
    internal static string DirectoryFor(MediaAssetSnapshot manifest) => Path.GetFullPath(Path.Combine(
        manifest.ProfileDirectory ?? ProfileUpgrade.WorkingDirectoryFor(Config.GetConfigDirectory()), "cache", DirectoryName));

    /// <summary>
    /// The file of one tile: content hash, length and requested box. Null when the original has no usable hash or the box is not a
    /// tile size; such decodes are never persisted.
    /// </summary>
    internal static string? PathFor(string directory, MediaAssetReference asset, int maximumWidth, int maximumHeight)
    {
        if (asset.Sha256 is not { Length: 64 } sha || !sha.All(char.IsAsciiHexDigit) || asset.Length <= 0) return null;
        if (maximumWidth is <= 0 or > MaximumTileWidth || maximumHeight is <= 0 or > MaximumTileHeight) return null;
        return Path.Combine(directory, $"{sha.ToLowerInvariant()}-{asset.Length}-{maximumWidth}x{maximumHeight}{Extension}");
    }

    /// <summary>
    /// A stored tile that is complete, CRC-intact and within the bounds of its box, or null. No pixel decode happens here. Call it
    /// only after the original was verified. A file that fails the check is deleted unless it was replaced meanwhile.
    /// </summary>
    internal static async Task<byte[]?> ReadAsync(string path, int maximumWidth, int maximumHeight, CancellationToken token)
    {
        if (BudgetBytes == 0) return null;
        try
        {
            FileInfo file = new(path);
            if (!file.Exists) return null;
            long length = file.Length;
            DateTime written = file.LastWriteTimeUtc;
            if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && length is > 0 and <= MaximumPngBytes)
            {
                byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                GalleryDiskReadStream.Count(bytes.Length, lane: MediaReadLane.Image);
                if (IntegrityReadMeter.ReadLimit is { } limit)
                {
                    IntegrityReadMeter.Add(bytes.Length);
                    await limit.ThrottleAsync(bytes.Length, token).ConfigureAwait(false);
                }
                if (PreviewPngIntegrity.IsIntactStored(bytes, MaximumPngBytes, maximumWidth, maximumHeight))
                {
                    TouchIfStale(path, length, written);
                    return bytes;
                }
            }
            DeleteIfUnchanged(path, length, written);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The tile at <paramref name="path"/> decoded for display, or null when there is none (or it cannot be decoded; then it is
    /// deleted). Reads no original.
    /// </summary>
    internal static async Task<Bitmap?> TryLoadAsync(string path, int maximumWidth, int maximumHeight, CancellationToken token)
    {
        byte[]? png = await ReadAsync(path, maximumWidth, maximumHeight, token).ConfigureAwait(false);
        if (png == null) return null;
        try
        {
            using MemoryStream stream = new(png, writable: false);
            Bitmap bitmap = new(stream);
            if (token.IsCancellationRequested) { bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
            return bitmap;
        }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            TryDelete(path);
            return null;
        }
    }

    /// <summary>
    /// Persists a freshly decoded tile atomically (temporary file, then rename) and keeps the directory within the budget. Never
    /// fails the decode it belongs to: errors are logged and the tile stays memory-only.
    /// </summary>
    internal static void TrySave(string path, Bitmap bitmap)
    {
        if (BudgetBytes == 0) return;
        if (bitmap.PixelSize.Width > MaximumTileWidth || bitmap.PixelSize.Height > MaximumTileHeight) return;
        try
        {
            using MemoryStream encoded = new();
            bitmap.Save(encoded);
            if (encoded.TryGetBuffer(out ArraySegment<byte> png))
                Publish(path, png.AsSpan());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Could not keep an image tile on disk; it is decoded again next time.");
        }
    }

    /// <summary>Writes <paramref name="png"/> atomically and trims (tests and <see cref="TrySave"/>).</summary>
    internal static void Publish(string path, ReadOnlySpan<byte> png)
    {
        if (BudgetBytes == 0 || png.Length is 0 or > MaximumPngBytes) return;
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, ".tile-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temporary, png);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
        TrimAfterPublish(directory, path, png.Length);
    }

    /// <summary>
    /// With the cache turned off, removes the tiles of <paramref name="directory"/> (they would never be read).
    /// </summary>
    internal static void ClearIfDisabled(string directory)
    {
        if (BudgetBytes != 0) return;
        lock (LedgerLock)
        {
            if (Cleared.Contains(directory)) return;
            if (Cleared.Count >= MaximumTrackedDirectories) Cleared.Clear();
            Cleared.Add(directory);
        }
        Trim(directory, 0, protectedPath: null);
    }

    private static void TrimAfterPublish(string directory, string published, long length)
    {
        long budget = BudgetBytes;
        lock (LedgerLock)
        {
            if (EstimatedBytes.TryGetValue(directory, out long estimate))
            {
                estimate += length;
                EstimatedBytes[directory] = estimate;
                if (estimate <= budget) return;
            }
        }
        // Unknown or over budget: scan once and evict down to a low-water mark, so a full cache does not rescan on every save.
        long remaining = Trim(directory, budget - budget / 16, published);
        lock (LedgerLock)
        {
            if (EstimatedBytes.Count >= MaximumTrackedDirectories && !EstimatedBytes.ContainsKey(directory)) EstimatedBytes.Clear();
            EstimatedBytes[directory] = remaining;
        }
    }

    /// <summary>
    /// Evicts the least recently used tiles (by write time, refreshed at most once a day on hits) until at most
    /// <paramref name="targetBytes"/> remain, never <paramref name="protectedPath"/>. Returns the bytes that remain.
    /// </summary>
    internal static long Trim(string directory, long targetBytes, string? protectedPath)
    {
        List<(string Path, long Length, DateTime Written)> files = new();
        long bytes = 0;
        try
        {
            foreach (string candidate in Directory.EnumerateFiles(directory, "*" + Extension))
            {
                try
                {
                    FileInfo info = new(candidate);
                    files.Add((candidate, info.Length, info.LastWriteTimeUtc));
                    bytes += info.Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            DateTime cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (string temporary in Directory.EnumerateFiles(directory, ".tile-*.tmp"))
                try { if (File.GetLastWriteTimeUtc(temporary) < cutoff) File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        catch (DirectoryNotFoundException) { return 0; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return bytes; }

        targetBytes = Math.Max(0, targetBytes);
        if (bytes <= targetBytes) return bytes;
        foreach ((string candidate, long length, _) in files.OrderBy(file => file.Written).ThenBy(file => file.Path, StringComparer.Ordinal))
        {
            if (protectedPath != null && string.Equals(candidate, protectedPath, StringComparison.Ordinal)) continue;
            if (!TryDelete(candidate)) continue;
            bytes -= length;
            if (bytes <= targetBytes) break;
        }
        return bytes;
    }

    // Use the persisted timestamp to throttle metadata writes without retaining a history of tile paths in RAM.
    private static void TouchIfStale(string path, long length, DateTime written)
    {
        DateTime now = DateTime.UtcNow;
        if (written >= now.AddDays(-1)) return;
        try
        {
            FileInfo current = new(path);
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) == 0
                && current.Length == length && current.LastWriteTimeUtc == written)
                current.LastWriteTimeUtc = now;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void DeleteIfUnchanged(string path, long length, DateTime written)
    {
        try
        {
            FileInfo current = new(path);
            if (current.Exists && current.Length == length && current.LastWriteTimeUtc == written) File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
