using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Booru;

/// <summary>How one original-download request was admitted.</summary>
internal enum BooruOriginalAdmissionStatus
{
    /// <summary>A new job for a scoped original was admitted to the shared queue.</summary>
    Queued,
    /// <summary>The same provider post original is already owned by an active queue job.</summary>
    AlreadyQueued,
    /// <summary>The catalog already links the post to a committed local asset; nothing is downloaded.</summary>
    AlreadyLinked,
    /// <summary>No acceptable original exists; sample/preview are never substituted.</summary>
    Unavailable,
    /// <summary>The queue refused the job (stopping, cancelled identity still draining, or closed admission).</summary>
    NotAdmitted,
    SourceUnavailable,
    ContentBlocked,
    TargetUnconfirmed,
    InMediaTrash,
    /// <summary>The refusal could not be saved; the original remains requested for recovery.</summary>
    RefusalPending
}

/// <summary>Observable lifecycle of an original download. Only <see cref="Linked"/> is a success.</summary>
internal enum BooruOriginalDownloadState
{
    Queued,
    Linked,
    /// <summary>The media is committed, but the catalog link failed. Retry relinks without a new transfer.</summary>
    LinkFailed,
    DownloadFailed,
    /// <summary>The user cancelled the original. Durable and terminal: restart recovery never re-admits it.</summary>
    Cancelled,
    Unavailable,
    NotAdmitted,
    ContentBlocked,
    RefusalPending,
    /// <summary>
    /// The queue stopped (shutdown, profile close) before the original completed. This is not a
    /// cancellation: the durable request is kept and <see cref="BooruOriginalQueue.RecoverPendingAsync"/>
    /// re-admits it after a restart.
    /// </summary>
    Interrupted
}

internal sealed record BooruOriginalDownloadOutcome(
    BooruOriginalDownloadState State,
    BooruMediaKey Identity,
    BooruOriginalSelectionError SelectionError = BooruOriginalSelectionError.None,
    string? AssetId = null,
    string? LocalPath = null,
    string? Sha256 = null,
    long? Length = null,
    string? Failure = null)
{
    internal FailureInfo? TransferFailure { get; init; }
    internal DateTimeOffset? FailedAtUtc { get; init; }
    internal int FailedAttempts { get; init; }

    internal string PostId => Identity.Post.PostId;
}

internal sealed record BooruOriginalAdmission(
    BooruOriginalAdmissionStatus Status,
    BooruMediaKey Identity,
    Task<BooruOriginalDownloadOutcome> Completion,
    BooruOriginalSelectionError SelectionError = BooruOriginalSelectionError.None)
{
    internal string PostId => Identity.Post.PostId;

    /// <summary>
    /// Set only for a <see cref="BooruOriginalAdmissionStatus.Queued"/> admission staged in a watcher page batch
    /// (P-066): the owner exists, but its queue offer waits until the caller has committed the batch. The caller
    /// invokes exactly one of <see cref="DeferredEnqueue"/> (after the commit) or <see cref="AbandonDeferred"/>.
    /// </summary>
    internal Func<CancellationToken, Task<BooruOriginalAdmission>>? DeferredEnqueue { get; init; }

    /// <summary>Releases a staged owner without a queue offer and without a catalog write (page not committed).</summary>
    internal Action? AbandonDeferred { get; init; }
}

/// <summary>
/// Connects explicit original requests to the existing <see cref="DownloadQueue"/>. There is
/// no second queue: each post gets a runtime-only queue owner whose job identity is exactly
/// (source, instance, post, primary medium, original), and the shared queue provides capacity, fairness, pause,
/// cancellation, bandwidth, target-space gating and the verified MediaStore commit (provider size and
/// MD5, transport length, measured SHA-256) before any file is published.
///
/// Durability is the B3 <see cref="BooruCatalogStore"/>, not the chan work journal: an admission first
/// stores the provider claim and its finding (provenance only); a plannable explicit request is then
/// recorded as <see cref="BooruOriginalIntent.Requested"/> (write-ahead, before it is visible as queued or
/// offered to the queue), the single pending state that restart recovery re-admits. A queue refusal replaces
/// it with <see cref="BooruOriginalIntent.NotAdmitted"/>. If that write fails, the admission reports
/// <see cref="BooruOriginalAdmissionStatus.RefusalPending"/> and the stored request remains recoverable. A user cancel is
/// recorded as <see cref="BooruOriginalIntent.Cancelled"/> before <see cref="CancelAsync"/> returns; a queue
/// stop keeps the request. Only after the queue reports an atomic <see cref="MediaCommitResult.AssetId"/> is <see cref="BooruCatalogStore.LinkLocalAssetAdmitted(BooruPostKey, string, string, ProfileAdmissionToken, CancellationToken, Action{BooruPostClaim})"/>
/// called, once, under the job's own producer admission. A failed link stays visible as
/// <see cref="BooruOriginalDownloadState.LinkFailed"/>; a retry finds the committed file through the
/// store's strict restore and relinks without a second transfer.
///
/// The runtime owner is never registered with the Registry, the session, the work journal or the
/// archive, never claims a URL, and never writes private tags.
/// </summary>
internal sealed class BooruOriginalQueue
{
    internal const string ProviderMediaHost = "cdn.donmai.us";
    internal const string PostsBoardCode = "posts";
    internal const string ProviderDirectoryName = "danbooru";

    private readonly object _sync = new();
    // Orders catalog observations with the registration of an owner or cancellation of a stored request.
    // Transfers and queue offers run outside this gate.
    private readonly BooruAsyncPermits _admissionGate = new(1);
    private readonly DownloadQueue _queue;
    private readonly BooruCatalogStore _catalog;
    private readonly Func<(string Path, string? Volume)?> _getOutputTarget;
    private readonly HashSet<string> _allowedMediaHosts;
    private readonly TimeProvider _timeProvider;
    private readonly OwnerProvider _provider;
    private readonly string _sourceId;
    private readonly string _instanceId;
    private readonly Func<bool>? _isEnabled;
    private readonly Func<BooruContentFilter>? _contentFilter;
    private readonly Func<BooruPostClaim, bool>? _allowsContent;
    private readonly long _startupStamp = BooruObservationClock.Next();
    private readonly Dictionary<BooruMediaKey, long> _unavailableStamps = new();
    private readonly Dictionary<BooruMediaKey, long> _originalObservationStamps = new();
    private const BooruPostClaimPresence ContentFields = BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags
        | BooruPostClaimPresence.Score;
    // Writes are ordered by _admissionGate. Transfer authorization can also read evidence that is not yet durable.
    private readonly ConcurrentDictionary<BooruPostKey, ContentObservation> _contentObservations = new();
    private readonly Dictionary<BooruMediaKey, PostOwner> _active = new();
    // Accepted queue work whose acknowledgement (RecordAccepted) has not completed yet. Requested is already
    // durable (write-ahead), so this only keeps the owner visible for AlreadyQueued and routes a cancel of a
    // fast, already finished job through the durable stored-cancel path.
    private readonly Dictionary<BooruMediaKey, PostOwner> _acceptedAwaitingIntent = new();
    private readonly Dictionary<BooruMediaKey, BooruOriginalDownloadOutcome> _outcomes = new();

    private enum AdmissionMode
    {
        /// <summary>A new explicit request (one-shot or search).</summary>
        Request,
        /// <summary>
        /// A watcher finding. Unlike an explicit request it never overrides a user cancellation, even if the
        /// cancel lands between the watcher's own check and this admission.
        /// </summary>
        WatcherRequest,
        /// <summary>An explicit user retry; it overrides a terminal cancelled/refused/unavailable intent.</summary>
        Retry,
        /// <summary>Only persist an outstanding refusal, even if the caller saw an older state.</summary>
        SaveRefusal,
        /// <summary>Restart recovery; only a still-Requested record without an asset is admitted.</summary>
        Recover
    }

    internal BooruOriginalQueue(DownloadQueue queue, BooruCatalogStore catalog, string outputRoot,
        HttpClient? mediaClient = null, IEnumerable<string>? allowedMediaHosts = null, TimeProvider? timeProvider = null,
        string sourceId = DanbooruPostReference.ProviderId, string instanceId = BooruPostKey.DefaultInstance,
        Func<bool>? isEnabled = null, Func<BooruPostClaim, bool>? allowsContent = null)
        : this(queue, catalog, FixedOutputRoot(outputRoot), mediaClient, allowedMediaHosts, timeProvider,
            sourceId, instanceId, isEnabled, allowsContent)
    { }

    internal BooruOriginalQueue(DownloadQueue queue, BooruCatalogStore catalog, Func<string> getOutputRoot,
        HttpClient? mediaClient = null, IEnumerable<string>? allowedMediaHosts = null, TimeProvider? timeProvider = null,
        string sourceId = DanbooruPostReference.ProviderId, string instanceId = BooruPostKey.DefaultInstance,
        Func<bool>? isEnabled = null, Func<BooruPostClaim, bool>? allowsContent = null)
        : this(queue, catalog, () => (ProfileLease.NormalizeDirectory(getOutputRoot()), null), mediaClient,
            allowedMediaHosts, timeProvider, sourceId, instanceId, isEnabled, allowsContent)
    {
        ArgumentNullException.ThrowIfNull(getOutputRoot);
    }

    internal BooruOriginalQueue(DownloadQueue queue, BooruCatalogStore catalog, Func<DownloadRootBinding?> getConfirmedRoot,
        HttpClient? mediaClient = null, IEnumerable<string>? allowedMediaHosts = null, TimeProvider? timeProvider = null,
        string sourceId = DanbooruPostReference.ProviderId, string instanceId = BooruPostKey.DefaultInstance,
        Func<bool>? isEnabled = null, Func<BooruPostClaim, bool>? allowsContent = null,
        Func<BooruContentFilter>? contentFilter = null)
        : this(queue, catalog, () => getConfirmedRoot() is { } root ? (root.Path, root.Volume) : null, mediaClient,
            allowedMediaHosts, timeProvider, sourceId, instanceId, isEnabled, allowsContent)
    {
        ArgumentNullException.ThrowIfNull(getConfirmedRoot);
        _contentFilter = contentFilter;
    }

    private BooruOriginalQueue(DownloadQueue queue, BooruCatalogStore catalog, Func<(string Path, string? Volume)?> getOutputTarget,
        HttpClient? mediaClient, IEnumerable<string>? allowedMediaHosts, TimeProvider? timeProvider,
        string sourceId, string instanceId, Func<bool>? isEnabled, Func<BooruPostClaim, bool>? allowsContent)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _getOutputTarget = getOutputTarget;
        _sourceId = sourceId;
        _instanceId = instanceId;
        _isEnabled = isEnabled;
        _allowsContent = allowsContent;
        if (!BooruPostKey.IsValidScope(sourceId, instanceId))
            throw new ArgumentException("The Booru source identity is invalid.", nameof(sourceId));
        bool legacy = BooruPostKey.IsLegacyScope(sourceId, instanceId);
        if (!legacy && (mediaClient is null || allowedMediaHosts is null))
            throw new ArgumentException("A Booru source requires its own transport and media host policy.", nameof(mediaClient));
        _allowedMediaHosts = new HashSet<string>(allowedMediaHosts ?? [ProviderMediaHost], StringComparer.OrdinalIgnoreCase);
        if (_allowedMediaHosts.Count == 0 || _allowedMediaHosts.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("At least one explicit provider media host is required.", nameof(allowedMediaHosts));
        _timeProvider = timeProvider ?? TimeProvider.System;
        // The existing media transport: no redirects, shared provider admission and cooldown.
        _provider = new OwnerProvider(mediaClient ?? ProviderHttpClientFactory.GetDefaultClient("danbooru-media"), sourceId, legacy);
    }

