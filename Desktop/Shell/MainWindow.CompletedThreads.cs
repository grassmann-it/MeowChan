using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private long _notifiedCompletedEpoch;
    private long _notifiedCompletedSequence;

    private void SyncCompletedThreadsEpoch(DesktopSessionProjection projection)
    {
        if (projection.Epoch == _notifiedCompletedEpoch) return;
        _notifiedCompletedEpoch = projection.Epoch;
        _notifiedCompletedSequence = projection.CompletedThreadSequence;
    }

    private void NotifyCompletedThreads(DesktopSessionProjection projection)
    {
        if (!_restoreCompleted || _isClosing || _galleryCoversWorkspace) return;
        SyncCompletedThreadsEpoch(projection);
        if (projection.CompletedThreadSequence <= _notifiedCompletedSequence) return;

        long previousSequence = _notifiedCompletedSequence;
        _notifiedCompletedSequence = projection.CompletedThreadSequence;
        if (!ToastPolicy.Allows(_config, "downloads.completed", FeedbackCategory.Success, hasAction: true)) return;

        int totalCompleted = (int)Math.Min(int.MaxValue, projection.CompletedThreadSequence - previousSequence);
        CompletedThreadNotice[] newlyCompleted = projection.RecentCompletedThreads
            .Where(item => item.Sequence > previousSequence).ToArray();

        string message = Texts.Count("downloads.completed.notice", totalCompleted);
        FeedbackToastAction[] actions =
        [
            new FeedbackToastAction(Texts.T("downloads.completed.showInArchive"),
                () => ShowCompletedThreadsInArchiveAsync(newlyCompleted), "archive")
        ];
        ShowActionNotification(Texts.T("downloads.title"), message, NotificationType.Success, actions,
            operation: "downloads.completed");
    }

    private async Task ShowCompletedThreadsInArchiveAsync(CompletedThreadNotice[] completed)
    {
        if (_isClosing) return;
        if (completed.Length != 1)
        {
            NavigateWorkspace(WorkspacePage.Archive);
            return;
        }
        await ShowThreadInArchiveAsync(completed[0].Id);
    }

    private async Task ShowThreadInArchiveAsync(ResourceId thread)
    {
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        await ArchivePage.ActivateAsync();
        if (_isClosing || _selectedPage != WorkspacePage.Archive) return;
        ArchivePage.ThreadReveal reveal = await ArchivePage.RevealThreadInListAsync(thread);
        if (reveal.RestoreSearch is { } restore && !_isClosing) ShowRevealedSearchToast(thread, () => restore(false));
    }
}
