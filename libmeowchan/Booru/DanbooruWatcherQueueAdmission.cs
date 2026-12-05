using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Persistence;

namespace MeowChan.Booru;

/// <summary>
/// Hands watcher findings to the existing B4 path (<see cref="BooruOriginalQueue"/>), so a watcher never
/// owns a second queue. B4 provides the dedupe: one runtime owner and one queue job per
/// (source, instance, provider post ID, primary medium, original), idempotent findings, catalog link only after verified commit.
/// <para>
/// One watcher-specific rule is added here: a post whose original the user explicitly cancelled is not
/// re-queued because another (or the same, replayed) watcher finds it again. The claim and the watcher
/// finding are still stored, so provenance stays complete; a retry stays an explicit user action.
/// </para>
/// </summary>
internal sealed class DanbooruWatcherQueueAdmission : IDanbooruWatcherAdmissionPort
{
    private readonly BooruOriginalQueue _originals;

    internal DanbooruWatcherQueueAdmission(BooruOriginalQueue originals, BooruCatalogStore catalog,
        TimeProvider? timeProvider = null)
    {
        _originals = originals ?? throw new ArgumentNullException(nameof(originals));
        ArgumentNullException.ThrowIfNull(catalog);
    }

    public Task ObserveAsync(BooruPostClaim post, long stamp, CancellationToken cancellationToken) =>
        ObserveAsync(post, stamp, admission: null, cancellationToken);

    public async Task ObserveAsync(BooruPostClaim post, long stamp, ProfileAdmissionToken? admission, CancellationToken cancellationToken)
    {
        try { await _originals.ObserveContentAsync(post, stamp, cancellationToken, admission: admission).ConfigureAwait(false); }
        catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception))
        {
            throw new BooruCatalogPersistenceException(exception);
        }
    }

    public async Task<DanbooruWatcherAdmissionResult> AdmitAsync(BooruPostClaim post, string watcherId, string query,
        CancellationToken cancellationToken)
    {
        if (!_originals.Owns(post.Identity)) return DanbooruWatcherAdmissionResult.NotAdmitted;
        long stamp = BooruObservationClock.Next();
        await ObserveAsync(post, stamp, cancellationToken).ConfigureAwait(false);
        return await AdmitAsync(post, watcherId, query, stamp, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DanbooruWatcherAdmissionResult> AdmitAsync(BooruPostClaim post, string watcherId, string query,
        long stamp, CancellationToken cancellationToken)
    {
        BooruOriginalAdmission admission = await _originals.AdmitAsync(post, BooruFindingKind.Watcher, watcherId, query,
            cancellationToken, stamp).ConfigureAwait(false);
        return await MapAsync(admission).ConfigureAwait(false);
    }

    public Task<DanbooruWatcherStagedAdmission> StageAsync(BooruPostClaim post, string watcherId, string query,
        long stamp, BooruCatalogPageBatch pageBatch, CancellationToken cancellationToken) =>
        StageAsync(post, watcherId, query, stamp, pageBatch, admission: null, cancellationToken);

    public async Task<DanbooruWatcherStagedAdmission> StageAsync(BooruPostClaim post, string watcherId, string query,
        long stamp, BooruCatalogPageBatch pageBatch, ProfileAdmissionToken? admission, CancellationToken cancellationToken)
    {
        BooruOriginalAdmission staged = await _originals.AdmitAsync(post, BooruFindingKind.Watcher, watcherId, query,
            cancellationToken, stamp, pageBatch, admission).ConfigureAwait(false);
        if (staged.DeferredEnqueue is { } enqueue)
            return new(DanbooruWatcherAdmissionResult.Queued,
                async token => await MapAsync(await enqueue(token).ConfigureAwait(false)).ConfigureAwait(false),
                staged.AbandonDeferred, DeferredToPageCommit: true);
        return new(await MapAsync(staged).ConfigureAwait(false), DeferredToPageCommit: true);
    }

    private static async Task<DanbooruWatcherAdmissionResult> MapAsync(BooruOriginalAdmission admission)
    {
        if (admission.Status == BooruOriginalAdmissionStatus.RefusalPending)
        {
            BooruOriginalDownloadOutcome outcome = await admission.Completion.ConfigureAwait(false);
            throw new BooruCatalogPersistenceException(new IOException(outcome.Failure), refusalPending: true);
        }
        return admission.Status switch
        {
            BooruOriginalAdmissionStatus.Queued => DanbooruWatcherAdmissionResult.Queued,
            BooruOriginalAdmissionStatus.AlreadyQueued => DanbooruWatcherAdmissionResult.AlreadyQueued,
            BooruOriginalAdmissionStatus.AlreadyLinked => DanbooruWatcherAdmissionResult.AlreadyLinked,
            BooruOriginalAdmissionStatus.ContentBlocked => DanbooruWatcherAdmissionResult.ContentBlocked,
            BooruOriginalAdmissionStatus.Unavailable => DanbooruWatcherAdmissionResult.Unavailable,
            BooruOriginalAdmissionStatus.SourceUnavailable => DanbooruWatcherAdmissionResult.SourceUnavailable,
            BooruOriginalAdmissionStatus.TargetUnconfirmed => DanbooruWatcherAdmissionResult.TargetUnconfirmed,
            BooruOriginalAdmissionStatus.InMediaTrash => DanbooruWatcherAdmissionResult.InMediaTrash,
            BooruOriginalAdmissionStatus.NotAdmitted when admission.Completion.IsCompletedSuccessfully
                && admission.Completion.Result.State == BooruOriginalDownloadState.Cancelled => DanbooruWatcherAdmissionResult.KeptCancelled,
            _ => DanbooruWatcherAdmissionResult.NotAdmitted
        };
    }
}