    private static Func<string> FixedOutputRoot(string outputRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        string normalized = ProfileLease.NormalizeDirectory(outputRoot);
        return () => normalized;
    }

    /// <summary>Raised outside locks whenever a post's visible download state changes.</summary>
    internal event Action<BooruOriginalDownloadOutcome>? OutcomeChanged;
    internal event Action? ContentChangedForResults;

    // Deterministic test observer: counts catalog links performed for a committed receipt.
    internal Action<string, string>? LinkingForTests { get; set; }

    // Deterministic test hook: runs after the queue accepted a job and before its Requested intent is
    // recorded, i.e. exactly in the window where a cancel or a fast completion can overtake admission.
    internal Func<string, Task>? AfterQueueAcceptedForTests { get; set; }

    /// <summary>The latest in-process state per post; durable success is the catalog link only.</summary>
    internal IReadOnlyDictionary<string, BooruOriginalDownloadOutcome> Snapshot()
    {
        lock (_sync) return _outcomes.ToDictionary(entry => entry.Key.Post.PostId, entry => entry.Value, StringComparer.Ordinal);
    }

    internal IReadOnlyDictionary<string, BooruOriginalDownloadOutcome> Snapshot(IEnumerable<string> postIds)
    {
        Dictionary<string, BooruOriginalDownloadOutcome> outcomes = new(StringComparer.Ordinal);
        lock (_sync)
            foreach (string id in postIds)
                if (_outcomes.TryGetValue(KeyFor(id), out BooruOriginalDownloadOutcome? outcome))
                    outcomes[id] = outcome;
        return outcomes;
    }

    /// <summary>Number of runtime owners that have not reached a terminal outcome yet.</summary>
    internal int ActiveCount
    {
        get { lock (_sync) return _active.Count; }
    }

    /// <summary>
    /// Persists the provider claim and the finding that explains this explicit request, then admits the
    /// original into the shared queue. A one-shot never creates a watcher; a watcher finding never marks
    /// anything but this single post.
    /// <para>
    /// The finding is provenance only and never makes the post pending: the durable
    /// <see cref="BooruOriginalIntent.Requested"/> is written ahead of the queue offer and replaced by
    /// <see cref="BooruOriginalIntent.NotAdmitted"/> when a refusal is successfully saved.
    /// An unacceptable original is recorded as <see cref="BooruOriginalIntent.Unavailable"/>; the claim
    /// itself is kept so a later, richer provider answer can still be evaluated.
    /// </para>
    /// </summary>
    internal async Task<BooruOriginalAdmission> AdmitAsync(BooruPostClaim post, BooruFindingKind kind,
        string? watcherId = null, string? query = null, CancellationToken cancellationToken = default,
        long? observationStamp = null, BooruCatalogPageBatch? pageBatch = null, ProfileAdmissionToken? admission = null)
    {
        ArgumentNullException.ThrowIfNull(post);
        cancellationToken.ThrowIfCancellationRequested();
        AdmissionMode mode = kind == BooruFindingKind.Watcher ? AdmissionMode.WatcherRequest : AdmissionMode.Request;
        if (!Owns(post.Identity) || !post.Identity.IsValid)
            throw new ArgumentException("The Booru post belongs to a different source or has an invalid identity.", nameof(post));
        Observation observation = new(post, kind, watcherId, query, _timeProvider.GetUtcNow(),
            observationStamp ?? BooruObservationClock.Next(), pageBatch, admission);
        return (await AdmitStoredAsync(BooruMediaKey.Original(post.Identity), mode, cancellationToken, observation).ConfigureAwait(false))!;
    }

    internal Task<bool> WithdrawOriginalAsync(BooruPostKey identity, CancellationToken cancellationToken) =>
        WithdrawOriginalAsync(identity, BooruObservationClock.Next(), cancellationToken);

    internal Task<bool> WithdrawOriginalAsync(BooruPostKey identity, long observationStamp,
        CancellationToken cancellationToken) => ObserveContentAsync(
            new(identity.SourceId, identity.PostId, BooruPostClaimPresence.None,
                InstanceId: identity.InstanceId == BooruPostKey.DefaultInstance ? null : identity.InstanceId),
            observationStamp, cancellationToken, withdrawOriginal: true);

