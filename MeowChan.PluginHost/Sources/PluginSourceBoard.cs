using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Downloader;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Sources;

internal sealed class PluginSourceBoard : BaseBoard
{
    private readonly PluginSourceImageBoard _source;
    private readonly BoardRequestGate _readGate = new();
    private SourceValidators? _validators;
    private IReadOnlyList<IThread>? _lastCatalog;
    // P-067: the catalog facts each listed thread was built from, so an unchanged reference keeps its instance.
    private Dictionary<string, CatalogEntry>? _lastCatalogEntries;
    private long _reusedCatalogThreads;
    private long _builtCatalogThreads;
    internal (long Reused, long Built) CatalogThreadCountersForTests =>
        (Interlocked.Read(ref _reusedCatalogThreads), Interlocked.Read(ref _builtCatalogThreads));
    private ObservedCatalogPages? _lastCatalogPages;
    private SourceValidators? _catalogProofValidators;
    private DateTimeOffset? _retryAt;
    private SourceCheckDeferredException? _deferredHistory;
    private Exception? _retryFailure;
    private TimeProvider Clock => SessionQueue?.Clock ?? TimeProvider.System;
    internal PluginSourceBoard(PluginSourceImageBoard source, string board, Uri canonical)
    { _source = source; BoardCode = board; BoardUri = canonical; Name = board; }
    public override IImageBoard ImageBoard => _source;
    public override string BoardCode { get; }
    public override string Name { get; protected set; }
    public override string NiceName => $"/{BoardCode}/ - {Name}";
    public override Uri BoardUri { get; }

