using System.Net;
using System.Net.Sockets;
using System.Text;
using MeowChan.Http;

namespace MeowChan.Tests;

// P-074: count handshakes, negotiated versions and DNS changes per source before any pool/HTTP2 change.
public sealed class ConnectionTelemetryTests
{
    [Fact]
    public async Task KeepAliveRequestsShareOneConnectionAndAreCountedPerHost()
    {
        await using LoopbackServer server = new(closeEachResponse: false);
        ConnectionTelemetry telemetry = new();
        using HttpClient client = Client(telemetry);
        for (int index = 0; index < 4; index++)
            Assert.Equal("ok", await client.GetStringAsync($"http://127.0.0.1:{server.Port}/{index}"));

        ConnectionTelemetry.HostSnapshot host = Assert.Single(telemetry.Snapshot());
        Assert.Equal("127.0.0.1", host.Host);
        Assert.Equal(4, host.Requests);
        Assert.Equal(server.AcceptedConnections, host.Connections);
        Assert.Equal(1, host.Connections);
        Assert.Equal(25, host.ConnectionsPer100Requests);
        Assert.Equal(4, host.Http11OrLower);
        Assert.Equal(0, host.Http2);
        Assert.Equal(0, host.AddressChanges);
    }

    [Fact]
    public async Task ClosedConnectionsCountOneHandshakeEach()
    {
        await using LoopbackServer server = new(closeEachResponse: true);
        ConnectionTelemetry telemetry = new();
        using HttpClient client = Client(telemetry);
        for (int index = 0; index < 3; index++)
            await client.GetStringAsync($"http://127.0.0.1:{server.Port}/{index}");

        ConnectionTelemetry.HostSnapshot host = Assert.Single(telemetry.Snapshot());
        Assert.Equal(3, host.Connections);
        Assert.Equal(server.AcceptedConnections, host.Connections);
        Assert.Equal(100, host.ConnectionsPer100Requests);
    }

    [Fact]
    public async Task TwoEndpointsBehindAProxyStaySeparateAndUseOnlyRealConnections()
    {
        // The loopback server answers absolute-form proxy requests for any origin.
        await using LoopbackServer proxy = new(closeEachResponse: false);
        ConnectionTelemetry telemetry = new();
        using HttpClient client = Client(telemetry, new WebProxy(new Uri($"http://127.0.0.1:{proxy.Port}/")));
        await client.GetStringAsync("http://a.example.test/1");
        await client.GetStringAsync("http://b.example.test/1");
        await client.GetStringAsync("http://a.example.test/2");

        IReadOnlyList<ConnectionTelemetry.HostSnapshot> hosts = telemetry.Snapshot();
        Assert.Equal(new[] { "a.example.test", "b.example.test" }, hosts.Select(host => host.Host));
        Assert.Equal(2, hosts[0].Requests);
        Assert.Equal(1, hosts[1].Requests);
        // A proxy connection may serve both origins; every counted connection was a real accept at the proxy.
        Assert.Equal(proxy.AcceptedConnections, hosts.Sum(host => host.Connections));
        Assert.Equal(1, hosts[0].Connections);
        Assert.All(proxy.RequestTargets, target => Assert.StartsWith("http://", target));
    }

    [Fact]
    public void ARemoteAddressChangeIsCountedPerHostOnly()
    {
        ConnectionTelemetry telemetry = new();
        telemetry.NoteConnection("a.example.test", IPAddress.Parse("192.0.2.1"));
        telemetry.NoteConnection("a.example.test", IPAddress.Parse("192.0.2.1"));
        telemetry.NoteConnection("b.example.test", IPAddress.Parse("198.51.100.7"));
        telemetry.NoteConnection("a.example.test", IPAddress.Parse("192.0.2.2"));
        telemetry.NoteConnection("a.example.test", null);

        IReadOnlyList<ConnectionTelemetry.HostSnapshot> hosts = telemetry.Snapshot();
        Assert.Equal(4, hosts[0].Connections);
        Assert.Equal(1, hosts[0].AddressChanges);
        Assert.Equal(0, hosts[1].AddressChanges);
    }

