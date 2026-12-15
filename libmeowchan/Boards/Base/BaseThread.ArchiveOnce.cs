namespace MeowChan.Boards.Base;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Interfaces;

public abstract partial class BaseThread
{
    private volatile bool _archiveOncePending;
    private volatile bool _archiveOnceWaitingForRetry;
    private Func<CapturedThreadSnapshot?, FailureInfo?, bool, CancellationToken, Task>? _archiveOnceProgress;

    internal virtual bool LatestMediaObservationWins => false;
    internal bool ArchivesOnce { get; private set; }
    internal bool HasArchiveOnceCapturePending => _archiveOncePending;
    internal bool CanRequestSourceCheck => !ArchivesOnce || _archiveOnceWaitingForRetry;

    internal void SetArchiveOnceProgressSink(Func<CapturedThreadSnapshot?, FailureInfo?, bool, CancellationToken, Task> sink) =>
        _archiveOnceProgress = sink;

    private Task PublishArchiveOnceProgressAsync(CapturedThreadSnapshot? snapshot, FailureInfo? failure, bool settled,
        CancellationToken token) => (_archiveOnceProgress
            ?? throw new InvalidOperationException("The snapshot has no durable owner."))(snapshot, failure, settled, token);

    private async Task ArchiveOnceAsync(DownloadQueue queue, CancellationToken token)
    {
        try
        {
            bool retryRequired = LastCheckFailure != null;
            while (true)
            {
                if (retryRequired)
                {
                    if (SourceState == ThreadSourceState.NotFound && _restoredFinalSnapshot == null) return;
                    _archiveOnceWaitingForRetry = true;
                    OnPropertyChanged();
                    await _checkTrigger.WaitForRequestAsync(token).ConfigureAwait(false);
                    lock (_monitoringLock)
                    {
                        _archiveOnceWaitingForRetry = false;
                        _checkTrigger.Consume();
                    }
                    OnPropertyChanged();
                }

                bool checksSource = _restoredFinalSnapshot == null && SourceState == ThreadSourceState.Active;
                FailureInfo? failure = await CaptureArchiveOnceAttemptAsync(queue, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await PublishArchiveOnceProgressAsync(null, failure, settled: failure == null, token).ConfigureAwait(false);
                SetCheckFailure(failure, checksSource ? queue.UtcNow : null);
                if (failure == null)
                {
                    _archiveOncePending = false;
                    return;
                }
                Activity = ThreadActivity.Error;
                retryRequired = true;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (QueueStoppingException) { }
        catch (Exception exception)
        {
            SetCheckFailure(FailureInfo.FromException(exception, media: false));
            Activity = ThreadActivity.Error;
            Logger.Error(exception, "Could not persist the one-time capture of thread {ThreadId}", ThreadId);
        }
        finally { _archiveOnceWaitingForRetry = false; }
    }

    private async Task<FailureInfo?> CaptureArchiveOnceAttemptAsync(DownloadQueue queue, CancellationToken token)
    {
        try
        {
            await queue.WaitUntilResumedAsync(token).ConfigureAwait(false);
            if (_restoredFinalSnapshot != null)
            {
                // A frozen response is sufficient to replay interrupted archive and media admission.
                await ReplayFrozenCaptureAsync(queue, token).ConfigureAwait(false);
            }
            else
            {
                while (true)
                {
                    try
                    {
                        // Recovery after a durable 404 settles its failure without rereading.
                        if (SourceState == ThreadSourceState.Active)
                            await checkThreadAsync(queue, token).ConfigureAwait(false);
                        break;
                    }
                    catch (SourceCheckDeferredException deferred) when (deferred.InitialNoSend)
                    {
                        await Task.Delay(deferred.Remaining(queue.UtcNow), token).ConfigureAwait(false);
                    }
                }
            }

            if (_restoredFinalSnapshot == null)
                return SourceState == ThreadSourceState.NotFound
                    ? new FailureInfo(FailureKind.Http, "The thread was not found.", HttpStatusCode.NotFound)
                    : new FailureInfo(FailureKind.InvalidData, "The source did not return a thread snapshot.");
            ThreadContentStatus? content = _content?.Snapshot;
            return content?.CaptureFailure ?? content?.SelectionFailure ?? ArchiveOnceAttachmentFailure();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (QueueStoppingException) { throw; }
        catch (SourceCheckDeferredException deferred) when (deferred.Failure != null)
        {
            return FailureInfo.FromException(deferred.Failure, media: false);
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Could not capture thread {ThreadId} once", ThreadId);
            return FailureInfo.FromException(exception, media: false);
        }

    }

    private async Task ReplayFrozenCaptureAsync(DownloadQueue queue, CancellationToken token)
    {
        Activity = ThreadActivity.Checking;
        Dictionary<string, DownloadItem> media = new(StringComparer.Ordinal);
        await RestorePluginContentCandidatesAsync(media, token).ConfigureAwait(false);
        await CaptureContentAsync(null, token).ConfigureAwait(false);
        await EnqueueKnownMediaAsync(queue, media, token).ConfigureAwait(false);
    }

    private FailureInfo? ArchiveOnceAttachmentFailure()
    {
        lock (_stateLock)
        {
            return _rejectedMedia.Select(entry => _destinationFailures.GetValueOrDefault(entry.Key.MediaId)
                    ?.GetValueOrDefault(entry.Value)).FirstOrDefault(failure => failure != null);
        }
    }
}
