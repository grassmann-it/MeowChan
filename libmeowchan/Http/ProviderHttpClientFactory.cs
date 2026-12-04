using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using Serilog;

namespace MeowChan.Http;

/// <summary>Long-lived provider clients sharing admission and cooldown across all default providers.</summary>
public static class ProviderHttpClientFactory
{
    private static readonly RequestPolicyState SharedPolicy = new RequestPolicyState();
    private static readonly HttpClient DefaultTransport = CreateTransport();
    // Logger identity is local to its consumer, while transport admission stays shared.
    // Weak ownership avoids retaining a finished host through its diagnostic logger.
    private static readonly ConditionalWeakTable<ILogger, ConcurrentDictionary<string, Lazy<HttpClient>>> Clients = new();

    /// <summary>Returns a process-owned client. Callers must not dispose or mutate it.</summary>
    public static HttpClient GetDefaultClient(string source, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ILogger assignedLogger = logger ?? Serilog.Core.Logger.None;
        ConcurrentDictionary<string, Lazy<HttpClient>> providerClients = Clients.GetValue(assignedLogger,
            static _ => new ConcurrentDictionary<string, Lazy<HttpClient>>(StringComparer.Ordinal));
        return providerClients.GetOrAdd(source, name => new Lazy<HttpClient>(
            () => CreatePolicyClient(DefaultTransport, name, SharedPolicy, assignedLogger))).Value;
    }

    /// <summary>
    /// Wraps a borrowed transport without modifying or disposing it. The caller owns the returned client.
    /// The transport must honor cancellation and disable its own automatic redirects and retries.
    /// Pass the same policy state to clients whose request limits and cooldowns must be shared.
    /// </summary>
    public static HttpClient CreatePolicyClient(HttpClient transport, string source, RequestPolicyState? policy = null, ILogger? logger = null)
    {
        HttpClient client = new HttpClient(new RequestPolicyHandler(transport, source, policy ?? SharedPolicy, logger))
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MeowChan");
        return client;
    }

    /// <summary>
    /// Upper age of a pooled connection, so a long session observes DNS changes. Shared by the provider and plugin
    /// transports; idle connections keep the runtime default. Pool/HTTP2 changes wait for P-074 telemetry.
    /// </summary>
    internal static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(10);

    private static HttpClient CreateTransport() => CreateTransport(TransferMeter.Shared);

    /// <summary>Creates the default transport with caller-owned lifetime and isolated counter storage.</summary>
    internal static HttpClient CreateTransport(SourceRegistry registry, ConnectionTelemetry? telemetry = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        SocketsHttpHandler handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = PooledConnectionLifetime
        };
        HttpMessageHandler counted = (telemetry ?? ConnectionTelemetry.Shared).Instrument(handler);
        return new HttpClient(new MeteringHandler(counted, registry)) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