    [Fact]
    public void VersionsAndHostCountAreBounded()
    {
        ConnectionTelemetry telemetry = new(maximumHosts: 2);
        telemetry.NoteResponse("a", HttpVersion.Version20);
        telemetry.NoteResponse("b", HttpVersion.Version30);
        telemetry.NoteResponse("c", HttpVersion.Version11);
        telemetry.NoteResponse(null, HttpVersion.Version10);

        IReadOnlyList<ConnectionTelemetry.HostSnapshot> hosts = telemetry.Snapshot();
        Assert.Equal(3, hosts.Count);
        Assert.Equal(1, hosts.Single(host => host.Host == "a").Http2);
        Assert.Equal(1, hosts.Single(host => host.Host == "b").Http3);
        Assert.Equal(2, hosts.Single(host => host.Host == ConnectionTelemetry.OtherKey).Http11OrLower);
    }

    [Fact]
    public void ProviderTransportUsesTheSharedPoolAgeAndInjectedTelemetry()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), ProviderHttpClientFactory.PooledConnectionLifetime);
        ConnectionTelemetry telemetry = new();
        using HttpClient transport = ProviderHttpClientFactory.CreateTransport(new SourceRegistry(8), telemetry);
        Assert.Empty(telemetry.Snapshot());
    }

    [Fact]
    public async Task ActualDefaultClientReusesTheLoopbackConnection()
    {
        await using LoopbackServer server = new(closeEachResponse: false);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        HttpClient client = ProviderHttpClientFactory.GetDefaultClient("connection-reuse-test");
        for (int index = 0; index < 4; index++)
            Assert.Equal("ok", await client.GetStringAsync($"http://127.0.0.1:{server.Port}/{index}", deadline.Token));

        Assert.Equal(4, server.RequestTargets.Count);
        Assert.Equal(1, server.AcceptedConnections);
    }

    private static HttpClient Client(ConnectionTelemetry telemetry, IWebProxy? proxy = null)
    {
        SocketsHttpHandler? handler = new() { AllowAutoRedirect = false, UseProxy = proxy is not null, Proxy = proxy };
        HttpMessageHandler? counter = null;
        try
        {
            counter = telemetry.Instrument(handler);
            handler = null;
            HttpClient client = new(counter, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
            counter = null;
            return client;
        }
        finally
        {
            counter?.Dispose();
            handler?.Dispose();
        }
    }

    private sealed class LoopbackServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accepting;
        private readonly bool _close;
        private int _accepted;
        private readonly List<string> _targets = new();

        internal LoopbackServer(bool closeEachResponse)
        {
            _close = closeEachResponse;
            _listener.Start();
            _accepting = AcceptAsync();
        }

        internal int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        internal int AcceptedConnections => Volatile.Read(ref _accepted);
        internal IReadOnlyList<string> RequestTargets { get { lock (_targets) return _targets.ToArray(); } }

        private async Task AcceptAsync()
        {
            List<Task> connections = new();
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _accepted);
                    connections.Add(ServeAsync(client));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
            await Task.WhenAll(connections);
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    byte[] buffer = new byte[8192];
                    StringBuilder pending = new();
                    while (!_stop.IsCancellationRequested)
                    {
                        int read = await stream.ReadAsync(buffer, _stop.Token);
                        if (read == 0) return;
                        pending.Append(Encoding.ASCII.GetString(buffer, 0, read));
                        string text = pending.ToString();
                        int end;
                        while ((end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal)) >= 0)
                        {
                            string requestLine = text[..text.IndexOf("\r\n", StringComparison.Ordinal)];
                            lock (_targets) _targets.Add(requestLine.Split(' ')[1]);
                            text = text[(end + 4)..];
                            string headers = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nContent-Type: text/plain\r\n"
                                + (_close ? "Connection: close\r\n" : "") + "\r\n";
                            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers + "ok"), _stop.Token);
                            if (_close) return;
                        }
                        pending.Clear().Append(text);
                    }
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (SocketException) { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Dispose();
            await _accepting;
            _stop.Dispose();
        }
    }
}
