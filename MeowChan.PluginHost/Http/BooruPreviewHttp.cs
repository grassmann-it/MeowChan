using System.Collections.Concurrent;
using System.Net;
using MeowChan.PluginHost.Sources.Booru;
using System.Net.Http.Headers;
using MeowChan.Http;
using MeowChan.Diagnostics;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Http;

internal enum BooruPreviewFailure { Deferred, None, Transient, Permanent, ByteLimit }

/// <summary>Preview delivery. A default result was deferred.</summary>
internal readonly record struct BooruPreviewResult(byte[]? Bytes, BooruPreviewFailure Failure = BooruPreviewFailure.None,
    DateTimeOffset? RetryAt = null);

/// <summary>One explicit refresh can encounter the same preview URL in several result rows.</summary>
internal sealed class BooruPreviewRefresh
{
    private readonly ConcurrentDictionary<(BooruPreviewHttp Host, long Revision, string Url), byte> _started = new();

    internal bool StartsVersion(BooruPreviewHttp host, long revision, string url) => _started.TryAdd((host, revision, url), 0);
}

/// <summary>
/// Preview bytes of a booru post-search source (the small provider thumbnail shown next to a search result).
/// MeowChan has no other remote preview path: chan thumbnails are generated from local media. This is the
/// minimal, separately bounded path for exactly one purpose, following the B1 metadata rules:
/// <list type="bullet">
/// <item>bodyless GET only, absolute https URL on a host the source declares with <see cref="HttpHostPurpose.PreviewMedia"/>,
/// default port, no user info, no fragment;</item>
/// <item>no redirects: a 3xx (or a transport that followed one) is simply "no preview";</item>
/// <item>no credentials: the transport must carry no Authorization/Cookie defaults, the request sends only the
/// product User-Agent, an image Accept header and <c>Accept-Encoding: identity</c>;</item>
/// <item>at most <see cref="MaximumPreviewBytes"/> per body (declared or streamed), a 15 s response deadline, at most
/// <see cref="MaximumConcurrentRequests"/> requests at once, and only bytes that start like JPEG, PNG, GIF or WebP;</item>
/// <item>no retry; shared provider budgets apply where configured. A failure or cooldown yields a placeholder.</item>
/// </list>
/// A small in-memory cache keeps paging back and forth from fetching the same thumbnail twice. It is bounded by
/// <see cref="MaximumCachedPreviews"/> entries and by the configured byte budget (<see cref="PreviewCacheBytes"/>). Nothing is
/// stored on disk. Concurrent misses of the same URL, variant and revision share one GET; each waiter can cancel on
/// its own and the last one to leave ends the transfer. <see cref="InvalidateAccess"/> (account change, logout, revocation)
/// retires every kept body and every transfer that started before it.
/// </summary>
public sealed partial class BooruPreviewHttp : IDisposable
{
    public const int MaximumPreviewBytes = 1024 * 1024;
    public const int MaximumConcurrentRequests = 2;
    public const int MaximumCachedPreviews = 120;
    /// <summary>Default byte budget of kept thumbnails (32 MiB); the count limit applies in addition.</summary>
    public const long DefaultPreviewCacheBytes = 32L * 1024 * 1024;
    /// <summary>Largest byte budget of kept thumbnails: the former worst case of the count limit (120 × 1 MiB).</summary>
    public const long MaximumPreviewCacheBytes = MaximumCachedPreviews * (long)MaximumPreviewBytes;
    public static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _transport;
    private readonly SourceDescription _source;
    private readonly BooruHostHttp? _provider;
    private readonly HashSet<string> _hosts;
    private readonly string _userAgent;
    private readonly TimeProvider _clock;
    private readonly bool _providerFreshness;
    private readonly RequestGate _gate = new(MaximumConcurrentRequests);
    private readonly object _cacheSync = new();
    private sealed record CachedMedia(string Url, BooruPreviewBodies.Handle Body, DateTimeOffset FreshUntil);
    private readonly BooruPreviewBodies _localBodies;
    internal BooruPreviewBodies? SharedPreviewBodies { get; init; }
    internal BooruPreviewBodies PreviewBodies => SharedPreviewBodies ?? _localBodies;
    private readonly Dictionary<string, LinkedListNode<CachedMedia>> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<CachedMedia> _order = new();
    private readonly OrderedDictionary<string, BooruPreviewFailure> _failedPreviews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Inflight> _inflight = new(StringComparer.Ordinal);
    // Keep URL versions only while callers are using them. A retired transfer may still finish after its callers leave.
    private readonly Dictionary<string, PreviewVersion> _activePreviews = new(StringComparer.Ordinal);
    private long _previewVersion;
    private sealed class PreviewVersion
    {
        internal long Number;
        internal int Callers;
    }
    // Retired transfers can outlive every waiter and their entry in _inflight.
    private int _runningTransfers;
    private TaskCompletionSource? _drained;
    private long _previewBudget = DefaultPreviewCacheBytes;
    private long _accessRevision;
    private int _requests;
    private volatile bool _disposed;

