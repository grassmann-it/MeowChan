using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    private bool _retryingDownloadsWatcherProblems;

    private bool IsCurrentDownloadsWatcherProblem(WatcherRow target, DownloadsWatcherFindingProblem problem) =>
        CanUseDownloadsWatchers && InspectorProblemsBody.IsEffectivelyVisible && IsDownloadsWatcherCurrent(target)
        && SelectedDownloadsWatcher is { } selected && selected.Key == target.Key && ReferenceEquals(selected.Owner, target.Owner)
        && HasDownloadsWatcherDetails(target) && _downloadsWatcherDetails?.Findings?.Problems.Contains(problem) == true;

    private async Task RetryDownloadsWatcherProblemsAsync(DownloadsWatcherFindingProblem? file = null)
    {
        if (_retryingDownloadsWatcherProblems || !CanUseDownloadsWatchers || _downloadsWatcherVisit is not { } visit
            || !InspectorProblemsBody.IsEffectivelyVisible || SelectedDownloadsWatcher is not { } target || !HasDownloadsWatcherDetails(target)
            || _downloadsWatcherDetails?.Findings is not { } findings) return;
        DownloadsWatcherFindingProblem[] selected = findings.Problems.Where(problem => problem.CanRetry
            && (file == null || problem == file)).ToArray();
        if (selected.Length == 0) return;

        var filter = _downloadsWatcherDetails?.Filter;
        long navigation = _downloadsWatcherNavigationRevision;
        bool BatchCurrent() => CanUseDownloadsWatchers && ReferenceEquals(visit, _downloadsWatcherVisit)
            && navigation == _downloadsWatcherNavigationRevision
            && ReferenceEquals(filter, _downloadsWatcherContent?.Snapshot.Filter)
            && SelectedDownloadsWatcher is { } current && current.Key == target.Key
            && ReferenceEquals(current.Owner, target.Owner) && IsDownloadsWatcherCurrent(target);
        _retryingDownloadsWatcherProblems = true;
        InspectorMediaRetryButton.IsEnabled = false;
        int accepted = 0;
        try
        {
            foreach (DownloadsWatcherFindingProblem problem in selected)
            {
                if (!BatchCurrent()) break;
                // Earlier admissions can invalidate the display snapshot. Reauthorize each frozen post against the live
                // watcher and current content rules before asking the queue to recheck original admission.
                if (!await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, problem.Finding.Post)
                    || !BatchCurrent()) continue;
                BooruLoadResult result = await target.Owner.Services.Queue.RetryOriginalAsync(problem.Finding.Post.PostId, visit.Token);
                if (result.Status == BooruLoadStatus.Queued) accepted++;
            }
            if (_isClosing || visit.IsCancellationRequested) return;
            ShowNotification(Texts.T("notification.session"), accepted == 0 ? Texts.T("work.retryNoneUnavailable")
                : Texts.Count(_session.Projection.IsPaused ? "work.retryPaused" : "work.retryAccepted", accepted),
                accepted == 0 ? NotificationType.Warning : NotificationType.Success, operation: "media.retry");
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            ShowNotification(Texts.T("notification.error"), DescribeMediaRetryFailure(exception), NotificationType.Error, operation: "media.retry");
        }
        finally
        {
            _retryingDownloadsWatcherProblems = false;
            if (!_isClosing)
            {
                RenderDownloadsWatcherInspector();
                ReadDownloadsWatcherDetails();
            }
        }
    }

    private async Task OpenDownloadsWatcherProblemSourceAsync(DownloadsWatcherFindingProblem problem, Uri uri)
    {
        if (SelectedDownloadsWatcher is not { } target || !IsCurrentDownloadsWatcherProblem(target, problem)) return;
        if (await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, problem.Finding.Post)
            && IsCurrentDownloadsWatcherProblem(target, problem)) OpenTarget(uri.AbsoluteUri);
    }

    private async Task OpenDownloadsWatcherProblemFileAsync(DownloadsWatcherFindingProblem problem, string asset, string path)
    {
        if (SelectedDownloadsWatcher is not { } target || !IsCurrentDownloadsWatcherProblem(target, problem)) return;
        if (await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, problem.Finding.Post))
            await OpenInspectorProblemFileAsync(BooruMediaIdentity.Thread(problem.Finding.Post), asset, path,
                () => IsCurrentDownloadsWatcherProblem(target, problem));
    }
}
