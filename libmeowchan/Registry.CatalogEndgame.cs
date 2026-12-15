using System;
using System.Threading;
using MeowChan.Boards.Base;

namespace MeowChan;

public sealed partial class Registry
{
    // P-067: changes that can make a previously refused or already handled catalog thread admissible again.
    private long _discoveryRevision;

    /// <summary>
    /// The admission revision a board compares before reporting an unchanged catalog again: registry-side changes
    /// (restored suppression, ended watches, transient refusals) plus saved board rule changes.
    /// </summary>
    internal long DiscoveryRevision => Interlocked.Read(ref _discoveryRevision) + (_boardAdmission?.Revision ?? 0);

    private void InvalidateDiscovery() => Interlocked.Increment(ref _discoveryRevision);

    private void SeedThreadEndgame(BaseThread thread)
    {
        if (!CatalogEndgameSource.Supports(thread.Board.ImageBoard.Name)) return;
        lock (_state)
            if (_watches.TryGetValue(Key(thread.Board), out Watch? parent) && !parent.Stopping
                && parent.Board is { } board && ReferenceEquals(board.ImageBoard, thread.Board.ImageBoard))
                ApplyThreadEndgame(thread, parent.CatalogPages);
    }

    private void PublishBoardEndgame(Watch watch, ObservedCatalogPages? pages)
    {
        lock (_state)
        {
            if (watch.Board is not { } board || watch.Stopping
                || !_watches.TryGetValue(Key(board), out Watch? current) || !ReferenceEquals(watch, current)
                || ReferenceEquals(watch.CatalogPages, pages)) return;
            ObservedCatalogPages? previous = watch.CatalogPages;
            watch.CatalogPages = pages;
            // P-067: only threads on the previous or the new last page can change their endgame; every other thread
            // of this board kept null through every earlier publication (and its admission seed).
            if (previous?.LastPageThreads is not { Count: > 0 } && pages?.LastPageThreads is not { Count: > 0 }) return;
            foreach (Watch threadWatch in _watches.Values)
                if (threadWatch is { Stopping: false, Thread: BaseThread thread }
                    && (previous?.LastPageThreads.Contains(thread.ThreadId) == true
                        || pages?.LastPageThreads.Contains(thread.ThreadId) == true)
                    && ReferenceEquals(board.ImageBoard, thread.Board.ImageBoard) && board.BoardCode == thread.Board.BoardCode)
                    ApplyThreadEndgame(thread, pages);
        }
    }

    private static void ApplyThreadEndgame(BaseThread thread, ObservedCatalogPages? pages) =>
        thread.ObserveEndgame(!thread.ArchivesOnce && pages != null && pages.LastPageThreads.Contains(thread.ThreadId)
            ? new ThreadEndgame(pages.LastPage, pages.ObservedAtUtc) : null);
}
