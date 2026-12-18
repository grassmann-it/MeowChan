using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

// Sound property of videos for the "Ton" filter. Whether a video has sound is read once per file from its
// container headers in the background (never on the UI thread), kept in cache/media-audio-v1.json and
// shown as a hint. A video whose sound is not known yet is shown for neither "mit Ton" nor "ohne Ton".
public sealed partial class MediaPage
{
    private readonly ComboBox _soundFilter = new() { Name = "MediaSoundFilter" };
    private readonly TextBlock _audioNote = new() { Name = "MediaAudioNote", TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false, Classes = { "muted" } };
    private MediaAudioMap _audio = MediaAudioMap.Empty;
    private MediaAudioScanProgress? _audioProgress;
    // The latest identity guards cache publication and queued UI updates (even after the worker finishes).
    private CancellationTokenSource? _audioScan;
    private readonly object _audioScanLock = new();
    private CancellationTokenSource? _activeAudioScan;
    private int _audioUnknown;

    /// <summary>Completes when the current background sound check has finished (or was cancelled).</summary>
    internal Task AudioScanTask { get; private set; } = Task.CompletedTask;
    internal MediaAudioMap AudioResults => _audio;
    internal int UncheckedVideos => _audioUnknown;
    // Called on the worker after results are merged, before they are reported to the UI or saved.
    internal Action<MediaAudioMap, MediaAudioScanProgress>? AudioScanProgressForTests { get; set; }

    private bool SoundFilterActive => HasField(MediaFilterField.Sound);

