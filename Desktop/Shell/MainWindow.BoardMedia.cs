using System;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public partial class MainWindow
{
    internal void ShowBoardInMedia(ResourceId board)
    {
        if (_isClosing || !_restoreCompleted || WorkspaceCommandBusy) return;
        LeaveReaderForMedia(); // also the reader a gallery rests behind (after "Show in thread", T)
        if (_largeReaderOpen || !NavigateWorkspace(WorkspacePage.Media) || _mediaPage is not { } page) return;
        page.FilterToBoard(board.Source, board.Board);
    }

    private ContextMenuBuilder BuildBoardMediaMenu(ResourceId thread, Control origin, Func<bool> current)
    {
        ResourceId board = new(thread.Source, thread.Board);
        string? address = OriginLinkMenus.WebAddress(_session.SourceLocation(board)?.AbsoluteUri);
        BoardArchiveLocation? archive = address == null ? null : _session.FindBoardArchive(address, fromBoard: true);
        return OriginLinkMenus.BoardMenu(OriginLinkMenus.Guard(current, () => ShowBoardInMedia(board)),
            archive == null ? null : OriginLinkMenus.Guard(current,
                () => OpenActions.Start(() => OpenBoardArchiveAsync(archive, origin, RestoreOrigin), "board.browse-archive")),
            address == null ? null : OriginLinkMenus.Guard(current, () => OpenTarget(address)));

        void RestoreOrigin()
        {
            if (current() && origin.IsEffectivelyVisible) origin.Focus();
        }
    }
}
