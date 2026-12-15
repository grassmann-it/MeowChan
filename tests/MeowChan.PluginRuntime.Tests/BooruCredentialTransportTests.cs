using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

[CollectionDefinition(nameof(BooruCredentialTransportTests), DisableParallelization = true)]
public sealed class BooruCredentialTransportCollection;

[Collection(nameof(BooruCredentialTransportTests))]
public sealed class BooruCredentialTransportTests
{
    private const string Canary = "Synthetic-Trace-Canary+/%";

    [Fact]
    public async Task AccountProbeSendsExactlyOneGetWhenServerClosesBeforeStatusLine()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        var requests = new List<string>();
        Task server = ReadRequestsAsync();
        using HttpClient client = BooruCredentialTransport.Create(singleAttempt: true);
        Uri canonical = LocalUri(listener);
        using HttpRequestMessage request = new(HttpMethod.Get, canonical);
        using BooruCredentials credential = QueryCredential();
        try
        {
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                BooruCredentialTransport.SendAsync(client, request, credential, deadline.Token));
        }
        finally
        {
            await deadline.CancelAsync();
            await server;
        }

        Assert.Equal($"GET /posts.json?limit=1&api_key={Uri.EscapeDataString(Canary)} HTTP/1.1", Assert.Single(requests));
        Assert.Equal(canonical, request.RequestUri);

        async Task ReadRequestsAsync()
        {
            while (!deadline.IsCancellationRequested)
            {
                try
                {
                    using TcpClient connection = await listener.AcceptTcpClientAsync(deadline.Token);
                    using Stream stream = connection.GetStream();
                    using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
                    string? line = await reader.ReadLineAsync(deadline.Token);
                    if (line is null) continue;
                    while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 }) { }
                    requests.Add(line);
                    if (requests.Count > 1)
                        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), deadline.Token);
                    // Return EOF after the first complete GET, before any status bytes.
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return; }
            }
        }
    }

    [Fact]
    public async Task BasicCredentialsReachOnlyTheWireAndTheResponseRemainsReadable()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        Task<string[]> server = ReceiveAsync();
        using HttpClient client = BooruCredentialTransport.Create();
        using HttpRequestMessage request = new(HttpMethod.Get, LocalUri(listener));
        using BooruCredentials credential = BooruCredentials.Open(null, Encoding.UTF8.GetBytes("fixture:" + Canary))!;
        using HttpResponseMessage response = await BooruCredentialTransport.SendAsync(client, request, credential, deadline.Token);

        Assert.Equal("[]", await response.Content.ReadAsStringAsync(deadline.Token));
        Assert.Contains("Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("fixture:" + Canary)),
            await server);
        Assert.Null(request.Headers.Authorization);
        Assert.Same(request, response.RequestMessage);

        async Task<string[]> ReceiveAsync()
        {
            using TcpClient connection = await listener.AcceptTcpClientAsync(deadline.Token);
            using Stream stream = connection.GetStream();
            using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
            List<string> lines = [];
            while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } line) lines.Add(line);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n[]"u8.ToArray(), deadline.Token);
            return lines.ToArray();
        }
    }

    [Fact]
    public async Task TurningOnHttpTracingDuringConnectNeverSendsOrLogsQueryCredential()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        TaskCompletionSource connecting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using HttpClient client = BooruCredentialTransport.Create(singleAttempt: true, beforeConnect: WaitToConnectAsync);
        using HttpRequestMessage request = new(HttpMethod.Get, LocalUri(listener));
        using BooruCredentials credential = QueryCredential();
        Task<HttpResponseMessage> send = BooruCredentialTransport.SendAsync(client, request, credential, deadline.Token);
        await connecting.Task.WaitAsync(deadline.Token);
        using HttpDiagnostics diagnostics = new();
        diagnostics.Start();
        resume.SetResult();

        await Assert.ThrowsAsync<HttpRequestException>(() => send);
        using TcpClient accepted = await listener.AcceptTcpClientAsync(deadline.Token);
        using Stream incoming = accepted.GetStream();
        Assert.Equal(0, await incoming.ReadAsync(new byte[1], deadline.Token));
        Assert.NotEmpty(diagnostics.Payloads);
        Assert.DoesNotContain(diagnostics.Payloads, payload => payload.Contains(Canary, StringComparison.Ordinal)
            || payload.Contains(Uri.EscapeDataString(Canary), StringComparison.Ordinal));

        async Task WaitToConnectAsync(CancellationToken token)
        {
            connecting.SetResult();
            await resume.Task.WaitAsync(token);
        }
    }

    private static Uri LocalUri(TcpListener listener) =>
        new($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/posts.json?limit=1");

    private static BooruCredentials QueryCredential()
    {
        BooruAccountDescriptor descriptor = new(BooruAccountAccess.Required, BooruAccountScheme.Query,
            [new("key", BooruAccountFieldKind.ApiKey, "API key", true, "api_key")],
            BooruAccountOperations.Search, new Uri("https://fixture.test/account"));
        return BooruCredentials.Open(descriptor, WireCredential())!;
    }

    private static byte[] WireCredential() =>
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["key"] = Canary });

    private sealed class HttpDiagnostics : EventListener
    {
        internal ConcurrentQueue<string> Payloads { get; } = new();

        internal void Start()
        {
            foreach (EventSource source in EventSource.GetSources().Where(source => source.Name is
                BooruCredentialTransport.HttpDiagnosticsName or "System.Net.Http" or "System.Net.Sockets" or "System.Net.Security"))
                EnableEvents(source, EventLevel.Verbose, EventKeywords.All);
            Assert.True(Assert.Single(EventSource.GetSources(), source => source.Name ==
                BooruCredentialTransport.HttpDiagnosticsName).IsEnabled());
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.Payload is not null)
                foreach (object? value in eventData.Payload)
                    if (value is not null) Payloads.Enqueue(value.ToString()!);
        }
    }
}
