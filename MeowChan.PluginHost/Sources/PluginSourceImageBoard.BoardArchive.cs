using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Sources;

internal sealed record BoardArchiveThread(string Id, string Url)
{
    public override string ToString() => "#" + Id;
}

internal sealed record BoardArchiveThreadDetails(string? Title, string OpeningPost, SourceThreadState State, bool AlreadyWatching = false);

public sealed partial class PluginSourceImageBoard
{
    private sealed record ArchiveSnapshot(IReadOnlyList<BoardArchiveThread> Threads, SourceValidators? Validators);

    // A preview baseline is scoped to the canonical thread endpoint and the worker generation that accepted it.
    private sealed record PreviewSnapshot(string Endpoint, string Generation, BoardArchiveThreadDetails Details,
        SourceValidators Validators);

    // Keep a small session cache. Only an accepted response can become a conditional baseline.
    private readonly Dictionary<string, ArchiveSnapshot> _archiveCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PreviewSnapshot> _previewCache = new(StringComparer.Ordinal);
    private readonly object _archiveCacheLock = new();

    internal void TrimBoardArchiveCache(int limit)
    {
        lock (_archiveCacheLock)
        {
            TrimArchiveSnapshots(limit);
            TrimPreviewSnapshots(limit);
        }
    }

    private void TrimArchiveSnapshots(int limit)
    {
        while (_archiveCache.Count > limit) _archiveCache.Remove(_archiveCache.Keys.First());
    }

    private void TrimPreviewSnapshots(int limit)
    {
        while (_previewCache.Count > Math.Max(0, limit)) _previewCache.Remove(_previewCache.Keys.First());
    }

    private static string PreviewGeneration(IPluginWorkerClient worker)
        => worker.Identity.ExecutionRevision + "\n" + worker.Identity.ConfigurationRevision;

    private static bool HasHttpValidator(SourceValidators? validators)
        => validators is { EntityTag: not null } or { LastModified: not null };

    internal async Task<IReadOnlyList<BoardArchiveThread>?> ReadBoardArchiveAsync(Uri archiveUri, Func<int> cacheLimit,
        CancellationToken token)
    {
        if (!Router.TryResolve(archiveUri, out SourceResourceKind kind, out string board, out _, out Uri? canonical)
            || kind != SourceResourceKind.BoardArchive)
            throw new ArgumentException("A declared board archive URL is required.", nameof(archiveUri));

        using CancellationTokenSource lifetime = LinkLifetime(token);
        token = lifetime.Token;
        ArchiveSnapshot? previous;
        lock (_archiveCacheLock)
        {
            TrimArchiveSnapshots(cacheLimit());
            _archiveCache.TryGetValue(board, out previous);
        }
        var request = new CatalogReadRequest(new SourceBoardId(Name, board),
            Validators: previous?.Validators, HasSnapshot: previous != null) { IsArchive = true };
        using var history = new PluginHostHttp.MetadataHistory();
        CatalogReadResult result = await ReadArchiveMetadataAsync(canonical!.AbsoluteUri, history,
            (worker, operation, cancellation) => worker.ReadCatalogAsync(request, operation, cancellation), token).ConfigureAwait(false);
        Validate(SdkValidation.ValidateCatalogResult(request, result, Description));

        ArchiveSnapshot? next;
        switch (result)
        {
            case CatalogSnapshot { Snapshot: { IsComplete: true, NextPage: null, NextCursor: null } snapshot }:
                List<BoardArchiveThread> threads = new(snapshot.Threads.Count);
                foreach (SourceThreadReference reference in snapshot.Threads)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Router.TryResolve(reference.Url, out SourceResourceKind threadKind, out string threadBoard, out string? id, out Uri? url)
                        || threadKind != SourceResourceKind.Thread || threadBoard != board || id != reference.Id.ThreadId)
                        throw new PluginWorkerException("invalid_source_result", "Archive URL does not identify the declared thread.");
                    threads.Add(new(id, url!.AbsoluteUri));
                }
                next = new ArchiveSnapshot(threads.AsReadOnly(), snapshot.Validators);
                break;
            case CatalogUnchanged unchanged when previous != null:
                next = previous with { Validators = unchanged.Validators };
                break;
            case CatalogFailure { Failure: { Code: "archive_unavailable", HttpStatusCode: 404 } }:
                next = null;
                break;
            case CatalogFailure failure:
                throw PluginSourceDiagnostics.FinalFailure(history, failure.Failure);
            case CatalogDeferred deferred:
                throw ArchiveDeferred(history, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
            default:
                throw new PluginWorkerException("invalid_source_result", "The archive requires a complete snapshot.");
        }