    public override async Task<IEnumerable<IThread>> GetThreadsAsync(CancellationToken cancellationToken = default)
    {
        await _readGate.EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using CancellationTokenSource lifetime = _source.LinkLifetime(cancellationToken);
            cancellationToken = lifetime.Token;
            if (_retryAt is DateTimeOffset due && due > Clock.GetUtcNow())
                throw _deferredHistory ?? new SourceCheckDeferredException(due, "source_failure_retry", false, _retryFailure);
            using var history = new Http.PluginHostHttp.MetadataHistory(progress =>
            {
                if (!cancellationToken.IsCancellationRequested) SetRequestProgress(progress);
            });
            var operation = new PluginOperationContext(BoardUri.AbsoluteUri, WatchGeneration);
            history.Bind(operation);
            CatalogReadRequest request = new(new SourceBoardId(_source.Name, BoardCode), Validators: _validators, HasSnapshot: _lastCatalog != null);
            // SDK continuation pages describe requests. The matching live provider response
            // supplies the physical catalog page numbers.
            if (ObservesCatalogPages && CatalogEndgameSource.CatalogEndpoint(_source.Name, BoardCode, BoardUri) is { } endpoint)
                history.ExpectNumberedCatalog(_source.Name, endpoint, _catalogProofValidators, Clock);
            var (result, singleResponse) = await ReadPagesAsync(request, operation, cancellationToken).ConfigureAwait(false);
            var catalogReceipt = singleResponse && ObservesCatalogPages ? history.CompletedCatalog() : null;
            cancellationToken.ThrowIfCancellationRequested();
            switch (result)
            {
                case CatalogSnapshot snapshot:
                    List<IThread> threads = new(snapshot.Snapshot.Threads.Count);
                    Dictionary<string, CatalogEntry> entries = new(snapshot.Snapshot.Threads.Count, StringComparer.Ordinal);
                    foreach (SourceThreadReference reference in snapshot.Snapshot.Threads)
                    {
                        if (!_source.Router.TryResolve(reference.Url, out SourceResourceKind kind, out string board, out string? id, out Uri? canonical)
                            || kind != SourceResourceKind.Thread || board != BoardCode || id != reference.Id.ThreadId)
                            throw new PluginWorkerException("invalid_source_result", "Catalog URL does not match its declared thread identity.");
                        string title = reference.Title ?? string.Empty;
                        string? openingHtml = reference.OpeningTextFormat == SourceTextFormat.Html ? reference.OpeningText : null;
                        string opening = openingHtml == null ? reference.OpeningText ?? string.Empty : ArchiveText.PlainText(openingHtml);
                        // A known reference with identical catalog facts keeps its instance (the 304 path does the
                        // same); a new or changed reference becomes a fresh thread object.
                        PluginSourceThread thread;
                        if (_lastCatalogEntries != null && _lastCatalogEntries.TryGetValue(id, out CatalogEntry known)
                            && known.Canonical == canonical && known.Title == title && known.OpeningText == opening
                            && known.OpeningHtml == openingHtml)
                        {
                            thread = known.Thread;
                            Interlocked.Increment(ref _reusedCatalogThreads);
                        }
                        else
                        {
                            thread = new PluginSourceThread(this, id, canonical!) { Title = title };
                            thread.SetCatalogOpeningText(opening, openingHtml);
                            Interlocked.Increment(ref _builtCatalogThreads);
                        }
                        entries[id] = new CatalogEntry(canonical!, title, opening, openingHtml, thread);
                        threads.Add(thread);
                    }
                    _lastCatalogEntries = entries;
                    _validators = snapshot.Snapshot.Validators;
                    _retryAt = null;
                    _deferredHistory = null;
                    _retryFailure = null;
                    _lastCatalog = threads.AsReadOnly();
                    _lastCatalogPages = snapshot.Snapshot.IsComplete && catalogReceipt is { Unchanged: false, Pages: { } pages }
                        ? pages with { LastPageThreads = threads.Select(thread => thread.ThreadId).Where(pages.LastPageThreads.Contains).ToHashSet(StringComparer.Ordinal) }
                        : null;
                    _catalogProofValidators = _lastCatalogPages != null && catalogReceipt != null
                        && SameHttpValidators(snapshot.Snapshot.Validators, catalogReceipt.Validators)
                        ? catalogReceipt.Validators : null;
                    PublishCatalogPages(_lastCatalogPages);
                    return _lastCatalog;
                case CatalogUnchanged unchanged:
                    _retryAt = null;
                    _deferredHistory = null;
                    _retryFailure = null;
                    _validators = unchanged.Validators;
                    if (_lastCatalogPages != null && _catalogProofValidators is { } previous && catalogReceipt is { Unchanged: true } proof)
                    {
                        SourceValidators merged = new(proof.Validators.EntityTag ?? previous.EntityTag,
                            proof.Validators.LastModified ?? previous.LastModified);
                        _catalogProofValidators = SameHttpValidators(_validators, proof.Validators)
                            ? proof.Validators : SameHttpValidators(_validators, merged) ? merged : null;
                        _lastCatalogPages = _catalogProofValidators == null ? null
                            : _lastCatalogPages with { ObservedAtUtc = proof.ObservedAtUtc };
                    }
                    else
                    {
                        _catalogProofValidators = null;
                        _lastCatalogPages = null;
                    }
                    PublishCatalogPages(_lastCatalogPages);
                    return _lastCatalog!;
                case CatalogDeferred deferred:
                    _retryAt = history.InitialNoSend || deferred.RetryAt > Clock.GetUtcNow().AddSeconds(10)
                        ? deferred.RetryAt : Clock.GetUtcNow().AddSeconds(10);
                    // Keep host history authoritative; only fill an evidence gap with
                    // validated SDK facts. Proven initial no-send waits stay neutral.
                    throw _deferredHistory = new SourceCheckDeferredException(_retryAt.Value, deferred.ReasonCode, history.InitialNoSend,
                        PluginSourceDiagnostics.DeferredFailure(history, deferred.ReasonCode, deferred.HttpStatusCode, deferred.RetryAt));
                case CatalogFailure failure:
                    _retryAt = failure.Failure.RetryAt is DateTimeOffset retry && retry > Clock.GetUtcNow().AddSeconds(10)
                        ? retry : Clock.GetUtcNow().AddSeconds(10);
                    _deferredHistory = null;
                    // Only an exact echo of the last unambiguous host failure may supply
                    // typed facts. An older operation-wide failure is not the SDK result's cause.
                    throw _retryFailure = PluginSourceDiagnostics.FinalFailure(history, failure.Failure);
                default: throw new PluginWorkerException("invalid_source_result", "Unsupported catalog result.");
            }
        }
        finally
        {
            // History is retired before this clear; the gate still excludes a successor.
            try { SetRequestProgress(null); }
            finally { _readGate.Exit(); }
        }
    }

    private readonly record struct CatalogEntry(Uri Canonical, string Title, string OpeningText, string? OpeningHtml, PluginSourceThread Thread);

    private static bool SameHttpValidators(SourceValidators? left, SourceValidators right)
        => left is { } reported && (right.EntityTag != null || right.LastModified != null)
            && reported.EntityTag == right.EntityTag && reported.LastModified == right.LastModified;

    private async Task<(CatalogReadResult Result, bool SingleResponse)> ReadPagesAsync(CatalogReadRequest request, PluginOperationContext operation, CancellationToken token)
    {
        List<SourceThreadReference> threads = new();
        HashSet<SourceThreadId> identities = new();
        HashSet<(string? Cursor, int? Page)> pages = new();
        SourceValidators? firstValidators = null;
        int textBytes = 0;
        DownloadQueue? queue = SessionQueue ?? _source.MetadataQueue;
        for (int page = 0; page < 128; page++)
        {
            if (!pages.Add((request.Cursor, request.Page))) throw new PluginWorkerException("catalog_pagination_loop", "The source repeated a catalog continuation.");
            Http.PluginHostHttp.MetadataHistory.Current?.BeginSourceResult();
            CatalogReadResult result;
            using (IDisposable? admission = queue == null ? null : await queue.AcquireMetadataAsync(_source.Name,
                DownloadPriority.BoardDiscovery, token).ConfigureAwait(false))
                result = await _source.InvokeAsync((worker, cancellation) => worker.ReadCatalogAsync(request,
                    operation, cancellation), token).ConfigureAwait(false);
            PluginSourceImageBoard.Validate(SdkValidation.ValidateCatalogResult(request, result, _source.Description));
            token.ThrowIfCancellationRequested();
            if (result is not CatalogSnapshot observed) return (result, page == 0);
            SourceCatalogSnapshot snapshot = observed.Snapshot;
            if (page == 0) firstValidators = snapshot.Validators;
            foreach (SourceThreadReference thread in snapshot.Threads)
            {
                if (!identities.Add(thread.Id)) continue;
                textBytes = checked(textBytes + System.Text.Encoding.UTF8.GetByteCount(thread.OpeningText ?? "")
                    + System.Text.Encoding.UTF8.GetByteCount(thread.Title ?? "") + thread.Url.AbsoluteUri.Length);
                if (threads.Count >= SdkLimits.MaximumCollectionCount || textBytes > SdkLimits.MaximumMetadataBytes)
                    throw new PluginWorkerException("catalog_too_large", "The combined catalog exceeds the host's bounded observation size.");
                threads.Add(thread);
            }
            if (snapshot.NextCursor == null && snapshot.NextPage == null)
                return (new CatalogSnapshot(snapshot with { Threads = threads.AsReadOnly(), Validators = firstValidators }), page == 0);
            request = new CatalogReadRequest(request.Board, snapshot.NextCursor, snapshot.NextPage);
        }
        throw new PluginWorkerException("catalog_page_limit", "The catalog exceeded 128 continuation pages.");
    }

    protected override Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        if (_retryAt is DateTimeOffset due && due - Clock.GetUtcNow() > interval) interval = due - Clock.GetUtcNow();
        return Task.Delay(interval, Clock, cancellationToken);
    }
}
