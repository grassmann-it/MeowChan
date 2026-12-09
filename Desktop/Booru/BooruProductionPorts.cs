using MeowChan.PluginSdk;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources.Booru;
using Serilog;

namespace MeowChan.Desktop.Booru;

// Production ports of the Danbooru window. They only call the B4 queue, the B3 catalog, the B5 scheduler and the
// bounded preview path and translate results; no queue, storage, scheduling or HTTP policy lives here.

/// <summary>
/// "Load original" over the shared <see cref="BooruOriginalQueue"/>: strict original only (a sample or preview never
/// stands in), one job per provider post id, provenance as a search or one-shot finding. Local states come from the
/// profile's <see cref="BooruCatalogStore"/> plus the queue's in-process outcomes.
/// </summary>
internal sealed class BooruOriginalQueuePort : IBooruQueuePort, IDisposable
{
    private readonly BooruOriginalQueue _originals;
    private readonly BooruCatalogStore _catalog;
    private readonly string _sourceId;
    private readonly BooruSourceProfile? _profile;
    private readonly string _instanceId;
    private readonly BooruPortAvailabilityGate _availability;
    private int _disposed;
    private long _resultMediaRevision;

    internal BooruOriginalQueuePort(BooruOriginalQueue originals, BooruCatalogStore catalog, string sourceId,
        BooruPortAvailabilityGate? availability = null, string instanceId = BooruPostKey.DefaultInstance, BooruSourceProfile? profile = null)
    {
        _originals = originals ?? throw new ArgumentNullException(nameof(originals));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _sourceId = sourceId;
        _profile = profile;
        _instanceId = instanceId;
        _availability = availability ?? new BooruPortAvailabilityGate();
        _originals.OutcomeChanged += OnOutcomeChanged;
        _originals.ContentChangedForResults += OnResultContentChanged;
        _catalog.LocalRatingChanged += OnResultMediaEvidenceChanged;
        _catalog.ObservedPageStarted += OnResultMediaEvidenceChanged;
        _catalog.ObservedPageFinished += OnResultMediaEvidenceChanged;
    }

    public IDisposable BeginContentRequest(string? postId = null) => _catalog.BeginContentRequest(_sourceId, _instanceId, postId);
    public IDisposable HoldObservedPage(IReadOnlyList<BooruPostView> posts) => _catalog.HoldObservedPage(
        posts.Select(MapObservedPost).OfType<BooruPostClaim>().ToArray());

    public event Action? LocalStatesChanged;
    internal event Action<BooruOriginalQueuePort>? ResultMediaEvidenceChanged;

    internal (long Queue, long Content, long Observations) ResultMediaRevision =>
        (Volatile.Read(ref _resultMediaRevision), _catalog.LocalRatingRevision, _catalog.ObservationsInProgressRevision);

    internal bool IsResultMediaCurrent((long Queue, long Content, long Observations) revision) =>
        Volatile.Read(ref _disposed) == 0 && _catalog.ProfileLease.IsHeld && _availability.IsAvailable
        && revision == ResultMediaRevision;

