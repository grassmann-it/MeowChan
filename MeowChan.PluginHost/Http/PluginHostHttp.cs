using System.Buffers;
using MeowChan.Boards.Base;
using System.Net;
using System.IO.Compression;
using System.Net.Http.Headers;
using MeowChan.Http;
using MeowChan.PluginSdk;
using MeowChan.PluginHost.Sources.Booru;

namespace MeowChan.PluginHost.Http;

/// <summary>Metadata HTTP through the session's existing request policy. Transport must disable automatic redirects.</summary>
public sealed class PluginHostHttp : IHostHttp, IDisposable
{
    private static readonly HttpRequestOptionsKey<CancellationToken> CallerCancellationKey = new("MeowChan.MetadataCallerCancellation");
    private readonly HttpClient _transport;
    private readonly HttpClient _borrowedTransport;
    private readonly RequestPolicyState _policy;
    private readonly BooruMetadataHttp _booru;
    private readonly IReadOnlyDictionary<string, SourceDescription> _sources;
    private readonly Dictionary<string, HttpClient> _clients = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    // Preserve the shipped constructor for binary PluginHost consumers. The live cap is
    // supplied only by the desktop host's internal production wiring.
    public PluginHostHttp(HttpClient transport, RequestPolicyState policy, IReadOnlyList<SourceDescription> sources)
        : this(transport, policy, sources, null)
    {
    }

