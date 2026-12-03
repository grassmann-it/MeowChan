using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private async Task ArchiveThreadOnceAsync()
    {
        if (!CanUseDownloadsIntakeAction) return;
        _importing = true;
        try
        {
            UpdateInteractionState();
            string? draft = UrlInput.Text;
            string[] entries = AddInput.Split(string.IsNullOrWhiteSpace(draft)
                ? await ReadClipboardAsync() ?? string.Empty : draft).ToArray();
            if (_isClosing) return;
            if (entries.Length != 1 || !ArePastedUrls(entries[0]) || FindInlineDisabledSource(entries[0]) != null)
            {
                ReportArchiveOnce("invalid", NotificationType.Warning);
                return;
            }

            DesktopAdmissionResult result = await _session.ArchiveThreadOnceAsync(entries[0]);
            if (_isClosing) return;
            switch (result.Status)
            {
                case AdmissionStatus.Added:
                    ReportArchiveOnce("queued", NotificationType.Information);
                    break;
                case AdmissionStatus.AlreadyPresent:
                    ReportArchiveOnce("duplicate", NotificationType.Information);
                    break;
                default:
                    ReportArchiveOnce("invalid", NotificationType.Warning);
                    break;
            }
        }
        catch (Exception exception)
        {
            if (!_isClosing) ReportArchiveOnce("failed", NotificationType.Error, exception.Message);
        }
        finally
        {
            _importing = false;
            if (!_isClosing) UpdateInteractionState();
        }
    }

    private void ReportArchiveOnce(string outcome, NotificationType type, params object[] args) =>
        ShowNotification(Texts.T("downloads.archiveOnce.menu"), Texts.T("downloads.archiveOnce." + outcome, args),
            type, operation: "downloads.archive-once");
}
