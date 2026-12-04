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
    // Keep established connections on a bounded lifetime so long sessions observe DNS changes.
    private static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(10);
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
        RequestPolicyHandler? handler = null;
        HttpClient? client = null;
        try
        {
            handler = new RequestPolicyHandler(transport, source, policy ?? SharedPolicy, logger);
            client = new HttpClient(handler, disposeHandler: true);
            handler = null;
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MeowChan");
            HttpClient result = client;
            client = null;
            return result;
        }
        finally
        {
            client?.Dispose();
            handler?.Dispose();
        }
    }

    private static HttpClient CreateTransport() => CreateTransport(TransferMeter.Shared);

    /// <summary>Creates the default transport with caller-owned lifetime and isolated counter storage.</summary>
    internal static HttpClient CreateTransport(SourceRegistry registry, ConnectionTelemetry? telemetry = null)
        => CreateTransport(registry, telemetry ?? ConnectionTelemetry.Shared,
            DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli, useCookies: true);

    // Plugin metadata bounds its own decoding and meters the visible wire bytes.
    internal static HttpClient CreatePluginTransport() =>
        CreateTransport(TransferMeter.Shared, ConnectionTelemetry.Shared, DecompressionMethods.None, useCookies: false);

    private static HttpClient CreateTransport(SourceRegistry registry, ConnectionTelemetry telemetry,
        DecompressionMethods decompression, bool useCookies)
    {
        ArgumentNullException.ThrowIfNull(registry);
        SocketsHttpHandler? socket = null;
        HttpMessageHandler? counted = null;
        MeteringHandler? metering = null;
        HttpClient? client = null;
        try
        {
            socket = new SocketsHttpHandler();
            socket.AllowAutoRedirect = false;
            socket.UseCookies = useCookies;
            socket.AutomaticDecompression = decompression;
            socket.PooledConnectionLifetime = PooledConnectionLifetime;
            counted = telemetry.Instrument(socket);
            socket = null;
            metering = new MeteringHandler(counted, registry);
            counted = null;
            client = new HttpClient(metering, disposeHandler: true);
            metering = null;
            client.Timeout = Timeout.InfiniteTimeSpan;
            HttpClient result = client;
            client = null;
            return result;
        }
        finally
        {
            client?.Dispose();
            metering?.Dispose();
            counted?.Dispose();
            socket?.Dispose();
        }
    }
}
