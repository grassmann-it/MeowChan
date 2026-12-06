using MeowChan.Http;
using MeowChan.PluginSdk;
using Serilog;

namespace MeowChan.PluginHost.Http;

/// <summary>Original-media GET/HEAD requests with explicit, source-declared redirect destinations.</summary>
public static class PluginOriginalMediaHttp
{
    public const int MaximumRedirects = 5;

    /// <summary>
    /// The returned client owns its policy/redirect wrappers, never the borrowed transport.
    /// Transport must disable automatic redirects/retries and must not carry authentication headers.
    /// All redirect headers share the policy's network/cooldown deadline (excluding healthy initial admission); body deadlines remain with DownloadWorker.
    /// </summary>
    public static HttpClient CreateClient(HttpClient transport, SourceDescription source, RequestPolicyState policy, ILogger? logger = null)
        => CreateClient(transport, source, policy, logger, null);

    internal static HttpClient CreateClient(HttpClient transport, SourceDescription source, RequestPolicyState policy,
        ILogger? logger, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? sendWithBudget)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(policy);
#pragma warning disable CA2000 // HttpClient owns the handler after construction.
        RedirectHandler handler = new(transport, source, policy, logger, sendWithBudget);
#pragma warning restore CA2000
        try { return new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan }; }
        catch { handler.Dispose(); throw; }
    }

    private sealed class RedirectHandler : HttpMessageHandler
    {
        private static readonly HashSet<string> SafeHeaders = new(StringComparer.OrdinalIgnoreCase)
        { "Accept", "Accept-Encoding", "Accept-Language", "User-Agent" };
        private readonly HttpClient _transport;
        private readonly HttpClient _checkedTransport;
        private readonly HttpClient _client;
        private readonly HashSet<string> _hosts;
        private readonly string _sourceId;
        private readonly string? _userAgent;
        private readonly TimeProvider _clock;
        private readonly ILogger _logger;

        internal RedirectHandler(HttpClient transport, SourceDescription source, RequestPolicyState policy, ILogger? logger,
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? sendWithBudget)
        {
            _transport = transport;
            _sourceId = source.SourceId;
            if (source.Capabilities.HasFlag(SourceCapabilities.PostSearch))
                _userAgent = BooruUserAgent.Build(BooruUserAgent.ProductVersion());
            _hosts = source.HttpHosts.Where(host => host.Purpose.HasFlag(HttpHostPurpose.OriginalMedia))
                .Select(host => host.Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _clock = policy.TimeProvider;
            _logger = logger ?? Serilog.Core.Logger.None;
            // RequestPolicyHandler replaces response.RequestMessage with its
            // caller's message. Check the raw destination before that rewrite.
#pragma warning disable CA2000 // The checked HttpClient owns the guard after construction.
            TransportGuard guard = new(transport, sendWithBudget);
#pragma warning restore CA2000
            try { _checkedTransport = new HttpClient(guard, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan }; }
            catch { guard.Dispose(); throw; }
            try { _client = ProviderHttpClientFactory.CreatePolicyClient(_checkedTransport, source.SourceId, policy, logger); }
            catch { _checkedTransport.Dispose(); throw; }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Content != null || request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
                throw new HttpRequestException("Original media supports only bodyless GET/HEAD requests.");
            if (request.Headers.Any(header => !SafeHeaders.Contains(header.Key)
                    && !string.Equals(header.Key, "Range", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(header.Key, "If-Range", StringComparison.OrdinalIgnoreCase))
                || _transport.DefaultRequestHeaders.Any(header => !SafeHeaders.Contains(header.Key)))
                throw new HttpRequestException("Original media request headers must not carry credentials or unsupported headers.");
            Uri uri = request.RequestUri ?? throw new HttpRequestException("An absolute original-media URI is required.");
            Validate(uri);
            using CancellationTokenSource deadline = new();
            using ITimer deadlineTimer = _clock.CreateTimer(_ =>
            {
                try { deadline.Cancel(); }
                catch (ObjectDisposedException) { }
                catch (Exception exception) { _logger.Warning(exception, "Original-media deadline cancellation observer failed"); }
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            int budgetStarted = 0;
            void StartBudget(TimeSpan overallDeadline)
            {
                if (Interlocked.Exchange(ref budgetStarted, 1) == 0)
                    deadlineTimer.Change(overallDeadline, Timeout.InfiniteTimeSpan);
            }
            try
            {
                for (int redirect = 0; redirect <= MaximumRedirects; redirect++)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    Validate(uri);
                    using HttpRequestMessage hop = new(request.Method, uri)
                    { Version = request.Version, VersionPolicy = request.VersionPolicy };
                    foreach (var header in request.Headers) hop.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    if (_userAgent is not null)
                    {
                        hop.Headers.UserAgent.Clear();
                        hop.Headers.UserAgent.ParseAdd(_userAgent);
                    }
                    hop.Headers.AcceptEncoding.Clear();
                    hop.Headers.AcceptEncoding.Add(new System.Net.Http.Headers.StringWithQualityHeaderValue("identity"));
                    foreach (var option in request.Options) hop.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
                    hop.Options.Set(RequestPolicyHandler.BudgetStartedKey, (Action<TimeSpan>)StartBudget);
                    HttpResponseMessage response = await _client.SendAsync(hop, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
                    try
                    {
                        linked.Token.ThrowIfCancellationRequested();
                        if ((response.RequestMessage?.RequestUri ?? uri) != uri)
                            throw new HttpRequestException("Original-media transport followed an unvalidated redirect.");
                        BrowserChallengeException.ThrowIfPresent(response);
                        if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                        {
                            // Only a successful media body requires identity encoding. Preserve HTTP
                            // failure status and headers so callers can handle 404, 416 and Retry-After.
                            if (response.IsSuccessStatusCode && response.Content.Headers.ContentEncoding.Any(encoding =>
                                    !string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase)))
                                throw new HttpRequestException("Original-media responses must use identity content encoding.");
                            return response;
                        }
                        if (redirect == MaximumRedirects || response.Headers.Location == null)
                            throw new HttpRequestException("Original-media redirect limit exceeded or Location missing.");
                        Uri next;
                        try { next = response.Headers.Location.IsAbsoluteUri ? response.Headers.Location : new Uri(uri, response.Headers.Location); }
                        catch (UriFormatException exception) { throw new HttpRequestException("Invalid original-media redirect destination.", exception); }
                        Validate(next);
                        if (uri.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                            throw new HttpRequestException("Original-media redirects cannot downgrade HTTPS.");
                        uri = next;
                    }
                    catch { response.Dispose(); throw; }
                    response.Dispose();
                }
                throw new HttpRequestException("Original-media redirect limit exceeded.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            { throw new OperationCanceledException(cancellationToken); }
            catch (OperationCanceledException exception) when (deadline.IsCancellationRequested)
            { throw new TimeoutException("Original-media redirect headers exceeded their shared deadline.", exception); }
            catch (UnvalidatedTransportRedirectException exception)
            { throw new HttpRequestException("Original-media transport followed an unvalidated redirect.", exception); }
        }

        private void Validate(Uri uri)
        {
            if (!OriginalMediaUri.IsAllowed(uri, _sourceId) || !_hosts.Contains(uri.IdnHost))
                throw new HttpRequestException("Original-media destination is outside the source's allowed origin or URL policy.");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _client.Dispose(); _checkedTransport.Dispose(); }
            base.Dispose(disposing);
        }
    }

    private sealed class UnvalidatedTransportRedirectException : Exception { }

    private sealed class TransportGuard(HttpClient transport,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? sendWithBudget) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using HttpRequestMessage raw = new(request.Method, request.RequestUri)
            { Version = request.Version, VersionPolicy = request.VersionPolicy };
            foreach (var header in request.Headers) raw.Headers.TryAddWithoutValidation(header.Key, header.Value);
            foreach (var option in request.Options) raw.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
            HttpResponseMessage response = await (sendWithBudget is null
                ? transport.SendAsync(raw, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                : sendWithBudget(raw, cancellationToken)).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((response.RequestMessage?.RequestUri ?? request.RequestUri) != request.RequestUri)
                    throw new UnvalidatedTransportRedirectException();
                return response;
            }
            catch { response.Dispose(); throw; }
        }
    }
}
