using System;
using System.Linq;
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
    internal ArchiveIndexWork ArchiveIndexWork => _archiveIndex?.Work ?? default;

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
                TimeSpan wait = TimeSpan.FromSeconds(15);
                while (!token.IsCancellationRequested)
                {
                    bool signaled = await _archiveIndexWake.WaitAsync(wait, token).ConfigureAwait(false);
                    if (signaled)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(150), token).ConfigureAwait(false);
                        _archiveIndexWake.Wait(0, token);
                    }
                    ArchiveIndexWork before = index.Work;
                    try { await index.PollAsync().ConfigureAwait(false); }
                    catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
                    ArchiveIndexWork after = index.Work;
                    wait = signaled || before.CatalogPages != after.CatalogPages || before.ThreadReads != after.ThreadReads
                        ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(Math.Min(60, wait.TotalSeconds * 2));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }, token);
    }

    private void WakeArchiveIndex(DesktopSessionProjection? before, DesktopSessionProjection after)
    {
        if (_archiveIndex is not { } index) return;
        bool wake = before == null || before.View.State != after.View.State;
        if (before != null && before.CompletedThreadSequence != after.CompletedThreadSequence)
        {
            foreach (var completed in after.RecentCompletedThreads)
                if (completed.Sequence > before.CompletedThreadSequence) wake |= index.MarkDirty(completed.Id);
        }
        if (before != null && !ReferenceEquals(before.View.Threads, after.View.Threads))
        {
            var oldRows = before.View.Threads;
            var newRows = after.View.Threads;
            int i = 0;
            // Match by watch identity if an insertion or reorder interrupts the common prefix.
            for (; i < Math.Min(oldRows.Count, newRows.Count) && oldRows[i].WatchId == newRows[i].WatchId; i++)
            {
                MarkChanged(oldRows[i], newRows[i]);
            }
            if (i < newRows.Count)
            {
                var previous = oldRows.Skip(i).ToDictionary(row => row.WatchId);
                for (; i < newRows.Count; i++) MarkChanged(previous.GetValueOrDefault(newRows[i].WatchId), newRows[i]);
            }
            wake |= oldRows.Count != newRows.Count;
        }
        if (wake && _archiveIndexWake.CurrentCount == 0) _archiveIndexWake.Release();

        void MarkChanged(DesktopThreadEntry? old, DesktopThreadEntry next)
        {
            var snapshot = next.Snapshot;
            if (ReferenceEquals(old?.Snapshot, snapshot)) return;
            if (old == null || old.Snapshot.Id != snapshot.Id || old.Snapshot.CompletedMedia != snapshot.CompletedMedia
                || old.Snapshot.Content?.CaptureRevision != snapshot.Content?.CaptureRevision
                || old.Snapshot.DownloadDirectory != snapshot.DownloadDirectory
                || old.Snapshot.Title != snapshot.Title || old.Snapshot.SourceState != snapshot.SourceState
                || old.Snapshot.Content?.CaptureEnabled != snapshot.Content?.CaptureEnabled)
                wake |= index.MarkDirty(snapshot.Id);
        }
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
        if (!_isClosing && _mediaWorkspaceSelected && !ShellHiddenNow && ReferenceEquals(_archiveIndex?.FirstTiles, first))
            _mediaPage?.ShowEarlyArchiveTiles(first);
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