    /// <param name="transport">Borrowed transport; it must not follow redirects and must not attach credentials.</param>
    /// <param name="source">The post-search source whose declared preview hosts form the allowlist.</param>
    /// <param name="productVersion">Product version for the User-Agent; null uses <see cref="BooruUserAgent.ProductVersion"/>.</param>
    /// <param name="timeProvider">Time provider for the response deadline; null uses <see cref="TimeProvider.System"/>.</param>
    public BooruPreviewHttp(HttpClient transport, SourceDescription source, string? productVersion = null,
        TimeProvider? timeProvider = null)
        : this(transport, source, null, productVersion, timeProvider)
    {
    }

    internal BooruPreviewHttp(HttpClient transport, SourceDescription source, BooruHostHttp? provider,
        string? productVersion = null, TimeProvider? timeProvider = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _providerFreshness = BooruEndpointPolicy.IsDerpibooru(source);
        _provider = provider;
        _hosts = source.HttpHosts.Where(host => host.Purpose.HasFlag(HttpHostPurpose.PreviewMedia))
            .Select(host => host.Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _userAgent = BooruUserAgent.Build(productVersion ?? BooruUserAgent.ProductVersion());
        _clock = timeProvider ?? provider?.TimeProvider ?? TimeProvider.System;
        _localBodies = new(() => Volatile.Read(ref _previewBudget));
    }

    /// <summary>Number of preview requests that reached the transport (diagnostics and tests).</summary>
    public int RequestCount => Volatile.Read(ref _requests);

    /// <summary>Bytes of the thumbnails kept in memory right now (diagnostics and tests).</summary>
    public long CachedPreviewBytes
    {
        get
        {
            lock (_cacheSync)
                return _order.Sum(item => (long)item.Body.Length);
        }
    }

    /// <summary>
    /// Byte budget of kept thumbnails, clamped to 0..<see cref="MaximumPreviewCacheBytes"/>. Zero keeps none.
    /// Lowering it evicts the least recently shown thumbnails at once.
    /// </summary>
    public long PreviewCacheBytes
    {
        get { lock (_cacheSync) return _previewBudget; }
        set
        {
            lock (_cacheSync)
            {
                _previewBudget = Math.Clamp(value, 0, MaximumPreviewCacheBytes);
                TrimPreviews();
                _ = PreviewBodies.Bytes;
            }
        }
    }

    /// <summary>Reads the configured byte budget whenever a thumbnail is kept; null keeps <see cref="PreviewCacheBytes"/>.</summary>
    internal Func<long>? PreviewCacheBudget { get; init; }

    // Lets regression tests place a revocation after shared completion but before delivery.
    internal Action? BeforeFlightDelivery { get; init; }

    /// <summary>The current access revision; bumped by <see cref="InvalidateAccess"/>.</summary>
    internal long AccessRevision => Interlocked.Read(ref _accessRevision);

    /// <summary>
    /// Drops cached thumbnail and sample byte arrays (for example while the window is hidden in the tray) without
    /// revoking access or retiring in-flight transfers. Returns the total bytes released.
    /// </summary>
    internal long ReleaseCachedBytes()
    {
        lock (_cacheSync)
        {
            long released = ClearPreviews() + _sampleBytes;
            ClearSamples();
            return released;
        }
    }

    /// <summary>
    /// The account or access of the source changed. Kept thumbnails and samples are dropped, transfers started earlier
    /// lose their waiters (they return null) and can no longer fill the cache.
    /// </summary>
    internal void InvalidateAccess()
    {
        Inflight[] retired;
        CancellationTokenSource? playback;
        lock (_cacheSync)
        {
            Interlocked.Increment(ref _accessRevision);
            ClearPreviews();
            _failedPreviews.Clear();
            ClearSamples();
            retired = [.. _inflight.Values];
            _inflight.Clear();
            _activePreviews.Clear();
            playback = _playbackAccess;
            _playbackAccess = null;
        }
        foreach (Inflight flight in retired) flight.Retire();
        try { playback?.Cancel(); }
        finally { playback?.Dispose(); }
    }

    /// <summary>True when <paramref name="url"/> may be requested at all.</summary>
    public bool IsAllowed(Uri? url) =>
        url is { IsAbsoluteUri: true } && url.Scheme == Uri.UriSchemeHttps && url.UserInfo.Length == 0
        && url.Fragment.Length == 0 && url.IsDefaultPort && _hosts.Contains(url.IdnHost);

    internal byte[]? ReadCachedPreview(Uri? url) =>
        IsAllowed(url) && TryGetCached(url!.AbsoluteUri, AccessRevision, out byte[]? bytes) ? bytes : null;

    /// <summary>
    /// The preview bytes, or null when the URL is not allowed or the provider did not deliver a small image.
    /// Only the caller's cancellation is thrown.
    /// </summary>
    public async Task<byte[]?> LoadAsync(Uri? url, CancellationToken cancellationToken = default) =>
        (await LoadPreviewResultAsync(url, refresh: null, cancellationToken).ConfigureAwait(false)).Bytes;

    internal async Task<BooruPreviewResult> LoadPreviewResultAsync(Uri? url, BooruPreviewRefresh? refresh,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) return default;
        if (!IsAllowed(url) || HasForbiddenTransportDefaults()) return new(null, BooruPreviewFailure.Permanent);
        string key = url!.AbsoluteUri;
        long revision;
        long version;
        PreviewVersion active;
        lock (_cacheSync)
        {
            if (_disposed) return default;
            revision = AccessRevision;
            bool startsVersion = refresh?.StartsVersion(this, revision, key) == true;
            if (!startsVersion)
            {
                if (TryGetCached(key, revision, out byte[]? cached)) return new(cached);
                if (_failedPreviews.TryGetValue(key, out BooruPreviewFailure failure)) return new(null, failure);
            }
            if (!_activePreviews.TryGetValue(key, out active!))
                _activePreviews.Add(key, active = new PreviewVersion { Number = ++_previewVersion });
            else if (startsVersion)
                active.Number = ++_previewVersion;
            if (startsVersion)
            {
                ForgetPreview(key);
                _failedPreviews.Remove(key);
            }
            version = active.Number;
            active.Callers++;
        }
        try
        {
            object? result = await JoinAsync("p\0" + revision + "\0" + version + "\0" + key, revision, cancellationToken,
                token => LoadPreviewAsync(url, key, revision, version, token)).ConfigureAwait(false);
            lock (_cacheSync)
                return IsCurrentPreview(key, revision, version) && result is BooruPreviewResult preview ? preview : default;
        }
        finally
        {
            lock (_cacheSync)
            {
                if (--active.Callers == 0 && _activePreviews.GetValueOrDefault(key) == active) _activePreviews.Remove(key);
            }
        }
    }

