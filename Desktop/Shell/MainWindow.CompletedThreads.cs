using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private long _notifiedCompletedEpoch;
    private long _notifiedCompletedSequence;

    private void NotifyCompletedThreads(DesktopSessionProjection projection)
    {
        if (!_restoreCompleted || _isClosing || _galleryCoversWorkspace) return;
        if (projection.Epoch != _notifiedCompletedEpoch)
        {
            _notifiedCompletedEpoch = projection.Epoch;
            _notifiedCompletedSequence = projection.CompletedThreadSequence;
            return;
        }
        if (projection.CompletedThreadSequence <= _notifiedCompletedSequence) return;

        int totalCompleted = (int)Math.Min(int.MaxValue, projection.CompletedThreadSequence - _notifiedCompletedSequence);
        CompletedThreadNotice[] newlyCompleted = projection.RecentCompletedThreads
            .Where(item => item.Sequence > _notifiedCompletedSequence).ToArray();
        _notifiedCompletedSequence = projection.CompletedThreadSequence;

        string message = Texts.Count("downloads.completed.notice", totalCompleted);
        FeedbackToastAction[] actions =
        [
            new FeedbackToastAction(Texts.T("downloads.completed.showInArchive"),
                () => ShowCompletedThreadsInArchiveAsync(newlyCompleted), "archive")
        ];
        ShowActionNotification(Texts.T("downloads.title"), message, NotificationType.Information, actions,
            operation: "downloads.completed");
    }

    private async Task ShowCompletedThreadsInArchiveAsync(CompletedThreadNotice[] completed)
    {
        if (_isClosing) return;
        if (!NavigateWorkspace(WorkspacePage.Archive)) return;
        if (completed.Length == 1)
            await ArchivePage.RevealThreadInListAsync(completed[0].Id);
    }
}
