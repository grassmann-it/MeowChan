using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Http;

/// <summary>
/// P-074 measurement before any pool or protocol change: per request host, new transport connections (one TCP
/// connect, and for HTTPS one TLS handshake, each), remote address changes between connections (DNS rotation),
/// requests and negotiated HTTP versions. It only counts; requests, proxy selection, authentication scope and
/// deadlines stay with the existing handlers.
/// </summary>
/// <remarks>
/// The key is the host of the request that opened the connection, so sources stay separate behind a proxy. A
/// proxy may share one connection between origins; such reuse appears as requests without a new connection. Behind
/// a proxy the observed remote address is the proxy's, so an origin DNS change is not visible there.
/// </remarks>
internal sealed class ConnectionTelemetry(int maximumHosts = 256)
{
    internal const string OtherKey = "*";
    internal static ConnectionTelemetry Shared { get; } = new();

    private readonly ConcurrentDictionary<string, HostCounters> _hosts = new(StringComparer.OrdinalIgnoreCase);

    internal sealed class HostCounters
    {
        public long Requests, Connections, AddressChanges, Http11OrLower, Http2, Http3;
        internal readonly object Gate = new();
        internal IPAddress? LastAddress;
    }

    internal readonly record struct HostSnapshot(string Host, long Requests, long Connections, long AddressChanges,
        long Http11OrLower, long Http2, long Http3)
    {
        /// <summary>The measurement criterion of P-074: new connections (handshakes) per 100 requests.</summary>
        public double ConnectionsPer100Requests => Requests == 0 ? 0 : Connections * 100.0 / Requests;
    }

    private HostCounters For(string? host)
    {
        string key = string.IsNullOrWhiteSpace(host) ? OtherKey : host;
        if (_hosts.TryGetValue(key, out HostCounters? existing)) return existing;
        if (_hosts.Count >= maximumHosts) key = OtherKey;
        return _hosts.GetOrAdd(key, static _ => new HostCounters());
    }

    internal void NoteConnection(string? host, IPAddress? remote)
    {
        HostCounters counters = For(host);
        Interlocked.Increment(ref counters.Connections);
        if (remote is null) return;
        lock (counters.Gate)
        {
            if (counters.LastAddress is not null && !counters.LastAddress.Equals(remote))
                Interlocked.Increment(ref counters.AddressChanges);
            counters.LastAddress = remote;
        }
    }

    internal void NoteResponse(string? host, Version version)
    {
        HostCounters counters = For(host);
        Interlocked.Increment(ref counters.Requests);
        if (version.Major >= 3) Interlocked.Increment(ref counters.Http3);
        else if (version.Major == 2) Interlocked.Increment(ref counters.Http2);
        else Interlocked.Increment(ref counters.Http11OrLower);
    }

    internal IReadOnlyList<HostSnapshot> Snapshot() => _hosts
        .Select(pair => new HostSnapshot(pair.Key, Volatile.Read(ref pair.Value.Requests), Volatile.Read(ref pair.Value.Connections),
            Volatile.Read(ref pair.Value.AddressChanges), Volatile.Read(ref pair.Value.Http11OrLower),
            Volatile.Read(ref pair.Value.Http2), Volatile.Read(ref pair.Value.Http3)))
        .OrderBy(snapshot => snapshot.Host, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>
    /// Installs the counting connect callback on <paramref name="handler"/> and returns the response counter
    /// wrapping it. The callback performs the same TCP connect as the default handler.
    /// </summary>
    internal HttpMessageHandler Instrument(SocketsHttpHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        handler.ConnectCallback = ConnectAsync;
        return new ResponseCounter(handler, this);
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        Socket? socket = null;
        try
        {
            socket = Socket.OSSupportsIPv6
                ? new Socket(SocketType.Stream, ProtocolType.Tcp)
                : new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.NoDelay = true;
            await socket.ConnectAsync(context.DnsEndPoint, cancellationToken).ConfigureAwait(false);
            IPAddress? remote = (socket.RemoteEndPoint as IPEndPoint)?.Address;
            if (remote is { IsIPv4MappedToIPv6: true }) remote = remote.MapToIPv4();
            NoteConnection(context.InitialRequestMessage.RequestUri?.IdnHost ?? context.DnsEndPoint.Host, remote);
            NetworkStream stream = new(socket, ownsSocket: true);
            socket = null;
            return stream;
        }
        finally { socket?.Dispose(); }
    }

    private sealed class ResponseCounter(HttpMessageHandler inner, ConnectionTelemetry telemetry) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            telemetry.NoteResponse(request.RequestUri?.IdnHost, response.Version);
            return response;
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = base.Send(request, cancellationToken);
            telemetry.NoteResponse(request.RequestUri?.IdnHost, response.Version);
            return response;
        }
    }
}