    // Call while holding _cacheSync.
    private bool IsCurrentPreview(string key, long revision, long version) =>
        IsCurrentAccess(revision) && _activePreviews.TryGetValue(key, out PreviewVersion? active) && active.Number == version;

    internal void ForgetPreview(Uri url, byte[] bytes)
    {
        lock (_cacheSync)
            if (_cache.TryGetValue(url.AbsoluteUri, out var node) && ReferenceEquals(node.Value.Body.Read(), bytes))
            {
                ForgetPreview(url.AbsoluteUri);
                RememberFailure(url.AbsoluteUri, BooruPreviewFailure.Permanent);
            }
    }

    // Call while holding _cacheSync. These entries do not own preview bytes and survive a bitmap/cache release.
    private void RememberFailure(string key, BooruPreviewFailure failure)
    {
        if (_failedPreviews.ContainsKey(key)) return;
        if (_failedPreviews.Count == MaximumCachedPreviews) _failedPreviews.RemoveAt(0);
        _failedPreviews.Add(key, failure);
    }

    private void ForgetPreview(string key)
    {
        if (!_cache.Remove(key, out var node)) return;
        _order.Remove(node);
        node.Value.Body.Forget();
    }

    private async Task<object?> LoadPreviewAsync(Uri url, string key, long revision, long version, CancellationToken token)
    {
        if (!await _gate.WaitAsync(highPriority: false, token).ConfigureAwait(false)) return null;
        try
        {
            lock (_cacheSync)
            {
                if (!IsCurrentPreview(key, revision, version)) return null;
                if (TryGetCached(key, revision, out byte[]? cached)) return new BooruPreviewResult(cached);
                if (_failedPreviews.TryGetValue(key, out BooruPreviewFailure failure)) return new BooruPreviewResult(null, failure);
            }
            using CancellationTokenSource deadline = new(ResponseTimeout, _clock);
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            (BooruPreviewResult result, DateTimeOffset freshUntil) =
                await FetchAsync(url, MaximumPreviewBytes, linked.Token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result.Bytes is { } bytes) Remember(key, bytes, freshUntil, revision, version);
            else if (result.Failure is BooruPreviewFailure.Permanent or BooruPreviewFailure.ByteLimit)
            {
                lock (_cacheSync)
                    if (IsCurrentPreview(key, revision, version)) RememberFailure(key, result.Failure);
            }
            return result;
        }
        catch (RequestPolicyDeferredException exception) { return new BooruPreviewResult(null, BooruPreviewFailure.Deferred, exception.RetryAt); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException
            or InvalidOperationException or ObjectDisposedException) { return new BooruPreviewResult(null, BooruPreviewFailure.Transient); }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Joins the transfer of <paramref name="key"/> or starts it. The transfer runs under its own cancellation, which fires
    /// only when its last waiter leaves; each waiter's own cancellation is thrown to that waiter alone.
    /// </summary>
    internal bool IsCurrentAccess(long revision) => !_disposed && revision == AccessRevision;

    private async Task<object?> JoinAsync(string key, long revision, CancellationToken token, Func<CancellationToken, Task<object?>> start)
    {
        Inflight flight;
        bool leader = false;
        lock (_cacheSync)
        {
            if (!IsCurrentAccess(revision)) return null;
            if (!_inflight.TryGetValue(key, out flight!))
            {
                flight = new Inflight();
                _inflight.Add(key, flight);
                _runningTransfers++;
                leader = true;
            }
            flight.Waiters++;
        }
        if (leader) _ = RunAsync(key, revision, flight, start);
        try
        {
            object? result = await flight.Result.WaitAsync(token).ConfigureAwait(false);
            BeforeFlightDelivery?.Invoke();
            return result;
        }
        finally { Leave(key, flight); }
    }

    private async Task RunAsync(string key, long revision, Inflight flight, Func<CancellationToken, Task<object?>> start)
    {
        object? result = null;
        try { result = await start(flight.Token).ConfigureAwait(false); }
        catch (Exception) { result = null; }
        finally
        {
            lock (_cacheSync)
            {
                bool registered = _inflight.TryGetValue(key, out Inflight? current) && ReferenceEquals(current, flight);
                if (registered) _inflight.Remove(key);
                // Completion and removal are one operation relative to access invalidation.
                flight.Publish(registered && IsCurrentAccess(revision) ? result : null);
            }
            try { await flight.FinishAsync().ConfigureAwait(false); }
            finally
            {
                lock (_cacheSync)
                {
                    if (--_runningTransfers == 0)
                    {
                        _drained?.TrySetResult();
                        _drained = null;
                    }
                }
            }
        }
    }

    // Session teardown revokes shared transfers as well as closing ingress. The standalone
    // synchronous Dispose contract lets already admitted requests finish on the borrowed client.
    internal void RevokeTransfers()
    {
        Dispose();
        InvalidateAccess();
    }

    internal Task DrainTransfersAsync()
    {
        lock (_cacheSync)
            return _runningTransfers == 0 ? Task.CompletedTask :
                (_drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    }

    private void Leave(string key, Inflight flight)
    {
        bool abandon;
        lock (_cacheSync)
        {
            abandon = --flight.Waiters == 0 && !flight.Result.IsCompleted;
            // A later miss starts a fresh transfer instead of joining one that is being abandoned.
            if (abandon && _inflight.TryGetValue(key, out Inflight? current) && ReferenceEquals(current, flight))
                _inflight.Remove(key);
        }
        if (abandon) flight.Retire();
    }

    /// <summary>One shared transfer. Waiter counts and result publication use the cache lock; cancellation does not.</summary>
    private sealed class Inflight : IDisposable
    {
        private readonly CancellationTokenSource _cancel = new();
        private readonly TaskCompletionSource<object?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _lifetime = new();
        private Task? _cancelling;
        private bool _finished;
        internal int Waiters;
        internal CancellationToken Token => _cancel.Token;
        internal Task<object?> Result => _result.Task;

        internal void Publish(object? value) => _result.TrySetResult(value);

        internal async Task FinishAsync()
        {
            Task? cancelling;
            lock (_lifetime)
            {
                _finished = true;
                cancelling = _cancelling;
            }
            try { if (cancelling != null) await cancelling.ConfigureAwait(false); }
            catch (AggregateException) { }
            finally { Dispose(); }
        }

        /// <summary>Ends the transfer and releases any waiter with "no preview".</summary>
        internal void Retire()
        {
            lock (_lifetime)
            {
                _result.TrySetResult(null);
                if (!_finished) _cancelling ??= _cancel.CancelAsync();
            }
        }

        public void Dispose() => _cancel.Dispose();
    }

    /// <summary>
    /// The request slots shared by thumbnails and samples. A sample is a user's explicit request for one larger image;
    /// it takes the next free slot ahead of queued thumbnails. After <see cref="Close"/> no new waiter is admitted, while
    /// queued waiters still receive a released slot and observe the disposal themselves.
    /// </summary>
    private sealed class RequestGate(int slots)
    {
        private readonly object _sync = new();
        private readonly LinkedList<TaskCompletionSource<bool>> _high = new();
        private readonly LinkedList<TaskCompletionSource<bool>> _low = new();
        private int _free = slots;
        private bool _closed;

        internal Task<bool> WaitAsync(bool highPriority, CancellationToken token)
        {
            if (token.IsCancellationRequested) return Task.FromCanceled<bool>(token);
            TaskCompletionSource<bool> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
            LinkedListNode<TaskCompletionSource<bool>> node;
            lock (_sync)
            {
                if (_closed) return Task.FromResult(false);
                if (_free > 0 && (highPriority || _high.Count == 0))
                {
                    _free--;
                    return Task.FromResult(true);
                }
                node = (highPriority ? _high : _low).AddLast(waiter);
            }
            if (token.CanBeCanceled)
            {
                CancellationTokenRegistration registration = token.Register(() =>
                {
                    bool removed;
                    lock (_sync)
                    {
                        removed = node.List is not null;
                        if (removed) node.List!.Remove(node);
                    }
                    if (removed) waiter.TrySetCanceled(token);
                });
                _ = waiter.Task.ContinueWith(static (_, state) => ((CancellationTokenRegistration)state!).Dispose(), registration,
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            return waiter.Task;
        }

        internal void Release()
        {
            TaskCompletionSource<bool> next;
            lock (_sync)
            {
                LinkedList<TaskCompletionSource<bool>>? queue = _high.Count != 0 ? _high : _low.Count != 0 ? _low : null;
                if (queue is null)
                {
                    _free++;
                    return;
                }
                next = queue.First!.Value;
                queue.RemoveFirst();
            }
            next.TrySetResult(true);
        }

        internal void Close()
        {
            lock (_sync) _closed = true;
        }
    }

    private async Task<(BooruPreviewResult Result, DateTimeOffset FreshUntil)> FetchAsync(Uri url, int maximumBytes,
        CancellationToken token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/webp"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/jpeg"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/png"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/gif"));
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        request.Options.Set(MeteringHandler.SourceKey, _source.SourceId);
        using HttpResponseMessage response = await (_provider is null
            ? Send() : _provider.SendMediaAsync(_source, url, Send, waitForCooldown: false, token)).ConfigureAwait(false);
        if ((response.RequestMessage?.RequestUri ?? url) != url || BrowserChallengeException.IsChallenge(response))
            return (new(null, BooruPreviewFailure.Permanent), default);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            BooruPreviewFailure failure = response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                || (int)response.StatusCode >= 500 ? BooruPreviewFailure.Transient : BooruPreviewFailure.Permanent;
            return (new(null, failure), default);
        }
        DateTimeOffset freshUntil = _providerFreshness
            ? DerpibooruHttpCache.FreshUntil(response, _clock.GetUtcNow()) : DateTimeOffset.MaxValue;
        HttpContent content = response.Content;
        if (!PooledMetadataBuffer.HasIdentityEncoding(content.Headers.ContentEncoding))
            return (new(null, BooruPreviewFailure.Permanent), default);
        long? length = content.Headers.ContentLength;
        if (length <= 0) return (new(null, BooruPreviewFailure.Permanent), default);
        if (length > maximumBytes) return (new(null, BooruPreviewFailure.ByteLimit), default);

        await using Stream body = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[]? bytes = await PooledMetadataBuffer.ReadIdentityAsync(body, length, maximumBytes, token).ConfigureAwait(false);
        if (bytes == null) return (new(null, BooruPreviewFailure.ByteLimit), default);
        return LooksLikeImage(bytes) ? (new(bytes), freshUntil) : (new(null, BooruPreviewFailure.Permanent), default);

        Task<HttpResponseMessage> Send()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Interlocked.Increment(ref _requests);
            PerformanceDiagnostics.Record("booru.preview.network", value: 1);
            return _transport.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        }
    }

