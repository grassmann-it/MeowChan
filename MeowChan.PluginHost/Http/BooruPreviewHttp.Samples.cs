using MeowChan.Http;

namespace MeowChan.PluginHost.Http;

/// <summary>Result of a gallery sample request, including whether its response deadline expired.</summary>
internal readonly record struct BooruSampleResult(byte[]? Bytes, bool TimedOut = false);

/// <summary>
/// The reduced-size version (sample) of a post, for the gallery. It is the same bounded path as the thumbnails (declared preview
/// host, GET, no redirects, identity encoding, image signature, the same request gate of <see cref="MaximumConcurrentRequests"/>), with two
/// differences the caller sets: the largest body it accepts and how many bytes of samples are kept in memory. Both come from settings, so the
/// 1 MiB thumbnail limit stays what it was. A user action asks for exactly one sample at a time; nothing here fetches a page ahead.
/// A sample takes the next free request slot ahead of queued thumbnails, and concurrent requests for the same sample share one GET.
/// </summary>
public sealed partial class BooruPreviewHttp
{
    /// <summary>The response deadline of a sample (it is larger than a thumbnail).</summary>
    public static readonly TimeSpan SampleResponseTimeout = TimeSpan.FromSeconds(60);

    private sealed record CachedSample(string Url, byte[] Bytes, DateTimeOffset FreshUntil);
    private readonly Dictionary<string, LinkedListNode<CachedSample>> _samples = new(StringComparer.Ordinal);
    private readonly LinkedList<CachedSample> _sampleOrder = new();
    private long _sampleBytes;
    private long _sampleBudget;

    /// <summary>Total bytes of the samples kept in memory right now (diagnostics and tests).</summary>
    public long CachedSampleBytes { get { lock (_cacheSync) return _sampleBytes; } }

    /// <summary>
    /// The sample bytes, or null when the URL is not allowed, the body is larger than <paramref name="maximumBytes"/> or the provider did not
    /// deliver an image. A kept sample is returned without a request. Only the caller's cancellation is thrown.
    /// </summary>
    /// <param name="maximumBytes">The largest body accepted (declared or streamed).</param>
    /// <param name="cacheBytes">How many bytes of samples may be kept; a sample larger than this is shown but not kept.</param>
    public async Task<byte[]?> LoadSampleAsync(Uri? url, int maximumBytes, long cacheBytes, CancellationToken cancellationToken = default)
    {
        long revision = AccessRevision;
        BooruSampleResult result = await LoadSampleAsync(url, maximumBytes, cacheBytes, SampleResponseTimeout, revision,
            cancellationToken).ConfigureAwait(false);
        lock (_cacheSync)
            return IsCurrentAccess(revision) ? result.Bytes : null;
    }

    /// <summary>Loads a gallery sample with the caller's response deadline.</summary>
    internal async Task<BooruSampleResult> LoadSampleAsync(Uri? url, int maximumBytes, long cacheBytes, TimeSpan responseTimeout,
        CancellationToken cancellationToken)
    {
        long revision = AccessRevision;
        BooruSampleResult result = await LoadSampleAsync(url, maximumBytes, cacheBytes, responseTimeout, revision,
            cancellationToken).ConfigureAwait(false);
        lock (_cacheSync)
            return IsCurrentAccess(revision) ? result : default;
    }

    private Task<BooruSampleResult> LoadSampleAsync(Uri? url, int maximumBytes, long cacheBytes, TimeSpan responseTimeout,
        long revision, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? key = _disposed || maximumBytes <= 0 || !IsAllowed(url) || HasForbiddenTransportDefaults() ? null : url!.AbsoluteUri;
        if (TryGetSample(key, maximumBytes, cacheBytes, revision, out byte[]? kept)) return Task.FromResult(new BooruSampleResult(kept));
        if (key is null) return Task.FromResult(default(BooruSampleResult));

        return JoinSampleAsync(url!, key, maximumBytes, responseTimeout, revision, cancellationToken);
    }

    private async Task<BooruSampleResult> JoinSampleAsync(Uri url, string key, int maximumBytes, TimeSpan responseTimeout,
        long revision, CancellationToken cancellationToken)
    {
        object? result = await JoinAsync("s\0" + revision + "\0" + maximumBytes + "\0" + key, revision, cancellationToken,
            token => FetchSampleAsync(url, key, maximumBytes, responseTimeout, revision, token)).ConfigureAwait(false);
        return result is BooruSampleResult sample ? sample : default;
    }

    private async Task<object?> FetchSampleAsync(Uri url, string key, int maximumBytes, TimeSpan responseTimeout, long revision,
        CancellationToken token)
    {
        if (!await _gate.WaitAsync(highPriority: true, token).ConfigureAwait(false)) return null;
        try
        {
            if (_disposed || revision != AccessRevision) return null;
            if (TryGetSample(key, maximumBytes, cacheBytes: null, revision, out byte[]? kept)) return new BooruSampleResult(kept);
            using CancellationTokenSource deadline = new(responseTimeout, _clock);
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                var (preview, freshUntil) = await FetchAsync(url, maximumBytes, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                if (preview.Bytes is { } bytes) RememberSample(key, bytes, freshUntil, revision);
                return new BooruSampleResult(preview.Bytes);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return new BooruSampleResult(null, TimedOut: deadline.IsCancellationRequested);
            }
        }
        catch (RequestPolicyDeferredException) { return null; }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException
            or InvalidOperationException or ObjectDisposedException) { return null; }
        finally { _gate.Release(); }
    }

    private bool TryGetSample(string? key, int maximumBytes, long? cacheBytes, long revision, out byte[]? bytes)
    {
        lock (_cacheSync)
        {
            bytes = null;
            if (!IsCurrentAccess(revision)) return false;
            if (cacheBytes is { } budget) _sampleBudget = Math.Max(0, budget);
            bool found = false;
            if (key != null && _samples.TryGetValue(key, out var node))
            {
                found = node.Value.FreshUntil > _clock.GetUtcNow();
                if (!found)
                {
                    _sampleOrder.Remove(node);
                    _samples.Remove(key);
                    _sampleBytes -= node.Value.Bytes.Length;
                }
                else if (node.Value.Bytes.Length <= maximumBytes)
                {
                    bytes = node.Value.Bytes;
                    _sampleOrder.Remove(node);
                    _sampleOrder.AddFirst(node);
                }
            }
            TrimSamples();
            return found;
        }
    }

    private void RememberSample(string key, byte[] bytes, DateTimeOffset freshUntil, long revision)
    {
        lock (_cacheSync)
        {
            if (_disposed || revision != AccessRevision || _samples.ContainsKey(key) || bytes.Length > _sampleBudget || freshUntil <= _clock.GetUtcNow()) return;
            _samples[key] = _sampleOrder.AddFirst(new CachedSample(key, bytes, freshUntil));
            _sampleBytes += bytes.Length;
            TrimSamples();
        }
    }

    private void TrimSamples()
    {
        while (_sampleBytes > _sampleBudget && _sampleOrder.Last is { } last)
        {
            _sampleOrder.RemoveLast();
            _samples.Remove(last.Value.Url);
            _sampleBytes -= last.Value.Bytes.Length;
        }
    }

    // Both callers already hold _cacheSync so the two caches retire with the same revision.
    private void ClearSamples()
    {
        _samples.Clear();
        _sampleOrder.Clear();
        _sampleBytes = 0;
    }
}