    /// <summary>Orders a provider's withdrawal and content evidence with admission and publication.</summary>
    internal async Task<bool> ObserveContentAsync(BooruPostClaim post, long observationStamp,
        CancellationToken cancellationToken, bool withdrawOriginal = false, ProfileAdmissionToken? admission = null)
    {
        if (!Owns(post.Identity) || !post.Identity.IsValid)
            throw new ArgumentException("The Booru post belongs to a different source or has an invalid identity.", nameof(post));
        withdrawOriginal |= WithdrawsOriginal(post);
        PostOwner? withdrawn = null;
        bool changed;
        try
        {
            using (await _admissionGate.EnterAsync(cancellationToken).ConfigureAwait(false))
            {
                BooruMediaKey key = BooruMediaKey.Original(post.Identity);
                bool withdraw = withdrawOriginal && observationStamp > _originalObservationStamps.GetValueOrDefault(key, _startupStamp);
                if (!withdrawOriginal) RecordAvailableObservation(post, observationStamp);
                ContentObservation previous = ContentEvidence(post.Identity);
                BooruPostClaimPresence fresh = FreshContentFields(post, observationStamp, previous);
                BooruPostClaim? observedMedia = post.Fields.HasFlag(BooruPostClaimPresence.Media) && observationStamp > _startupStamp
                    && observationStamp >= _originalObservationStamps.GetValueOrDefault(key, _startupStamp) ? post : null;
                if (fresh == 0 && !withdraw && !previous.NeedsPersistence
                    && !(observedMedia is not null && _catalog.NeedsContentConfirmation(post.Identity))) return false;

                PostOwner? owner = FindOwner(key);
                using var publication = owner == null ? null : await owner.PublicationGate.EnterAsync(cancellationToken).ConfigureAwait(false);
                if (withdraw)
                {
                    owner?.WithdrawOriginal();
                    withdrawn = owner;
                    RecordUnavailableStamp(key, observationStamp);
                }

                ContentObservation next = previous.Advance(post, fresh, observationStamp);
                bool pendingWithdrawal = withdraw || (previous.PendingWithdrawal
                    && _originalObservationStamps.GetValueOrDefault(key) == UnavailableSince(key, false));
                _contentObservations[post.Identity] = next with { NeedsPersistence = true, PendingWithdrawal = pendingWithdrawal };
                changed = PersistObservedContent(post.Identity, previous, next.Known, pendingWithdrawal, cancellationToken,
                    observedMedia, admission);
                _contentObservations[post.Identity] = next with { NeedsPersistence = false, PendingWithdrawal = false };
            }
        }
        catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception))
        {
            ContentChangedForResults?.Invoke();
            throw;
        }
        finally
        {
            if (withdrawn != null) _queue.CancelDownloadsForThread(withdrawn);
        }
        if (changed) ContentChangedForResults?.Invoke();
        return changed;
    }

    private bool PersistObservedContent(BooruPostKey key, ContentObservation previous, BooruPostClaim? known,
        bool withdraw, CancellationToken cancellationToken, BooruPostClaim? observedMedia, ProfileAdmissionToken? admission)
    {
        var attempted = known?.Fields ?? BooruPostClaimPresence.None;
        try
        {
            BooruPostRecord? record = _catalog.TryGetPost(key);
            bool changedSinceReceipt = previous.Known is { } unstored && known is not null && ContentChanged(unstored, known);
            if (record is null && !withdraw && !changedSinceReceipt && !_catalog.NeedsContentConfirmation(key) && !_catalog.HasSavedTab(key))
                return known is not null && (!BooruContentFilter.Check(known, _contentFilter?.Invoke()).IsAllowed
                    || _allowsContent?.Invoke(known) == false);

            attempted = known is null ? BooruPostClaimPresence.None
                : record is null ? known.Fields : ChangedFields(record.Post, known);
            var update = known is null || attempted == 0 ? null : ContentIdentity(known).WithContent(known, attempted);
            if (update is null && !withdraw && !_catalog.NeedsContentConfirmation(key)) return false;
            return _catalog.SaveObservedContent(key, _timeProvider.GetUtcNow(), cancellationToken,
                update, withdraw, known?.Fields ?? BooruPostClaimPresence.None, observedMedia, admission);
        }
        catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception)
            || exception is OperationCanceledException)
        {
            _catalog.MarkContentUnconfirmed(key, attempted | (withdraw ? BooruPostClaimPresence.Media : 0), admission);
            throw;
        }
    }

    private static bool RatingChanged(BooruPostClaim current, BooruPostClaim update) =>
        update.Fields.HasFlag(BooruPostClaimPresence.Rating)
        && (!current.Fields.HasFlag(BooruPostClaimPresence.Rating)
            || current.Rating != update.Rating || current.RawRating != update.RawRating);

    private static bool TagsChanged(BooruPostClaim current, BooruPostClaim update) =>
        update.Fields.HasFlag(BooruPostClaimPresence.Tags)
        && (!current.Fields.HasFlag(BooruPostClaimPresence.Tags) || current.TagsIncomplete != update.TagsIncomplete
            || !update.TagsIncomplete && !current.Tags.SequenceEqual(update.Tags));

    private static bool ContentChanged(BooruPostClaim current, BooruPostClaim update) => ChangedFields(current, update) != 0;

    private static BooruPostClaimPresence ChangedFields(BooruPostClaim current, BooruPostClaim update)
    {
        BooruPostClaimPresence fields = BooruPostClaimPresence.None;
        if (RatingChanged(current, update)) fields |= BooruPostClaimPresence.Rating;
        if (TagsChanged(current, update)) fields |= BooruPostClaimPresence.Tags;
        if (update.Fields.HasFlag(BooruPostClaimPresence.Score)
            && (!current.Fields.HasFlag(BooruPostClaimPresence.Score) || current.Score != update.Score))
            fields |= BooruPostClaimPresence.Score;
        return fields;
    }

    private sealed record ContentObservation(long RatingStamp, long TagsStamp, long ScoreStamp, BooruPostClaim? Known = null,
        bool NeedsPersistence = false, bool PendingWithdrawal = false)
    {
        internal ContentObservation Advance(BooruPostClaim post, BooruPostClaimPresence fields, long stamp)
        {
            if (fields == 0) return this;
            BooruPostClaim known = (Known ?? ContentIdentity(post)).WithContent(post, fields);
            return new(fields.HasFlag(BooruPostClaimPresence.Rating) ? stamp : RatingStamp,
                fields.HasFlag(BooruPostClaimPresence.Tags) ? stamp : TagsStamp,
                fields.HasFlag(BooruPostClaimPresence.Score) ? stamp : ScoreStamp, known, NeedsPersistence, PendingWithdrawal);
        }
    }

    private ContentObservation ContentEvidence(BooruPostKey key) =>
        _contentObservations.GetValueOrDefault(key) ?? new(_startupStamp, _startupStamp, _startupStamp);

    private static BooruPostClaim ContentIdentity(BooruPostClaim post) =>
        new(post.SourceId, post.PostId, BooruPostClaimPresence.None, InstanceId: post.InstanceId);

    private static BooruPostClaimPresence FreshContentFields(BooruPostClaim post, long stamp, ContentObservation evidence)
    {
        BooruPostClaimPresence fields = post.Fields & ContentFields;
        if (stamp <= evidence.RatingStamp) fields &= ~BooruPostClaimPresence.Rating;
        if (stamp <= evidence.TagsStamp) fields &= ~BooruPostClaimPresence.Tags;
        if (stamp <= evidence.ScoreStamp) fields &= ~BooruPostClaimPresence.Score;
        return fields;
    }

    private static BooruPostClaim CurrentContent(BooruPostClaim candidate, long stamp, BooruPostClaim? stored,
        ContentObservation evidence)
    {
        // A missing field has no authority, regardless of the observation's age.
        BooruPostClaimPresence useKnown = ContentFields & ~FreshContentFields(candidate, stamp, evidence);
        if (evidence.Known is { } known && !evidence.NeedsPersistence)
            candidate = candidate.WithContent(known, useKnown & known.Fields);
        if (stored is not null)
        {
            var storedFields = useKnown & stored.Fields;
            // A restored tab has no receipt stamp. Both durable sources can raise the rating,
            // but an unsequenced lower rating cannot establish that the higher one was superseded.
            if (stamp == 0 && candidate.Fields.HasFlag(BooruPostClaimPresence.Rating) && candidate.Rating > stored.Rating)
                storedFields &= ~BooruPostClaimPresence.Rating;
            candidate = candidate.WithContent(stored, storedFields);
        }
        // Unpersisted in-session evidence has not reached the catalog yet, so it supersedes stale stored fields.
        if (evidence.Known is { } pending && evidence.NeedsPersistence)
            candidate = candidate.WithContent(pending, useKnown & pending.Fields);
        return candidate;
    }

    internal bool AllowsResultContent(BooruPostClaim candidate, long stamp, BooruPostClaim? stored, out BooruPostClaim current)
    {
        ContentObservation evidence = ContentEvidence(candidate.Identity);
        current = CurrentContent(candidate, stamp, stored, evidence);
        if (!AllowsContent(current)) return false;
        // An undated cached row and durable catalog evidence can fill gaps, but neither can erase the other's veto.
        if (stamp == 0 && !BooruContentFilter.AllowsUnsequenced(candidate, stored ?? current, AllowsContent))
            return false;
        // Enforce both in-session observation evidence and stored catalog evidence against non-fresh fields,
        // so neither a stale catalog snapshot nor an older in-session observation can downgrade a stricter claim.
        BooruPostClaimPresence useKnown = ContentFields & ~FreshContentFields(candidate, stamp, evidence);
        if (evidence.Known is { } known)
        {
            BooruPostClaimPresence knownFields = useKnown & known.Fields;
            if (knownFields != 0 && !AllowsContent(current.WithContent(known, knownFields))) return false;
        }
        if (stored is not null)
        {
            BooruPostClaimPresence storedFields = useKnown & stored.Fields;
            if (storedFields != 0 && !AllowsContent(current.WithContent(stored, storedFields))) return false;
        }
        return true;
    }

    private bool AllowsObservedContent(BooruPostClaim post) =>
        ContentEvidence(post.Identity).Known is not { } known
        || AllowsContent(post.WithContent(known, known.Fields));

    private PostOwner? FindOwner(BooruMediaKey key)
    {
        lock (_sync)
            return _active.TryGetValue(key, out PostOwner? owner) ? owner : _acceptedAwaitingIntent.GetValueOrDefault(key);
    }

    internal long? UnavailableSince(string postId, bool knownUnavailable) =>
        UnavailableSince(KeyFor(postId), knownUnavailable);

    private long? UnavailableSince(BooruMediaKey identity, bool knownUnavailable)
    {
        // The startup fallback protects persisted withdrawals and Unavailable records from restored observations.
        lock (_sync)
            return _unavailableStamps.TryGetValue(identity, out long stamp) ? stamp
                : knownUnavailable ? _startupStamp : null;
    }

    private void RecordAvailableObservation(BooruPostClaim post, long stamp)
    {
        if (!post.Fields.HasFlag(BooruPostClaimPresence.Media)) return;
        BooruMediaKey key = BooruMediaKey.Original(post.Identity);
        if (stamp > _originalObservationStamps.GetValueOrDefault(key, _startupStamp) && TryPlan(post, out _, out _))
            _originalObservationStamps[key] = stamp;
    }

    private void RecordUnavailableStamp(BooruMediaKey identity, long? observationStamp = null)
    {
        long stamp = observationStamp ?? BooruObservationClock.Next();
        _originalObservationStamps[identity] = stamp;
        lock (_sync) _unavailableStamps[identity] = stamp;
    }

    /// <summary>Saves an outstanding refusal or re-admits a stored post without adding a finding.</summary>
    internal async Task<BooruOriginalAdmission> RetryAsync(string postId, CancellationToken cancellationToken = default)
    {
        BooruMediaKey identity = KeyFor(postId);
        if (!identity.Post.IsValid) throw new ArgumentException("The Booru post id is invalid.", nameof(postId));
        return (await AdmitStoredAsync(identity, AdmissionMode.Retry, cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>Retries the stored original, or admits the result claim if no original has been observed locally.</summary>
    internal async Task<BooruOriginalAdmission> RetryAsync(BooruPostClaim post, BooruFindingKind kind, string? query,
        long observationStamp, CancellationToken cancellationToken)
    {
        if (!Owns(post.Identity) || !post.Identity.IsValid)
            throw new ArgumentException("The Booru post belongs to a different source or has an invalid identity.", nameof(post));
        Observation fallback = new(post, kind, null, query, _timeProvider.GetUtcNow(), observationStamp);
        return (await AdmitStoredAsync(BooruMediaKey.Original(post.Identity), AdmissionMode.Retry, cancellationToken,
            retryFallback: fallback).ConfigureAwait(false))!;
    }

    internal async Task<BooruOriginalAdmission> SaveRefusalAsync(string postId, CancellationToken cancellationToken)
    {
        BooruMediaKey identity = KeyFor(postId);
        if (!identity.Post.IsValid) throw new ArgumentException("The Booru post id is invalid.", nameof(postId));
        return await AdmitStoredAsync(identity, AdmissionMode.SaveRefusal, cancellationToken).ConfigureAwait(false)
            ?? new BooruOriginalAdmission(BooruOriginalAdmissionStatus.NotAdmitted, identity,
                Task.FromResult(new BooruOriginalDownloadOutcome(BooruOriginalDownloadState.NotAdmitted, identity)));
    }

    /// <summary>
    /// Stored posts whose original was explicitly requested and is still awaiting a committed local asset.
    /// A cancelled, unavailable or queue-refused request is deliberately not pending, so a restart never
    /// silently re-admits work the user did not ask for. A queue stop is not a cancellation: an
    /// interrupted request stays pending.
    /// </summary>
    internal IReadOnlyList<BooruPostRecord> GetPendingOriginals() => _catalog.ReadPendingOriginals(Owns);

    /// <summary>
    /// Restart recovery: re-admits every pending stored original from local data only. A medium that was
    /// committed before a crash is restored and linked without a network transfer. Each record is re-read
    /// under the admission gate, so a post cancelled or linked after the pending scan is skipped. One
    /// record's admission failure keeps its durable request. Admissions are serial within each stored output
    /// root and volume so a blocked target cannot hold up the others. Cancellation drains all in-progress admissions and
    /// returns their results, including interruptions. Jobs already handed to the queue keep their ownership.
    /// </summary>
    internal async Task<IReadOnlyList<BooruOriginalAdmission>> RecoverPendingAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<BooruPostRecord> pending = GetPendingOriginals();
        BooruOriginalAdmission?[] admitted = new BooruOriginalAdmission?[pending.Count];
        // Keep one admission in flight per stored target. Unbound requests share a separate sequence and still
        // resolve the current output root when admitted. The shared queue enforces its normal capacity limits.
        var byTarget = pending.Select((record, index) => (Record: record, Index: index))
            .GroupBy(entry => (Root: OperatingSystem.IsWindows()
                ? entry.Record.OriginalOutputRoot?.ToUpperInvariant() : entry.Record.OriginalOutputRoot,
                entry.Record.OriginalOutputVolume));
        await Task.WhenAll(byTarget.Select(RecoverRootAsync)).ConfigureAwait(false);
        return admitted.OfType<BooruOriginalAdmission>().ToArray();

        async Task RecoverRootAsync(IEnumerable<(BooruPostRecord Record, int Index)> records)
        {
            foreach ((BooruPostRecord record, int index) in records)
            {
                if (cancellationToken.IsCancellationRequested || !IsEnabled) break;
                BooruMediaKey identity = record.OriginalIdentity;
                try
                {
                    admitted[index] = await AdmitStoredAsync(identity, AdmissionMode.Recover, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    // This record keeps its stored intent; the others are still recovered.
                    BooruOriginalDownloadOutcome interrupted = new(BooruOriginalDownloadState.Interrupted, identity,
                        Failure: exception.Message);
                    admitted[index] = new(BooruOriginalAdmissionStatus.NotAdmitted, identity, Task.FromResult(interrupted));
                }
            }
        }
    }

    /// <summary>
    /// Cancels the original of a post. The decision is durable before this returns: the post is recorded as
    /// <see cref="BooruOriginalIntent.Cancelled"/> and is never re-admitted by restart recovery. This holds
    /// for a running, queued or still-admitting job and for a stored request without a runtime owner (for
    /// example after a failed transfer or before recovery ran). A completed link is never turned into a
    /// cancellation. True means a pending original became cancelled by this call.
    /// </summary>
    internal async Task<bool> CancelAsync(string postId)
    {
        BooruMediaKey identity = KeyFor(postId);
        if (!identity.Post.IsValid) throw new ArgumentException("The Booru post id is invalid.", nameof(postId));
        bool cancelled = false;
        while (true)
        {
            PostOwner? owner;
            bool storedCancellation = false;
            BooruOriginalDownloadOutcome? storedOutcome = null;
            await _admissionGate.WaitAsync().ConfigureAwait(false);
            bool holdsGate = true;
            try
            {
                lock (_sync)
                {
                    _active.TryGetValue(identity, out owner);
                    if (owner is null) _acceptedAwaitingIntent.TryGetValue(identity, out owner);
                }
                // A staged watcher owner is not yet durable in the catalog; wait for the page batch to commit or
                // abandon before recording a cancellation so the post exists on disk (or no false cancel is reported).
                if (owner is { StagedPage: { } stagedPage } && !stagedPage.Publication.IsCompleted)
                {
                    holdsGate = false;
                    _admissionGate.Release();
                    await Task.WhenAny(stagedPage.Publication, owner.Completion).ConfigureAwait(false);
                    continue;
                }
                // Without a runtime owner the stored request is cancelled here. An accepted owner that has
                // already finished but is still waiting for RecordAccepted is handled by the same durable
                // path, even though its record may still have OriginalIntent.None.
                if (owner == null)
                    storedCancellation = CancelStoredRequest(identity, acceptedWithoutIntent: false);
                else if (!IsActive(owner) && owner.Completion.IsCompleted)
                    storedCancellation = CancelStoredRequest(identity, acceptedWithoutIntent: true);
                else
                    // Set before the queue cancel: a refused admission or a stop that races with this cancel
                    // then settles as Cancelled instead of NotAdmitted/Interrupted.
                    owner.RequestCancel();
                if (storedCancellation)
                {
                    storedOutcome = new BooruOriginalDownloadOutcome(BooruOriginalDownloadState.Cancelled, identity);
                    lock (_sync) _outcomes[identity] = storedOutcome;
                }
            }
            finally { if (holdsGate) _admissionGate.Release(); }

            if (owner == null || storedCancellation)
            {
                // Publish only after releasing _admissionGate. Observers are allowed to synchronously issue
                // another admission/cancel and must never deadlock behind this stored cancellation.
                if (storedOutcome is not null) RaiseOutcome(storedOutcome);
                return storedCancellation | cancelled;
            }

            await _queue.CancelDownloadsForThreadAsync(owner).ConfigureAwait(false);
            // The queue normally reported the cancellation already; this is the fallback for an owner it
            // never notified (still admitting, or the job had just finished).
            Settle(owner, new BooruOriginalDownloadOutcome(BooruOriginalDownloadState.Cancelled, identity),
                BooruOriginalIntent.Cancelled);
            BooruOriginalDownloadOutcome final = await owner.Completion.ConfigureAwait(false);
            if (final.State == BooruOriginalDownloadState.Linked) return cancelled;
            cancelled |= final.State == BooruOriginalDownloadState.Cancelled;
            // Otherwise the job reached a non-success state first (failed download or link) and its request
            // may still be durable: the next pass cancels that stored request, or a newer owner.
        }
    }

    private bool IsActive(PostOwner owner)
    {
        lock (_sync) return IsActiveLocked(owner);
    }

    private bool IsActiveLocked(PostOwner owner) =>
        _active.TryGetValue(owner.Plan.Identity, out PostOwner? current) && ReferenceEquals(current, owner);

    /// <summary>Caller holds the admission gate and has verified that no runtime owner is active.</summary>
    private bool CancelStoredRequest(BooruMediaKey identity, bool acceptedWithoutIntent)
    {
        BooruPostRecord? record = FindRecord(identity);
        if (record is not { } || record.LocalAssetId is not null
            || record.OriginalIntent == BooruOriginalIntent.Linked)
            return false;
        if (!record.HasPendingOriginal && !acceptedWithoutIntent) return false;
        _catalog.SetOriginalIntent(identity.Post, BooruOriginalIntent.Cancelled,
            CancellationToken.None);
        return true;
    }

    private BooruPostRecord? FindRecord(BooruMediaKey identity) => _catalog.TryGetPost(identity.Post);

    private BooruMediaKey KeyFor(string postId) => BooruMediaKey.Original(new BooruPostKey(_sourceId, _instanceId, postId));

    private bool IsEnabled => _isEnabled?.Invoke() ?? true;

    internal bool AllowsContent(BooruPostClaim post) =>
        BooruContentFilter.Check(post, _contentFilter?.Invoke(), _catalog.NeedsContentConfirmation(post.Identity),
            inProgress: _catalog.ObservationsInProgress(post.Identity)).IsAllowed
        && (_allowsContent?.Invoke(post) ?? true);

    private bool AllowsInFlightObservations(BooruPostClaim current)
    {
        foreach (var incoming in _catalog.ObservationsInProgress(current.Identity))
        {
            if (WithdrawsOriginal(incoming) || !AllowsContent(current.WithContent(incoming, incoming.Fields & ContentFields))) return false;
        }
        return true;
    }

    private static bool WithdrawsOriginal(BooruPostClaim post) => post.IsDeleted || post.IsBanned
        || (post.Fields.HasFlag(BooruPostClaimPresence.Media)
            && !post.Media.Any(variant => variant.Role == BooruPostClaimMediaRole.Original && variant.Url is not null));

    internal bool Owns(BooruPostKey identity) => identity.SourceId == _sourceId && identity.InstanceId == _instanceId;

    /// <summary>The claim and finding an explicit request stores in the same write as its intent.</summary>
    private sealed record Observation(BooruPostClaim Post, BooruFindingKind Kind, string? WatcherId, string? Query,
        DateTimeOffset ObservedAtUtc, long ObservationStamp, BooruCatalogPageBatch? PageBatch = null,
        ProfileAdmissionToken? Admission = null);

    private enum AdmissionStep { AlreadyLinked, AlreadyQueued, NotPending, KeptCancelled, SaveRefusal, Unavailable, ContentBlocked, Admit }

    /// <summary>
    /// The admission decision for a stored (or just merged) record. Pure: it reads only its arguments, so it may run
    /// inside the catalog's write lock. A linked record wins over an owner that is just finishing its link.
    /// </summary>
    private AdmissionStep Decide(BooruPostRecord record, AdmissionMode mode, PostOwner? existing, bool refusalPending,
        out BooruOriginalDownloadPlan? plan, out BooruOriginalSelectionError error)
    {
        plan = null;
        error = default;
        if (!AllowsContent(record.Post)) return AdmissionStep.ContentBlocked;
        if (record.LocalAssetId != null) return AdmissionStep.AlreadyLinked;
        if (existing != null)
            return TryPlan(record.Post, out plan, out error) ? AdmissionStep.AlreadyQueued : AdmissionStep.Unavailable;
        if (mode == AdmissionMode.Recover && !record.HasPendingOriginal) return AdmissionStep.NotPending;
        if (refusalPending && record.HasPendingOriginal) return AdmissionStep.SaveRefusal;
        if (mode == AdmissionMode.SaveRefusal) return AdmissionStep.NotPending;
        // Nothing is written for a kept cancellation: the stored cancellation stays the durable decision.
        if (mode == AdmissionMode.WatcherRequest && record.OriginalIntent == BooruOriginalIntent.Cancelled)
            return AdmissionStep.KeptCancelled;
        // An explicit retry overrides a previously recorded terminal outcome (unavailable/not admitted/cancelled):
        // the plan below records either Unavailable or the write-ahead Requested over it.
        return TryPlan(record.Post, out plan, out error) ? AdmissionStep.Admit : AdmissionStep.Unavailable;
    }

    /// <summary>
    /// Acts on the current stored record. Recovery and refusal-only requests return null if there is no work to do.
    /// </summary>
    private async Task<BooruOriginalAdmission?> AdmitStoredAsync(BooruMediaKey identity, AdmissionMode mode,
        CancellationToken cancellationToken, Observation? request = null, Observation? retryFallback = null)
    {
        while (true)
        {
            Observation? observation = request;
            PostOwner? owner = null;
            PostOwner? retiring = null;
            PostOwner? cancelAfterGate = null;
            BooruOriginalAdmission? immediate = null;
            BooruOriginalDownloadOutcome? publishAfterGate = null;
            await _admissionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            bool holdsGate = true;
            try
            {
                if (!IsEnabled) return mode == AdmissionMode.Recover ? null : SourceUnavailable(identity);
                if (_catalog.NeedsContentConfirmation(identity.Post)
                    || observation is { ObservationStamp: 0 } cached && !AllowsContent(cached.Post))
                    return ContentBlocked(identity);
                PostOwner? existing;
                bool refusalPending;
                lock (_sync)
                {
                    if (!_active.TryGetValue(identity, out existing)) _acceptedAwaitingIntent.TryGetValue(identity, out existing);
                    if (existing is { IsWithdrawn: true } && existing.Completion.IsCompleted && !IsActiveLocked(existing))
                        existing = null;
                    refusalPending = _outcomes.TryGetValue(identity, out BooruOriginalDownloadOutcome? last)
                        && last.State == BooruOriginalDownloadState.RefusalPending;
                }
                // A staged owner reserves the identity, but is not yet evidence of a request. Wait outside
                // the gate, then re-read the catalog: a failed page leaves nothing for a manual call to join.
                if (existing is { StagedPage: { } stagedPage } && !stagedPage.Publication.IsCompleted
                    && !ReferenceEquals(stagedPage, observation?.PageBatch))
                {
                    // Another batch must replay, rather than potentially waiting on one of its own competitors.
                    if (observation?.PageBatch is not null) throw new BooruCatalogStore.PagePublicationCancelledException();
                    holdsGate = false;
                    _admissionGate.Release();
                    await Task.WhenAny(stagedPage.Publication, existing.Completion).WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }
                // Select the fallback under the admission gate, alongside provider withdrawals.
                // A missing media field isn't a withdrawal; a withheld/absent original in a media
                // observation, a tombstone or an existing original decision must stay authoritative.
                bool metadataOnlyRetry = false;
                if (retryFallback is { } fallback)
                {
                    BooruPostRecord? stored = FindRecord(identity);
                    metadataOnlyRetry = stored is not null && IsMetadataOnly(stored);
                    if (stored is null || metadataOnlyRetry)
                    {
                        if (ContentEvidence(identity.Post).PendingWithdrawal
                            || fallback.ObservationStamp == 0 && !AllowsContent(fallback.Post))
                            return ContentBlocked(identity);
                        observation = fallback;
                    }
                }
                // Never let an old observation write a claim or intent over a provider withdrawal.
                if (!metadataOnlyRetry && observation is { } incoming && IsStaleUnavailable(identity, incoming.ObservationStamp))
                {
                    BooruOriginalDownloadOutcome staleUnavailable = new(BooruOriginalDownloadState.Unavailable, identity,
                        BooruOriginalSelectionError.OriginalUrlMissing);
                    return new(BooruOriginalAdmissionStatus.Unavailable, identity, Task.FromResult(staleUnavailable),
                        BooruOriginalSelectionError.OriginalUrlMissing);
                }

                if (existing is { IsWithdrawn: true })
                {
                    if (observation is null)
                    {
                        if (mode == AdmissionMode.Recover) return null;
                        BooruOriginalDownloadOutcome withdrawn = new(BooruOriginalDownloadState.Unavailable, identity,
                            BooruOriginalSelectionError.OriginalUrlMissing);
                        return new(BooruOriginalAdmissionStatus.Unavailable, identity, Task.FromResult(withdrawn),
                            BooruOriginalSelectionError.OriginalUrlMissing);
                    }
                    if (!TryPlan(observation.Post, out _, out BooruOriginalSelectionError planError))
                    {
                        BooruOriginalDownloadOutcome withdrawn = new(BooruOriginalDownloadState.Unavailable, identity, planError);
                        return new(BooruOriginalAdmissionStatus.Unavailable, identity, Task.FromResult(withdrawn), planError);
                    }
                    // The existing owner was withdrawn and can never fulfill a fresh valid claim.
                    // Retire it outside _admissionGate and then admit a fresh owner with Requested.
                    retiring = existing;
                }
                else
                {
                    AdmissionStep step = AdmissionStep.NotPending;
                    BooruOriginalDownloadPlan? plan = null;
                    BooruOriginalSelectionError error = default;
                    bool wasRequested = false;
                    BooruPostRecord record;
                    if (observation is { } seen)
                    {
                        using var publication = existing == null ? null
                            : await existing.PublicationGate.EnterAsync(cancellationToken).ConfigureAwait(false);
                        ContentObservation evidence = ContentEvidence(identity.Post);
                        BooruPostRecord? stored = FindRecord(identity);
                        if (!AllowsResultContent(seen.Post, seen.ObservationStamp, stored?.Post, out BooruPostClaim claim))
                            return ContentBlocked(identity);
                        // One durable write for the claim, its finding and the decided intent (write-ahead Requested or
                        // Unavailable). The decision runs on the merged record inside the catalog write. Only this
                        // persistence boundary is translated; an IOException later returned by the shared queue must stay
                        // an admission_failed result for the watcher.
                        try
                        {
                            record = _catalog.RecordObservation(claim, seen.ObservedAtUtc, seen.Kind, seen.WatcherId, seen.Query,
                                merged =>
                                {
                                    wasRequested = merged.OriginalIntent == BooruOriginalIntent.Requested;
                                    step = Decide(merged, mode, existing, refusalPending, out plan, out error);
                                    return step switch
                                    {
                                        AdmissionStep.SaveRefusal => (BooruOriginalIntentUpdate)BooruOriginalIntent.NotAdmitted,
                                        AdmissionStep.Unavailable => BooruOriginalIntent.Unavailable,
                                         AdmissionStep.Admit when !wasRequested => new BooruOriginalIntentUpdate(
                                             BooruOriginalIntent.Requested, AwaitingAdmission: true),
                                        _ => null
                                    };
                                }, cancellationToken, seen.PageBatch, seen.Admission);
                        }
                        catch (Exception exception) when (step == AdmissionStep.SaveRefusal
                            && BooruCatalogPersistenceException.IsStoreWriteFailure(exception))
                        {
                            return PendingRefusal(identity, exception.Message);
                        }
                        catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception))
                        {
                            throw new BooruCatalogPersistenceException(exception);
                        }
                        var fresh = FreshContentFields(seen.Post, seen.ObservationStamp, evidence);
                        if (fresh != 0 || evidence.NeedsPersistence)
                            _contentObservations[identity.Post] = evidence.Advance(seen.Post, fresh, seen.ObservationStamp)
                                with { NeedsPersistence = seen.PageBatch is not null && (evidence.NeedsPersistence || fresh != 0) };
                        RecordAvailableObservation(seen.Post, seen.ObservationStamp);
                        if (step == AdmissionStep.Unavailable)
                        {
                            existing?.WithdrawOriginal();
                            cancelAfterGate = existing;
                            RecordUnavailableStamp(identity);
                        }
                        else if (step == AdmissionStep.AlreadyQueued && existing is not null
                            && (existing.IsWithdrawn || !existing.MatchesPlan(plan!)))
                        {
                            // A fresh valid observation replaced the active owner's claim; retire the old owner and re-admit.
                            existing.WithdrawOriginal();
                            retiring = existing;
                        }
                    }
                    else
                    {
                        record = FindRecord(identity) ?? throw new InvalidOperationException("The provider post is not stored locally.");
                        wasRequested = record.OriginalIntent == BooruOriginalIntent.Requested;
                        step = AllowsObservedContent(record.Post)
                            ? Decide(record, mode, existing, refusalPending, out plan, out error)
                            : AdmissionStep.ContentBlocked;
                        if (step == AdmissionStep.SaveRefusal)
                        {
                            try
                            {
                                _catalog.SetOriginalIntent(identity.Post,
                                    BooruOriginalIntent.NotAdmitted, cancellationToken);
                            }
                            catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception))
                            {
                                return PendingRefusal(identity, exception.Message);
                            }
                        }
                        if (step == AdmissionStep.Unavailable)
                        {
                            _catalog.SetOriginalIntent(identity.Post,
                                BooruOriginalIntent.Unavailable, cancellationToken);
                            RecordUnavailableStamp(identity);
                        }
                        // Keep the request durable before exposing it as Queued, but bind the root only at admission.
                        else if (step == AdmissionStep.Admit && !wasRequested)
                            _catalog.SetOriginalIntent(identity.Post,
                                new BooruOriginalIntentUpdate(BooruOriginalIntent.Requested, AwaitingAdmission: true),
                                cancellationToken);
                    }

                    if (retiring is null)
                    {
                        switch (step)
                        {
                            case AdmissionStep.AlreadyLinked:
                                if (record.LocalPath is { } localPath
                                    && LegacyTrashMediaAccess.IsReserved(_catalog.ProfileLease.ProfileDirectory, localPath))
                                {
                                    var parked = new BooruOriginalDownloadOutcome(BooruOriginalDownloadState.Unavailable, identity);
                                    return new(BooruOriginalAdmissionStatus.InMediaTrash, identity, Task.FromResult(parked));
                                }
                                BooruOriginalDownloadOutcome linked = new(BooruOriginalDownloadState.Linked, identity,
                                    AssetId: record.LocalAssetId, LocalPath: record.LocalPath);
                                return new(BooruOriginalAdmissionStatus.AlreadyLinked, identity, Task.FromResult(linked));
                            case AdmissionStep.AlreadyQueued:
                                return new(BooruOriginalAdmissionStatus.AlreadyQueued, identity, existing!.Completion);
                            case AdmissionStep.NotPending:
                                return null;
                            case AdmissionStep.KeptCancelled:
                                BooruOriginalDownloadOutcome kept = new(BooruOriginalDownloadState.Cancelled, identity);
                                return new(BooruOriginalAdmissionStatus.NotAdmitted, identity, Task.FromResult(kept));
                            case AdmissionStep.SaveRefusal:
                                publishAfterGate = new(BooruOriginalDownloadState.NotAdmitted, identity);
                                immediate = new(BooruOriginalAdmissionStatus.NotAdmitted, identity, Task.FromResult(publishAfterGate));
                                break;
                            case AdmissionStep.ContentBlocked:
                                immediate = ContentBlocked(identity);
                                publishAfterGate = immediate.Completion.Result;
                                break;
                            case AdmissionStep.Unavailable:
                                BooruOriginalDownloadOutcome unavailable = new(BooruOriginalDownloadState.Unavailable, identity, error);
                                immediate = new(BooruOriginalAdmissionStatus.Unavailable, identity, Task.FromResult(unavailable), error);
                                // Do not invoke observers while _admissionGate is held; an observer may retry synchronously.
                                publishAfterGate = unavailable;
                                break;
                            default:
                                owner = new PostOwner(this, record.Post, plan!, wasRequested,
                                    record.OriginalOutputRoot, record.OriginalOutputVolume,
                                    canChooseTarget: !wasRequested || record.OriginalAwaitingAdmission)
                                { StagedPage = observation?.PageBatch };
                                if (owner.StagedPage is { } page)
                                {
                                    PostOwner staged = owner;
                                    // Do not acquire queue/owner locks under the catalog lease.
                                    page.OwnerChecks.Add(() => !staged.CancelRequested && !staged.IsWithdrawn
                                        && !staged.Completion.IsCompleted);
                                }
                                lock (_sync)
                                {
                                    _active.Add(identity, owner);
                                    if (owner.StagedPage is null)
                                        _outcomes[identity] = new(BooruOriginalDownloadState.Queued, identity)
                                        { FailedAttempts = _outcomes.GetValueOrDefault(identity)?.FailedAttempts ?? 0 };
                                }
                                break;
                        }
                        if (publishAfterGate is not null)
                            lock (_sync) _outcomes[identity] = publishAfterGate;
                    }
                }
            }
            finally { if (holdsGate) _admissionGate.Release(); }

            if (cancelAfterGate is not null) _queue.CancelDownloadsForThread(cancelAfterGate);
            if (retiring is not null)
            {
                await _queue.CancelDownloadsForThreadAsync(retiring).WaitAsync(cancellationToken).ConfigureAwait(false);
                await retiring.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (publishAfterGate is not null) RaiseOutcome(publishAfterGate);
            if (immediate is not null) return immediate;
            if (owner is null) throw new InvalidOperationException("The original admission did not produce an owner.");
            // P-066: a staged write-ahead Requested is not durable yet; the queue offer (and its Queued
            // notification) waits for the page commit.
            if (observation?.PageBatch is not null)
            {
                PostOwner staged = owner;
                return new(BooruOriginalAdmissionStatus.Queued, identity, owner.Completion)
                {
                    DeferredEnqueue = token =>
                    {
                        var queued = new BooruOriginalDownloadOutcome(BooruOriginalDownloadState.Queued, identity);
                        lock (_sync)
                            if (IsActiveLocked(staged))
                                _outcomes[identity] = queued with { FailedAttempts = _outcomes.GetValueOrDefault(identity)?.FailedAttempts ?? 0 };
                        RaiseOutcome(queued);
                        return EnqueueAsync(staged, token, replayOnCallerCancellation: true);
                    },
                    AbandonDeferred = () =>
                    {
                        BooruOriginalDownloadOutcome outcome = new(BooruOriginalDownloadState.Interrupted, identity,
                            Failure: "The watcher page did not hand off the original.");
                        if (staged.StagedPage is { Publication.IsCompleted: false })
                            AbandonUncommittedStaged(staged, outcome);
                        else
                            Settle(staged, outcome, durable: null);
                    }
                };
            }
            RaiseOutcome(new(BooruOriginalDownloadState.Queued, identity));
            return await EnqueueAsync(owner, cancellationToken).ConfigureAwait(false);
        }
    }

    internal bool CanRetryMetadataOnlyOriginal(BooruPostRecord record) =>
        IsMetadataOnly(record) && !ContentEvidence(record.Post.Identity).PendingWithdrawal;

    private static bool IsMetadataOnly(BooruPostRecord record) =>
        // An older stored retry could set Unavailable just because there was no media field to retry.
        record is { OriginalWasWithdrawn: false, OriginalIntent: BooruOriginalIntent.None or BooruOriginalIntent.Unavailable,
            LocalAssetId: null } && !WithdrawsOriginal(record.Post)
            && !record.Post.Fields.HasFlag(BooruPostClaimPresence.Media) && record.Post.Media.Count == 0;

    private bool IsStaleUnavailable(BooruMediaKey identity, long observationStamp)
    {
        BooruPostRecord? record = FindRecord(identity);
        // Keep the fence even after a fresh claim is admitted: another tab can still hold the old URL.
        bool storedUnavailable = record is { OriginalWasWithdrawn: true }
            or { LocalAssetId: null, OriginalIntent: BooruOriginalIntent.Unavailable };
        return (record is null || storedUnavailable)
            && UnavailableSince(identity, storedUnavailable) is long stamp && observationStamp <= stamp;
    }

    private static BooruOriginalAdmission SourceUnavailable(BooruMediaKey identity) =>
        new(BooruOriginalAdmissionStatus.SourceUnavailable, identity,
            Task.FromResult(new BooruOriginalDownloadOutcome(BooruOriginalDownloadState.Interrupted, identity)));

    private static BooruOriginalAdmission ContentBlocked(BooruMediaKey identity) =>
        new(BooruOriginalAdmissionStatus.ContentBlocked, identity,
            Task.FromResult(new BooruOriginalDownloadOutcome(BooruOriginalDownloadState.ContentBlocked, identity)));

    private static BooruOriginalAdmission PendingRefusal(BooruMediaKey identity, string failure) =>
        new(BooruOriginalAdmissionStatus.RefusalPending, identity,
            Task.FromResult(new BooruOriginalDownloadOutcome(BooruOriginalDownloadState.RefusalPending, identity, Failure: failure)));

    private async Task<BooruOriginalAdmission> EnqueueAsync(PostOwner owner, CancellationToken cancellationToken,
        bool replayOnCallerCancellation = false)
    {
        BooruMediaKey identity = owner.Plan.Identity;
        if (owner.IsWithdrawn)
            return await SettleWithdrawnBeforeAdmissionAsync(owner).ConfigureAwait(false);
        if (owner.CancelRequested)
            return await SettleCancelledBeforeAdmissionAsync(owner).ConfigureAwait(false);
        if (replayOnCallerCancellation && cancellationToken.IsCancellationRequested)
        {
            Settle(owner, new(BooruOriginalDownloadState.Interrupted, identity), durable: null);
            cancellationToken.ThrowIfCancellationRequested();
        }
        if (!IsEnabled)
            return await SettlePreAdmissionRejectionAsync(owner, BooruOriginalAdmissionStatus.SourceUnavailable,
                owner.WasRequested
                    ? new(BooruOriginalDownloadState.Interrupted, identity)
                    : new(BooruOriginalDownloadState.NotAdmitted, identity, Failure: "The Booru source is unavailable."))
                .ConfigureAwait(false);
        if (!AllowsContent(owner.Post))
            return await SettlePreAdmissionRejectionAsync(owner, BooruOriginalAdmissionStatus.ContentBlocked,
                new(BooruOriginalDownloadState.ContentBlocked, identity)).ConfigureAwait(false);
        if (!owner.CanChooseTarget && owner.BoundVolume is null)
            return await SettlePreAdmissionRejectionAsync(owner, BooruOriginalAdmissionStatus.NotAdmitted,
                new(BooruOriginalDownloadState.Interrupted, identity,
                    Failure: "The historical download volume is unknown. Cancel the request before explicitly starting it at the current destination."))
                .ConfigureAwait(false);
        bool accepted;
        string? failure = null;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    DownloadItem? item = owner.CreateItem(_catalog.ProfileLease);
                    if (item == null)
                        return await SettlePreAdmissionRejectionAsync(owner, BooruOriginalAdmissionStatus.TargetUnconfirmed,
                            new(BooruOriginalDownloadState.NotAdmitted, identity,
                                Failure: "The download folder requires explicit volume confirmation in Settings.")
                            { TransferFailure = new(FailureKind.Storage, string.Empty) })
                            .ConfigureAwait(false);
                    accepted = await _queue.EnqueueAsync(item, cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (DownloadAdmissionTargetChangedException)
                {
                    // This attempt left the queue without a durable admission. Probe the new destination
                    // before reserving capacity again; do not report a refusal or lose the write-ahead.
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A committed watcher page must replay an interrupted offer. An explicit user cancellation
            // still wins; only cancellation of the check's wait is non-terminal.
            if (replayOnCallerCancellation && !owner.CancelRequested)
                Settle(owner, new(BooruOriginalDownloadState.Interrupted, identity), durable: null);
            else
                SettleRefused(owner, "The original admission was cancelled by its caller.", callerCancelled: true);
            throw;
        }
        catch (Exception exception)
        {
            // A queue that stops during the admission wait may surface that as an exception; it is a
            // refusal like any other and must not escape as a fault of this request.
            accepted = false;
            failure = exception.Message;
        }
        if (!accepted)
        {
            if (owner.IsWithdrawn || owner.CommitRejection == AdmissionRejection.Withdrawn)
                return await SettleWithdrawnBeforeAdmissionAsync(owner).ConfigureAwait(false);
            if (owner.CancelRequested || owner.CommitRejection == AdmissionRejection.Cancelled)
                return await SettleCancelledBeforeAdmissionAsync(owner).ConfigureAwait(false);
            if (owner.CommitRejection == AdmissionRejection.SourceUnavailable)
                return await SettlePreAdmissionRejectionAsync(owner, BooruOriginalAdmissionStatus.SourceUnavailable,
                    owner.WasRequested
                        ? new(BooruOriginalDownloadState.Interrupted, identity)
                        : new(BooruOriginalDownloadState.NotAdmitted, identity, Failure: owner.CommitRejectionFailure))
                    .ConfigureAwait(false);
            if (owner.CommitRejection == AdmissionRejection.ContentBlocked)
                return await SettlePreAdmissionRejectionAsync(owner, BooruOriginalAdmissionStatus.ContentBlocked,
                    new(BooruOriginalDownloadState.ContentBlocked, identity)).ConfigureAwait(false);
            if (replayOnCallerCancellation && cancellationToken.IsCancellationRequested && !owner.CancelRequested)
                Settle(owner, new(BooruOriginalDownloadState.Interrupted, identity), durable: null);
            else
                SettleRefused(owner, owner.CommitRejectionFailure ?? failure ?? (_queue.IsStopping
                    ? "The download queue is stopping."
                    : "The download queue refused the original."), callerCancelled: cancellationToken.IsCancellationRequested);
            BooruOriginalDownloadOutcome outcome = await owner.Completion.ConfigureAwait(false);
            if (outcome.State == BooruOriginalDownloadState.Unavailable) return WithdrawnAdmission(owner);
            BooruOriginalAdmissionStatus status = outcome.State == BooruOriginalDownloadState.RefusalPending
                ? BooruOriginalAdmissionStatus.RefusalPending : BooruOriginalAdmissionStatus.NotAdmitted;
            return new(status, identity, owner.Completion);
        }

        lock (_sync) _acceptedAwaitingIntent[identity] = owner;
        if (owner.IsWithdrawn) _queue.CancelDownloadsForThread(owner);
        if (AfterQueueAcceptedForTests is { } hook) await hook(identity.Post.PostId).ConfigureAwait(false);
        await RecordAcceptedAsync(owner).ConfigureAwait(false);
        return new(BooruOriginalAdmissionStatus.Queued, identity, owner.Completion);
    }

    private async Task<BooruOriginalAdmission> SettleCancelledBeforeAdmissionAsync(PostOwner owner)
    {
        BooruMediaKey identity = owner.Plan.Identity;
        Settle(owner, new(BooruOriginalDownloadState.Cancelled, identity), BooruOriginalIntent.Cancelled);
        BooruOriginalDownloadOutcome settled = await owner.Completion.ConfigureAwait(false);
        return settled.State == BooruOriginalDownloadState.Unavailable
            ? WithdrawnAdmission(owner)
            : new(BooruOriginalAdmissionStatus.NotAdmitted, identity, owner.Completion);
    }

    private async Task<BooruOriginalAdmission> SettleWithdrawnBeforeAdmissionAsync(PostOwner owner)
    {
        Settle(owner, new(BooruOriginalDownloadState.Unavailable, owner.Plan.Identity), durable: null);
        await owner.Completion.ConfigureAwait(false);
        return WithdrawnAdmission(owner);
    }

    private static BooruOriginalAdmission WithdrawnAdmission(PostOwner owner) =>
        new(BooruOriginalAdmissionStatus.Unavailable, owner.Plan.Identity, owner.Completion,
            BooruOriginalSelectionError.OriginalUrlMissing);

    private async Task<BooruOriginalAdmission> SettlePreAdmissionRejectionAsync(PostOwner owner,
        BooruOriginalAdmissionStatus status, BooruOriginalDownloadOutcome outcome)
    {
        BooruMediaKey identity = owner.Plan.Identity;
        BooruOriginalIntent? durable = owner.CancelRequested
            ? BooruOriginalIntent.Cancelled
            : owner.WasRequested ? null : BooruOriginalIntent.NotAdmitted;
        if (durable == BooruOriginalIntent.Cancelled)
            outcome = new(BooruOriginalDownloadState.Cancelled, identity);
        Settle(owner, outcome, durable);
        BooruOriginalDownloadOutcome settled = await owner.Completion.ConfigureAwait(false);
        if (settled.State == BooruOriginalDownloadState.Unavailable) return WithdrawnAdmission(owner);
        BooruOriginalAdmissionStatus effective = settled.State switch
        {
            BooruOriginalDownloadState.RefusalPending => BooruOriginalAdmissionStatus.RefusalPending,
            BooruOriginalDownloadState.Cancelled => BooruOriginalAdmissionStatus.NotAdmitted,
            _ => status
        };
        return new(effective, identity, owner.Completion);
    }

    /// <summary>
    /// Single durable admission point called from <see cref="DownloadQueue"/> right after capacity, target,
    /// stop and cancel checks and before any worker starts. Re-verifies ownership, the current claim,
    /// source availability and content rules before binding <see cref="PostOwner.OutputRoot"/> durably.
    /// </summary>
    private bool TryCommitAdmission(PostOwner owner, DownloadItem item, ProfileAdmissionToken? admission)
    {
        lock (owner.Gate)
        {
            if (owner.IsWithdrawn)
            {
                owner.SetCommitRejection(AdmissionRejection.Withdrawn, null);
                return false;
            }
            if (owner.Completion.IsCompleted || owner.CancelRequested)
            {
                owner.SetCommitRejection(AdmissionRejection.Cancelled, null);
                return false;
            }
            if (!IsEnabled)
            {
                owner.SetCommitRejection(AdmissionRejection.SourceUnavailable, "The Booru source is unavailable.");
                return false;
            }
            if (!AllowsContent(owner.Post))
            {
                owner.SetCommitRejection(AdmissionRejection.ContentBlocked, "Booru content is blocked.");
                return false;
            }
            if (admission is null)
            {
                owner.SetCommitRejection(AdmissionRejection.WriteFailed, "The profile is not accepting catalog writes.");
                return false;
            }
            try
            {
                string volume = item.ExpectedTargetVolume
                    ?? throw new InvalidDataException("A Booru original requires a verified download volume at admission.");
                _catalog.SetOriginalIntentAdmitted(owner.Plan.Identity.Post,
                    new BooruOriginalIntentUpdate(BooruOriginalIntent.Requested, owner.OutputRoot, volume), admission,
                    authorizeUpdate: current =>
                    {
                        if (current.OriginalIntent != BooruOriginalIntent.Requested)
                            throw new OriginalWithdrawnException();
                        owner.AuthorizeCommit(current.Post);
                        if (item.IsAdmissionTargetCurrent?.Invoke() == false)
                            throw new DownloadAdmissionTargetChangedException();
                        bool sameTarget = owner.CanChooseTarget ? current.OriginalAwaitingAdmission
                            : ProfileSnapshot.PathComparer.Equals(current.OriginalOutputRoot, owner.OutputRoot)
                                && current.OriginalOutputVolume == item.ExpectedTargetVolume;
                        if (!sameTarget)
                            throw new InvalidDataException("The Booru original's durable target changed before admission.");
                    });
                return true;
            }
            catch (OriginalWithdrawnException)
            {
                owner.WithdrawOriginal();
                owner.SetCommitRejection(AdmissionRejection.Withdrawn, null);
                return false;
            }
            catch (BooruOriginalContentBlockedException)
            {
                if (!IsEnabled)
                    owner.SetCommitRejection(AdmissionRejection.SourceUnavailable, "The Booru source is unavailable.");
                else
                    owner.SetCommitRejection(AdmissionRejection.ContentBlocked, "Booru content is blocked.");
                return false;
            }
            catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception))
            {
                owner.SetCommitRejection(AdmissionRejection.WriteFailed, exception.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// Acknowledges a genuinely accepted queue job: re-asserts the write-ahead Requested. The job may already
    /// have ended while the accept was returning: a cancel or link has recorded its own terminal intent and is
    /// never overwritten, while a failure or stop still leaves the accepted request pending. The re-assert is
    /// only a confirmation: the write-ahead Requested is already durable, so a profile that cannot take a
    /// write now (closing, or an exclusive admission reserved) skips it. The owner always leaves the
    /// accepted-awaiting set; a stale entry would answer every later admission of the post as AlreadyQueued.
    /// </summary>
    private async Task RecordAcceptedAsync(PostOwner owner)
    {
        // Serialize the durable acknowledgement with CancelStoredRequest. Without this fence, a fast failure
        // can remove the owner, a later cancel can persist Cancelled, and this delayed acknowledgement can
        // resurrect the request as Requested after the cancel has returned. The gate is awaited, never blocked on.
        await _admissionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            using ProfileAdmissionToken? admission = TryEnterStoreWriter();
            if (admission is null) return;
            lock (owner.Gate)
            {
                if (owner.IsWithdrawn || (owner.Completion.IsCompleted
                    && owner.Completion.Result.State is BooruOriginalDownloadState.Cancelled
                        or BooruOriginalDownloadState.Linked or BooruOriginalDownloadState.Unavailable))
                    return;
                try
                {
                    BooruPostRecord? current = FindRecord(owner.Plan.Identity);
                    if (current is null || current.OriginalIntent is BooruOriginalIntent.Cancelled
                        or BooruOriginalIntent.Linked or BooruOriginalIntent.Unavailable)
                        return;
                    _catalog.SetOriginalIntentAdmitted(owner.Plan.Identity.Post, BooruOriginalIntent.Requested, admission);
                }
                catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException
                    or IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // The queue already accepted the job and the write-ahead Requested is durable, so a storage
                    // failure of this confirmation must not turn an admitted original into a faulted admission
                    // (InvalidDataException: a full or unreadable catalog).
                }
            }
        }
        finally
        {
            lock (_sync)
            {
                if (_acceptedAwaitingIntent.TryGetValue(owner.Plan.Identity, out PostOwner? current)
                    && ReferenceEquals(current, owner))
                    _acceptedAwaitingIntent.Remove(owner.Plan.Identity);
            }
            _admissionGate.Release();
        }
    }

    /// <summary>The queue did not admit the job (refusal, stop, caller cancellation or failure).</summary>
    private void SettleRefused(PostOwner owner, string failure, bool callerCancelled = false)
    {
        BooruMediaKey identity = owner.Plan.Identity;
        if (owner.IsWithdrawn)
            Settle(owner, new(BooruOriginalDownloadState.Unavailable, identity), durable: null);
        else if (owner.CancelRequested)
            Settle(owner, new(BooruOriginalDownloadState.Cancelled, identity), BooruOriginalIntent.Cancelled);
        else if (owner.WasRequested)
            // A recovered or re-requested original that could not be re-admitted (typically a stop during
            // startup) keeps its durable request; it is not a refusal of a new request.
            Settle(owner, new(BooruOriginalDownloadState.Interrupted, identity, Failure: failure), durable: null);
        else
            // Report a terminal refusal only after replacing the write-ahead Requested.
            Settle(owner, new(BooruOriginalDownloadState.NotAdmitted, identity, Failure: failure),
                BooruOriginalIntent.NotAdmitted, callerCancelled: callerCancelled);
    }

    /// <summary>Checks original metadata against the same selection and host policy as admission.</summary>
    internal bool CanPlanOriginal(BooruPostClaim post) => TryPlan(post, out _, out _);

    private bool TryPlan(BooruPostClaim post, out BooruOriginalDownloadPlan? plan, out BooruOriginalSelectionError error)
    {
        if (!BooruOriginalDownloadSelector.TrySelect(post, out plan, out error)) return false;
        if (post.IsDeleted || post.IsBanned)
            error = BooruOriginalSelectionError.OriginalUrlMissing;
        else if (plan!.ExpectedSize is null || plan.ExpectedMd5 is null)
            error = BooruOriginalSelectionError.MissingIntegrityClaims;
        else if (!_allowedMediaHosts.Contains(plan.DownloadUri.IdnHost))
            error = BooruOriginalSelectionError.MediaHostNotAllowed;
        else return true;
        plan = null;
        return false;
    }

    private void OnCommitted(PostOwner owner, MediaCommitResult committed, ProfileAdmissionToken? admission)
    {
        BooruMediaKey identity = owner.Plan.Identity;
        lock (owner.Gate)
        {
            try
            {
                if (committed.AssetId is not { Length: > 0 } assetId || !MediaIntegrityValidation.IsSha256(committed.Sha256)
                    || committed.Length != owner.Plan.ExpectedSize)
                    throw new InvalidDataException("The media commit lacks an exact verified asset receipt.");
                // The queue job's own Ordinary producer admission is the only write authority here.
                ProfileAdmissionToken token = admission
                    ?? throw new InvalidOperationException("A Booru catalog link requires the queue job's profile admission.");
                LinkingForTests?.Invoke(identity.Post.PostId, assetId);
                // Re-authorize against the locked catalog claim immediately before recording the link.
                BooruPostRecord linked = _catalog.LinkLocalAssetAdmitted(identity.Post,
                    assetId, committed.Path, token, authorizeClaim: owner.AuthorizeCommit, outputRoot: owner.OutputRoot);
                owner.Result = new(BooruOriginalDownloadState.Linked, identity, AssetId: linked.LocalAssetId,
                    LocalPath: linked.LocalPath, Sha256: committed.Sha256, Length: committed.Length);
            }
            catch (OriginalWithdrawnException)
            {
                owner.Result = new(BooruOriginalDownloadState.Unavailable, identity);
            }
            catch (BooruOriginalContentBlockedException)
            {
                owner.Result = new(BooruOriginalDownloadState.ContentBlocked, identity);
            }
            catch (Exception exception)
            {
                // The durable request stays Requested: recovery finds the committed file and relinks it.
                owner.Result = new(BooruOriginalDownloadState.LinkFailed, identity, AssetId: committed.AssetId,
                    LocalPath: committed.Path, Sha256: committed.Sha256, Length: committed.Length, Failure: exception.Message);
            }
        }
    }

    private void OnFailed(PostOwner owner, Exception exception)
    {
        // A failed transfer keeps the durable request: a retry or restart recovery may try again.
        lock (owner.Gate)
            owner.Result = exception switch
            {
                OriginalWithdrawnException => new(BooruOriginalDownloadState.Unavailable, owner.Plan.Identity),
                BooruOriginalContentBlockedException => new(BooruOriginalDownloadState.ContentBlocked, owner.Plan.Identity),
                _ => new(BooruOriginalDownloadState.DownloadFailed, owner.Plan.Identity, Failure: exception.Message)
                {
                    TransferFailure = FailureInfo.FromException(exception, media: true)
                }
            };
    }

    private void OnReleased(PostOwner owner)
    {
        BooruOriginalDownloadOutcome outcome;
        bool completed;
        lock (owner.Gate)
        {
            if (owner.Result is not { } result) return;
            outcome = result;
            owner.Result = null;
            completed = Complete(owner, ref outcome);
        }
        if (completed) RaiseOutcome(outcome);
        else if (outcome.State == BooruOriginalDownloadState.Linked) Publish(outcome);
    }

    private void OnCancelled(PostOwner owner, ExternalMediaCancellation reason, ProfileAdmissionToken? admission)
    {
        BooruMediaKey identity = owner.Plan.Identity;
        if (owner.IsWithdrawn)
            Settle(owner, new(BooruOriginalDownloadState.Unavailable, identity), durable: null);
        else if (reason == ExternalMediaCancellation.Cancelled || owner.CancelRequested)
            // A cancelled job is never a success and never a pending original after a restart.
            Settle(owner, new(BooruOriginalDownloadState.Cancelled, identity), BooruOriginalIntent.Cancelled, admission);
        else
            // A queue stop is not a user decision: the accepted request stays durable for recovery.
            Settle(owner, new(BooruOriginalDownloadState.Interrupted, identity,
                Failure: "The download queue stopped before the original completed."), durable: null);
    }

    /// <summary>
    /// Brings an owner to its single terminal outcome and records the matching durable intent under the
    /// owner's gate, so concurrent terminal events and the post-accept Requested write are ordered. A
    /// <paramref name="durable"/> of null keeps the stored intent. The profile token is entered before the
    /// gate; entering never blocks, so the gate is never held while waiting for admission.
    /// </summary>
    private bool Settle(PostOwner owner, BooruOriginalDownloadOutcome outcome, BooruOriginalIntent? durable,
        ProfileAdmissionToken? admission = null, bool callerCancelled = false)
    {
        if (owner.Completion.IsCompleted) return false;
        ProfileAdmissionToken? entered = null;
        bool completed;
        try
        {
            if (durable != null && admission == null) entered = TryEnterStoreWriter();
            lock (owner.Gate)
            {
                if (owner.Completion.IsCompleted) return false;
                if (owner.IsWithdrawn)
                {
                    durable = null;
                    outcome = new(BooruOriginalDownloadState.Unavailable, owner.Plan.Identity);
                }
                else if (owner.CancelRequested && durable == BooruOriginalIntent.NotAdmitted)
                {
                    durable = BooruOriginalIntent.Cancelled;
                    outcome = new(BooruOriginalDownloadState.Cancelled, owner.Plan.Identity);
                }
                if (durable is { } intent)
                {
                    ProfileAdmissionToken? writer = admission ?? entered;
                    string? writeFailure = writer != null
                        ? TryWriteIntent(owner.Plan.Identity, intent, writer)
                        : "The profile is not accepting catalog writes.";
                    if (writeFailure != null && intent == BooruOriginalIntent.NotAdmitted)
                        // A profile cut can cancel the admission wait and reserve the store for exclusive work.
                        // Keep the request replayable when no writer was available to settle that interruption.
                        outcome = callerCancelled && writer == null
                            ? outcome with { State = BooruOriginalDownloadState.Interrupted }
                            : outcome with { State = BooruOriginalDownloadState.RefusalPending, Failure = writeFailure };
                }
                completed = Complete(owner, ref outcome);
            }
        }
        finally { entered?.Dispose(); }
        if (completed) RaiseOutcome(outcome);
        return completed;
    }

    private ProfileAdmissionToken? TryEnterStoreWriter()
    {
        try { return _catalog.ProfileLease.Admission.EnterStoreWriter(); }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            // The profile is closing; the in-memory outcome is still terminal.
            return null;
        }
    }

    private string? TryWriteIntent(BooruMediaKey identity, BooruOriginalIntent intent, ProfileAdmissionToken admission)
    {
        try
        {
            _catalog.SetOriginalIntentAdmitted(identity.Post, intent, admission);
            return null;
        }
        catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception))
        {
            return exception.Message;
        }
    }

    // An uncommitted staged owner never became a durable request: release it without publishing Interrupted.
    private void AbandonUncommittedStaged(PostOwner owner, BooruOriginalDownloadOutcome outcome)
    {
        lock (owner.Gate)
        {
            if (owner.Completion.IsCompleted) return;
            lock (_sync)
            {
                if (!owner.TryComplete(outcome)) return;
                owner.ReleaseRequestClient();
                if (_active.TryGetValue(owner.Plan.Identity, out PostOwner? current) && ReferenceEquals(current, owner))
                    _active.Remove(owner.Plan.Identity);
            }
        }
    }

    // Complete and publish to the snapshot under one lock so an awaiting retry observes the terminal state.
    private bool Complete(PostOwner owner, ref BooruOriginalDownloadOutcome outcome)
    {
        lock (_sync)
        {
            BooruMediaKey identity = owner.Plan.Identity;
            bool current = IsActiveLocked(owner);
            if (current && outcome.State is (BooruOriginalDownloadState.DownloadFailed or BooruOriginalDownloadState.LinkFailed))
            {
                outcome = outcome with
                {
                    FailedAtUtc = _timeProvider.GetUtcNow(),
                    FailedAttempts = 1 + (_outcomes.GetValueOrDefault(identity)?.FailedAttempts ?? 0)
                };
            }
            if (!owner.TryComplete(outcome)) return false;
            owner.ReleaseRequestClient();
            if (current)
            {
                _active.Remove(identity);
                _outcomes[identity] = outcome;
            }
            return true;
        }
    }

    private void Publish(BooruOriginalDownloadOutcome outcome)
    {
        lock (_sync)
        {
            // The late link never hides a concurrently active job for the same post.
            if (_active.ContainsKey(outcome.Identity)) return;
            _outcomes[outcome.Identity] = outcome;
        }
        RaiseOutcome(outcome);
    }

    private void RaiseOutcome(BooruOriginalDownloadOutcome outcome)
    {
        try { OutcomeChanged?.Invoke(outcome); }
        catch (Exception) { /* Observers cannot change the admission or download result. */ }
    }

    private enum AdmissionRejection { None, Withdrawn, Cancelled, SourceUnavailable, ContentBlocked, WriteFailed }

    /// <summary>
    /// Runtime-only queue job owner for exactly one provider post. It implements the queue's owner
    /// contract, but it is not a chan thread: it never claims a URL, cannot be monitored or checked and
    /// is never given to the Registry, the session, the work journal or the archive.
    /// </summary>
    private sealed class PostOwner : IThread, IExternalMediaWorkOwner
    {
        private readonly BooruOriginalQueue _owner;
        private readonly TaskCompletionSource<BooruOriginalDownloadOutcome> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly OwnerProvider _provider;
        private readonly string? _boundRoot;
        private int _committed;
        private volatile bool _cancelRequested;
        private volatile bool _originalWithdrawn;
        private AdmissionRejection _commitRejection;
        private string? _commitRejectionFailure;

        internal PostOwner(BooruOriginalQueue owner, BooruPostClaim post, BooruOriginalDownloadPlan plan,
            bool wasRequested, string? boundRoot, string? boundVolume, bool canChooseTarget)
        {
            _owner = owner;
            Plan = plan;
            WasRequested = wasRequested;
            _boundRoot = boundRoot;
            BoundVolume = boundVolume;
            CanChooseTarget = canChooseTarget;
            Post = post;
            _provider = owner._provider.ForPost(AuthorizeTransfer);
            Board = _provider.Board;
            ThreadUri = plan.PostUrl ?? plan.DownloadUri;
        }

        internal void ReleaseRequestClient() => _provider.GetHttpClient().Dispose();

        // Held through the file/manifest commit and by observations replacing this owner's claim.
        internal BooruAsyncPermits PublicationGate { get; } = new(1);

        internal BooruPostClaim Post { get; }
        internal BooruOriginalDownloadPlan Plan { get; }
        internal BooruCatalogPageBatch? StagedPage { get; init; }
        internal string OutputRoot { get; private set; } = null!;
        internal string? BoundVolume { get; }
        internal bool CanChooseTarget { get; }
        internal AdmissionRejection CommitRejection { get { lock (Gate) return _commitRejection; } }
        internal string? CommitRejectionFailure { get { lock (Gate) return _commitRejectionFailure; } }
        /// <summary>Caller holds <see cref="Gate"/>.</summary>
        internal void SetCommitRejection(AdmissionRejection reason, string? failure)
        {
            _commitRejection = reason;
            _commitRejectionFailure = failure;
        }

        internal bool IsWithdrawn => _originalWithdrawn;

        // A later matching observation cannot authorize a receipt from this withdrawn transfer.
        internal void WithdrawOriginal() => _originalWithdrawn = true;

        internal bool MatchesPlan(BooruOriginalDownloadPlan latest) =>
            latest.DownloadUri == Plan.DownloadUri
            && latest.ExpectedMd5 == Plan.ExpectedMd5
            && latest.ExpectedSize == Plan.ExpectedSize
            && latest.Extension == Plan.Extension;

        internal void RequireCurrentOriginal(BooruPostClaim current)
        {
            if (_originalWithdrawn || !_owner.TryPlan(current, out var latest, out _) || !MatchesPlan(latest!))
                throw new OriginalWithdrawnException();
        }

        internal void AuthorizeCommit(BooruPostClaim current)
        {
            RequireCurrentOriginal(current);
            if (!_owner.IsEnabled || !_owner.AllowsContent(current) || !_owner.AllowsObservedContent(current)
                || !_owner.AllowsInFlightObservations(current))
                throw new BooruOriginalContentBlockedException();
        }

        private void AuthorizeTransfer()
        {
            BooruPostClaim? current = _owner.FindRecord(Plan.Identity)?.Post;
            if (current == null) throw new OriginalWithdrawnException();
            AuthorizeCommit(current);
        }
        /// <summary>Orders terminal outcomes and their durable intent writes for this owner.</summary>
        internal object Gate { get; } = new();
        /// <summary>The stored intent was already Requested when this owner started (recovery or retry).</summary>
        internal bool WasRequested { get; }
        /// <summary>Result of the worker, published once the queue releases its identity. Guarded by <see cref="Gate"/>.</summary>
        internal BooruOriginalDownloadOutcome? Result { get; set; }
        internal bool CancelRequested => _cancelRequested;
        internal void RequestCancel() => _cancelRequested = true;
        internal Task<BooruOriginalDownloadOutcome> Completion => _completion.Task;
        /// <summary>Caller holds <see cref="Gate"/>.</summary>
        internal bool TryComplete(BooruOriginalDownloadOutcome outcome) => _completion.TrySetResult(outcome);

        internal DownloadItem? CreateItem(ProfileLease lease)
        {
            var target = CanChooseTarget ? _owner._getOutputTarget() : (_boundRoot!, BoundVolume);
            if (target is not { } selected) return null;
            (string outputRoot, string? volume) = selected;
            OutputRoot = outputRoot;
            string name = Plan.Identity.UsesLegacyLayout ? Plan.PostId : Plan.MediaIdentifier;
            string root = Plan.Identity.UsesLegacyLayout ? ProviderDirectoryName : "booru";
            string directory = Path.Combine(outputRoot, root, name);
            string destination = Path.Combine(directory, name + Plan.Extension);
            DownloadItem item = new(Plan.DownloadUri, destination, Board.ImageBoard, this, Plan.MediaIdentifier,
                Plan.ExpectedSize, Plan.ExpectedMd5, originalFileName: null, legacyPath: null, BooruOriginalDownloadPlan.Variant)
            {
                // The catalog's exact lease is the consumer identity; a different queue profile fails closed.
                ContentProfileLease = lease,
                ExpectedMimeType = Plan.ExpectedMimeType,
                IsAdmissionTargetCurrent = CanChooseTarget
                    ? () => _owner._getOutputTarget() is { } current
                        && ProfileSnapshot.PathComparer.Equals(outputRoot, current.Path) && volume == current.Volume
                    : null
            };
            return item.WithTargetVolume(volume)
                .WithPublicationAuthorization(AuthorizeTransfer).WithPublicationFence(PublicationGate.EnterAsync);
        }

        bool IExternalMediaWorkOwner.TryCommitAdmission(DownloadItem item, ProfileAdmissionToken? admission) =>
            ReferenceEquals(item.Thread, this) && item.MediaIdentifier == Plan.MediaIdentifier
                && item.Variant == BooruOriginalDownloadPlan.Variant
            && _owner.TryCommitAdmission(this, item, admission);

        void IExternalMediaWorkOwner.OnMediaCommitted(DownloadItem item, MediaCommitResult committed,
            ProfileAdmissionToken? admission)
        {
            if (!ReferenceEquals(item.Thread, this) || item.MediaIdentifier != Plan.MediaIdentifier
                || item.Variant != BooruOriginalDownloadPlan.Variant) return;
            // Exactly one link per owner, even if a queue path ever reported twice.
            if (Interlocked.Exchange(ref _committed, 1) != 0) return;
            _owner.OnCommitted(this, committed, admission);
        }

        public void ReportMediaFailure(string mediaIdentifier, Exception exception, string? destinationPath = null)
        {
            if (mediaIdentifier == Plan.MediaIdentifier && Volatile.Read(ref _committed) == 0) _owner.OnFailed(this, exception);
        }

        void IExternalMediaWorkOwner.OnMediaReleased(DownloadItem item)
        {
            if (ReferenceEquals(item.Thread, this) && item.MediaIdentifier == Plan.MediaIdentifier
                && item.Variant == BooruOriginalDownloadPlan.Variant) _owner.OnReleased(this);
        }

        void IExternalMediaWorkOwner.OnMediaCancelled(DownloadItem item, ExternalMediaCancellation reason,
            ProfileAdmissionToken? admission)
        {
            if (!ReferenceEquals(item.Thread, this) || item.MediaIdentifier != Plan.MediaIdentifier) return;
            // Pause/interruption re-queues the same job and reports nothing, so only a job that left the
            // queue reaches this path. A stop keeps the request; only an owner cancel is terminal.
            if (Volatile.Read(ref _committed) == 0) _owner.OnCancelled(this, reason, admission);
        }

        public IBoard Board { get; }
        public Uri ThreadUri { get; }
        public string ThreadId => Plan.Identity.UsesLegacyLayout ? Plan.PostId : Plan.MediaIdentifier;
        public string Url => ThreadUri.AbsoluteUri;
        public string Title { get => $"{Board.ImageBoard.NiceName} #{Plan.PostId}"; set { } }
        public string NiceName => Title;
        public string DownloadDirectory => string.Empty;
        public ThreadSourceState SourceState => ThreadSourceState.Active;
        public ThreadActivity Activity { get => ThreadActivity.Downloading; set { } }
        public FailureInfo? LastCheckFailure => null;
        public RequestPolicyProgress? RequestProgress => null;
        public IReadOnlyDictionary<string, string> MediaFailures => new Dictionary<string, string>();
        public string Status => string.Empty;
        public string Progress => string.Empty;
        public int TotalMediaCount => 1;
        public int DownloadedMediaCount => 0;
        public HashSet<string> DownloadedMedia { get => new(); set { } }
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public bool IsMediaDownloaded(string mediaIdentifier) => false;
        public void MarkMediaAsDownloaded(string mediaIdentifier, string? destinationPath = null) { }
        public void MarkMediaPending(string mediaIdentifier, string? destinationPath = null) { }
        public IDisposable RegisterRemovalSink(Action<IThread> sink) => throw NotAChanThread();
        public ThreadSnapshot GetSnapshot(DownloadCounts downloads) => throw NotAChanThread();
        public void StartMonitoring(DownloadQueue queue, string outputDirectory, TimeSpan interval) => throw NotAChanThread();
        public void UpdateMonitoringInterval(TimeSpan interval) => throw NotAChanThread();
        public Task StopMonitoringAsync() => Task.CompletedTask;
        public Task EnqueueMediaDownloadsAsync(DownloadQueue queue, CancellationToken cancellationToken = default) => throw NotAChanThread();
        public Task checkThreadAsync(DownloadQueue queue, CancellationToken cancellationToken = default) => throw NotAChanThread();
        public void NotifyThreadRemoval(bool abort) { }
    }

    private static NotSupportedException NotAChanThread() =>
        new("A Booru original download owner is not a chan thread and cannot be watched or registered.");

    private sealed class OriginalWithdrawnException() : InvalidOperationException("The original claim is no longer current.");

    private sealed class BooruOriginalContentBlockedException() : InvalidOperationException("Booru content is blocked.");

    /// <summary>Provider identity for queue owners; it never resolves or claims a URL.</summary>
    private sealed class OwnerProvider : IImageBoard
    {
        private readonly HttpClient _client;
        private readonly bool _legacy;
        internal OwnerProvider(HttpClient client, string sourceId, bool legacy)
        {
            _client = client;
            _legacy = legacy;
            Name = sourceId;
            NiceName = legacy ? "Danbooru" : sourceId;
            BaseUri = legacy ? new Uri($"https://{DanbooruPostReference.MetadataHost}/")
                : new Uri("about:blank");
            Board = new OwnerBoard(this);
        }
        internal OwnerBoard Board { get; }
        public string Name { get; }
        public string NiceName { get; }
        public Uri BaseUri { get; }
        public bool CanHandle(Uri uri) => false;
        public bool IsThreadUri(Uri uri) => false;
        public bool IsBoardUri(Uri uri) => false;
        public IBoard GetBoard(Uri boardUri) => throw NotAChanThread();
        public IThread GetThread(Uri threadUri) => throw NotAChanThread();
        internal OwnerProvider ForPost(Action authorizeTransfer) =>
            new(BooruOriginalRequestGuard.CreateClient(_client, authorizeTransfer), Name, _legacy);

        public HttpClient GetHttpClient() => _client;
    }

    private sealed class OwnerBoard(OwnerProvider provider) : IBoard
    {
        public IImageBoard ImageBoard => provider;
        public string BoardCode => PostsBoardCode;
        public string Name => PostsBoardCode;
        public string NiceName => provider.NiceName;
        public Uri BoardUri => provider.BaseUri.Scheme == Uri.UriSchemeHttps
            ? new Uri(provider.BaseUri, PostsBoardCode) : provider.BaseUri;
        public RequestPolicyProgress? RequestProgress => null;
        public FailureInfo? LastCheckFailure => null;
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public Task<IEnumerable<IThread>> GetThreadsAsync(CancellationToken cancellationToken = default) => throw NotAChanThread();
        public void StartMonitoring(int intervalInSeconds) => throw NotAChanThread();
        public void UpdateMonitoringInterval(TimeSpan interval) => throw NotAChanThread();
        public void StopMonitoring() { }
        public Task StopMonitoringAsync() => Task.CompletedTask;
        public IDisposable RegisterDiscoverySink(Func<IThread, CancellationToken, ValueTask> sink) => throw NotAChanThread();
        public BoardSnapshot GetSnapshot(string downloadDirectory) => throw NotAChanThread();
    }
}