    public Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, CancellationToken cancellationToken) =>
        LoadOriginalAsync(post, origin, null, cancellationToken);

    public Task<string?> ObservePostAsync(BooruPostView post, CancellationToken cancellationToken)
    {
        if (post.ObservationStamp == 0
            || (!post.WithdrawsOriginal && (post.Post.Fields & (BooruFieldPresence.Rating | BooruFieldPresence.Tags
                | BooruFieldPresence.Score | BooruFieldPresence.Media)) == 0))
            return Task.FromResult<string?>(null);
        if (MapObservedPost(post) is not { } claim) return Task.FromResult<string?>(BooruCodes.MalformedPost);
        return PersistObservationAsync(post.Identity, token =>
            _originals.ObserveContentAsync(claim, post.ObservationStamp, token));
    }

    private BooruPostClaim? MapObservedPost(BooruPostView post)
    {
        try { return BooruClaimMapper.Map(post.ObservedPost, _sourceId, _instanceId); }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or FormatException or OverflowException)
        { return null; }
    }

    public Task<string?> ObserveOriginalWithdrawalAsync(BooruPostKey identity, long observationStamp,
        CancellationToken cancellationToken) =>
        PersistObservationAsync(identity, token => _originals.WithdrawOriginalAsync(identity, observationStamp, token));

    public BooruPostView? ResolveContent(BooruPostView post)
    {
        try { return ResolveContent(post, _catalog.TryGetPost(post.Identity)?.Post); }
        catch (Exception error) when (BooruCatalogPersistenceException.IsStoreWriteFailure(error)) { return null; }
    }

    public Func<BooruPostView, BooruPostView?> ResolveSavedContent()
    {
        try
        {
            BooruCatalogSnapshot catalog = _catalog.Read();
            return post => ResolveContent(post, catalog.TryGetPost(post.Identity)?.Post);
        }
        catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception))
        {
            return _ => null;
        }
    }

    private async Task<string?> PersistObservationAsync(BooruPostKey identity, Func<CancellationToken, Task<bool>> persist)
    {
        if (!identity.IsValid || !_originals.Owns(identity)) return BooruCodes.BooruSource;
        try
        {
            // The provider response was already received and validated. Disabling the source stops
            // subsequent network requests, while this local observation still protects existing originals.
            await Task.Run(() => persist(CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException
            or InvalidDataException or ObjectDisposedException or OperationCanceledException)
        {
            Log.Warning(exception, "Booru post observation failed for post {PostId}", identity.PostId);
            RaiseLocalStatesChanged();
            return BooruCodes.NotAdmitted;
        }
    }

    public async Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, string? query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(post);
        cancellationToken.ThrowIfCancellationRequested();
        if (post.SourceId != _sourceId || post.Identity.InstanceId != _instanceId || !_originals.Owns(post.Identity))
            return new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.BooruSource);
        if (post.WithdrawsOriginal && post.ObservationStamp != 0)
        {
            using var receipt = BeginContentRequest(post.PostId);
            string? error = await ObservePostAsync(post, cancellationToken).ConfigureAwait(false);
            return error is null ? BooruLoadResult.ForUnavailableOriginal(post) : new(BooruLoadStatus.Failed, error);
        }
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(cancellationToken);
        if (Volatile.Read(ref _disposed) != 0 || operation == null) return Unavailable();
        // The result's preflight drives the UI. Explicit admissions still let the queue decide against
        // the authoritative catalog claim and keep its existing finding and refusal semantics.
        if (post.OriginalAccess != BooruOriginalAccess.Available && !post.LacksOriginalIntegrityClaims)
            return BooruLoadResult.ForUnavailableOriginal(post);
        BooruPostClaim claim;
        try { claim = BooruClaimMapper.Map(post.ObservedPost, _sourceId, _instanceId); }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or FormatException or OverflowException)
        {
            return new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.MalformedPost);
        }
        BooruFindingKind kind = origin == BooruLoadOrigin.OneShot ? BooruFindingKind.OneShot : BooruFindingKind.Search;
        BooruOriginalAdmission? admission;
        try
        {
            // The admission writes the catalog synchronously before its first await: never on the UI thread.
            admission = await Task.Run(async () =>
            {
                if (!operation.TryStart(() => _originals.AdmitAsync(claim, kind, query: Provenance(kind, query, _sourceId, _profile),
                    cancellationToken: operation.Token, observationStamp: post.ObservationStamp), out Task<BooruOriginalAdmission> pending)) return null;
                return await pending.ConfigureAwait(false);
            }, operation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (!operation.IsCurrent) { return Unavailable(); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException
            or InvalidDataException or ObjectDisposedException or OperationCanceledException)
        {
            if (!operation.IsCurrent) return Unavailable();
            Log.Warning(exception, "Danbooru original admission failed for post {PostId}", post.PostId);
            return new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.NotAdmitted);
        }
        // An accepted job stays with the queue even if its acknowledgement arrives after revocation. Never cancel
        // the post owner or reinterpret its durable intent here; only discard the stale UI completion.
        if (admission == null || !operation.IsCurrent) return Unavailable();
        BooruLoadResult result = Map(admission);
        // The catalog changed (claim, finding, intent) even when the queue raised nothing yet.
        RaiseLocalStatesChanged();
        return result;
    }

    public async Task<bool> CancelOriginalAsync(string postId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(cancellationToken);
        if (Volatile.Read(ref _disposed) != 0 || operation == null) return false;
        try
        {
            Task<bool>? pending = null;
            bool accepted = await Task.Run(() => operation.TryStart(() => _originals.CancelAsync(postId), out pending),
                operation.Token).ConfigureAwait(false);
            if (!accepted || pending is null || !operation.IsCurrent) return false;
            bool cancelled = await pending.ConfigureAwait(false);
            if (!operation.IsCurrent) return false;
            RaiseLocalStatesChanged();
            return cancelled;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (!operation.IsCurrent) { return false; }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException
            or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (operation.IsCurrent) Log.Warning(exception, "Danbooru original cancellation failed for post {PostId}", postId);
            return false;
        }
    }

    public Task<BooruLoadResult> RetryOriginalAsync(string postId, CancellationToken cancellationToken) =>
        RetryOriginalAsync(postId, saveRefusalOnly: false, cancellationToken);

    public async Task<BooruLoadResult> RetryOriginalAsync(BooruPostView post, BooruLoadOrigin origin, string? query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(post);
        cancellationToken.ThrowIfCancellationRequested();
        if (post.SourceId != _sourceId || post.Identity.InstanceId != _instanceId || !_originals.Owns(post.Identity))
            return new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.BooruSource);

        if (post.OriginalAccess == BooruOriginalAccess.Available && MapObservedPost(post) is { } claim)
        {
            BooruFindingKind kind = origin == BooruLoadOrigin.OneShot ? BooruFindingKind.OneShot : BooruFindingKind.Search;
            return await RunOriginalActionAsync(post.PostId, token => _originals.RetryAsync(claim, kind,
                Provenance(kind, query, _sourceId, _profile), post.ObservationStamp, token), cancellationToken).ConfigureAwait(false);
        }

        // An unusable row cannot supply a fallback claim, but may still retry a usable stored original.
        bool stored;
        try { stored = await Task.Run(() => _catalog.TryGetPost(post.Identity) is not null, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (BooruCatalogPersistenceException.IsStoreWriteFailure(exception))
        {
            return new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.NotAdmitted);
        }
        return stored
            ? await RetryOriginalAsync(post.PostId, saveRefusalOnly: false, cancellationToken).ConfigureAwait(false)
            : await LoadOriginalAsync(post, origin, query, cancellationToken).ConfigureAwait(false);
    }

    public Task<BooruLoadResult> SaveOriginalRefusalAsync(string postId, CancellationToken cancellationToken) =>
        RetryOriginalAsync(postId, saveRefusalOnly: true, cancellationToken);

    private Task<BooruLoadResult> RetryOriginalAsync(string postId, bool saveRefusalOnly, CancellationToken cancellationToken) =>
        RunOriginalActionAsync(postId,
            token => saveRefusalOnly ? _originals.SaveRefusalAsync(postId, token) : _originals.RetryAsync(postId, token),
            cancellationToken);

    private async Task<BooruLoadResult> RunOriginalActionAsync(string postId,
        Func<CancellationToken, Task<BooruOriginalAdmission>> action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(cancellationToken);
        if (Volatile.Read(ref _disposed) != 0 || operation == null) return Unavailable();
        try
        {
            Task<BooruOriginalAdmission>? pending = null;
            bool accepted = await Task.Run(() => operation.TryStart(
                () => action(operation.Token), out pending), operation.Token).ConfigureAwait(false);
            if (!accepted || pending is null || !operation.IsCurrent) return Unavailable();
            BooruOriginalAdmission admission = await pending.ConfigureAwait(false);
            if (!operation.IsCurrent) return Unavailable();
            BooruLoadResult result = Map(admission);
            RaiseLocalStatesChanged();
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (!operation.IsCurrent) { return Unavailable(); }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException
            or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException or OperationCanceledException)
        {
            if (operation.IsCurrent) Log.Warning(exception, "Danbooru original retry failed for post {PostId}", postId);
            return new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.NotAdmitted);
        }
    }

    private static BooruLoadResult Unavailable() => new(BooruLoadStatus.Failed, BooruCodes.SourceUnavailable);

    /// <summary>
    /// The query a search finding keeps: only the canonical provider query the catalog itself accepts. Anything else (a
    /// one-shot, an empty or not canonical text) is dropped rather than failing the load or storing odd text.
    /// </summary>
    internal static string? Provenance(BooruFindingKind kind, string? query,
        string sourceId = DanbooruPostReference.ProviderId, BooruSourceProfile? profile = null)
    {
        if (kind != BooruFindingKind.Search || query is not { Length: > 0 and <= 1024 }) return null;
        if (sourceId == DanbooruPostReference.ProviderId)
            return DanbooruTagQuery.TryParse(query, out DanbooruTagQuery? parsed, out _)
                && parsed is { IsMd5Lookup: false } && parsed.ProviderQuery == query ? query : null;
        return BooruEndpointPolicy.ParseQuery(sourceId, profile, query, out string canonical) == DanbooruTagQueryError.None
            && canonical == query ? query : null;
    }

    internal static BooruLoadResult Map(BooruOriginalAdmission admission) => admission.Status switch
    {
        BooruOriginalAdmissionStatus.ContentBlocked => new(BooruLoadStatus.Failed, BooruCodes.ContentBlocked),
        BooruOriginalAdmissionStatus.Queued => new BooruLoadResult(BooruLoadStatus.Queued),
        BooruOriginalAdmissionStatus.AlreadyQueued => new BooruLoadResult(BooruLoadStatus.AlreadyQueued),
        BooruOriginalAdmissionStatus.AlreadyLinked => new BooruLoadResult(BooruLoadStatus.AlreadyLoaded),
        BooruOriginalAdmissionStatus.SourceUnavailable => Unavailable(),
        BooruOriginalAdmissionStatus.InMediaTrash => new(BooruLoadStatus.Failed, BooruCodes.InMediaTrash),
        BooruOriginalAdmissionStatus.TargetUnconfirmed => new(BooruLoadStatus.Failed, BooruCodes.TargetUnconfirmed),
        BooruOriginalAdmissionStatus.RefusalPending => new BooruLoadResult(BooruLoadStatus.RefusalPending),
        BooruOriginalAdmissionStatus.Unavailable when admission.SelectionError == BooruOriginalSelectionError.MissingOriginal
            => new BooruLoadResult(BooruLoadStatus.NoOriginal),
        // Withheld URL, missing integrity claims or an unusable original: never substituted by a sample.
        BooruOriginalAdmissionStatus.Unavailable => new BooruLoadResult(BooruLoadStatus.Restricted, admission.SelectionError.ToString()),
        _ => new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.NotAdmitted)
    };

    public IReadOnlyDictionary<string, BooruOriginalDownloadOutcome> GetFindingOutcomes(IEnumerable<string> postIds) =>
        _originals.Snapshot(postIds);

    public async Task<IReadOnlyDictionary<string, BooruLocalState>> GetLocalStatesAsync(IReadOnlyList<string> postIds,
        CancellationToken cancellationToken)
    {
        var states = await ReadLocalStatesAsync(postIds, null, cancellationToken).ConfigureAwait(false);
        return states.ToDictionary(pair => pair.Key, pair => pair.Value.State, StringComparer.Ordinal);
    }

    public Task<IReadOnlyDictionary<string, BooruResultLocalState>> GetResultLocalStatesAsync(IReadOnlyList<BooruPostView> posts,
        CancellationToken cancellationToken) => ReadResultLocalStatesAsync(posts, cancellationToken);

    internal Task<IReadOnlyDictionary<string, BooruResultLocalState>> ReadResultLocalStatesAsync(IReadOnlyList<BooruPostView> posts,
        CancellationToken cancellationToken, Dictionary<BooruPostView, BooruResultMediaStatus>? media = null,
        BooruContentFilter? rules = null)
    {
        Dictionary<string, BooruPostView> byId = posts.ToDictionary(post => post.PostId, StringComparer.Ordinal);
        return ReadLocalStatesAsync(byId.Keys, byId, cancellationToken, media, rules);
    }

    private Task<IReadOnlyDictionary<string, BooruResultLocalState>> ReadLocalStatesAsync(IEnumerable<string> postIds,
        IReadOnlyDictionary<string, BooruPostView>? posts, CancellationToken cancellationToken,
        Dictionary<BooruPostView, BooruResultMediaStatus>? media = null, BooruContentFilter? rules = null) =>
        Task.Run<IReadOnlyDictionary<string, BooruResultLocalState>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            HashSet<string> wanted = new(postIds, StringComparer.Ordinal);
            BooruCatalogSnapshot catalog = _catalog.Read();
            var reserved = Storage.LegacyTrashStore.ReadReservations(_catalog.ProfileLease.ProfileDirectory);
            IReadOnlyDictionary<string, BooruOriginalDownloadOutcome> outcomes = _originals.Snapshot(wanted);
            Dictionary<string, BooruResultLocalState> states = new(StringComparer.Ordinal);
            foreach (string postId in wanted)
            {
                BooruPostRecord? record = catalog.TryGetPost(new BooruPostKey(_sourceId, _instanceId, postId));
                if (posts is null && record is null) continue;
                BooruPostView? result = posts?.GetValueOrDefault(postId);
                BooruPostView? resolved = result is null ? null : ResolveContent(result, record?.Post);
                if (result is not null
                    ? resolved is null
                    : record is not null && !_originals.AllowsContent(record.Post))
                {
                    states[postId] = new(BooruLocalState.ContentBlocked, null);
                    continue;
                }
                outcomes.TryGetValue(postId, out BooruOriginalDownloadOutcome? outcome);
                // A successful catalog read also confirms absence. Search results need not have a catalog record yet.
                if (record?.LocalPath is { } localPath && reserved.Contains(localPath))
                {
                    states[postId] = new(BooruLocalState.Unavailable, null);
                    continue;
                }
                BooruLocalState state = LocalState(record, outcome);
                bool knownUnavailable = state == BooruLocalState.Unavailable;
                // A failed attempt against metadata alone did not revoke the result's original.
                // Project it as retryable; admission will recheck the record under the queue's gate.
                if (knownUnavailable && record is not null && result is not null
                    && _originals.CanRetryMetadataOnlyOriginal(record) && CanPlanOriginal(result))
                    state = BooruLocalState.RetryableOriginal;
                // An in-process withdrawal also applies to results not yet stored in the catalog.
                else if ((knownUnavailable || (record is null && state == BooruLocalState.NotLoaded))
                    && _originals.UnavailableSince(postId, knownUnavailable) is long stamp)
                    state = result is not null
                        && result.ObservationStamp > stamp && CanPlanOriginal(result)
                        ? BooruLocalState.NotLoaded : BooruLocalState.Unavailable;
                // Only a verified commit for the catalog's linked asset can supply the saved size.
                long? savedLength = record is { LocalAssetId: { } assetId, LocalPath: { } path }
                    && outcome is { State: BooruOriginalDownloadState.Linked, Length: > 0 }
                    && outcome.AssetId == assetId && outcome.LocalPath == path
                    ? outcome.Length : null;
                bool canRetryStored = result?.LacksOriginalIntegrityClaims == true && record is not null
                    && state is (BooruLocalState.DownloadFailed or BooruLocalState.LinkFailed or BooruLocalState.Interrupted
                        or BooruLocalState.NotAdmitted or BooruLocalState.Cancelled)
                    && _originals.CanPlanOriginal(record.Post);
                states[postId] = new(state, savedLength, canRetryStored);
                if (media is not null && state == BooruLocalState.Loaded && result is not null
                    && record is { LocalAssetId.Length: > 0 } && record.Identity == result.Identity
                    && _originals.AllowsContent(record.Post)
                    && (rules is null || rules.Evaluate(record.Post).IsAllowed && BooruWorkspaceContent.Allows(rules, resolved!)))
                    media.Add(result, ClassifySavedMedia(record));
            }
            return states;
        }, cancellationToken);

    internal static BooruResultMediaStatus ClassifySavedMedia(BooruPostRecord record)
    {
        if (BooruMediaProjection.DirectoryOf(record) is null) return BooruResultMediaStatus.SavedWithoutDirectory;
        string? fileName = Path.GetFileName(record.LocalPath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            string? extension = record.Post.Media.FirstOrDefault(media => media.Role == BooruPostClaimMediaRole.Original)?.Extension;
            if (!string.IsNullOrWhiteSpace(extension)) fileName = "original." + extension.TrimStart('.');
        }
        return PhotoSimilarityMenu.IsSupportedKind(SavedMediaTypes.Classify(fileName ?? string.Empty))
            ? BooruResultMediaStatus.SavedPhoto : BooruResultMediaStatus.SavedNotPhoto;
    }

    private bool CanPlanOriginal(BooruPostView post)
    {
        if (post.SourceId != _sourceId || post.Identity.InstanceId != _instanceId
            || post.OriginalAccess != BooruOriginalAccess.Available) return false;
        try { return _originals.CanPlanOriginal(BooruClaimMapper.Map(post.Post, _sourceId, _instanceId)); }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or FormatException or OverflowException)
        {
            return false;
        }
    }

    private BooruPostView? ResolveContent(BooruPostView post, BooruPostClaim? stored)
    {
        try
        {
            BooruPostClaim claim = BooruClaimMapper.Map(post.Post, _sourceId, _instanceId);
            if (!_originals.AllowsResultContent(claim, post.ObservationStamp, stored, out BooruPostClaim current))
                return null;
            bool undated = post.ObservationStamp == 0;
            BooruPost metadata = post.Post;
            bool hasRating = claim.Fields.HasFlag(BooruPostClaimPresence.Rating);
            bool hasTags = claim.Fields.HasFlag(BooruPostClaimPresence.Tags);
            bool hasScore = claim.Fields.HasFlag(BooruPostClaimPresence.Score);
            if (current.Fields.HasFlag(BooruPostClaimPresence.Rating) && (!hasRating || !undated &&
                (claim.Rating != current.Rating || claim.RawRating != current.RawRating)))
                metadata = metadata with { Fields = metadata.Fields | BooruFieldPresence.Rating,
                    Rating = (BooruRating)current.Rating, RawRating = current.RawRating };
            // Undated fields are independent evidence. Fill only missing fields for later rule changes.
            if (current.Fields.HasFlag(BooruPostClaimPresence.Tags) && (!hasTags || !undated &&
                (claim.TagsIncomplete != current.TagsIncomplete || !claim.Tags.SequenceEqual(current.Tags))))
                metadata = metadata with { Fields = metadata.Fields | BooruFieldPresence.Tags,
                    Tags = current.Tags.Select(tag => new BooruTag(tag.Name, (BooruTagCategory)tag.Category)).ToArray(),
                    TagsIncomplete = current.TagsIncomplete };
            if (current.Fields.HasFlag(BooruPostClaimPresence.Score) && (!hasScore || !undated && claim.Score != current.Score))
                metadata = metadata with { Fields = metadata.Fields | BooruFieldPresence.Score, Score = current.Score };
            BooruPostView projected = (ReferenceEquals(metadata, post.Post) ? post : post.WithContent(metadata))
                .WithOriginalIntegrityCheck();
            if (!undated || !hasRating) return projected;
            return current.Rating > claim.Rating
                ? projected.WithPresentedRating((BooruRating)current.Rating, current.RawRating)
                : projected.WithPresentedRating((BooruRating)claim.Rating, claim.RawRating);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or FormatException or OverflowException)
        {
            return null;
        }
    }

    private static BooruLocalState LocalState(BooruPostRecord? record, BooruOriginalDownloadOutcome? outcome)
    {
        if (record?.LocalAssetId != null) return BooruLocalState.Loaded;
        if (record?.OriginalIntent == BooruOriginalIntent.Unavailable) return BooruLocalState.Unavailable;
        return outcome?.State switch
        {
            BooruOriginalDownloadState.Queued => BooruLocalState.Queued,
            BooruOriginalDownloadState.Linked => BooruLocalState.Loaded,
            BooruOriginalDownloadState.LinkFailed => BooruLocalState.LinkFailed,
            BooruOriginalDownloadState.DownloadFailed => BooruLocalState.DownloadFailed,
            BooruOriginalDownloadState.ContentBlocked => BooruLocalState.ContentBlocked,
            BooruOriginalDownloadState.Interrupted => BooruLocalState.Interrupted,
            BooruOriginalDownloadState.Cancelled => BooruLocalState.Cancelled,
            BooruOriginalDownloadState.Unavailable => BooruLocalState.Unavailable,
            BooruOriginalDownloadState.NotAdmitted => BooruLocalState.NotAdmitted,
            BooruOriginalDownloadState.RefusalPending => BooruLocalState.RefusalPending,
            _ => record?.OriginalIntent switch
            {
                BooruOriginalIntent.Requested => BooruLocalState.Queued,
                BooruOriginalIntent.Cancelled => BooruLocalState.Cancelled,
                BooruOriginalIntent.Unavailable => BooruLocalState.Unavailable,
                BooruOriginalIntent.NotAdmitted => BooruLocalState.NotAdmitted,
                _ => BooruLocalState.NotLoaded
            }
        };
    }

    private void OnOutcomeChanged(BooruOriginalDownloadOutcome outcome) => RaiseLocalStatesChanged();

    private void OnResultContentChanged()
    {
        Interlocked.Increment(ref _resultMediaRevision);
        RaiseLocalStatesChanged();
    }

    private void OnResultMediaEvidenceChanged()
    {
        Interlocked.Increment(ref _resultMediaRevision);
        if (Volatile.Read(ref _disposed) == 0) ResultMediaEvidenceChanged?.Invoke(this);
    }

    private void RaiseLocalStatesChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Action? observers = LocalStatesChanged;
        if (observers == null) return;
        foreach (Action observer in observers.GetInvocationList().Cast<Action>())
        {
            try { observer(); }
            catch (Exception exception) { Log.Error(exception, "Danbooru local-state observer failed"); }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _originals.OutcomeChanged -= OnOutcomeChanged;
        _originals.ContentChangedForResults -= OnResultContentChanged;
        _catalog.LocalRatingChanged -= OnResultMediaEvidenceChanged;
        _catalog.ObservedPageStarted -= OnResultMediaEvidenceChanged;
        _catalog.ObservedPageFinished -= OnResultMediaEvidenceChanged;
    }
}

