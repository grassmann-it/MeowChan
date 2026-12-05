using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Rules;
using MeowChan.Storage;

namespace MeowChan.Archive;

/// <summary>Optional profile-owned content services. The same contracts serve desktop and library consumers.</summary>
public sealed class ThreadContentRuntime : IAsyncDisposable
{
    private readonly string _profileDirectory;
    private readonly ProfileLease _lease;
    private ArchiveCatalog? _catalog;
    private bool _disposed;
    public bool IsInitialized => _catalog != null && !_disposed;
    public MediaRuleStore Rules { get; }
    internal ProfileLease ProfileLease => _lease;
    internal IOriginalMediaFilterFactory? OriginalFilters { get; set; }
    public ArchiveCatalog Catalog => _catalog ?? throw new InvalidOperationException("Initialize content services before starting watches.");

    /// <summary>P-019: first-intent decisions written per archive commit. The desktop setting (V3) supplies the value.</summary>
    public const int DefaultDecisionBatchSize = 32, MinimumDecisionBatchSize = 1, MaximumDecisionBatchSize = 256;
    private int _decisionBatchSize = DefaultDecisionBatchSize;
    public int DecisionBatchSize
    {
        get => Volatile.Read(ref _decisionBatchSize);
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MinimumDecisionBatchSize);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaximumDecisionBatchSize);
            Volatile.Write(ref _decisionBatchSize, value);
        }
    }
    public string? LoadWarning { get; private set; }

    public ThreadContentRuntime(string profileDirectory, ProfileLease lease)
    {
        _profileDirectory = profileDirectory;
        _lease = lease;
        Rules = new MediaRuleStore(profileDirectory, lease);
    }

    // Compatibility ownership is accepted before any asynchronous child is started.
    public Task InitializeAsync(CancellationToken cancellationToken = default)
        => WithStoreWriterAsync(admission => InitializeAdmittedAsync(admission, cancellationToken), cancellationToken);

    internal async Task InitializeAdmittedAsync(ProfileAdmissionToken admission, CancellationToken cancellationToken = default)
    {
        ValidateAdmission(admission);
        cancellationToken.ThrowIfCancellationRequested();
        if (_catalog != null) return;
        MediaRuleLoadResult rules = await Rules.LoadAsync(cancellationToken).ConfigureAwait(false);
        LoadWarning = rules.Warning;
        _catalog = await ArchiveCatalog.OpenAdmittedAsync(_profileDirectory, _lease, admission, cancellationToken).ConfigureAwait(false);
    }

    private long _rememberPostIdHashDerivations;
    internal long RememberPostIdHashDerivations => Interlocked.Read(ref _rememberPostIdHashDerivations);
    internal void NoteRememberPostIdHashDerivation() => Interlocked.Increment(ref _rememberPostIdHashDerivations);

    internal Task BindAsync(BaseThread thread, string outputRoot, bool restored, CancellationToken cancellationToken = default)
        => WithStoreWriterAsync(admission => BindAdmittedAsync(admission, thread, outputRoot, restored, cancellationToken), cancellationToken);

    internal async Task BindAdmittedAsync(ProfileAdmissionToken admission, BaseThread thread, string outputRoot,
        bool restored, CancellationToken cancellationToken = default)
    {
        ValidateAdmission(admission);
        ArchiveThreadRegistration registration = CreateRegistration(thread, outputRoot, restored);
        ArchiveWatchRegistrationResult bound = await Catalog.BindThreadAdmittedAsync(admission, registration, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateAdmission(admission);
        AttachRegisteredThread(thread, bound);
    }

    internal async Task<IReadOnlyDictionary<ResourceId, ArchiveWatchRegistrationResult>?> PrepareRestoredBatchAdmittedAsync(
        ProfileAdmissionToken admission, IReadOnlyList<(BaseThread Thread, string OutputRoot)> threads,
        CancellationToken cancellationToken = default)
    {
        ValidateAdmission(admission);
        if (threads.Count <= 1) return null;
        ArchiveThreadRegistration[] registrations = new ArchiveThreadRegistration[threads.Count];
        for (int i = 0; i < threads.Count; i++)
            registrations[i] = CreateRegistration(threads[i].Thread, threads[i].OutputRoot, restored: true);
        return await Catalog.BindThreadsBatchAdmittedAsync(admission, registrations, cancellationToken).ConfigureAwait(false);
    }

    internal void AttachPreboundAdmitted(ProfileAdmissionToken admission, BaseThread thread,
        ArchiveWatchRegistrationResult bound)
    {
        ValidateAdmission(admission);
        AttachRegisteredThread(thread, bound);
    }

    private static ArchiveThreadRegistration CreateRegistration(BaseThread thread, string outputRoot, bool restored)
    {
        ResourceId id = new ResourceId(thread.Board.ImageBoard.Name, thread.Board.BoardCode, thread.ThreadId);
        string directory = StorageLayout.GetThreadDirectory(outputRoot, thread);
        return new ArchiveThreadRegistration(id, thread.Url, thread.SourceTitle, directory, !restored);
    }

    private void AttachRegisteredThread(BaseThread thread, ArchiveWatchRegistrationResult bound)
    {
        ThreadContentContext context = new ThreadContentContext(this, bound.Summary, thread.ArchivesOnce);
        context.InitializeFromBinding(bound.Binding, bound.Binding.Decisions, thread.HasChanMediaRouting);
        thread.RestoreTitleMetadata(bound.Summary.Title, context.OpeningTitle);
        thread.AttachContent(context);
    }

    // Up-front domain/live-role check also protects cached/no-op paths and in-memory
    // context publication. Actual SQL is pinned separately by each Catalog consumer.
    internal void ValidateAdmission(ProfileAdmissionToken admission)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(admission);
        _lease.RunStoreWrite(admission, () => true);
    }

    internal Task WithStoreWriterAsync(Func<ProfileAdmissionToken, Task> operation, CancellationToken cancellationToken)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteAsync();
        async Task CompleteAsync()
        {
            try { await operation(admission).ConfigureAwait(false); }
            finally { admission.Dispose(); }
        }
    }

    internal Task<T> WithStoreWriterAsync<T>(Func<ProfileAdmissionToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteAsync();
        async Task<T> CompleteAsync()
        {
            try { return await operation(admission).ConfigureAwait(false); }
            finally { admission.Dispose(); }
        }
    }

    public Task<ArchiveReader> OpenReaderAsync(CancellationToken cancellationToken = default) =>
        ArchiveReader.OpenAsync(_profileDirectory, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        if (_catalog != null) await _catalog.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>A watch's awaited capture/selection path. Source polling owns these calls; no persistence listeners.</summary>
internal sealed class ThreadContentContext
{
    private readonly ThreadContentRuntime _runtime;
    private readonly ResourceId _id;
    private readonly string _directory;
    private CapturedThreadSnapshot? _pending;
    private CapturedThreadSnapshot? _latest;
    // P-028: the latest observation once it is merged into _pending, and the observations whose content a
    // confirmed archive commit holds. Only a committed observation may be replaced by its compact marker form;
    // failed, disabled or not-yet-activated captures keep the full picture for retry, late activation and replay.
    // Only the reference already held as _latest is tracked, so failing captures retain no extra snapshots.
    private CapturedThreadSnapshot? _pendingLatest;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<CapturedThreadSnapshot, object> _committed = new();
    private static readonly object CommittedMarker = new();
    // One permit serializes capture and metadata saves. Waiting is asynchronous
    // and leaves no disposable wait handle on the individual watch.
    private readonly Channel<byte> _captureGate = Channel.CreateBounded<byte>(1);
    private readonly ConcurrentDictionary<(string MediaId, string Variant), CandidateDecision> _decisions = new();
    private readonly Dictionary<(string MediaId, string Variant), string> _capturedDestinations = new();
    private long _decisionRelocationRevision;
    private readonly ConcurrentDictionary<(string MediaId, string Variant), (string PostId, int Position)> _postIds = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<AttachmentRevisionReference>> _attachmentReferences = new(StringComparer.Ordinal);
    private FailureInfo? _filterFailure;
    private readonly bool _captureOnce;
    private bool _enabled;
    private DateTimeOffset? _capturedAt;
    private long _captureRevision;
    private FailureInfo? _captureFailure;
    private FailureInfo? _titleFailure;
    private string? _pendingTitle;
    private string _savedTitle;
    internal string OpeningTitle { get; private set; } = string.Empty;
    private FailureInfo? _selectionFailure;
    private FailureInfo? _sourceFailure;
    private ThreadSourceState? _sourceStateToSave;
    private ThreadSourceState? _lastObservedSourceState;
    private int _excluded;
    private readonly object _state = new object();
    private Dictionary<(string MediaId, string Variant), string>? _previouslySaved;

    internal ThreadContentContext(ThreadContentRuntime runtime, ArchiveThreadSummary summary, bool captureOnce = false)
    {
        _runtime = runtime;
        _captureOnce = captureOnce;
        _ = _captureGate.Writer.TryWrite(0);
        _id = summary.Id;
        _directory = summary.MediaDirectory;
        _enabled = summary.CaptureEnabled;
        _capturedAt = summary.LastCapturedAt;
        _captureRevision = summary.Revision;
        _savedTitle = summary.Title;
    }

    internal ProfileLease ProfileLease => _runtime.ProfileLease;
    internal ArchiveCatalog Catalog => _runtime.Catalog;
    // P-038: selection inputs for the local pre-round fingerprint.
    internal string RuleRevision => _runtime.Rules.Current.Revision;
    internal long RelocationRevision => _runtime.Catalog.StorageRelocationRevision;
    internal Task<T> WithStoreWriterAsync<T>(Func<ProfileAdmissionToken, Task<T>> operation, CancellationToken cancellationToken)
        => _runtime.WithStoreWriterAsync(operation, cancellationToken);
    internal void ValidateAdmission(ProfileAdmissionToken admission) => _runtime.ValidateAdmission(admission);
    internal Task WithStoreWriterAsync(Func<ProfileAdmissionToken, Task> operation, CancellationToken cancellationToken)
        => _runtime.WithStoreWriterAsync(operation, cancellationToken);

    internal ThreadContentStatus Snapshot
    {
        get
        {
            lock (_state)
                return new ThreadContentStatus(_enabled, _capturedAt, _captureFailure ?? _titleFailure ?? _sourceFailure,
                    _selectionFailure ?? _filterFailure, _excluded) { CaptureRevision = _captureRevision };
        }
    }
    internal bool NeedsRetry { get { lock (_state) return _captureFailure != null || _titleFailure != null || _sourceFailure != null || _selectionFailure != null; } }

    internal Task RecordSourceStateAsync(ThreadSourceState state, CancellationToken cancellationToken)
        => _runtime.WithStoreWriterAsync(admission => RecordSourceStateAdmittedAsync(admission, state, cancellationToken), cancellationToken);

    internal async Task RecordSourceStateAdmittedAsync(ProfileAdmissionToken admission, ThreadSourceState state,
        CancellationToken cancellationToken)
    {
        ValidateAdmission(admission);
        await _captureGate.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ValidateAdmission(admission);
            _lastObservedSourceState = state;
            _sourceStateToSave = state;
            await SaveSourceStateAdmittedAsync(admission, cancellationToken).ConfigureAwait(false);
        }
        finally { _ = _captureGate.Writer.TryWrite(0); }
    }

    private async Task SaveSourceStateAdmittedAsync(ProfileAdmissionToken admission, CancellationToken cancellationToken)
    {
        if (_sourceStateToSave is not ThreadSourceState state) return;
        try
        {
            await _runtime.Catalog.UpdateSourceStateAdmittedAsync(admission, _id, state, cancellationToken).ConfigureAwait(false);
            _sourceStateToSave = null;
            lock (_state) _sourceFailure = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) { lock (_state) _sourceFailure = new FailureInfo(FailureKind.Storage, exception.Message); }
    }

    internal Task SetCaptureEnabledAsync(bool enabled, CancellationToken cancellationToken)
        => _runtime.WithStoreWriterAsync(admission => SetCaptureEnabledAdmittedAsync(admission, enabled, cancellationToken), cancellationToken);

    internal async Task SetCaptureEnabledAdmittedAsync(ProfileAdmissionToken admission, bool enabled, CancellationToken cancellationToken,
        Func<CapturedThreadSnapshot, CapturedThreadSnapshot>? route = null)
    {
        ValidateAdmission(admission);
        await _runtime.Catalog.SetCaptureEnabledAdmittedAsync(admission, _id, enabled, cancellationToken).ConfigureAwait(false);
        lock (_state) { _enabled = enabled; }
        if (enabled) await CaptureAdmittedAsync(admission, null, cancellationToken, forceLatest: true, route: route).ConfigureAwait(false);
    }

    internal Task CaptureAsync(CapturedThreadSnapshot? observed, CancellationToken cancellationToken, bool forceLatest = false,
        bool restoredObservation = false)
        => _runtime.WithStoreWriterAsync(admission => CaptureAdmittedAsync(admission, observed, cancellationToken, forceLatest,
            restoredObservation), cancellationToken);

    internal async Task CaptureAdmittedAsync(ProfileAdmissionToken admission, CapturedThreadSnapshot? observed,
        CancellationToken cancellationToken, bool forceLatest = false, bool restoredObservation = false,
        Func<CapturedThreadSnapshot, CapturedThreadSnapshot>? route = null)
    {
        ValidateAdmission(admission);
        await _captureGate.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
        ValidateAdmission(admission);
        bool enabled;
        lock (_state) enabled = _enabled || _captureOnce;
        if (observed != null)
        {
            if (observed.Id != _id) throw new ArgumentException("Observation belongs to another thread.", nameof(observed));
            if (!restoredObservation) observed = ArchiveCatalog.StampObservedAttachments(observed);
            // A replay is not a new source observation and must not replace newer
            // metadata already bound from the catalog.
            if ((!restoredObservation || string.IsNullOrWhiteSpace(_savedTitle)) && !string.IsNullOrWhiteSpace(observed.Title))
            {
                _pendingTitle = observed.Title == _savedTitle ? null : observed.Title;
                if (_pendingTitle == null) lock (_state) _titleFailure = null;
            }
            _latest = observed; _lastObservedSourceState = observed.SourceState; RememberPostIds(observed.Posts);
        }
        observed ??= enabled && (forceLatest || _capturedAt == null) ? _latest : null;
        if (enabled && observed != null)
        {
            _pending = _pending == null ? observed : ArchiveCaptureMerge.Merge(_pending, observed);
            if (ReferenceEquals(observed, _latest)) _pendingLatest = observed;
        }
        if (_pending == null)
        {
            await SaveTitleAdmittedAsync(admission, cancellationToken).ConfigureAwait(false);
            await SaveSourceStateAdmittedAsync(admission, cancellationToken).ConfigureAwait(false);
            return;
        }
        try
        {
            // Pending post captures can predate later metadata-only observations.
            string title = _pendingTitle ?? _savedTitle;
            CapturedThreadSnapshot capture = route?.Invoke(_pending) ?? _pending;
            await _runtime.Catalog.CapturePreservingRevisionsAdmittedAsync(admission, capture with {
                Title = title, SourceState = _lastObservedSourceState ?? _pending.SourceState
            }, cancellationToken).ConfigureAwait(false);
            if (route != null) RememberCapturedDestinations(capture.Posts);
            MeowChan.Diagnostics.BackgroundWorkCounters.Shared.AddCapture(CaptureContentLength(capture));
            _savedTitle = title;
            _pendingTitle = null;
            lock (_state)
            {
                _capturedAt = _pending.CapturedAt;
                _captureRevision++;
                _captureFailure = null;
                _titleFailure = null;
            }
            _pending = null;
            ConfirmCommittedSources();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            lock (_state) _captureFailure = new FailureInfo(FailureKind.Storage, exception.Message);
        }
        await SaveTitleAdmittedAsync(admission, cancellationToken).ConfigureAwait(false);
        await SaveSourceStateAdmittedAsync(admission, cancellationToken).ConfigureAwait(false);
        }
        finally { _ = _captureGate.Writer.TryWrite(0); }
    }

    // For the performance minute log: a capture reads the stored thread back, which is about as large as the
    // captured posts. Characters of their text, not exact database bytes; cheap enough for every capture.
    private static long CaptureContentLength(CapturedThreadSnapshot capture)
    {
        long length = 0;
        foreach (CapturedPost post in capture.Posts)
            length += (post.Html?.Length ?? 0) + (post.Subject?.Length ?? 0) + (post.Author?.Length ?? 0);
        return length;
    }

    // P-028: called only after CapturePreservingRevisionsAdmittedAsync committed the pending capture.
    private void ConfirmCommittedSources()
    {
        CapturedThreadSnapshot? committed = _pendingLatest;
        _pendingLatest = null;
        if (committed == null) return;
        _committed.AddOrUpdate(committed, CommittedMarker);
        if (ReferenceEquals(_latest, committed))
        {
            _latest = CompactCommitted(_latest);
            _committed.AddOrUpdate(_latest, CommittedMarker);
        }
    }

    /// <summary>P-028: true when a confirmed archive commit contains this exact observation (or its compact form).</summary>
    internal bool IsCommitted(CapturedThreadSnapshot snapshot) => _committed.TryGetValue(snapshot, out _);

    internal void RememberCommitted(CapturedThreadSnapshot snapshot) => _committed.AddOrUpdate(snapshot, CommittedMarker);

    internal CapturedThreadSnapshot? LatestForTests => _latest;

    /// <summary>
    /// P-028: marker form of a committed observation. Reply HTML is dropped together with its presence flag,
    /// so a later merge or replay keeps the archived HTML (missing fields are retained). The opening post keeps
    /// its HTML for title restoration; identities, order, attachments and all other fields stay intact.
    /// </summary>
    internal static CapturedThreadSnapshot CompactCommitted(CapturedThreadSnapshot snapshot)
    {
        bool changed = false;
        CapturedPost[] posts = new CapturedPost[snapshot.Posts.Count];
        for (int index = 0; index < posts.Length; index++)
        {
            CapturedPost post = snapshot.Posts[index];
            if (post.PostId != snapshot.Id.Thread && (post.Html != null || post.Fields.HasFlag(PostFieldPresence.Html)))
            {
                post = post with { Fields = post.Fields & ~PostFieldPresence.Html, Html = null };
                changed = true;
            }
            posts[index] = post;
        }
        return changed ? snapshot with { Posts = Array.AsReadOnly(posts) } : snapshot;
    }

    private async Task SaveTitleAdmittedAsync(ProfileAdmissionToken admission, CancellationToken cancellationToken)
    {
        if (_pendingTitle == null) return;
        try
        {
            await _runtime.Catalog.UpdateObservedTitleAdmittedAsync(admission, _id, _pendingTitle, cancellationToken).ConfigureAwait(false);
            _savedTitle = _pendingTitle;
            _pendingTitle = null;
            lock (_state) _titleFailure = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) { lock (_state) _titleFailure = new FailureInfo(FailureKind.Storage, exception.Message); }
    }

    internal async Task<IReadOnlyList<DownloadItem>> RestoreCandidatesAsync(BaseThread owner, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // P-018: the first valid restore reuses the list read while binding; otherwise read the durable state again.
        IReadOnlyList<CandidateDecision>? bound = TakeBoundDecisions();
        IReadOnlyList<CandidateDecision> decisions;
        if (bound != null)
        {
            // In-memory updates since binding (filter outcome, explicit retry) are newer than the bound row.
            decisions = bound.Select(decision => _decisions.GetValueOrDefault(
                (decision.Metadata.Key.MediaId, decision.Metadata.Key.Variant)) ?? decision).ToArray();
        }
        else
        {
            decisions = await _runtime.Catalog.GetDecisionsAsync(_id, cancellationToken).ConfigureAwait(false);
            foreach (CandidateDecision decision in decisions) _decisions[(decision.Metadata.Key.MediaId, decision.Metadata.Key.Variant)] = decision;
        }
        return Array.AsReadOnly(decisions.Select(decision => ToItem(decision.Metadata, owner)).ToArray());
    }

    /// <summary>
    /// P-018: the decision list loaded at bind time, bound to this watch, the rule revision and the storage
    /// relocation revision (target). It serves exactly one restore. A relocation, a rule change or any decision
    /// written by selection discards it, so the restore then rereads the durable list.
    /// </summary>
    private sealed record BoundDecisionList(IReadOnlyList<CandidateDecision> Decisions, string RuleRevision, long RelocationRevision);
    private BoundDecisionList? _boundDecisions;

    internal bool HasBoundDecisionsForTests => Volatile.Read(ref _boundDecisions) != null;
    internal IReadOnlyList<CandidateDecision>? TakeBoundDecisionsForTests() => TakeBoundDecisions();

    private void BindDecisionList(IReadOnlyList<CandidateDecision> decisions) =>
        Volatile.Write(ref _boundDecisions, new BoundDecisionList(decisions, _runtime.Rules.Current.Revision,
            _runtime.Catalog.StorageRelocationRevision));

    private void DiscardBoundDecisions() => Volatile.Write(ref _boundDecisions, null);

    private IReadOnlyList<CandidateDecision>? TakeBoundDecisions()
    {
        BoundDecisionList? bound = Interlocked.Exchange(ref _boundDecisions, null);
        return bound != null && bound.RuleRevision == _runtime.Rules.Current.Revision
            && bound.RelocationRevision == _runtime.Catalog.StorageRelocationRevision ? bound.Decisions : null;
    }

    internal string? FindPreviouslySavedDestination(string mediaId, string variant) =>
        _previouslySaved?.GetValueOrDefault((mediaId, variant));

    internal CandidateDecision? FindDecision(string mediaId, string variant) =>
        _decisions.GetValueOrDefault((mediaId, variant));

    internal string? FindCapturedDestination(string mediaId, string variant)
    {
        lock (_state) return _capturedDestinations.GetValueOrDefault((mediaId, variant));
    }

    private void RememberCapturedDestinations(IEnumerable<CapturedPost> posts)
    {
        lock (_state)
            foreach (CapturedPost post in posts)
                foreach (CapturedAttachment attachment in post.Attachments ?? Array.Empty<CapturedAttachment>())
                    if (attachment.MediaId != null && attachment.PlannedPath != null)
                        _capturedDestinations.TryAdd((attachment.MediaId, attachment.Variant), attachment.PlannedPath);
    }

    internal async Task LoadSavedDestinationsAsync(CancellationToken token)
    {
        RefreshRelocationState();
        if (_previouslySaved != null) return;
        string directory = _runtime.Catalog.StorageRelocationRevision == 0 ? _directory
            : await _runtime.Catalog.ResolveRelocatedDirectoryAsync(_id, _directory, token).ConfigureAwait(false);
        MediaAssetSnapshot manifest;
        try { manifest = await MediaAssetReader.OpenAsync(directory, token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // The journal and catalog still own known destinations. Retry this legacy lookup on a later observation.
            return;
        }
        Dictionary<(string MediaId, string Variant), string> saved = new();
        for (int offset = 0; offset < manifest.Count; offset += 500)
            foreach (MediaAssetReference asset in manifest.GetPage(offset, 500))
                if (asset.IsCurrent)
                    saved.TryAdd((asset.MediaIdentifier, asset.Variant), Path.Combine(manifest.Directory, asset.RequestedFileName));
        _previouslySaved = saved;
    }

    private void RefreshRelocationState()
    {
        long relocationRevision = _runtime.Catalog.StorageRelocationRevision;
        if (relocationRevision == Volatile.Read(ref _decisionRelocationRevision)) return;
        DiscardBoundDecisions();
        _decisions.Clear();
        _previouslySaved = null;
        Volatile.Write(ref _decisionRelocationRevision, relocationRevision);
    }

    internal Task<IReadOnlyList<DownloadItem>?> SelectAsync(BaseThread owner, IEnumerable<DownloadItem> candidates,
        CancellationToken cancellationToken)
        => _runtime.WithStoreWriterAsync(admission => SelectAdmittedAsync(admission, owner, candidates, cancellationToken), cancellationToken);

    internal async Task<IReadOnlyList<DownloadItem>?> SelectAdmittedAsync(ProfileAdmissionToken admission, BaseThread owner,
        IEnumerable<DownloadItem> candidates, CancellationToken cancellationToken)
    {
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("thread.media.select", watch: owner.Url);
        ValidateAdmission(admission);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await LoadSavedDestinationsAsync(cancellationToken).ConfigureAwait(false);
            // P-019: build candidates first, then write missing or changed decisions in bounded groups.
            // Only decisions of a committed group enter the cache; a later attempt resumes from there.
            List<(DownloadItem Item, CandidateMetadata Metadata, CandidateDecision? Decision)> slots = new();
            List<int> pending = new List<int>();
            foreach (DownloadItem item in candidates)
            {
                CandidateMetadata metadata;
                try
                {
                    var knownMetadata = FindDecision(item.MediaIdentifier, item.Variant)?.Metadata;
                    string acquisition = SelectionAcquisitionKey(MediaIntegrityValidation.Resource(item),
                        MediaIntegrityValidation.Provider(item), knownMetadata);
                    metadata = new CandidateMetadata(new CandidateKey(_id, item.MediaIdentifier, item.Variant), item.DownloadUri,
                        item.DestinationPath, item.ExpectedSize, item.ExpectedMd5, item.OriginalFileName, item.LegacyPath,
                        Path.GetExtension(item.OriginalFileName ?? item.DestinationPath))
                    {
                        ExpectedSha256 = item.ExpectedSha256, ExpectedSha1 = item.ExpectedSha1, ProviderSizeHint = item.ProviderSizeHint,
                        AcquisitionRevisionKey = acquisition,
                        AttachmentReferences = MergeReferences(item.AttachmentReferences, _attachmentReferences.GetValueOrDefault(acquisition))
                    };
                }
                // Host validation of one attachment is deterministic: skip and mark that item, never fail the thread or retry.
                catch (ArgumentException rejected)
                {
                    owner.ReportRejectedMedia(item.MediaIdentifier, item.Variant, item.DestinationPath, "Rejected attachment metadata: " + rejected.Message);
                    continue;
                }
                owner.ClearRejectedMedia(item.MediaIdentifier, item.Variant);
                CandidateDecision? cached = _decisions.TryGetValue((item.MediaIdentifier, item.Variant), out CandidateDecision? known)
                    && SameMetadata(known.Metadata, metadata) ? known : null;
                if (cached == null) pending.Add(slots.Count);
                slots.Add((item, metadata, cached));
            }
            int batchSize = _runtime.DecisionBatchSize;
            for (int start = 0; start < pending.Count; start += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(batchSize, pending.Count - start);
                CandidateDecisionRequest[] requests = new CandidateDecisionRequest[count];
                for (int offset = 0; offset < count; offset++)
                {
                    var (pendingItem, pendingMetadata, _) = slots[pending[start + offset]];
                    requests[offset] = new CandidateDecisionRequest(pendingMetadata,
                        FindPreviouslySavedDestination(pendingItem.MediaIdentifier, pendingItem.Variant) != null
                        || owner.IsMediaDownloaded(pendingItem.MediaIdentifier, pendingItem.Variant));
                }
                IReadOnlyList<CandidateDecision> written = await _runtime.Catalog.GetOrCreateDecisionsAdmittedAsync(admission,
                    requests, _runtime.Rules, cancellationToken, registerMediaDirectory: true).ConfigureAwait(false);
                for (int offset = 0; offset < count; offset++)
                {
                    int slot = pending[start + offset];
                    CandidateDecision decision = written[offset];
                    _decisions[(slots[slot].Item.MediaIdentifier, slots[slot].Item.Variant)] = decision;
                    slots[slot] = slots[slot] with { Decision = decision };
                }
                // P-018: a changed selection invalidates the decision list bound at startup.
                DiscardBoundDecisions();
            }
            List<DownloadItem> selected = new List<DownloadItem>();
            int excluded = 0;
            FailureInfo? filterFailure = null;
            foreach ((DownloadItem Item, CandidateMetadata Metadata, CandidateDecision? Decision) slot in slots)
            {
                CandidateDecision decision = slot.Decision!;
                if (decision.Selection.Outcome == MediaSelectionOutcome.Selected) selected.Add(ToItem(decision.Metadata, owner));
                else if (decision.Selection.Outcome == MediaSelectionOutcome.Excluded) excluded++;
                else filterFailure = new FailureInfo(FailureKind.Storage, decision.Selection.FilterReason ?? "Filter unavailable");
            }
            lock (_state)
            {
                _excluded = excluded;
                if (_captureOnce)
                {
                    _selectionFailure = null;
                    _filterFailure = filterFailure;
                }
                else if (filterFailure != null) _filterFailure = filterFailure;
            }
            return selected.AsReadOnly();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            lock (_state) _selectionFailure = new FailureInfo(FailureKind.Storage, exception.Message);
            return null;
        }
    }

    private DownloadItem ToItem(CandidateMetadata metadata, BaseThread owner, bool explicitRetry = false)
    {
        DownloadItem item = new DownloadItem(metadata.DownloadUri, metadata.DestinationPath, owner.Board.ImageBoard, owner,
            metadata.Key.MediaId, metadata.ExpectedSize, metadata.ExpectedMd5, metadata.OriginalFileName, metadata.LegacyPath, metadata.Key.Variant)
        {
            ExpectedSha256 = metadata.ExpectedSha256, ExpectedSha1 = metadata.ExpectedSha1, ProviderSizeHint = metadata.ProviderSizeHint, AcquisitionRevisionKey = metadata.AcquisitionRevisionKey,
            AttachmentReferences = metadata.AttachmentReferences,
            ContentProfileLease = _runtime.ProfileLease
        };
        AttachmentRevisionReference? frozenPost = item.AttachmentReferences.FirstOrDefault();
        if (frozenPost != null) { item.FilterPostId = frozenPost.PostId; item.FilterPosition = frozenPost.Position; }
        else if (_postIds.TryGetValue((metadata.Key.MediaId, metadata.Key.Variant), out var post)) { item.FilterPostId = post.PostId; item.FilterPosition = post.Position; }
        if (_decisions.TryGetValue((metadata.Key.MediaId, metadata.Key.Variant), out CandidateDecision? decision)
            && decision.Selection.EffectiveRule.ImageFilter.Mode == MediaImageFilterMode.Plugin
            && decision.Selection.Reason != MediaSelectionReason.PreviouslySaved)
        {
            if (explicitRetry && decision.Selection.Outcome != MediaSelectionOutcome.Excluded)
            {
                decision = decision with { Selection = decision.Selection with { EffectiveRule = _runtime.Rules.Resolve(_id) } };
                _decisions[(metadata.Key.MediaId, metadata.Key.Variant)] = decision;
            }
            bool Current() => _runtime.Rules.Current.Revision == decision.Selection.EffectiveRule.Revision
                && _decisions.TryGetValue((metadata.Key.MediaId, metadata.Key.Variant), out CandidateDecision? current)
                && ReferenceEquals(current, decision) && SameMetadata(current.Metadata, metadata);
            // The execution job lends its exact authority. The descriptor and this
            // closure retain the domain, never the monitor's admission or a new owner.
            async Task Record(DownloadItem executionItem, bool? noMatch, string reason, CancellationToken token)
            {
                ProfileAdmissionToken admission = executionItem.RequireProfileWriteAdmission(_runtime.ProfileLease);
                ValidateAdmission(admission);
                if (noMatch != null && !Current()) return;
                CandidateDecision? saved = await _runtime.Catalog.RecordFilterOmissionAdmittedAsync(admission, decision, noMatch, reason, token).ConfigureAwait(false);
                if (saved != null)
                {
                    DiscardBoundDecisions();
                    lock (_state)
                    {
                        _decisions[(metadata.Key.MediaId, metadata.Key.Variant)] = saved;
                        _excluded = _decisions.Values.Count(value => value.Selection.Outcome == MediaSelectionOutcome.Excluded);
                        CandidateDecision? omitted = _decisions.Values.FirstOrDefault(value => value.Selection.Outcome == MediaSelectionOutcome.TechnicalOmission);
                        _filterFailure = omitted == null ? null : new FailureInfo(FailureKind.Storage, omitted.Selection.FilterReason ?? "Filter unavailable");
                    }
                }
            }
            item.Filter = decision.Selection.EffectiveRule.ImageFilter.Mode != MediaImageFilterMode.Plugin
                ? new RuleBypassFilter(decision, Current, Record)
                : _runtime.OriginalFilters?.Create(item, decision, Current, Record) ?? new MissingFilter(Record);
        }
        // Explicit retry may replace the effective rule (including removing its plugin filter).
        // Derive the actual byte cap only after that final rule has been selected.
        if (_decisions.TryGetValue((metadata.Key.MediaId, metadata.Key.Variant), out CandidateDecision? limitDecision))
            item.MaximumActualBytes = limitDecision.Selection.EffectiveRule.SizeLimit.Mode == MediaSizeLimitMode.Limited
                ? limitDecision.Selection.EffectiveRule.SizeLimit.Bytes : null;
        return item;
    }

    internal async Task InitializeFiltersAsync(CancellationToken token, bool restoreDestinations = false)
    {
        // P-018: one narrow read transaction supplies decisions, the opening post and attachment references.
        // Reply HTML is not loaded; the decision list is kept for the first restore of this binding.
        ArchiveWatchBinding? binding = await _runtime.Catalog.ReadWatchBindingAsync(_id, token).ConfigureAwait(false);
        IReadOnlyList<CandidateDecision> decisions = binding?.Decisions
            ?? await _runtime.Catalog.GetDecisionsAsync(_id, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        InitializeFromBinding(binding, decisions, restoreDestinations);
    }

    internal void InitializeFromBinding(ArchiveWatchBinding? binding, IReadOnlyList<CandidateDecision> decisions,
        bool restoreDestinations = false)
    {
        foreach (CandidateDecision decision in decisions)
            _decisions[(decision.Metadata.Key.MediaId, decision.Metadata.Key.Variant)] = decision;
        lock (_state)
        {
            _excluded = _decisions.Values.Count(value => value.Selection.Outcome == MediaSelectionOutcome.Excluded);
            CandidateDecision? omitted = _decisions.Values.FirstOrDefault(value => value.Selection.Outcome == MediaSelectionOutcome.TechnicalOmission);
            if (omitted != null) _filterFailure = new FailureInfo(FailureKind.Storage, omitted.Selection.FilterReason ?? "Filter unavailable");
        }
        if (binding != null)
        {
            OpeningTitle = ArchiveText.PlainText(binding.OpeningHtml);
            RememberPostIds(binding.AttachmentPosts);
            if (restoreDestinations) RememberCapturedDestinations(binding.AttachmentPosts);
        }
        BindDecisionList(decisions);
    }

    internal void RememberPostIds(IEnumerable<CapturedPost> posts)
    {
        foreach (CapturedPost post in posts) foreach (CapturedAttachment attachment in post.Attachments ?? Array.Empty<CapturedAttachment>())
        {
            if (attachment.MediaId == null) continue;
            _postIds[(attachment.MediaId, attachment.Variant)] = (post.PostId, attachment.Position);
            if (attachment.Url == null || attachment.AttachmentRevisionKey == null) continue;
            // Reuse the verified AcquisitionRevisionKey already loaded into _decisions when every provider field
            // matches identically, avoiding tens of thousands of redundant SHA-256 hashes at startup restore.
            string acquisition;
            if (_decisions.TryGetValue((attachment.MediaId, attachment.Variant), out CandidateDecision? knownDecision)
                && knownDecision.Metadata.AcquisitionRevisionKey is { } knownKey
                && knownDecision.Metadata.Key.Resource == _id
                && MatchesProvider(knownDecision.Metadata, attachment))
            {
                acquisition = knownKey;
            }
            else
            {
                MediaProviderMetadata provider = new(attachment.MediaId, attachment.Variant, attachment.Url, attachment.OriginalFileName,
                    attachment.ExpectedSize, attachment.ExpectedMd5, attachment.ExpectedSha256) { ExpectedSha1 = attachment.ExpectedSha1, ProviderSizeHint = attachment.ProviderSizeHint };
                acquisition = MediaRevisionKeys.CreateAcquisitionKey(_id, provider);
                _runtime.NoteRememberPostIdHashDerivation();
            }
            AttachmentRevisionReference reference = new(_id, post.PostId, attachment.Position,
                attachment.AttachmentRevisionKey);
            // P-089: a reference that is already known keeps the existing list instead of copying it.
            _attachmentReferences.AddOrUpdate(acquisition, _ => Array.AsReadOnly(new[] { reference }),
                (_, existing) => existing.Contains(reference) ? existing : Array.AsReadOnly(existing.Append(reference).Distinct().ToArray()));
        }
    }

    private static bool MatchesProvider(CandidateMetadata known, CapturedAttachment attachment) =>
        known.Key.MediaId == attachment.MediaId
        && known.Key.Variant == attachment.Variant
        && known.DownloadUri.AbsoluteUri == attachment.Url
        && known.OriginalFileName == attachment.OriginalFileName
        && known.ExpectedSize == attachment.ExpectedSize
        && known.ExpectedMd5 == attachment.ExpectedMd5
        && known.ExpectedSha256 == attachment.ExpectedSha256
        && known.ExpectedSha1 == attachment.ExpectedSha1
        && known.ProviderSizeHint == attachment.ProviderSizeHint;

    internal DownloadItem BindRestoredMediaFilter(DownloadItem item, BaseThread owner, bool explicitRetry)
    {
        if (!_decisions.TryGetValue((item.MediaIdentifier, item.Variant), out CandidateDecision? decision)) return item;
        CandidateMetadata metadata = new(decision.Metadata.Key, item.DownloadUri, item.DestinationPath, item.ExpectedSize,
            item.ExpectedMd5, item.OriginalFileName, item.LegacyPath, decision.Metadata.Extension) {
            ExpectedSha256 = item.ExpectedSha256, ExpectedSha1 = item.ExpectedSha1, ProviderSizeHint = item.ProviderSizeHint, AcquisitionRevisionKey = item.AcquisitionRevisionKey, AttachmentReferences = item.AttachmentReferences };
        return ToItem(metadata, owner, explicitRetry);
    }

    private sealed class MissingFilter(Func<DownloadItem, bool?, string, CancellationToken, Task> record) : IOriginalMediaFilter
    {
        public bool CanStart => true;
        public event Action? CapacityChanged { add { } remove { } }
        public async Task<IOriginalMediaFilterLease> AcquireAsync(DownloadItem item, CancellationToken cancellationToken)
        {
            await record(item, false, "filter_host_unavailable", cancellationToken).ConfigureAwait(false);
            throw new MediaFilterOmissionException(false, "filter_host_unavailable");
        }
    }

    private sealed class RuleBypassFilter(CandidateDecision decision, Func<bool> current,
        Func<DownloadItem, bool?, string, CancellationToken, Task> record) : IOriginalMediaFilter, IOriginalMediaFilterLease
    {
        public bool CanStart => true;
        public event Action? CapacityChanged { add { } remove { } }
        public async Task<IOriginalMediaFilterLease> AcquireAsync(DownloadItem item, CancellationToken cancellationToken)
        {
            if (!current()) throw new MediaFilterOmissionException(false, "filter_rule_changed");
            EffectiveMediaRule rule = decision.Selection.EffectiveRule;
            if (rule.Types.Mode == MediaTypeSelectionMode.Selected && !rule.Types.Extensions.Contains(decision.Metadata.Extension)
                || rule.SizeLimit.Mode == MediaSizeLimitMode.Limited && item.ExpectedSize > rule.SizeLimit.Bytes)
            {
                await record(item, true, "filter_metadata_excluded", cancellationToken).ConfigureAwait(false);
                throw new MediaFilterOmissionException(true, "filter_metadata_excluded");
            }
            return this;
        }
        public async Task<MediaCommitResult> CommitAsync(DownloadItem item, Stream source, MediaStore store,
            Func<int, CancellationToken, Task> throttle, CancellationToken cancellationToken)
        {
            if (!current()) throw new MediaFilterOmissionException(false, "filter_rule_changed");
            MediaCommitResult result = await store.CommitAuthorizedAsync(item, source, () => {
                if (!current()) throw new MediaFilterOmissionException(false, "filter_rule_changed");
            }, cancellationToken, throttle).ConfigureAwait(false);
            await record(item, null, "filter_removed_by_explicit_retry", CancellationToken.None).ConfigureAwait(false);
            return result;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// P-089: same elements as primary.Concat(extra).Distinct(), but returns the primary set itself when it is an
    /// immutable distinct set that already contains every extra reference, so unchanged media share one list.
    /// </summary>
    internal static IReadOnlyList<AttachmentRevisionReference> MergeReferences(IReadOnlyList<AttachmentRevisionReference> primary,
        IReadOnlyList<AttachmentRevisionReference>? extra)
    {
        extra ??= Array.Empty<AttachmentRevisionReference>();
        // A MediaAttachmentReferences set is already distinct; reuse it when it holds every extra reference.
        bool reusable = primary is MediaAttachmentReferences;
        if (reusable)
            foreach (AttachmentRevisionReference reference in extra)
                if (!primary.Contains(reference)) { reusable = false; break; }
        return reusable ? primary : Array.AsReadOnly(primary.Concat(extra).Distinct().ToArray());
    }

    // Catalog reads and writes have already checked this key against the raw provider fields.
    // The descriptor's supplied key never attests to those fields.
    internal static string SelectionAcquisitionKey(ResourceId resource, MediaProviderMetadata provider, CandidateMetadata? known)
        => known?.AcquisitionRevisionKey is { } key && known.Key.Resource == resource && known.ProviderMetadata() == provider
            ? key : MediaRevisionKeys.CreateAcquisitionKey(resource, provider);

    private static bool SameRevisionKeys(IReadOnlyList<AttachmentRevisionReference> first, IReadOnlyList<AttachmentRevisionReference> second)
    {
        // Both candidate accessors freeze the references in ordinal revision-key order.
        if (ReferenceEquals(first, second)) return true;
        if (first.Count != second.Count) return false;
        for (int i = 0; i < first.Count; i++)
            if (first[i].RevisionKey != second[i].RevisionKey) return false;
        return true;
    }

    private static bool SameMetadata(CandidateMetadata first, CandidateMetadata second) => first.DownloadUri == second.DownloadUri
        && first.ExpectedSize == second.ExpectedSize && first.ExpectedMd5 == second.ExpectedMd5
        && first.ExpectedSha256 == second.ExpectedSha256 && first.ExpectedSha1 == second.ExpectedSha1 && first.ProviderSizeHint == second.ProviderSizeHint && first.AcquisitionRevisionKey == second.AcquisitionRevisionKey
        && SameRevisionKeys(first.AttachmentReferences, second.AttachmentReferences)
        && first.OriginalFileName == second.OriginalFileName;
}

public sealed record ThreadContentStatus(bool CaptureEnabled, DateTimeOffset? LastCapturedAt,
    FailureInfo? CaptureFailure, FailureInfo? SelectionFailure, int ExcludedMedia)
{
    internal long CaptureRevision { get; init; }
}