    /// <summary>JPEG, PNG, GIF or WebP signature; anything else never reaches an image decoder.</summary>
    public static bool LooksLikeImage(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF
        || bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })
        || bytes.Length >= 6 && (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8))
        || bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8);

    private bool HasForbiddenTransportDefaults() =>
        _transport.DefaultRequestHeaders.Authorization is not null
        || _transport.DefaultRequestHeaders.Contains("Cookie")
        || _transport.DefaultRequestHeaders.Contains("Proxy-Authorization");

    private bool TryGetCached(string key, long revision, out byte[]? bytes)
    {
        lock (_cacheSync)
        {
            if (IsCurrentAccess(revision) && _cache.TryGetValue(key, out LinkedListNode<CachedMedia>? node))
            {
                _order.Remove(node);
                if (node.Value.FreshUntil > _clock.GetUtcNow() && node.Value.Body.Read() is { } cached)
                {
                    _order.AddFirst(node);
                    bytes = cached;
                    return true;
                }
                _cache.Remove(key);
                node.Value.Body.Forget();
            }
        }
        bytes = null;
        return false;
    }

    private void Remember(string key, byte[] bytes, DateTimeOffset freshUntil, long revision, long version)
    {
        lock (_cacheSync)
        {
            if (PreviewCacheBudget is { } budget) _previewBudget = Math.Clamp(budget(), 0, MaximumPreviewCacheBytes);
            if (!IsCurrentPreview(key, revision, version) || _cache.ContainsKey(key) || bytes.Length > _previewBudget
                || freshUntil <= _clock.GetUtcNow()) return;
            BooruPreviewBodies.Handle body = PreviewBodies.Keep(bytes);
            if (body.Owner == null) return;
            _cache[key] = _order.AddFirst(new CachedMedia(key, body, freshUntil));
            TrimPreviews();
        }
    }

    private void TrimPreviews()
    {
        while (_cache.Count > MaximumCachedPreviews && _order.Last is { } last)
        {
            _order.RemoveLast();
            _cache.Remove(last.Value.Url);
            last.Value.Body.Forget();
        }
    }

    private long ClearPreviews()
    {
        long released = 0;
        foreach (CachedMedia entry in _order) released += entry.Body.Forget();
        _cache.Clear();
        _order.Clear();
        return released;
    }

    /// <summary>
    /// Idempotent. Waiting previews return null without a request; requests already in flight finish on the borrowed
    /// transport, which is not disposed here, and their bytes are not cached.
    /// </summary>
    public void Dispose()
    {
        CancellationTokenSource? playback;
        lock (_cacheSync)
        {
            if (_disposed) return;
            _disposed = true;
            _gate.Close();
            ClearPreviews();
            _failedPreviews.Clear();
            ClearSamples();
            playback = _playbackAccess;
            _playbackAccess = null;
        }
        try { playback?.Cancel(); }
        finally { playback?.Dispose(); }
    }
}
