using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    private ArchiveIndexSession? _archiveIndex;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "DrainArchiveIndexAsync disposes the source after the background worker and page requests have ended.")]
    private readonly CancellationTokenSource _archiveIndexLifetime = new();
    private Task _archiveIndexDrain = Task.CompletedTask;
    private bool _archiveIndexStarted;

    private void InitializeArchiveIndex()
    {
        _archiveIndex = new(_session.ProfileDirectory, OpenReadableArchiveIndexReaderAsync,
            () => _session.Config.CanonicalDownloadPath,
            () =>
            {
                Config config = _session.Config;
                return (config.MediaIndexCacheLimitMiB * 1024L * 1024, config.MediaIndexMaxEntries, config.MediaIndexMaxThreads);
            }, _archiveIndexLifetime.Token,
            // A prefix serves any configured page size, including a change between runs.
            previewLimits: new ArchiveIndexPreviewLimits(threadLimit: Config.ArchivePageSizeMaximum),
            retryLimitSeconds: () => _session.Config.ArchiveIndexRetryMaxSeconds);
        _archiveIndex.Changed += OnArchiveIndexChanged;
        _archiveIndex.FirstTilesReady += OnArchiveIndexFirstTiles;
        _session.CatalogReadableChanged += OnArchiveIndexCatalogReadable;
    }

    internal ArchiveIndexSession? ArchiveIndexForTests => _archiveIndex;

    private void StartArchiveIndex()
    {
        if (_isClosing || !_hasOpened || !_session.CatalogReadable || _archiveIndexStarted || _archiveIndex is not { } index) return;
        _archiveIndexStarted = true;
        index.StartReconciliation();
    }

    private void OnArchiveIndexCatalogReadable() => Dispatcher.UIThread.Post(() =>
    {
        StartArchiveIndex();
        if (_selectedPage == WorkspacePage.Archive && !ShellHiddenNow)
            OpenActions.Start(WarmArchiveIndexForListAsync, "archive.index.warm");
        if (_selectedPage == WorkspacePage.Tagging && !ShellHiddenNow)
            OpenActions.Start(WarmArchiveIndexForTaggingAsync, "tagging.queue.resolve");
    }, DispatcherPriority.Background);

    private Task<ArchiveReader> OpenReadableArchiveIndexReaderAsync(CancellationToken token) =>
        _session.CatalogReadable ? _session.OpenArchiveReaderAsync(token)
            : Task.FromException<ArchiveReader>(new IOException("The archive catalog is not readable."));

    private Task WarmArchiveIndexForListAsync() => _largeReaderOpen && _archivePage?.IsThreadListVisible != true
        ? Task.CompletedTask : WarmArchiveIndexAsync();

    private async Task WarmArchiveIndexAsync()
    {
        if (_isClosing || !_session.CatalogReadable || _archiveIndex is not { Current: null } index) return;
        try { await index.RefreshAsync(); }
        catch (OperationCanceledException) when (_archiveIndexLifetime.IsCancellationRequested) { }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
    }

    private void WakeArchiveIndex(DesktopSessionProjection? before, DesktopSessionProjection after)
    {
        if (Volatile.Read(ref _archiveIndex) is not { } index || ReferenceEquals(before, after)) return;
        index.MarkDirty(ArchiveIndexChanges(before, after));
    }

    private static IEnumerable<ResourceId> ArchiveIndexChanges(DesktopSessionProjection? before, DesktopSessionProjection after)
    {
        if (before == null) yield break;
        if (before.CompletedThreadSequence != after.CompletedThreadSequence)
        {
            foreach (CompletedThreadNotice notice in after.RecentCompletedThreads)
                if (notice.Sequence > before.CompletedThreadSequence) yield return notice.Id;
        }

        IReadOnlyList<DesktopThreadEntry> oldThreads = before.View.Threads;
        IReadOnlyList<DesktopThreadEntry> newThreads = after.View.Threads;
        int offset = 0;
        for (; offset < Math.Min(oldThreads.Count, newThreads.Count); offset++)
        {
            if (oldThreads[offset].WatchId != newThreads[offset].WatchId) break;
            if (ArchiveThreadChanged(oldThreads[offset].Snapshot, newThreads[offset].Snapshot))
                yield return newThreads[offset].Snapshot.Id;
        }
        if (offset == oldThreads.Count && offset == newThreads.Count) yield break;

        // A watch can disappear or move when the registry publishes a new watch set.
        var remaining = oldThreads.Skip(offset).ToDictionary(thread => thread.WatchId, thread => thread.Snapshot);
        for (; offset < newThreads.Count; offset++)
        {
            DesktopThreadEntry next = newThreads[offset];
            if (!remaining.Remove(next.WatchId, out var old) || ArchiveThreadChanged(old, next.Snapshot))
                yield return next.Snapshot.Id;
        }
        foreach (ThreadSnapshot removed in remaining.Values) yield return removed.Id;
    }

    private static bool ArchiveThreadChanged(ThreadSnapshot before, ThreadSnapshot after) =>
        !ReferenceEquals(before, after)
        && (before.Id != after.Id || before.CompletedMedia != after.CompletedMedia
            || before.Content?.CaptureRevision != after.Content?.CaptureRevision
            || before.DownloadDirectory != after.DownloadDirectory || before.Title != after.Title
            || before.SourceState != after.SourceState || before.Content?.CaptureEnabled != after.Content?.CaptureEnabled);

    private void OnArchiveIndexChanged()
    {
        bool revoked = _archiveIndex?.Current == null;
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing) return;
            MediaLibrarySnapshot? snapshot = _archiveIndex?.Current;
            bool archiveVisible = _selectedPage == WorkspacePage.Archive && !ShellHiddenNow;
            if (revoked || archiveVisible)
                _archivePage?.ArchiveIndexChanged(revoked ? null : snapshot, archiveVisible);
            if (_mediaPage is { } media)
                media.ArchiveIndexChanged(snapshot, _mediaWorkspaceSelected && !ShellHiddenNow);
            if (_selectedPage == WorkspacePage.Tagging && !ShellHiddenNow)
                _taggingPage?.ArchiveIndexChanged();
        }, DispatcherPriority.Background);
    }

    private void OnArchiveIndexFirstTiles(MediaLibrarySnapshot first) => Dispatcher.UIThread.Post(() =>
    {
        if (!_isClosing && _mediaWorkspaceSelected && !ShellHiddenNow && ReferenceEquals(_archiveIndex?.FirstTiles, first))
            _mediaPage?.ShowEarlyArchiveTiles(first);
    }, DispatcherPriority.DataBind); // Bind the small first batch before the next layout.

    private void StopArchiveIndex()
    {
        if (_archiveIndex is not { } index) return;
        _archiveIndex = null;
        _session.CatalogReadableChanged -= OnArchiveIndexCatalogReadable;
        index.Changed -= OnArchiveIndexChanged;
        index.FirstTilesReady -= OnArchiveIndexFirstTiles;
        _archiveIndexLifetime.Cancel();
        _archiveIndexDrain = DrainArchiveIndexAsync(index);
    }

    private async Task DrainArchiveIndexAsync(ArchiveIndexSession index)
    {
        try { await index.DrainAsync().ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (ArchiveIndexCache.IsCacheError(error)) { }
        finally { _archiveIndexLifetime.Dispose(); }
    }
}