/// <summary>
/// Watcher commands over the B5 <see cref="DanbooruWatcherScheduler"/>. The scheduler owns pacing, cooldown, the single
/// running check and persistence; this port maps its snapshot, command results and check summaries to the window's
/// models. "Check now" on a paused watcher runs one check and the watcher stays paused (scheduler rule).
/// </summary>
internal sealed class BooruSchedulerWatcherPort : IBooruWatcherPort, IDisposable
{
    private volatile DanbooruWatcherScheduler _scheduler;
    // Reads (list, open a stored finding, change notices) follow the source's availability; commands follow
    // _commandAvailability, which is permanently closed for a source whose watchers are withheld.
    private readonly BooruPortAvailabilityGate _availability;
    private readonly BooruPortAvailabilityGate _commandAvailability;
    private readonly BooruCatalogStore? _catalog;
    private readonly string _sourceId;
    private readonly Func<BooruHostHttp.CooldownReset?>? _beginTransportCooldownReset;
    private readonly BooruWorkspaceContent? _content;
    private readonly object _noticeGate = new();
    private readonly Dictionary<string, DateTimeOffset> _reported = new(StringComparer.Ordinal);
    private long _findingsRevision;
    private int _disposed;

    internal BooruSchedulerWatcherPort(DanbooruWatcherScheduler scheduler, BooruCatalogStore? catalog = null,
        string sourceId = DanbooruPostReference.ProviderId, BooruPortAvailabilityGate? availability = null,
        Func<BooruHostHttp.CooldownReset?>? beginTransportCooldownReset = null, BooruWorkspaceContent? content = null,
        bool withheld = false, BooruPortAvailabilityGate? commandAvailability = null)
    {
        IsWithheld = withheld;
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _availability = availability ?? new BooruPortAvailabilityGate();
        _commandAvailability = withheld ? new BooruPortAvailabilityGate(static () => false) : commandAvailability ?? _availability;
        _catalog = catalog;
        _sourceId = sourceId;
        _beginTransportCooldownReset = beginTransportCooldownReset;
        _content = content;
        _scheduler.Changed += OnSchedulerChanged;
        if (_content is not null) _content.Changed += NotifyChanged;
        if (_catalog is not null) _catalog.WatcherFindingInvalidated += OnCatalogFindingsChanged;
    }