        lock (_archiveCacheLock)
        {
            token.ThrowIfCancellationRequested();
            int limit = cacheLimit();
            TrimArchiveSnapshots(limit);
            // A slower observation must not replace another accepted snapshot.
            if (ReferenceEquals(_archiveCache.GetValueOrDefault(board), previous))
            {
                if (next is null) _archiveCache.Remove(board);
                else
                {
                    if (previous == null) TrimArchiveSnapshots(limit - 1);
                    _archiveCache[board] = next;
                }
            }
        }
        return next?.Threads;
    }

    /// <summary>
    /// Reads one archive preview. With a positive <paramref name="cacheLimit"/> an accepted preview that carried an
    /// HTTP validator becomes the conditional baseline for the next selection of the same canonical endpoint by the
    /// same worker generation; a confirmed 304 then reuses it without a body. Any other result drops the baseline.
    /// </summary>
    internal async Task<BoardArchiveThreadDetails?> ReadBoardArchiveThreadAsync(string url, CancellationToken token,
        Func<int>? cacheLimit = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || !Router.TryResolve(uri, out SourceResourceKind kind, out string board, out string? id, out Uri? canonical)
            || kind != SourceResourceKind.Thread)
            throw new ArgumentException("A declared thread URL is required.", nameof(url));

        using CancellationTokenSource lifetime = LinkLifetime(token);
        token = lifetime.Token;
        string endpoint = canonical!.AbsoluteUri;
        PreviewSnapshot? stored = null;
        if (cacheLimit != null)
            lock (_archiveCacheLock)
            {
                TrimPreviewSnapshots(cacheLimit());
                _previewCache.TryGetValue(endpoint, out stored);
            }
        var identity = new SourceThreadId(Name, board, id!);
        // The base actually offered to the worker; a retried invocation recomputes it for its own generation.
        PreviewSnapshot? previous = null;
        string? generation = null;
        using var history = new PluginHostHttp.MetadataHistory();
        ThreadReadResult result = await ReadArchiveMetadataAsync(endpoint, history, (worker, operation, cancellation) =>
        {
            generation = PreviewGeneration(worker);
            previous = stored is { } candidate && candidate.Endpoint == endpoint && candidate.Generation == generation
                && HasHttpValidator(candidate.Validators) ? candidate : null;
            var request = new ThreadReadRequest(identity, previous?.Validators, HasSnapshot: previous != null);
            return ReadValidatedThreadAsync(worker, request, operation, cancellation);
        }, token).ConfigureAwait(false);

        BoardArchiveThreadDetails? details;
        PreviewSnapshot? next;
        switch (result)
        {
            case PluginSdk.ThreadSnapshot { Snapshot: var snapshot }:
                if (!Router.TryResolve(snapshot.Url, out SourceResourceKind threadKind, out string threadBoard, out string? threadId, out Uri? snapshotCanonical)
                    || threadKind != SourceResourceKind.Thread || threadBoard != board || threadId != id)
                    throw new PluginWorkerException("invalid_source_result", "Snapshot URL does not identify the selected thread.");
                SourcePost? op = ArchivePostOrder.ThreadNumberIdentifiesOpeningPost(Name)
                    ? snapshot.Posts.FirstOrDefault(post => post.PostId == id)
                    : ArchivePostOrder.FirstDeclaredPost(snapshot.Posts, post => post.PostId, post => post.Ordinal,
                        Description.PostOrder == PostOrderKind.DecimalPostId);
                string openingPost = op is { TextFormat: SourceTextFormat.Html } ? ArchiveText.PlainText(op.Text) : op?.Text ?? string.Empty;
                details = new BoardArchiveThreadDetails(snapshot.Title, openingPost, snapshot.SourceState);
                next = generation != null && snapshotCanonical!.AbsoluteUri == endpoint && HasHttpValidator(snapshot.Validators)
                    ? new PreviewSnapshot(endpoint, generation, details, snapshot.Validators!) : null;
                break;
            case ThreadUnchanged unchanged when previous != null:
                // Field-wise: a headerless 304 keeps the validators the baseline proved.
                details = previous.Details;
                next = previous with
                {
                    Validators = new(unchanged.Validators.EntityTag ?? previous.Validators.EntityTag,
                        unchanged.Validators.LastModified ?? previous.Validators.LastModified,
                        unchanged.Validators.Revision ?? previous.Validators.Revision)
                };
                break;
            case ThreadNotFound:
                details = null;
                next = null;
                break;
            case ThreadFailure failure:
                ForgetPreview(endpoint, stored);
                throw PluginSourceDiagnostics.FinalFailure(history, failure.Failure);
            case ThreadDeferred deferred:
                throw ArchiveDeferred(history, deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode);
            default:
                ForgetPreview(endpoint, stored);
                throw new PluginWorkerException("invalid_source_result", "The preview requires a complete thread.");
        }

        if (cacheLimit != null)
            lock (_archiveCacheLock)
            {
                token.ThrowIfCancellationRequested();
                int limit = cacheLimit();
                TrimPreviewSnapshots(limit);
                // A slower observation must not replace another accepted preview.
                if (ReferenceEquals(_previewCache.GetValueOrDefault(endpoint), stored))
                {
                    if (next is null || limit <= 0) _previewCache.Remove(endpoint);
                    else
                    {
                        if (stored == null) TrimPreviewSnapshots(limit - 1);
                        _previewCache[endpoint] = next;
                    }
                }
            }
        return details;
    }

    private void ForgetPreview(string endpoint, PreviewSnapshot? stored)
    {
        if (stored == null) return;
        lock (_archiveCacheLock)
            if (ReferenceEquals(_previewCache.GetValueOrDefault(endpoint), stored)) _previewCache.Remove(endpoint);
    }

    private async Task<T> ReadArchiveMetadataAsync<T>(string url, PluginHostHttp.MetadataHistory history,
        Func<IPluginWorkerClient, PluginOperationContext, CancellationToken, Task<T>> read, CancellationToken token)
    {
        var operation = new PluginOperationContext(url, 0);
        history.Bind(operation);
        history.BeginSourceResult();
        using IDisposable? admission = MetadataQueue == null ? null : await MetadataQueue.AcquireMetadataAsync(
            Name, DownloadPriority.Manual, token).ConfigureAwait(false);
        return await InvokeAsync((worker, cancellation) => read(worker, operation, cancellation), token).ConfigureAwait(false);
    }

    private static SourceCheckDeferredException ArchiveDeferred(PluginHostHttp.MetadataHistory history, DateTimeOffset retryAt,
        string reason, int? status) => new(retryAt, reason, history.InitialNoSend,
            PluginSourceDiagnostics.DeferredFailure(history, reason, status, retryAt));
}