    private string? AudioCachePath
    {
        get
        {
            if (_cacheFile?.Path is { } cachePath)
                return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cachePath))!, MediaAudioCache.FileName);
            return ArchiveIndex is { } archive
                ? Path.Combine(Path.GetDirectoryName(archive.DatabasePath)!, "cache", MediaAudioCache.FileName)
                : null;
        }
    }

    internal Func<bool>? ShouldDeferAudioProbe { get; init; }

    internal void DeferAudioProbe()
    {
        lock (_audioScanLock)
        {
            _activeAudioScan?.Cancel();
            _audioScan = null;
        }
        _audioProgress = null;
        UpdateAudioNote();
    }

    private void RefreshAudioProbeForContentBoundary()
    {
        lock (_audioScanLock)
        {
            _activeAudioScan?.Cancel();
            _audioScan = null;
        }
        _audioProgress = null;
        UpdateAudioNote();
        if (_snapshot is { } snapshot && _providerEntries > 0)
            StartAudioProbe(snapshot, reconcileCache: true);
    }

    /// <summary>Starts (or restarts, for a newer index) the low-priority sound check of the videos in the index.</summary>
    private void StartAudioProbe(MediaLibrarySnapshot snapshot, bool reconcileCache = false)
    {
        // A superseded save/build or a hidden page with background work deferred cannot start a scan.
        if (!ReferenceEquals(_snapshot, snapshot) || ShouldDeferAudioProbe?.Invoke() == true) return;
        CancellationTokenSource scan;
        lock (_audioScanLock)
        {
            _activeAudioScan?.Cancel();
            if (_lifetime.IsCancellationRequested) return;
            scan = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
            _audioScan = _activeAudioScan = scan;
        }
        MediaAudioMap current = _audio;
        string? cachePath = AudioCachePath;
        bool checkBoundary = _providerEntries > 0;
        Func<BooruContentProfileSnapshot>? readProfile = checkBoundary ? ReadContentProfile : null;
        Func<BooruCatalogSnapshot?>? readCatalog = checkBoundary ? ReadBooruCatalog : null;
        // Asynchronous throughout: no thread is held while a manifest or a video file is opened.
        Task work = Task.Run(() => RunAudioScanAsync(snapshot, current, cachePath, scan,
            checkBoundary, readProfile, readCatalog, reconcileCache), scan.Token);
        AudioScanTask = work.ContinueWith(_ =>
        {
            lock (_audioScanLock)
            {
                if (ReferenceEquals(_activeAudioScan, scan)) _activeAudioScan = null;
                scan.Dispose();
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>The index without provider videos the current content boundary withholds: never open, count or cache those.</summary>
    internal static MediaLibrarySnapshot SoundProbeSnapshot(MediaLibrarySnapshot snapshot,
        Func<BooruContentProfileSnapshot>? readProfile, Func<BooruCatalogSnapshot?>? readCatalog)
    {
        BooruContentFilter? filter = null;
        bool profileUnavailable = false;
        if (readProfile is not null)
        {
            try { filter = readProfile()?.Filter; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
            { profileUnavailable = true; }
        }
        Func<BooruCatalogSnapshot?>? safeCatalog = profileUnavailable ? () => null
            : readCatalog is null ? null
            : () =>
            {
                try { return readCatalog(); }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
                { return null; }
            };
        MediaContentBoundary boundary = new(filter, safeCatalog);
        IReadOnlyList<MediaLibraryEntry> entries = snapshot.Entries;
        List<MediaLibraryEntry>? allowed = null;
        for (int index = 0; index < entries.Count; index++)
        {
            MediaLibraryEntry entry = entries[index];
            if (boundary.Allows(entry)) allowed?.Add(entry);
            else if (allowed == null)
            {
                allowed = new List<MediaLibraryEntry>(entries.Count - 1);
                for (int previous = 0; previous < index; previous++) allowed.Add(entries[previous]);
            }
        }
        return allowed == null ? snapshot : MediaLibrarySnapshot.FromSharedEntries(allowed.AsReadOnly(),
            snapshot.Threads, snapshot.Warnings, snapshot.Complete, snapshot.ProviderManifests, snapshot.ArchiveThreads);
    }

    // Runs on the thread pool without blocking it; everything it shows goes through the dispatcher.
    private async Task RunAudioScanAsync(MediaLibrarySnapshot snapshot, MediaAudioMap current, string? cachePath,
        CancellationTokenSource scan, bool checkBoundary,
        Func<BooruContentProfileSnapshot>? readProfile, Func<BooruCatalogSnapshot?>? readCatalog, bool reconcileCache)
    {
        void Post(MediaAudioMap map, MediaAudioScanProgress? progress) =>
            Dispatcher.UIThread.Post(() => OnAudioUpdate(scan, map, progress));
        bool PublishCache(Action replace)
        {
            // Preparing and flushing the temporary file stays outside this lock. The atomic replace
            // and scan invalidation are ordered so a superseded scan cannot commit after its successor.
            lock (_audioScanLock)
            {
                if (!ReferenceEquals(_audioScan, scan) || scan.IsCancellationRequested) return false;
                replace();
                return true;
            }
        }
        try
        {
            if (checkBoundary) snapshot = SoundProbeSnapshot(snapshot, readProfile, readCatalog);
            scan.Token.ThrowIfCancellationRequested();
            using IntegrityReadMeter.Scope? readBudget = MeasureBackgroundReads?.Invoke();
            // The scanner filters cached results before reporting them. Opening videos waits for the first previews.
            MediaAudioMap known = current;
            if (known.Count == 0 && cachePath != null)
                known = await MediaAudioCache.LoadAsync(cachePath, scan.Token).ConfigureAwait(false) ?? current;
            MediaAudioCacheLimits? limits = AudioCacheLimits?.Invoke();
            scan.Token.ThrowIfCancellationRequested();
            bool waited = false;
            RecentManifestViews manifests = new(_manifests);
            MediaAudioMap result = await MediaLibraryAudioScanner.ScanAsync(snapshot, known, async (entry, token) =>
            {
                if (!waited) { waited = true; await WaitForFirstThumbnailWaveAsync(token).ConfigureAwait(false); }
                return await OpenForAudioProbeAsync(manifests, entry, token).ConfigureAwait(false);
            }, (map, progress) =>
            {
                AudioScanProgressForTests?.Invoke(map, progress);
                Post(map, progress);
            }, cachePath, scan.Token, limits, PublishCache, reconcileCache).ConfigureAwait(false);
            Post(result, null);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            Post(current, null); // Whatever could not be checked stays unknown.
        }
    }

    /// <summary>How long the sound check lets the first tiles begin loading their previews, and the longest it waits for them.</summary>
    internal static TimeSpan AudioScanGrace { get; set; } = TimeSpan.FromMilliseconds(400);
    internal static TimeSpan AudioScanMaximumWait { get; set; } = TimeSpan.FromSeconds(6);

    // The sound check opens a file per video (up to tens of thousands) and competes with the index save and the tiles' previews for the
    // disk. It starts after the save (it is started from there) and, here, before its first file is opened, once the first wave of
    // previews is through: a short grace for the visible tiles to begin, then until no preview is waiting or loading, but never for
    // long (scrolling keeps loading). Reading the stored results does not wait: it is cheap and the sound filter needs it at once.
    private static async Task WaitForFirstThumbnailWaveAsync(CancellationToken token)
    {
        System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(AudioScanGrace, token).ConfigureAwait(false);
        while (waited.Elapsed < AudioScanMaximumWait && MediaLibraryTileView.PendingThumbnailLoads > 0)
            await Task.Delay(100, token).ConfigureAwait(false);
    }

    private bool AllowsBooruAudioProbe(MediaLibraryEntry entry) =>
        new MediaContentBoundary(ReadContentProfile?.Invoke()?.Filter, ReadBooruCatalog).Allows(entry);

    internal async Task<Stream?> OpenForAudioProbeAsync(RecentManifestViews manifests, MediaLibraryEntry entry, CancellationToken token)
    {
        if (entry.Directory == null || entry.AssetId == null) return null;
        bool booru = entry.BooruPostId is not null || BooruMediaIdentity.IsBooruThread(entry.Thread);
        if (booru && !AllowsBooruAudioProbe(entry)) return null;
        MediaAssetSnapshot manifest;
        try { manifest = await manifests.ReadAsync(entry.Directory, token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        // Only the file the index recorded: same hash in the manifest and the same length on disk.
        if (booru && !AllowsBooruAudioProbe(entry)) return null;
        token.ThrowIfCancellationRequested();
        return MediaLibraryAudioScanner.OpenForProbe(manifest.FindById(entry.AssetId), entry.Sha256, entry.Length);
    }

    /// <summary>
    /// Manifest views of one background pass (sound check, orientation filter). It reads through the page cache without
    /// keeping its reads there (a tile's kept view is still reused), so a pass over every video or image does not pin all
    /// thread manifests for the page's lifetime; the last few views are remembered because files of one thread follow
    /// each other. One pass uses it sequentially.
    /// </summary>
    internal sealed class RecentManifestViews(MediaManifestCache cache, int remembered = 8)
    {
        private readonly LinkedList<(string Directory, MediaAssetSnapshot Manifest)> _recent = new();

        internal async Task<MediaAssetSnapshot> ReadAsync(string directory, CancellationToken token)
        {
            for (LinkedListNode<(string Directory, MediaAssetSnapshot Manifest)>? node = _recent.First; node != null; node = node.Next)
                if (string.Equals(node.Value.Directory, directory, StringComparison.Ordinal))
                {
                    _recent.Remove(node);
                    _recent.AddFirst(node);
                    return node.Value.Manifest;
                }
            MediaAssetSnapshot manifest = (await cache.ReadAsync(directory, token).ConfigureAwait(false)).Snapshot;
            _recent.AddFirst((directory, manifest));
            while (_recent.Count > Math.Max(1, remembered)) _recent.RemoveLast();
            return manifest;
        }
    }

    private void OnAudioUpdate(CancellationTokenSource scan, MediaAudioMap map, MediaAudioScanProgress? progress)
    {
        if (!ReferenceEquals(_audioScan, scan) || _lifetime.IsCancellationRequested) return;
        bool changed = !ReferenceEquals(_audio, map);
        _audio = map;
        _audioProgress = progress is { } value && value.Done < value.Total ? value : null;
        // The grid only depends on the results while a sound filter is active.
        if (changed && SoundFilterActive && _snapshot != null) Present(keepView: true); else UpdateAudioNote();
        UpdateExportAll(); // The end of the scan enables "export all" again.
    }

    private void UpdateAudioNote()
    {
        List<string> parts = new();
        if (_audioProgress is { } progress) parts.Add(Texts.T("media.audio.probing", progress.Done, progress.Total));
        if (SoundFilterActive && _audioUnknown > 0) parts.Add(Texts.T("media.audio.unknown", _audioUnknown));
        _audioNote.Text = string.Join(" · ", parts);
        _audioNote.IsVisible = parts.Count > 0;
    }
}