    internal PluginHostHttp(HttpClient transport, RequestPolicyState policy, IReadOnlyList<SourceDescription> sources,
        Func<TimeSpan>? maximumCooldownProvider)
    {
        _borrowedTransport = transport;
        _booru = new BooruMetadataHttp(transport, policy, sources, maximumCooldownProvider);
        _transport = CreateHistoryClient(transport);
        _policy = policy;
        _sources = sources.ToDictionary(source => source.SourceId, StringComparer.Ordinal);
    }
    private static HttpClient CreateHistoryClient(HttpClient transport)
    {
        HistoryTransport? handler = new(transport);
        try
        {
            HttpClient client = new(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            handler = null;
            return client;
        }
        finally { handler?.Dispose(); }
    }

    private HttpClient CreatePolicyClient(string sourceId)
    {
        RequestPolicyHandler? handler = new(_transport, sourceId, _policy);
        try
        {
            HttpClient client = new(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            handler = null;
            return client;
        }
        finally { handler?.Dispose(); }
    }

    public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        => SendCoreAsync(request, null, cancellationToken);

    /// <summary>
    /// Worker host-service entry point. A post-search request is served by the booru job
    /// bound to <paramref name="operation"/> for the whole typed operation (see
    /// <see cref="MetadataHistory.BindOperation"/>); without a live binding it fails closed
    /// instead of falling back to a per-request job.
    /// </summary>
    public Task<HostHttpResult> SendAsync(HostHttpRequest request, Contracts.PluginOperationContext operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return SendCoreAsync(request, operation, cancellationToken);
    }

    private async Task<HostHttpResult> SendCoreAsync(HostHttpRequest request, Contracts.PluginOperationContext? operation,
        CancellationToken cancellationToken)
    {
        // The explicit host-owned context wins over an unrelated ambient operation,
        // including for admission failures and their final SDK echo. WorkerConnection
        // already resumes it, but direct callers of this overload need the same isolation.
        using IDisposable? operationScope = operation is null ? null : MetadataHistory.Resume(operation);
        // A final SDK failure may echo only the last completed, non-overlapping
        // host failure. Keep this separate from the operation's deferred history.
        using MetadataHistory.RequestObservation? observation = MetadataHistory.Current?.BeginRequest();
        HostHttpFailure Failure(string code, string message, Exception? evidence = null, HttpStatusCode? responseStatus = null)
        {
            string bounded = message[..Math.Min(message.Length, 2048)];
            FailureDetail detail = new(code, bounded);
            observation?.RecordReturnedFailure(detail, evidence, responseStatus);
            return new(detail);
        }
        if (!_sources.TryGetValue(request.SourceId, out SourceDescription? source))
            return Failure("http-source", "The plugin did not declare this source.");
        IReadOnlyList<ValidationIssue> issues = SdkValidation.ValidateHttpRequest(request, source);
        if (issues.Count > 0) return Failure("http-request", issues[0].Message);
        if (source.Capabilities.HasFlag(SourceCapabilities.PostSearch))
        {
            BooruJob? operationJob = null;
            if (operation is not null)
            {
                operationJob = MetadataHistory.BooruJobFor(operation, _booru.TimeProvider);
                if (operationJob is null)
                    return Failure("booru-job", "The booru job is not live.");
            }
            HostHttpResult booruResult = await _booru.SendAsync(request, source, operationJob, cancellationToken).ConfigureAwait(false);
            if (booruResult is HostHttpFailure booruFailure)
                observation?.RecordReturnedFailure(booruFailure.Failure, null, booruFailure.Failure.HttpStatusCode is int status ? (HttpStatusCode)status : null);
            return booruResult;
        }
        HttpClient client;
        lock (_sync)
        {
            if (!_clients.TryGetValue(request.SourceId, out client!))
            {
                client = CreatePolicyClient(request.SourceId);
                if (_borrowedTransport.DefaultRequestHeaders.UserAgent.Count == 0)
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("MeowChan");
                _clients.Add(request.SourceId, client);
            }
        }
        Uri uri = request.Url;
        HttpStatusCode? responseFailureStatus = null;
        using CancellationTokenSource bodyDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            for (int redirect = 0; redirect <= 5; redirect++)
            {
                responseFailureStatus = null;
                HostHttpRequest hop = SameAuthority(uri, request.Url) ? request with { Url = uri } : WithoutConditions(request, uri);
                issues = SdkValidation.ValidateHttpRequest(hop, source);
                if (issues.Count > 0) return Failure("http-redirect", "Redirect destination is outside the declared metadata hosts.");
                // A deferred redirect would lose the hop when the caller retries the original URL.
                // Keep following hops in the normal admission queue so each still observes provider limits.
                using HttpResponseMessage response = await SendHopAsync(client, hop, operation, deferWhenWaiting: redirect == 0,
                    cancellationToken).ConfigureAwait(false);
                if ((int)response.StatusCode is >= 400 and <= 599) responseFailureStatus = response.StatusCode;
                Uri actual = response.RequestMessage?.RequestUri ?? uri;
                if (actual != uri) return Failure("http-transport", "The supplied metadata transport followed a redirect automatically.", responseStatus: responseFailureStatus);
                if (BrowserChallengeException.IsChallenge(response))
                    return Failure(BrowserChallengeException.Code, BrowserChallengeException.Description,
                        new BrowserChallengeException(response.StatusCode));
                int status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    if (redirect == 5 || response.Headers.Location == null) return Failure("http-redirect", "Metadata redirect limit exceeded or Location missing.");
                    uri = response.Headers.Location.IsAbsoluteUri ? response.Headers.Location : new Uri(uri, response.Headers.Location);
                    continue;
                }
                Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
                foreach (string name in new[] { "ETag", "Last-Modified", "Content-Type", "Retry-After", "Cache-Control", "Date" })
                {
                    if (response.Headers.TryGetValues(name, out IEnumerable<string>? values) || response.Content.Headers.TryGetValues(name, out values))
                        headers[name] = string.Join(", ", values);
                }
                byte[] bytes = [];
                if (request.Method != HostHttpMethod.Head && status != 304)
                {
                    bodyDeadline.CancelAfter(TimeSpan.FromSeconds(30));
                    long? contentLength = response.Content.Headers.ContentLength;
                    if (contentLength > SdkLimits.MaximumMetadataBytes)
                        return Failure("metadata-too-large", "Metadata body exceeds 8 MiB.", responseStatus: responseFailureStatus);
                    ICollection<string> encodings = response.Content.Headers.ContentEncoding;
                    bool isIdentity = encodings.Count <= 2 && PooledMetadataBuffer.HasIdentityEncoding(encodings);
                    await using Stream body = isIdentity
                        ? await response.Content.ReadAsStreamAsync(bodyDeadline.Token).ConfigureAwait(false)
                        : await ReadDecodedBodyAsync(response.Content, bodyDeadline.Token).ConfigureAwait(false);
                    if (isIdentity)
                    {
                        byte[]? identity = await PooledMetadataBuffer.ReadIdentityAsync(body, contentLength,
                            SdkLimits.MaximumMetadataBytes, bodyDeadline.Token).ConfigureAwait(false);
                        if (identity == null)
                            return Failure("metadata-too-large", "Decompressed metadata body exceeds 8 MiB.", responseStatus: responseFailureStatus);
                        bytes = identity;
                    }
                    else
                    {
                        using PooledMetadataBuffer buffer = new(SdkLimits.MaximumMetadataBytes);
                        byte[] chunk = ArrayPool<byte>.Shared.Rent(PooledMetadataBuffer.ChunkSize);
                        try
                        {
                            int count;
                            while ((count = await body.ReadAsync(chunk.AsMemory(0, PooledMetadataBuffer.ChunkSize), bodyDeadline.Token).ConfigureAwait(false)) != 0)
                            {
                                if (!buffer.TryAppend(chunk.AsSpan(0, count)))
                                    return Failure("metadata-too-large", "Decompressed metadata body exceeds 8 MiB.", responseStatus: responseFailureStatus);
                            }
                        }
                        finally { ArrayPool<byte>.Shared.Return(chunk); }
                        bytes = buffer.ToArray();
                    }
                }
                SourceValidators validators = new(response.Headers.ETag?.ToString(), response.Content.Headers.LastModified);
                SourceValidators? effective = validators;
                if (status == 304)
                {
                    // A 304 confirms only the conditions this hop sent. Another authority never saw them.
                    if (PluginRequestHeaders.IsConditional(request) && !PluginRequestHeaders.IsConditional(hop))
                        return Failure("http-redirect", "A redirected authority answered 304 without the original validators.");
                    effective = NotModifiedValidators(validators, hop.Validators);
                }
                HostHttpResult result = new HostHttpResponse(status, uri, headers, bytes, effective);
                issues = SdkValidation.ValidateHttpResult(request, result, source);
                if (issues.Count != 0) return Failure("http-response", issues[0].Message, responseStatus: responseFailureStatus);
                observation?.RecordCatalogResponse(request, uri, status, bytes, validators, cancellationToken);
                observation?.RecordBodyEvidence(request, uri, status, headers, bytes);
                return result;
            }
            return Failure("http-redirect", "Redirect limit exceeded.");
        }
        catch (RequestPolicyDeferredException deferred)
        {
            MetadataHistory.Current?.AdmittedWait();
            return new HostHttpDeferred(deferred.RetryAt, deferred.ReasonCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException exception)
        {
            // Keep the SDK result unchanged. For passive facts only a fired body
            // deadline proves timeout; an unrelated cancellation has no such evidence.
            return Failure("http-timeout", "Metadata body deadline exceeded.",
                bodyDeadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested
                    ? new TimeoutException("Metadata body deadline exceeded.") : exception, responseFailureStatus);
        }
        catch (TimeoutException exception) { return Failure("http-timeout", exception.Message, exception, responseFailureStatus); }
        catch (HttpRequestException exception) { return Failure("http-network", exception.Message, exception, responseFailureStatus); }
        catch (InvalidDataException exception) { return Failure("http-encoding", exception.Message, exception, responseFailureStatus); }
        catch (IOException exception) { return Failure("http-network", exception.Message, exception, responseFailureStatus); }
    }
    private static bool SameAuthority(Uri left, Uri right)
        => string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase) && left.Port == right.Port;

