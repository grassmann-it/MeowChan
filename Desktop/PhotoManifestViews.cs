using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>Raw local manifest views. A cache hit is evidence about the bytes, not permission to open an original.</summary>
internal sealed class PhotoManifestViews
{
    private sealed record View(string Name, RegularProfileFileIdentity Identity, MediaAssetSnapshot Snapshot);
    private readonly OrderedDictionary<string, View> _views = new(StringComparer.Ordinal);
    private long _bytes;
    private int _maxViews;
    private long _maxBytes;

    internal PhotoManifestViews(int maxViews = MediaManifestBudget.DefaultViews, long maxBytes = MediaManifestBudget.DefaultBytes)
    {
        _maxViews = ClampViews(maxViews);
        _maxBytes = ClampBytes(maxBytes);
    }

    internal int Count { get { lock (_views) return _views.Count; } }
    internal long TotalBytes { get { lock (_views) return _bytes; } }
    internal int MaxViews { get { lock (_views) return _maxViews; } }
    internal long MaxBytes { get { lock (_views) return _maxBytes; } }

    internal void Configure(int maxViews, long maxBytes)
    {
        int views = ClampViews(maxViews);
        long bytes = ClampBytes(maxBytes);
        lock (_views)
        {
            _maxViews = views;
            _maxBytes = bytes;
            EvictLocked();
        }
    }

    private static int ClampViews(int maxViews) =>
        Math.Clamp(maxViews, Config.PhotoHashManifestCacheViewsMinimum, Config.PhotoHashManifestCacheViewsMaximum);

    private static long ClampBytes(long maxBytes) =>
        Math.Clamp(maxBytes, Config.PhotoHashManifestCacheMiBMinimum * 1048576L, Config.PhotoHashManifestCacheMiBMaximum * 1048576L);

    internal static RegularProfileFileIdentity? Probe(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()
                && (!RegularProfileFile.TryGetEntryAttributes(path, out var attributes) || FolderSourceEntries.NeedsRecall(attributes)))
                return null;
            return RegularProfileFile.TryGetIdentity(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static bool IsMissing(string path)
    {
        try { return !RegularProfileFile.TryGetEntryAttributes(path, out _); }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsCurrent(string directory, View view) =>
        (view.Name == MediaStore.ManifestFileName
            || IsMissing(Path.Combine(directory, MediaStore.ManifestFileName)))
        && Probe(Path.Combine(directory, view.Name)) == view.Identity;

    internal async Task<MediaAssetSnapshot> ReadAsync(string directory, string profile, Func<Func<FileStream>, FileStream> guard,
        Action? parsing, CancellationToken token, Func<int, CancellationToken, Task> chargeRead)
    {
        string full = Path.GetFullPath(directory);
        token.ThrowIfCancellationRequested();
        bool physical = !VirtualMediaManifests.OwnsDirectory(full);
        View? cached = null;
        if (physical)
        {
            lock (_views) _views.TryGetValue(full, out cached);
            if (cached != null && IsCurrent(full, cached))
            {
                lock (_views)
                {
                    if (_views.TryGetValue(full, out View? current) && ReferenceEquals(current, cached))
                    {
                        _views.Remove(full);
                        _views.Add(full, cached);
                    }
                }
                return cached.Snapshot;
            }
            parsing?.Invoke();
        }

        string? name = null;
        RegularProfileFileIdentity identity = default;
        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenLocalForPhotoHashAsync(full, profile, token, guard,
            includeReservations: false, onManifestRead: (fileName, pinned) => (name, identity) = (fileName, pinned),
            chargeRead: chargeRead).ConfigureAwait(false);
        if (name != null) Store(full, name, identity, snapshot);
        return snapshot;
    }

    internal void StoreForTests(string directory, MediaAssetSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(snapshot);
        Store(Path.GetFullPath(directory), MediaStore.ManifestFileName, default, snapshot);
    }

    private void Store(string full, string name, RegularProfileFileIdentity identity, MediaAssetSnapshot snapshot)
    {
        View view = new(name, identity, snapshot);
        lock (_views)
        {
            if (_views.Remove(full, out View? replaced)) _bytes -= replaced.Snapshot.EstimatedBytes;
            _views.Add(full, view);
            _bytes += snapshot.EstimatedBytes;
            EvictLocked();
        }
    }

    private void EvictLocked()
    {
        // Keep even one large manifest: reparsing that manifest for every member is quadratic.
        while (_views.Count > _maxViews || (_views.Count > 1 && _bytes > _maxBytes))
        {
            _bytes -= _views.GetAt(0).Value.Snapshot.EstimatedBytes;
            _views.RemoveAt(0);
        }
    }

    internal void Clear()
    {
        lock (_views)
        {
            _views.Clear();
            _bytes = 0;
        }
    }
}
