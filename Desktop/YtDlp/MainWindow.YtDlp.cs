using System;
using System.Threading.Tasks;
using MeowChan.Desktop;
using MeowChan.Import;

namespace MeowChan;

public partial class MainWindow
{
    private YtDlpImportDialog? _videoImportDialog;

    private async Task OpenVideoImportAsync()
    {
        if (!CanOpenManualImport || _videoImportDialog != null) return;
        DesktopSessionHost session = _session;
        YtDlpImportTarget target = session.CaptureVideoImportTarget();
        YtDlpImportDialog dialog = new(ManualImportIdentity.ImportRoot(target.DownloadRoot), async (url, progress, token) =>
        {
            ManualImportBatch batch = await session.ImportVideoLinkAsync(url, target, progress, token);
            if (!_isClosing && ReferenceEquals(session, _session))
            {
                if (_mediaPage is { } media)
                    OpenActions.Start(media.RebuildAsync, "media.rebuild-after-video-import");
                NotifyBackgroundVideoImportCompleted(batch);
            }
            return batch;
        },
        resolveExecutable: session.ResolveYtDlpExecutable,
        saveExecutablePath: async path =>
        {
            await session.SaveYtDlpExecutablePathAsync(path);
            if (!_isClosing && ReferenceEquals(session, _session))
                _settingsEditor?.RefreshConfirmedYtDlpExecutablePath();
        });
        _videoImportDialog = dialog;
        try
        {
            ManualImportBatch? selected = await dialog.ShowDialog<ManualImportBatch?>(this);
            if (selected != null && !_isClosing && ReferenceEquals(session, _session)) ShowManualImportBatch(selected);
        }
        finally
        {
            _videoImportDialog = null;
        }
    }
}
