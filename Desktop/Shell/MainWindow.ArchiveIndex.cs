using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    private ArchiveIndexSession? _archiveIndex;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "DrainArchiveIndexAsync disposes the source after the background worker and page requests have ended.")]
    private readonly CancellationTokenSource _archiveIndexLifetime = new();
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "DrainArchiveIndexAsync disposes the semaphore after the background worker has ended.")]
    private readonly SemaphoreSlim _archiveIndexWake = new(0, 1);
    private Task _archiveIndexWorker = Task.CompletedTask;
    private Task _archiveIndexDrain = Task.CompletedTask;

    private void InitializeArchiveIndex()
    {
        _archiveIndex = new(_session.ProfileDirectory, _session.OpenArchiveReaderAsync,
            () => _session.Config.CanonicalDownloadPath,
            () =>
            {
                Config config = _session.Config;
                return (config.MediaIndexCacheLimitMiB * 1024L * 1024, config.MediaIndexMaxEntries, config.MediaIndexMaxThreads);
            }, _archiveIndexLifetime.Token);
        _archiveIndex.Changed += OnArchiveIndexChanged;
        _archiveIndex.FirstTilesReady += OnArchiveIndexFirstTiles;
    }

    private void StartArchiveIndex()
    {
        if (_archiveIndex is not { } index) return;
        CancellationToken token = _archiveIndexLifetime.Token;
        _archiveIndexWorker = Task.Run(async () =>
        {
            try
            {
                do
                {
                    try { await index.RefreshAsync().ConfigureAwait(false); }
                    catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
                    // Downloads normally wake this loop. The periodic pass covers edits from outside the session.
                    if (await _archiveIndexWake.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false))
                        await Task.Delay(TimeSpan.FromMilliseconds(150), token).ConfigureAwait(false);
                }
                while (!token.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }, token);
    }

    private void WakeArchiveIndex(DesktopSessionProjection? before, DesktopSessionProjection after)
    {
        if (_archiveIndex == null || _archiveIndexWake.CurrentCount != 0) return;
        if (before == null || before.View.State != after.View.State || before.CompletedThreadSequence != after.CompletedThreadSequence
            || ArchiveIndexInputsChanged(before, after)) _archiveIndexWake.Release();
    }

    private static bool ArchiveIndexInputsChanged(DesktopSessionProjection before, DesktopSessionProjection after)
    {
        if (before.View.Threads.Count != after.View.Threads.Count) return true;
        for (int i = 0; i < after.View.Threads.Count; i++)
        {
            var old = before.View.Threads[i];
            var next = after.View.Threads[i];
            if (ReferenceEquals(old.Snapshot, next.Snapshot)) continue;
            if (old.WatchId != next.WatchId || old.Snapshot.CompletedMedia != next.Snapshot.CompletedMedia
                || old.Snapshot.Content?.CaptureRevision != next.Snapshot.Content?.CaptureRevision
                || old.Snapshot.DownloadDirectory != next.Snapshot.DownloadDirectory
                || old.Snapshot.Title != next.Snapshot.Title || old.Snapshot.SourceState != next.Snapshot.SourceState
                || old.Snapshot.Content?.CaptureEnabled != next.Snapshot.Content?.CaptureEnabled) return true;
        }
        return false;
    }

    private void OnArchiveIndexChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isClosing) return;
        MediaLibrarySnapshot? snapshot = _archiveIndex?.Current;
        if (_selectedPage == WorkspacePage.Archive && !ShellHiddenNow) _archivePage?.ArchiveIndexChanged(snapshot);
        if (_mediaPage is { } media)
            media.ArchiveIndexChanged(snapshot, _mediaWorkspaceSelected && !ShellHiddenNow);
    }, DispatcherPriority.Background);

    private void OnArchiveIndexFirstTiles(MediaLibrarySnapshot first) => Dispatcher.UIThread.Post(() =>
    {
        if (!_isClosing && _mediaWorkspaceSelected && !ShellHiddenNow) _mediaPage?.ShowEarlyArchiveTiles(first);
    }, DispatcherPriority.Background);

    private void StopArchiveIndex()
    {
        if (_archiveIndex is not { } index) return;
        _archiveIndex = null;
        index.Changed -= OnArchiveIndexChanged;
        index.FirstTilesReady -= OnArchiveIndexFirstTiles;
        _archiveIndexLifetime.Cancel();
        _archiveIndexDrain = DrainArchiveIndexAsync(index);
    }

    private async Task DrainArchiveIndexAsync(ArchiveIndexSession index)
    {
        try { await Task.WhenAll(_archiveIndexWorker, index.DrainAsync()).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
        finally
        {
            _archiveIndexWake.Dispose();
            _archiveIndexLifetime.Dispose();
        }
    }
}