    public event Action? Changed;
    public event Action? FindingsChanged;
    public event Action<WatcherFindingInvalidation>? FindingInvalidated;
    public long FindingsRevision => Volatile.Read(ref _findingsRevision);
    public bool IsWithheld { get; }

    public event Action<BooruWatcherCheckNotice>? CheckQueued;

    internal void NotifyChanged() => OnSchedulerChanged();

    public Task<IReadOnlyList<BooruWatcherView>> ListAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<BooruWatcherView>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            DanbooruWatcherScheduler scheduler = _scheduler;
            DanbooruWatcherSchedulerSnapshot snapshot = scheduler.GetSnapshot();
            BooruContentFilter? filter = _content?.Snapshot.Filter;
            long findingsRevision = FindingsRevision;
            // A load fault (unreadable catalog, invalid record) means nothing is scheduled: show it, not an empty list.
            if (snapshot.FaultCode is { } fault) throw new BooruPortException(fault);
            // Before the user confirms Booru content rules, the composition keeps the scheduler unloaded so no
            // automatic checks or recovery writes run. Project stored watchers read-only from the profile catalog.
            if (_catalog is not null && !scheduler.IsLoaded && !scheduler.IsStopping)
                return ReadStoredWatchers(filter, findingsRevision);
            Dictionary<string, BooruWatcherView> counts = new(StringComparer.Ordinal);
            if (_catalog != null && snapshot.Watchers.Count > 0)
            {
                try
                {
                    BooruCatalogSnapshot catalog = BooruWatcherCheckReportStore.ReadCatalog(_catalog);
                    foreach (BooruWatcherView stored in BooruCatalogReadMapper.Watchers(catalog, _sourceId, filter))
                        counts[stored.WatcherId] = stored;
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                    or InvalidOperationException or ObjectDisposedException)
                {
                    // Counts are a convenience; the scheduler snapshot alone still lists every watcher.
                    Log.Warning(exception, "Danbooru watcher counts could not be read");
                }
            }
            return snapshot.Watchers.Select(status => View(status, snapshot.ProviderCooldownUntilUtc,
                counts.GetValueOrDefault(status.WatcherId)) with { FindingsRevision = findingsRevision }).ToArray();
        }, cancellationToken);

    public async Task<bool> CanOpenFindingAsync(string watcherId, BooruPostKey post, CancellationToken cancellationToken)
    {
        if (_catalog is not { } catalog || post.SourceId != _sourceId || post.InstanceId != BooruPostKey.DefaultInstance
            || !post.IsValid || Volatile.Read(ref _disposed) != 0) return false;
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(cancellationToken);
        if (operation is null) return false;
        BooruContentFilter? filter = _content?.Snapshot.Filter;
        long findingsRevision = FindingsRevision;
        try
        {
            bool allowed = await Task.Run(() =>
            {
                if (!operation.IsCurrent) return false;
                BooruCatalogSnapshot snapshot = catalog.Read();
                return snapshot.Watchers.Any(watcher => watcher.SourceId == _sourceId && watcher.WatcherId == watcherId
                        && BooruCatalogReadMapper.Status(watcher.State) != BooruWatcherStatus.Removed)
                    && snapshot.TryGetPost(post) is { } stored
                    && stored.Findings.Any(finding => finding.Kind == BooruFindingKind.Watcher && finding.WatcherId == watcherId)
                    && snapshot.CheckContent(stored.Post, filter).IsAllowed;
            }, operation.Token).ConfigureAwait(false);
            return allowed && operation.IsCurrent && Volatile.Read(ref _disposed) == 0
                && ReferenceEquals(filter, _content?.Snapshot.Filter) && findingsRevision == FindingsRevision;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (!operation.IsCurrent) { return false; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    private IReadOnlyList<BooruWatcherView> ReadStoredWatchers(BooruContentFilter? filter, long findingsRevision)
    {
        if (_catalog is null) return [];
        IReadOnlyList<BooruWatcherRecord> storedWatchers;
        try { storedWatchers = _catalog.ReadWatchers(); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or ObjectDisposedException)
        {
            throw new BooruPortException(BooruCodes.CatalogUnreadable);
        }
        bool hasActiveSourceWatcher = false;
        for (int i = 0; i < storedWatchers.Count; i++)
        {
            BooruWatcherRecord candidate = storedWatchers[i];
            if (candidate.SourceId == _sourceId && candidate.State != nameof(DanbooruWatcherState.Removed))
            {
                hasActiveSourceWatcher = true;
                break;
            }
        }
        if (!hasActiveSourceWatcher) return [];
        BooruCatalogSnapshot catalog;
        try { catalog = BooruWatcherCheckReportStore.ReadCatalog(_catalog); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or ObjectDisposedException)
        {
            throw new BooruPortException(BooruCodes.CatalogUnreadable);
        }
        var counts = BooruCatalogStore.WatcherFindings(catalog, filter);
        List<(DanbooruWatcher Watcher, BooruWatcherCheckReportView? Report)> watchers = new();
        foreach (BooruWatcherRecord record in catalog.Watchers)
        {
            if (record.SourceId != _sourceId || record.State == nameof(DanbooruWatcherState.Removed)) continue;
            try
            {
                DanbooruWatcher watcher = DanbooruWatcher.RecoverAfterRestart(DanbooruWatcherRecordMapper.FromRecord(record, _sourceId));
                watchers.Add((watcher, BooruWatcherCheckReportProjection.Read(catalog, record, filter)));
            }
            catch (InvalidDataException) { throw new BooruPortException("watcher_record_invalid"); }
        }
        return watchers
            .OrderBy(item => item.Watcher.CreatedAtUtc)
            .ThenBy(item => item.Watcher.WatcherId, StringComparer.Ordinal)
            .Select(item =>
            {
                DanbooruWatcher watcher = item.Watcher;
                var hits = counts.GetValueOrDefault((_sourceId, BooruPostKey.DefaultInstance, watcher.WatcherId));
                return BooruCatalogReadMapper.View(watcher, nextCheckAt: null, hits.Hits, hits.LocalLinks) with
                {
                    LatestPostId = hits.LatestPostId, LatestPostSaved = hits.LatestPostSaved, FindingsFilter = filter,
                    FindingsRevision = findingsRevision, LastCheckReport = item.Report
                };
            })
            .ToArray();
    }

    internal static BooruWatcherView View(DanbooruWatcherStatus status, DateTimeOffset? providerCooldown, BooruWatcherView? stored)
    {
        BooruWatcherStatus mapped = status.Activity switch
        {
            DanbooruWatcherActivity.Checking or DanbooruWatcherActivity.QueuedForCheck => BooruWatcherStatus.Checking,
            DanbooruWatcherActivity.Paused => BooruWatcherStatus.Paused,
            DanbooruWatcherActivity.Cooldown => BooruWatcherStatus.Cooldown,
            DanbooruWatcherActivity.Error => BooruWatcherStatus.Error,
            _ => BooruWatcherStatus.Active
        };
        DateTimeOffset? cooldown = status.CooldownUntilUtc;
        if (mapped == BooruWatcherStatus.Cooldown && providerCooldown is { } shared
            && (cooldown == null || shared > cooldown.Value))
            cooldown = shared;
        string? error = status.ErrorCode;
        return new BooruWatcherView(status.WatcherId, status.Query, mapped, status.CreatedAtUtc, status.LastCheckedAtUtc,
            mapped is BooruWatcherStatus.Active or BooruWatcherStatus.Cooldown ? status.NextCheckAtUtc : null, cooldown, error,
            stored?.HitCount ?? 0, stored?.LocalLinkCount ?? 0, status.BaselineEstablished, status.BudgetLimited,
            stored?.LatestPostId)
        {
            PauseUntilUtc = status.PauseUntilUtc,
            HiddenCount = status.LastCheck?.HiddenCount ?? 0, LastCheck = status.LastCheck,
            LatestPostSaved = stored?.LatestPostSaved, FindingsFilter = stored?.FindingsFilter,
            LastCheckReport = stored?.LastCheckReport
        };
    }

    // Called only with availability closed and the old host physically drained. Escaped UI handles stay valid,
    // but no old scheduler or manual-request queue is revived; the shared OriginalQueue is never replaced.
    internal void ReplaceScheduler(DanbooruWatcherScheduler scheduler)
    {
        _scheduler.Changed -= OnSchedulerChanged;
        _scheduler = scheduler;
        lock (_noticeGate) _reported.Clear();
        if (Volatile.Read(ref _disposed) == 0) _scheduler.Changed += OnSchedulerChanged;
    }

    public Task<BooruWatcherCommandResult> CreateAsync(string canonicalQuery, CancellationToken cancellationToken) =>
        IsWithheld ? Task.FromResult(Withheld()) : BooruMd5Lookup.IsMd5Query(canonicalQuery)
            ? Task.FromResult(new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected))
            : Mutate(scheduler => scheduler.AddWatcher(canonicalQuery), cancellationToken);

    public async Task<BooruWatcherCommandResult> CheckNowAsync(string watcherId, CancellationToken cancellationToken)
    {
        if (IsWithheld) return Withheld();
        using BooruPortAvailabilityGate.Lease? operation = _commandAvailability.TryEnter(cancellationToken);
        if (Volatile.Read(ref _disposed) != 0 || operation == null) return Unavailable();
        try
        {
            // Queue registration itself must be fenced, not merely the caller's wait. Disable also stops/drains
            // this scheduler in composition, so a cancelled wait cannot leave a queued check for re-enable.
            var registration = await Task.Run(() =>
            {
                bool accepted = operation.TryStart(() => _scheduler.CheckNowAsync(watcherId),
                    out Task<DanbooruWatcherCheckSummary> task);
                return (accepted, task);
            }, operation.Token).ConfigureAwait(false);
            if (!registration.accepted) return Unavailable();
            DanbooruWatcherCheckSummary summary = await registration.task.WaitAsync(operation.Token).ConfigureAwait(false);
            return operation.IsCurrent ? Check(summary) : Unavailable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !operation.IsCurrent)
        { return Unavailable(); }
    }

    public Task<BooruWatcherCommandResult> PauseAsync(string watcherId, CancellationToken cancellationToken) =>
        Mutate(scheduler => scheduler.Pause(watcherId), cancellationToken);

    public Task<BooruWatcherCommandResult> PauseForOneHourAsync(string watcherId, CancellationToken cancellationToken) =>
        Mutate(scheduler => scheduler.PauseForOneHour(watcherId), cancellationToken);

    public Task<BooruWatcherCommandResult> PauseUntilTomorrowAsync(string watcherId, CancellationToken cancellationToken) =>
        Mutate(scheduler => scheduler.PauseUntilTomorrow(watcherId), cancellationToken);

    public Task<BooruWatcherCommandResult> ResumeAsync(string watcherId, CancellationToken cancellationToken) =>
        Mutate(scheduler => scheduler.Resume(watcherId), cancellationToken);

    /// <summary>Removes the observation only; posts, findings and local media stay (scheduler/catalog contract).</summary>
    public Task<BooruWatcherCommandResult> RemoveAsync(string watcherId, CancellationToken cancellationToken) =>
        Mutate(scheduler => scheduler.Remove(watcherId), cancellationToken);

    public Task<BooruWatcherCommandResult> RestartFromNowAsync(string watcherId, CancellationToken cancellationToken) =>
        Mutate(scheduler => scheduler.RestartFromNow(watcherId), cancellationToken);

    public async Task<BooruWatcherCommandResult> ResetProviderCooldownAsync(CancellationToken cancellationToken)
    {
        // Establish the transport barrier before changing durable scheduler state. It remains held
        // until that persistence has succeeded, so no request can enter the gap between the two fences.
        if (_beginTransportCooldownReset is not { } beginTransportReset)
            return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, "transport_reset_unavailable");
        if (IsWithheld) return Withheld();
        using BooruPortAvailabilityGate.Lease? operation = _commandAvailability.TryEnter(cancellationToken);
        if (Volatile.Read(ref _disposed) != 0 || operation == null) return Unavailable();
        try
        {
            BooruWatcherCommandResult result = await Task.Run(() =>
            {
                BooruHostHttp.CooldownReset? transportReset = null;
                bool committed = false;
                try
                {
                    // Do not enter the availability monitor while waiting for an in-flight HTTP send:
                    // that send's lease may need the same monitor to finish and dispose. The transport
                    // barrier is still established before TryStart admits the durable scheduler mutation.
                    if (!operation.IsCurrent) return Unavailable();
                    try { transportReset = beginTransportReset(); }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    { return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, "transport_reset_failed"); }
                    if (transportReset is null)
                        return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, "transport_reset_unavailable");
                    BooruHostHttp.CooldownReset activeTransportReset = transportReset;

                    if (!operation.TryStart(() =>
                        {
                            DanbooruWatcherCommandResult scheduler = _scheduler.ResetProviderCooldown(notifySibling: false);
                            if (!scheduler.Accepted) return Command(scheduler);
                            // The host barrier is released only after every durable scheduler reset above
                            // has succeeded. A late 429 from a request admitted before the barrier remains
                            // versioned in the host transaction and cannot be erased here.
                            if (!activeTransportReset.Commit())
                                return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, "transport_reset_failed");
                            committed = true;
                            if (_scheduler.GetEffectiveProviderCooldown() is { } remaining)
                                return new BooruWatcherCommandResult(BooruWatcherCommandStatus.Cooldown, BooruCodes.ProviderCooldown,
                                    RetryAt: remaining.UntilUtc) { RemainingCooldownSource = remaining.SiblingSourceId };
                            return BooruWatcherCommandResult.Success();
                        }, out BooruWatcherCommandResult value)) return Unavailable();
                    return value;
                }
                finally
                {
                    if (!committed) transportReset?.Dispose();
                    else _scheduler.NotifyProviderCooldownResetCommitted();
                }
            }, operation.Token).ConfigureAwait(false);
            return operation.IsCurrent ? result : Unavailable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !operation.IsCurrent)
        { return Unavailable(); }
    }

    private async Task<BooruWatcherCommandResult> Mutate(Func<DanbooruWatcherScheduler, DanbooruWatcherCommandResult> command,
        CancellationToken cancellationToken)
    {
        if (IsWithheld) return Withheld();
        using BooruPortAvailabilityGate.Lease? operation = _commandAvailability.TryEnter(cancellationToken);
        if (Volatile.Read(ref _disposed) != 0 || operation == null) return Unavailable();
        try
        {
            BooruWatcherCommandResult result = await Task.Run(() =>
                operation.TryStart(() => Command(command(_scheduler)), out BooruWatcherCommandResult value)
                    ? value : Unavailable(), operation.Token).ConfigureAwait(false);
            return operation.IsCurrent ? result : Unavailable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !operation.IsCurrent)
        { return Unavailable(); }
    }

    private static BooruWatcherCommandResult Withheld() =>
        new(BooruWatcherCommandStatus.Rejected, BooruCodes.SourceWithheld);

    private static BooruWatcherCommandResult Unavailable() =>
        new(BooruWatcherCommandStatus.Failed, BooruCodes.SourceUnavailable);

    /// <summary>Read-only: size, post count and configured limit of the profile's catalog (cached; no parse while unchanged).</summary>
    public Task<BooruCatalogUsageView?> GetCatalogUsageAsync(CancellationToken cancellationToken) => _catalog is not { } catalog
        ? Task.FromResult<BooruCatalogUsageView?>(null)
        : Task.Run<BooruCatalogUsageView?>(() => BooruCatalogUsageView.From(catalog.GetUsage(_content?.Snapshot.Filter)), cancellationToken);

    internal static BooruWatcherCommandResult Command(DanbooruWatcherCommandResult result) => result.Accepted
        ? BooruWatcherCommandResult.Success()
        : new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, result.Code);

    internal static BooruWatcherCommandResult Check(DanbooruWatcherCheckSummary summary) => summary.Kind switch
    {
        DanbooruWatcherCheckKind.Completed or DanbooruWatcherCheckKind.BaselineEstablished or DanbooruWatcherCheckKind.PartialBudgetLimited
            => BooruWatcherCommandResult.Success(summary.NewPosts - summary.HiddenCount, summary.Queued),
        DanbooruWatcherCheckKind.Deferred => new BooruWatcherCommandResult(DeferredStatus(summary.Code), summary.Code,
            summary.NewPosts, summary.Queued, summary.RetryAtUtc),
        DanbooruWatcherCheckKind.Rejected when summary.Code is BooruCodes.CooldownActive or BooruCodes.ProviderCooldown
            && summary.RetryAtUtc is { } retry
            => new BooruWatcherCommandResult(BooruWatcherCommandStatus.Cooldown, summary.Code, RetryAt: retry),
        DanbooruWatcherCheckKind.Rejected => new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, summary.Code),
        DanbooruWatcherCheckKind.Failed when summary.Code is "http-network" or "http-timeout"
            => new BooruWatcherCommandResult(BooruWatcherCommandStatus.Offline, summary.Code),
        // A build that does not bind to this SDK is enabled and running, not "disabled or not running": say what it is.
        DanbooruWatcherCheckKind.SourceUnavailable when summary.Code == BooruText.SdkMismatchCode
            => new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, BooruCodes.PluginSdkMismatch),
        // The worker's own reason (stopped, worker-exit, …) is diagnostic; the user sees "plugin not available".
        DanbooruWatcherCheckKind.SourceUnavailable => new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed,
            BooruCodes.SourceUnavailable),
        _ => new BooruWatcherCommandResult(BooruWatcherCommandStatus.Failed, summary.Code ?? summary.Kind.ToString())
    };

    private static BooruWatcherCommandStatus DeferredStatus(string? code) => code switch
    {
        BooruCodes.BooruCooldown or BooruCodes.ProviderThrottled => BooruWatcherCommandStatus.RateLimited,
        "http-network" or "http-timeout" => BooruWatcherCommandStatus.Offline,
        _ => BooruWatcherCommandStatus.Cooldown
    };

    private void OnSchedulerChanged()
    {
        if (Volatile.Read(ref _disposed) != 0 || !_availability.IsAvailable) return;
        try { Changed?.Invoke(); }
        catch (Exception exception) { Log.Error(exception, "Danbooru watcher observer failed"); }
        ReportFinishedChecks();
    }

    private void OnCatalogFindingsChanged(BooruPostKey post, bool contentChanged)
    {
        if (Volatile.Read(ref _disposed) != 0 || post.SourceId != _sourceId || post.InstanceId != BooruPostKey.DefaultInstance)
            return;
        long revision = Interlocked.Increment(ref _findingsRevision);
        // The catalog writer holds the profile lock. Observers only invalidate and schedule their next read.
        try
        {
            FindingInvalidated?.Invoke(new(post, contentChanged, revision));
            FindingsChanged?.Invoke();
        }
        catch (Exception exception) { Log.Error(exception, "Booru watcher findings observer failed"); }
    }

    /// <summary>
    /// The scheduler publishes each watcher's last check summary in its status. A summary not seen before that queued new
    /// originals is reported once (one notice per check). Manual checks are skipped: the window already shows their result,
    /// and a check that queued nothing, failed or was deferred has nothing to announce.
    /// </summary>
    private void ReportFinishedChecks()
    {
        // Summaries are marked as seen even while nobody listens, so a later observer never gets an old check.
        List<BooruWatcherCheckNotice> notices = new();
        try
        {
            lock (_noticeGate)
            {
                DanbooruWatcherSchedulerSnapshot snapshot = _scheduler.GetSnapshot();
                foreach (DanbooruWatcherStatus status in snapshot.Watchers)
                {
                    if (status.LastCheck is not { } check) continue;
                    if (_reported.TryGetValue(status.WatcherId, out DateTimeOffset seen) && check.FinishedAtUtc <= seen) continue;
                    _reported[status.WatcherId] = check.FinishedAtUtc;
                    if (!check.Manual && check.Queued > 0)
                        notices.Add(new BooruWatcherCheckNotice(status.WatcherId, status.Query, check.Queued));
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning(exception, "Danbooru watcher check summaries could not be read");
            return;
        }
        Action<BooruWatcherCheckNotice>? observers = CheckQueued;
        if (observers is null) return;
        foreach (BooruWatcherCheckNotice notice in notices)
        {
            foreach (Action<BooruWatcherCheckNotice> observer in observers.GetInvocationList().Cast<Action<BooruWatcherCheckNotice>>())
            {
                try { observer(notice); }
                catch (Exception exception) { Log.Error(exception, "Danbooru watcher notice observer failed"); }
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _scheduler.Changed -= OnSchedulerChanged;
        if (_content is not null) _content.Changed -= NotifyChanged;
        if (_catalog is not null) _catalog.WatcherFindingInvalidated -= OnCatalogFindingsChanged;
    }
}

/// <summary>Preview bytes only through <see cref="BooruPreviewHttp"/> (declared preview hosts, GET, no redirects, bounded).</summary>
internal sealed class BooruHostPreviewPort : IBooruPreviewPort, IBooruSamplePort, IBooruPlaybackPort
{
    private readonly Func<BooruPreviewHttp> _http;
    private readonly System.Net.Http.HttpClient? _playbackOriginals;
    private readonly string _sourceId;
    private readonly BooruPortAvailabilityGate _availability;

    private readonly BooruWorkspaceContent? _content;
    private readonly Func<BooruPostView, BooruPostView?>? _resolveStored;
    private readonly BooruCatalogStore? _catalog;

    /// <param name="resolveStored">
    /// The post with the newer evidence of the profile's catalog (stored rating upgrade, pending fence, held page), or null
    /// when that evidence blocks it. <paramref name="catalog"/> announces such changes so a running transfer is dropped.
    /// </param>
    internal BooruHostPreviewPort(BooruPreviewHttp http, string sourceId, BooruPortAvailabilityGate? availability = null,
        Func<BooruPreviewHttp>? currentHttp = null, BooruWorkspaceContent? content = null,
        Func<BooruPostView, BooruPostView?>? resolveStored = null, BooruCatalogStore? catalog = null,
        System.Net.Http.HttpClient? playbackOriginals = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = currentHttp ?? (() => http);
        _playbackOriginals = playbackOriginals;
        _content = content;
        _resolveStored = resolveStored;
        _catalog = catalog;
        _sourceId = sourceId;
        _availability = availability ?? new BooruPortAvailabilityGate();
    }

    // Kept bytes are keyed by URL. Every delivery, also from that cache, is checked against the current evidence.
    private bool Allows(BooruPostView post)
    {
        if (_content is null) return true;
        if (_resolveStored is null) return _content.Allows(post);
        try { return _resolveStored(post) is { } current && _content.Allows(current); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ObjectDisposedException or InvalidOperationException) { return false; }
    }

    internal BooruPreviewBodies PreviewBodies => _http().PreviewBodies;

    internal byte[]? ReadCachedPreview(BooruPostView post)
    {
        if (post.PreviewUrl is null || !string.Equals(post.SourceId, _sourceId, StringComparison.Ordinal)) return null;
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(CancellationToken.None);
        if (operation == null || !Allows(post)) return null;
        BooruPreviewHttp http = _http();
        long revision = http.AccessRevision;
        byte[]? bytes = http.ReadCachedPreview(post.PreviewUrl);
        return operation.IsCurrent && http.IsCurrentAccess(revision) && Allows(post) ? bytes : null;
    }

    internal void ForgetPreview(BooruPostView post, byte[] bytes)
    {
        if (post.PreviewUrl is { IsAbsoluteUri: true } url) _http().ForgetPreview(url, bytes);
    }

    public async Task<byte[]?> LoadPreviewAsync(BooruPostView post, CancellationToken cancellationToken) =>
        (await LoadPreviewResultAsync(post, refresh: null, cancellationToken).ConfigureAwait(false)).Bytes;

    internal async Task<BooruPreviewResult> LoadPreviewResultAsync(BooruPostView post, BooruPreviewRefresh? refresh,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (post is null || post.PreviewUrl is null || !string.Equals(post.SourceId, _sourceId, StringComparison.Ordinal))
            return new(null, BooruPreviewFailure.Permanent);
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(cancellationToken);
        if (operation == null) return _availability.IsStopped ? new(null, BooruPreviewFailure.Permanent) : default;
        using MediaAuthorization authorization = new(this, post, operation.Token);
        try
        {
            BooruPreviewHttp? http = null;
            long revision = 0;
            if (!operation.TryStart(() =>
                {
                    if (!Allows(post)) return Task.FromResult(default(BooruPreviewResult));
                    http = _http();
                    revision = http.AccessRevision;
                    return http.LoadPreviewResultAsync(post.PreviewUrl, refresh, authorization.Token);
                }, out Task<BooruPreviewResult> pending)) return default;
            BooruPreviewResult result = await pending.ConfigureAwait(false);
            return operation.IsCurrent && Allows(post) && !authorization.Token.IsCancellationRequested
                && http?.IsCurrentAccess(revision) == true ? result : default;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested
            && (!operation.IsCurrent || authorization.Token.IsCancellationRequested))
        { return default; }
    }

    /// <summary>The sample of <paramref name="post"/> through the same gate and host rules as the preview; null when it has none or it was refused.</summary>
    public async Task<BooruSampleResult> LoadSampleAsync(BooruPostView post, int maximumBytes, long cacheBytes, TimeSpan responseTimeout,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (post is null || post.SampleUrl is null || !string.Equals(post.SourceId, _sourceId, StringComparison.Ordinal))
            return default;
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(cancellationToken);
        if (operation == null) return default;
        using MediaAuthorization authorization = new(this, post, operation.Token);
        try
        {
            BooruPreviewHttp? http = null;
            long revision = 0;
            if (!operation.TryStart(() =>
                {
                    if (!Allows(post)) return Task.FromResult(default(BooruSampleResult));
                    http = _http();
                    revision = http.AccessRevision;
                    return http.LoadSampleAsync(post.SampleUrl, maximumBytes, cacheBytes, responseTimeout, authorization.Token);
                }, out Task<BooruSampleResult> pending)) return default;
            BooruSampleResult result = await pending.ConfigureAwait(false);
            return operation.IsCurrent && Allows(post) && !authorization.Token.IsCancellationRequested
                && http?.IsCurrentAccess(revision) == true ? result : default;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested
            && (!operation.IsCurrent || authorization.Token.IsCancellationRequested))
        { return default; }
    }

    public async Task<BooruPlaybackDownload> LoadPlaybackAsync(BooruPostView post, long autoplayBytes, bool manual,
        long? confirmedLength, CancellationToken cancellationToken)
    {
        if (post.Playback is not { } media || post.SourceId != _sourceId
            || (media.Role == BooruMediaRole.Original && _playbackOriginals is null)) return default;
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(cancellationToken);
        if (operation is null) return default;
        using MediaAuthorization authorization = new(this, post, operation.Token, AllowsPlayback, observeMedia: true);
        BooruPreviewHttp http = _http();
        long revision = http.AccessRevision;
        try
        {
            Authorize();
            BooruPlaybackDownload result = await http.LoadPlaybackAsync(media.Url, media.Extension,
                media.ExpectedSize ?? (manual ? confirmedLength : null), media.ExpectedMd5, autoplayBytes, manual,
                media.Role == BooruMediaRole.Original ? _playbackOriginals : null, Authorize, authorization.Token)
                .ConfigureAwait(false);
            if (IsCurrent() && !result.Access.IsCancellationRequested)
            {
                if (result.File is null) return result;
#pragma warning disable CA2000 // The file owns the presentation authorization from delivery through decoder retirement.
                MediaAuthorization presentation = new(this, post, result.Access, AllowsPlayback, observeMedia: true);
#pragma warning restore CA2000
                result.File.OwnAuthorization(presentation);
                if (IsCurrent() && !presentation.Token.IsCancellationRequested)
                    return result with { Access = presentation.Token };
            }
            result.File?.Dispose();
            return default;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return default; }

        bool IsCurrent() => !authorization.Token.IsCancellationRequested && operation.IsCurrent
            && ReferenceEquals(http, _http()) && http.IsCurrentAccess(revision) && AllowsPlayback(post);
        void Authorize()
        {
            if (!IsCurrent()) throw new OperationCanceledException();
        }
    }

    private bool AllowsPlayback(BooruPostView post)
    {
        if (post.Playback is not { } media || post.IsDeleted || post.IsBanned || !_availability.IsAvailable) return false;
        try
        {
            BooruPostView? current = _resolveStored is null ? post : _resolveStored(post);
            return current is not null && current.Identity == post.Identity && current.Playback == media
                && !current.IsDeleted && !current.IsBanned && (_content?.Allows(current) ?? true)
                && _catalog?.TryGetPost(post.Identity)?.OriginalWasWithdrawn != true
                && _catalog?.ObservationsInProgress(post.Identity).Any(claim => claim.IsDeleted || claim.IsBanned
                    || claim.Fields.HasFlag(BooruPostClaimPresence.Media)
                    && !claim.Media.Any(variant => variant.Role == BooruClaimMapper.MapMediaRole(media.Role)
                        && Uri.TryCreate(variant.Url, UriKind.Absolute, out Uri? uri) && uri == media.Url)) != true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ObjectDisposedException or InvalidOperationException) { return false; }
    }

    private sealed class MediaAuthorization : IDisposable
    {
        private readonly BooruHostPreviewPort _port;
        private readonly BooruPostView _post;
        private readonly Func<BooruPostView, bool> _allows;
        private readonly bool _observeMedia;
        private readonly CancellationTokenSource? _cancellation;

        // Both a stricter content profile and a catalog rating upgrade (or unconfirmed observation) end the transfer.
        internal MediaAuthorization(BooruHostPreviewPort port, BooruPostView post, CancellationToken token,
            Func<BooruPostView, bool>? allows = null, bool observeMedia = false)
        {
            _port = port;
            _post = post;
            _allows = allows ?? port.Allows;
            _observeMedia = observeMedia;
            if (port._content is not null || port._catalog is not null)
            {
                _cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                if (port._content is not null) port._content.Changed += OnChanged;
                if (port._catalog is { } catalog)
                {
                    catalog.LocalRatingChanged += OnChanged;
                    if (observeMedia) catalog.ObservedPageStarted += OnChanged;
                }
            }
            Token = _cancellation?.Token ?? token;
        }

        internal CancellationToken Token { get; }

        private void OnChanged()
        {
            if (_cancellation is null || _cancellation.IsCancellationRequested || _allows(_post)) return;
            try { _cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            if (_port._content is not null) _port._content.Changed -= OnChanged;
            if (_port._catalog is { } catalog)
            {
                catalog.LocalRatingChanged -= OnChanged;
                if (_observeMedia) catalog.ObservedPageStarted -= OnChanged;
            }
            _cancellation?.Dispose();
        }
    }
}

/// <summary>Points the window's code seam at the shared booru message catalog (B8) so codes read as sentences.</summary>
internal static class BooruCodeTexts
{
    internal static string Localized(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return Texts.T("booru.failure.unknownNoCode");
        if (BuiltInCatalog.English.ContainsKey("booru.watcher.problem." + code)) return BooruMessages.WatcherProblem(code);
        string text = BooruMessages.Failure(code);
        // An unlisted code keeps its own short form inside the surrounding sentence instead of a nested one.
        return text == Texts.T("booru.failure.unknown", code) ? code : text;
    }
}
