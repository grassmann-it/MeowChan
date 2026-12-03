using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Desktop;

namespace MeowChan;

public partial class MainWindow
{
    private LegacyTrashWindow? _legacyTrashDialog;

    internal async Task OpenLegacyTrashAsync(Window? owner = null)
    {
        Window dialogOwner = owner ?? this;
        if (_legacyTrashDialog != null || _isClosing || !_restoreCompleted || !dialogOwner.IsVisible
            || WorkspaceCommandBusy || _session.State != DesktopSessionState.Ready)
            return;

        await OpenActions.RunAsync(async () =>
        {
            using var dialog = new LegacyTrashWindow(new LegacyTrashWindow.Actions(_session.ReadLegacyTrashAsync,
                _session.RecoverLegacyTrashAsync, _session.RestoreLegacyTrashAsync, _session.PurgeLegacyTrashAsync,
                _session.PrepareLegacyTrashReturnAsync, _session.ReturnLegacyTrashConflictAsync,
                _session.PrepareLegacyTrashReleaseOriginalAsync, _session.ReleaseLegacyTrashOriginalAsync,
                _session.CanPurgeLegacyTrash));
            _legacyTrashDialog = dialog;
            try { await dialog.ShowDialog(dialogOwner); }
            finally { _legacyTrashDialog = null; }
        }, "legacy-trash.open");
    }
}
