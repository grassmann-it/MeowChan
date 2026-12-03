using System;
using MeowChan.Boards.Base;

namespace MeowChan;

public sealed partial class Registry
{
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
            watch.CatalogPages = pages;
            foreach (Watch threadWatch in _watches.Values)
                if (threadWatch is { Stopping: false, Thread: BaseThread thread }
                    && ReferenceEquals(board.ImageBoard, thread.Board.ImageBoard) && board.BoardCode == thread.Board.BoardCode)
                    ApplyThreadEndgame(thread, pages);
        }
    }

    private static void ApplyThreadEndgame(BaseThread thread, ObservedCatalogPages? pages) =>
        thread.ObserveEndgame(!thread.ArchivesOnce && pages != null && pages.LastPageThreads.Contains(thread.ThreadId)
            ? new ThreadEndgame(pages.LastPage, pages.ObservedAtUtc) : null);
}
