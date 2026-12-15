using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public partial class MainWindow
{
    private ArchiveLocalFileCheckDialog? _localFileCheckDialog;

    internal async Task OpenArchiveLocalFileCheckAsync(ResourceId scope, Control origin)
    {
        if (!DesktopFeatureFlags.ArchiveLocalFileCheckEnabled
            || _isClosing || _localFileCheckDialog != null || !origin.IsEffectivelyVisible) return;
        using var dialog = new ArchiveLocalFileCheckDialog(scope,
            (progress, token) => _session.CheckArchiveLocalFilesAsync(scope, progress, token),
            _config.GetDialogPageLimitOptions().Clamped().ArchiveLocalFileCheckPageSize);
        _localFileCheckDialog = dialog;
        try
        {
            await DialogWindow.ShowActiveDialogAsync<object?>(dialog, TopLevel.GetTopLevel(origin) as Window ?? this);
        }
        finally
        {
            dialog.Dispose();
            try { await dialog.Drain; }
            finally
            {
                _localFileCheckDialog = null;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_isClosing && origin.IsEffectivelyVisible) origin.Focus();
                }, DispatcherPriority.Input);
            }
        }
    }
}