    // Validators belong to the authority that issued them; a cross-authority redirect is fetched unconditionally.
    private static HostHttpRequest WithoutConditions(HostHttpRequest request, Uri uri)
    {
        IReadOnlyDictionary<string, string>? headers = request.Headers;
        if (headers is not null)
        {
            Dictionary<string, string> kept = new(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, string value) in headers)
                if (!name.Equals("If-None-Match", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("If-Modified-Since", StringComparison.OrdinalIgnoreCase))
                    kept[name] = value;
            headers = kept;
        }
        return request with { Url = uri, Headers = headers, Validators = null };
    }

    // Merge a headerless or partial 304 field by field with the validators the hop sent.
    // Without any validator the result carries none instead of an empty object.
    private static SourceValidators? NotModifiedValidators(SourceValidators response, SourceValidators? sent)
    {
        SourceValidators merged = new(response.EntityTag ?? sent?.EntityTag, response.LastModified ?? sent?.LastModified,
            response.Revision ?? sent?.Revision);
        return merged.EntityTag is null && merged.LastModified is null && merged.Revision is null ? null : merged;
    }

    private static async Task<HttpResponseMessage> SendHopAsync(HttpClient client, HostHttpRequest request,
        Contracts.PluginOperationContext? operation, bool deferWhenWaiting, CancellationToken cancellationToken)
    {
        HttpMethod method = request.Method == HostHttpMethod.Head ? HttpMethod.Head : HttpMethod.Get;
        using HttpRequestMessage message = new(method, request.Url);
        message.Options.Set(RequestPolicyHandler.DeferWhenWaitingKey, deferWhenWaiting);
        if (operation != null)
            message.Options.Set(RequestPolicyHandler.DeferredWatchKey, (operation.ResourceId, operation.Generation));
        message.Options.Set(CallerCancellationKey, cancellationToken);
        // Retain the correlated operation when the policy reports progress.
        if (MetadataHistory.Current is MetadataHistory history)
            message.Options.Set(RequestPolicyHandler.ObserverKey, history.ReportProgress);
        PluginRequestHeaders.Apply(message, request);

        // The shared transport leaves decoding to ReadDecodedBodyAsync.
        message.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        message.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("deflate"));
        message.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));
        return await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    // Observe the actual transport, not advisory policy reasons (which also occur after retries).
    private sealed class HistoryTransport(HttpClient transport) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            MetadataHistory? history = MetadataHistory.Current;
            history?.Sent();
            try
            {
                using HttpRequestMessage forwarded = new(request.Method, request.RequestUri);
                foreach (var header in request.Headers)
                    if (!header.Key.Equals("If-None-Match", StringComparison.OrdinalIgnoreCase))
                        forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);
                foreach (EntityTagHeaderValue tag in request.Headers.IfNoneMatch)
                    forwarded.Headers.IfNoneMatch.Add(tag);
                // The forwarded copy must keep the source the policy handler attached for the metering handler below.
                if (request.Options.TryGetValue(MeteringHandler.SourceKey, out string? meteredSource)) forwarded.Options.Set(MeteringHandler.SourceKey, meteredSource);
                HttpResponseMessage response = await transport.SendAsync(forwarded, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if ((int)response.StatusCode is >= 400 and <= 599) history?.Failed(response.StatusCode);
                return response;
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or TimeoutException or IOException)
            {
                // The attempt token also includes policy deadlines: it is not caller evidence.
                request.Options.TryGetValue(CallerCancellationKey, out CancellationToken caller);
                if (!caller.IsCancellationRequested) history?.Failed(exception);
                throw;
            }
        }
    }

    internal sealed class MetadataHistory : IDisposable
    {
        private static readonly AsyncLocal<MetadataHistory?> Slot = new();
        // Preserve correlation even when Resume cannot find a live history. Context-free
        // IHostHttp bridges must not turn that missing binding into a standalone booru job.
        private static readonly AsyncLocal<bool> ResumedScope = new();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Contracts.PluginOperationContext, MetadataHistory> Operations = new();
        private static readonly object OperationsLock = new();
        /// <summary>
        /// Binds this history to <paramref name="operation"/>, replacing an earlier binding of the same operation.
        /// Like every other access to the table it runs under <see cref="OperationsLock"/>, so it cannot race a
        /// concurrent <c>Remove</c> (a plain <c>Add</c> throws when the key exists).
        /// </summary>
        internal void Bind(Contracts.PluginOperationContext operation)
        {
            lock (OperationsLock) Operations.AddOrUpdate(operation, this);
        }

        /// <summary>
        /// Binds a non-ambient history to a typed operation for exactly the caller's scope,
        /// so every host HTTP service call of that operation shares one booru job. The job
        /// is linked to <paramref name="lifetime"/> (caller cancellation, operation deadline,
        /// worker lifetime), starts at this bind using <paramref name="clock"/> (not at the first HTTP),
        /// and is closed when the returned owner is disposed. Returns null when
        /// the caller already bound a live history: that owner keeps the job lifetime.
        /// </summary>
        internal static MetadataHistory? BindOperation(Contracts.PluginOperationContext operation, CancellationToken lifetime, TimeProvider clock)
        {
            ArgumentNullException.ThrowIfNull(operation);
            lock (OperationsLock)
            {
                if (Operations.TryGetValue(operation, out MetadataHistory? existing))
                {
                    if (Volatile.Read(ref existing._disposed) == 0) return null;
                    Operations.Remove(operation);
                }
                MetadataHistory history = new(null, ambient: false)
                {
                    _operationLifetime = lifetime,
                    _boundOperation = operation,
                    _booruJob = new BooruJob(clock, lifetime)
                };
                Operations.Add(operation, history);
                return history;
            }
        }

        /// <summary>The booru job of the live history bound to <paramref name="operation"/>, if any.</summary>
        internal static BooruJob? BooruJobFor(Contracts.PluginOperationContext operation, TimeProvider clock)
        {
            MetadataHistory? history;
            lock (OperationsLock)
                if (!Operations.TryGetValue(operation, out history) || Volatile.Read(ref history._disposed) != 0) return null;
            return history.GetBooruJob(clock);
        }
        internal static IDisposable Resume(Contracts.PluginOperationContext operation)
        {
            MetadataHistory? previous = Slot.Value;
            bool previousScope = ResumedScope.Value;
            MetadataHistory? history;
            lock (OperationsLock)
            {
                if (!Operations.TryGetValue(operation, out MetadataHistory? candidate)
                    || Volatile.Read(ref candidate._disposed) != 0)
                {
                    Operations.Remove(operation);
                    history = null;
                }
                else
                {
                    history = candidate;
                }
            }
            Slot.Value = history;
            ResumedScope.Value = true;
            return new Restore(previous, previousScope);
        }
        private sealed class Restore(MetadataHistory? previous, bool previousScope) : IDisposable
        {
            public void Dispose()
            {
                Slot.Value = previous;
                ResumedScope.Value = previousScope;
            }
        }
        private readonly Action? _restoreAmbient;
        private CancellationToken _operationLifetime;
        private Contracts.PluginOperationContext? _boundOperation;
        private readonly object _progressLock = new();
        private Action<RequestPolicyProgress>? _observer;
        private int _sends, _waits, _disposed;
        private long _requestSequence;
        private int _activeRequests;
        private FailureReceipt? _completedFailure;
        private CatalogReceipt? _completedCatalog;
        private CatalogRequest? _catalogRequest;
        private int _catalogRequestCount;
        // P-098 shadow pilot: digest of the single metadata 200 of this source result (only when expected).
        private bool _bodyEvidenceExpected;
        private int _bodyRequestCount;
        private Sources.UnchangedBodyEvidence? _completedBody;

        internal void ExpectBodyEvidence() => _bodyEvidenceExpected = true;

        /// <summary>The body digest of the operation's only request, if it was one completed 200 GET; otherwise null.</summary>
        internal Sources.UnchangedBodyEvidence? CompletedBodyEvidence()
        {
            lock (_progressLock)
                return _disposed == 0 && _activeRequests == 0 && _bodyRequestCount == 1 ? _completedBody : null;
        }
        private sealed record CatalogRequest(string Source, Uri Endpoint, SourceValidators? Validators, TimeProvider Clock);
        internal sealed record CatalogReceipt(ObservedCatalogPages? Pages, DateTimeOffset ObservedAtUtc,
            SourceValidators Validators, bool Unchanged);

        internal void ExpectNumberedCatalog(string source, Uri endpoint, SourceValidators? validators, TimeProvider clock) =>
            _catalogRequest = new(source, endpoint, validators, clock);

        internal CatalogReceipt? CompletedCatalog()
        {
            lock (_progressLock)
                return _disposed == 0 && _activeRequests == 0 && _catalogRequestCount == 1 ? _completedCatalog : null;
        }

        internal static MetadataHistory? Current => Slot.Value is MetadataHistory history
            && Volatile.Read(ref history._disposed) == 0 ? history : null;
        // Preserve the actual parameterless constructor used by existing internal callers.
        internal MetadataHistory() : this(null) { }
        internal MetadataHistory(Action<RequestPolicyProgress>? observer) : this(observer, ambient: true) { }
        private MetadataHistory(Action<RequestPolicyProgress>? observer, bool ambient)
        {
            _observer = observer;
            if (ambient)
            {
                MetadataHistory? previous = Slot.Value;
                _restoreAmbient = () => Slot.Value = previous;
                Slot.Value = this;
            }
        }
        internal void ReportProgress(RequestPolicyProgress progress)
        {
            // Serialize delivery with retirement so an in-flight callback cannot write
            // after the adapter's finally clears progress or a successor check starts.
            lock (_progressLock)
                if (_disposed == 0) _observer?.Invoke(progress);
        }
        internal bool InitialNoSend => _sends == 0 && _waits > 0 && Failure == null;
        internal Exception? Failure { get; private set; }
        internal void Sent() => Interlocked.Increment(ref _sends);
        internal void AdmittedWait() => Interlocked.Increment(ref _waits);
        internal void Failed(string code, string message) => Failure = new DiagnosticFailure(
            FailureDiagnostics.FromException(new Contracts.PluginWorkerException(code, message)));
        internal void Failed(HttpStatusCode status) => Failure = new DiagnosticFailure(
            FailureDiagnostics.FromException(new HttpRequestException("Metadata HTTP response failure.", null, status))
                with { DiagnosticCode = $"http-{(int)status}" });
        internal void Failed(Exception exception, HttpStatusCode? responseStatus = null)
        {
            FailureInfo facts = FailureDiagnostics.FromException(exception);
            // A body/validation failure must not erase a failed HTTP response that
            // this very send already observed. Never borrow status from older sends.
            Failure = new DiagnosticFailure(facts with { HttpStatusCode = responseStatus ?? facts.HttpStatusCode });
        }

        internal void BeginSourceResult()
        {
            lock (_progressLock)
            {
                _completedFailure = null;
                _completedCatalog = null;
                _catalogRequestCount = 0;
                _completedBody = null;
                _bodyRequestCount = 0;
                ++_requestSequence; // A prior catalog page cannot lend its echo to this result.
            }
        }

        internal RequestObservation? BeginRequest()
        {
            lock (_progressLock)
            {
                if (_disposed != 0) return null;
                _completedFailure = null;
                _completedCatalog = null;
                _completedBody = null;
                if (_catalogRequest != null) _catalogRequestCount++;
                if (_bodyEvidenceExpected) _bodyRequestCount++;
                return new RequestObservation(this, ++_requestSequence, _activeRequests++ == 0);
            }
        }

        internal BooruJob? GetBooruJob(TimeProvider clock)
        {
            lock (_progressLock)
            {
                if (_disposed != 0) return null;
                return _booruJob ??= new BooruJob(clock, _operationLifetime);
            }
        }
        /// <summary>
        /// Resolves the captured ambient scope without treating a missing binding or retirement as absence.
        /// A late continuation must not replace a retired operation with a standalone job.
        /// </summary>
        internal static BooruJob? GetAmbientBooruJob(TimeProvider clock, out bool hasScope)
        {
            MetadataHistory? history = Slot.Value;
            hasScope = history is not null || ResumedScope.Value;
            return history?.GetBooruJob(clock);
        }
        private BooruJob? _booruJob;

        internal FailureInfo? MatchFinalFailure(FailureDetail final)
        {
            lock (_progressLock)
                return _disposed == 0 && _activeRequests == 0 && _completedFailure is FailureReceipt completed
                    && completed.Code == final.Code && completed.Status == final.HttpStatusCode
                    && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                        completed.MessageDigest, MessageDigest(final.Message)) ? completed.Facts : null;
        }

        // Exact echo comparison survives SDK serialization without retaining the raw
        // message. Hash UTF-16 code units (including malformed surrogate sequences).
        private static byte[] MessageDigest(string message) => System.Security.Cryptography.SHA256.HashData(
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(message.AsSpan()));
        private sealed record FailureReceipt(string Code, int? Status, byte[] MessageDigest, FailureInfo Facts);

        internal sealed class RequestObservation(MetadataHistory owner, long sequence, bool exclusive) : IDisposable
        {
            private FailureReceipt? _failure;
            private CatalogReceipt? _catalog;
            private Sources.UnchangedBodyEvidence? _body;
            private bool _disposed;

            internal void RecordBodyEvidence(HostHttpRequest request, Uri actual, int status,
                IReadOnlyDictionary<string, string> headers, byte[] bytes)
            {
                if (!exclusive || !owner._bodyEvidenceExpected || request.Method != HostHttpMethod.Get || status != 200) return;
                _body = Sources.UnchangedBodyEvidence.From(actual, status, headers, bytes);
            }

            internal void RecordCatalogResponse(HostHttpRequest request, Uri actual, int status, byte[] bytes,
                SourceValidators validators, CancellationToken token)
            {
                if (!exclusive || owner._catalogRequest is not { } expected || request.SourceId != expected.Source
                    || request.Method != HostHttpMethod.Get || request.Url != expected.Endpoint || actual != expected.Endpoint
                    || status is not (200 or 304)) return;
                DateTimeOffset observed = expected.Clock.GetUtcNow();
                if (status == 200)
                    _catalog = new(NumberedCatalogPages.Read(bytes, observed, token), observed, validators, Unchanged: false);
                else if (expected.Validators is { } previous && (previous.EntityTag != null || previous.LastModified != null)
                    && request.Validators is { } sent && sent.EntityTag == previous.EntityTag && sent.LastModified == previous.LastModified)
                    _catalog = new(null, observed, validators, Unchanged: true);
            }
            internal void RecordReturnedFailure(FailureDetail detail, Exception? evidence, HttpStatusCode? responseStatus)
            {
                FailureInfo facts = FailureDiagnostics.FromException(evidence
                    ?? new Contracts.PluginWorkerException(detail.Code, detail.Message));
                DiagnosticFailure diagnostic = new(facts with { HttpStatusCode = responseStatus ?? facts.HttpStatusCode });
                lock (owner._progressLock)
                {
                    if (_disposed || owner._disposed != 0) return;
                    // Preserve the existing post-failure-deferred observation independently.
                    owner.Failure = diagnostic;
                    _failure = new(detail.Code, detail.HttpStatusCode, MessageDigest(detail.Message), diagnostic.FailureInfo);
                }
            }
            public void Dispose()
            {
                lock (owner._progressLock)
                {
                    if (_disposed) return;
                    _disposed = true;
                    owner._activeRequests--;
                    if (owner._disposed == 0 && exclusive && sequence == owner._requestSequence && owner._activeRequests == 0)
                    {
                        owner._completedFailure = _failure;
                        owner._completedCatalog = _catalog;
                        owner._completedBody = _body;
                    }
                }
            }
        }

        // Keep only the mapper's facts, never the raw exception/inner chain, URL,
        // body or message. Failure remains Exception for existing adapter consumers.
        private sealed class DiagnosticFailure : Exception, IFailureInfoProvider
        {
            public FailureInfo FailureInfo { get; }
            internal DiagnosticFailure(FailureInfo facts) : base("Metadata request failed.")
                => FailureInfo = facts with { Message = Message };
        }
        public void Dispose()
        {
            // Correlated service tasks may arrive after the parent operation
            // retires. A retained context must never resurrect its history.
            BooruJob? booruJob;
            lock (_progressLock)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                // A retained operation/callback must not keep the watch observer alive.
                _observer = null;
                _completedFailure = null;
                _completedCatalog = null;
                booruJob = _booruJob;
                _booruJob = null;
            }
            booruJob?.Close();
            if (_boundOperation is Contracts.PluginOperationContext operation)
                lock (OperationsLock)
                    if (Operations.TryGetValue(operation, out MetadataHistory? bound) && ReferenceEquals(bound, this))
                        Operations.Remove(operation);
            _restoreAmbient?.Invoke();
        }
    }

    private static async Task<Stream> ReadDecodedBodyAsync(HttpContent content, CancellationToken token)
    {
        Stream body = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        try
        {
            if (content.Headers.ContentEncoding.Count > 2) throw new InvalidDataException("Too many content encodings.");
            foreach (string encoding in content.Headers.ContentEncoding.Reverse())
                body = WrapDecoder(encoding, body);
            return body;
        }
        catch { await body.DisposeAsync().ConfigureAwait(false); throw; }
    }
    // Each wrapper owns the inner stream. The caller owns the returned outer stream.
    private static Stream WrapDecoder(string encoding, Stream body) => encoding.ToLowerInvariant() switch
    {
        "gzip" => new GZipStream(body, CompressionMode.Decompress),
        "deflate" => new DeflateStream(body, CompressionMode.Decompress),
        "br" => new BrotliStream(body, CompressionMode.Decompress),
        "identity" => body,
        _ => throw new InvalidDataException("Unsupported metadata content encoding.")
    };

    public void Dispose() { lock (_sync) { foreach (HttpClient client in _clients.Values) client.Dispose(); _clients.Clear(); _booru.Dispose(); _transport.Dispose(); } }

    /// <summary>Creates a transport with visible response bytes and no invisible redirects/retries.</summary>
    public static HttpClient CreateTransport() => ProviderHttpClientFactory.CreatePluginTransport();
}
