using MeowChan.TestSupport;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

/// <summary>
/// B5 end-to-end with the real Danbooru plugin in the real worker process against a loopback stub
/// (same preconditions as <see cref="BooruRealWorkerTests"/>: plugin and worker are built in the test configuration by project references).
/// A manual clock controls the 1 s host pacing while requests cross a real TCP connection on 127.0.0.1.
/// </summary>
public sealed class BooruWatcherRealWorkerTests
{
    [Fact]
    public async Task RealPluginWatcherBaselineThenNewPostIsPacedAndAdmittedOnce()
    {
        string root = FindRoot();
        string pluginPath = BuiltTestBinaries.LibraryOf(Path.Combine("plugins", "Official", "Danbooru"), "MeowChan.Plugin.Danbooru");
        string workerPath = BuiltTestBinaries.WorkerAssembly();
        Assert.True(File.Exists(pluginPath), "Build the Danbooru plugin in the test configuration.");
        Assert.True(File.Exists(workerPath), "Build the plugin worker in the test configuration.");

        // The complete post with a separate sample (id 1001), whatever its position in the fixture.
        JsonObject template = (JsonObject)JsonNode.Parse(File.ReadAllText(
            Path.Combine(root, "tests/MeowChan.OfficialPlugins.Tests/Fixtures/danbooru/search-normal.json")))!.AsArray()
            .Single(post => (long)post!["id"]! == 1001)!;
        List<long> ids = [100, 99];
        object idsGate = new();
        ManualClock clock = new();
        TimeSpan interval = TimeSpan.FromSeconds(1);
        await using Loopback server = new(clock, target =>
        {
            // Danbooru semantics: page=<n> counts pages from the newest post, page=b<id> lists the posts below <id>.
            Dictionary<string, string> query = target[(target.IndexOf('?') + 1)..].Split('&')
                .Select(part => part.Split('=', 2)).ToDictionary(part => part[0], part => part[1]);
            int limit = int.Parse(query["limit"]);
            string pageValue = query["page"];
            JsonArray page = new();
            lock (idsGate)
                foreach (long id in (pageValue.StartsWith('b')
                             ? ids.Where(value => value < long.Parse(pageValue[1..])).OrderByDescending(value => value)
                             : ids.OrderByDescending(value => value).Skip((int.Parse(pageValue) - 1) * limit)).Take(limit))
                {
                    JsonObject post = (JsonObject)template.DeepClone();
                    post["id"] = id;
                    page.Add(post);
                }
            return page.ToJsonString();
        });
        using Rewriting rewriting = new(server.Port);
        using HttpClient transport = new(rewriting, disposeHandler: false);
        SourceDescription source = new("danbooru", "Danbooru", new("https://danbooru.donmai.us/"),
            SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews, [],
            [new("danbooru.donmai.us", HttpHostPurpose.Metadata), new("cdn.donmai.us", HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia)],
            new("1", []), PostOrderKind.DecimalPostId);
        using BooruHostHttp booruHttp = new(transport, new RequestPolicyState(clock), [source], productVersion: "1.1.0");
        BooruHostServices services = new(new NoInner(), booruHttp);
        string workspace = Path.Combine(Path.GetTempPath(), "meowchan-b5-real-" + Guid.NewGuid().ToString("N"));
        string profile = Path.Combine(workspace, "profile");
        Directory.CreateDirectory(profile);
        try
        {
            await using PluginWorkerManager manager = new();
            PluginConfiguration configuration = new("config1", new("1", []), new Dictionary<string, SettingsSnapshot> { ["danbooru"] = new("1", []), ["aibooru"] = new("1", []) });
            await using IPluginWorkerClient worker = await manager.StartAsync(
                new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "/usr/share/dotnet/dotnet", [workerPath], workspace),
                new PluginArtifact("compile1", "build1", pluginPath, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pluginPath))),
                    SdkContract.Version, "compiler1", [], null),
                configuration, services);
            using ProfileLease lease = ProfileLease.Acquire(profile);
            BooruCatalogStore catalog = new(lease.ProfileDirectory, lease);
            catalog.Read();
            lease.Admission.CompleteStartup();
            BooruWatcherSchedulerHostTests.RecordingAdmission admission = new();
            BooruWatcherSearchPort port = new(new BooruSearchService(services), services,
                _ => Task.FromResult<IPluginWorkerClient?>(worker), clock);
            await using DanbooruWatcherScheduler scheduler = new(catalog, port, admission, clock,
                new DanbooruWatcherSchedulerOptions { Interval = interval, CheckStartSpacing = TimeSpan.Zero });
            using CancellationTokenSource guard = new(TimeSpan.FromSeconds(30));
            scheduler.Load();
            string watcher = scheduler.AddWatcher("cat_ears").Watcher!.WatcherId;

            DanbooruWatcherCheckSummary baseline = Assert.IsType<DanbooruWatcherCheckSummary>(
                await scheduler.RunNextAsync(guard.Token).WaitAsync(guard.Token));
            Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, baseline.Kind);
            lock (idsGate) ids.Add(101);
            Assert.Null(await scheduler.RunNextAsync(guard.Token));
            clock.Advance(interval);
            DanbooruWatcherCheckSummary check = Assert.IsType<DanbooruWatcherCheckSummary>(
                await scheduler.RunNextAsync(guard.Token).WaitAsync(guard.Token));
            Assert.Equal(DanbooruWatcherCheckKind.Completed, check.Kind);
            Assert.Equal(1, check.Queued);
            Assert.Equal(1, admission.PerPost["101"]);
            Assert.Single(admission.PerPost);
            Assert.Equal("101", catalog.Read().Watchers.Single(w => w.WatcherId == watcher).HighWaterMark);

            // More new posts than one page: the real plugin continues with a before-id page through the real
            // worker, the host allowlist and the bounded transport.
            lock (idsGate) ids.AddRange(Enumerable.Range(102, 24).Select(value => (long)value));
            clock.Advance(interval);
            Task<DanbooruWatcherCheckSummary?> pending = scheduler.RunNextAsync(guard.Token);
            // Observe the cursor page's pacing timer before advancing to its exact deadline.
            await clock.WaitForTimerAsync(interval, tolerance: TimeSpan.Zero);
            TimeSpan tick = TimeSpan.FromTicks(1);
            clock.Advance(interval - tick);
            Assert.False(pending.IsCompleted);
            Assert.Equal(3, server.Requests.Count);
            clock.Advance(tick);
            DanbooruWatcherCheckSummary catchUp = Assert.IsType<DanbooruWatcherCheckSummary>(await pending.WaitAsync(guard.Token));
            Assert.Equal(DanbooruWatcherCheckKind.Completed, catchUp.Kind);
            Assert.Equal(2, catchUp.PagesRead);
            Assert.Equal(24, catchUp.Queued);
            Assert.Equal(25, admission.PerPost.Count);
            Assert.All(admission.PerPost.Values, count => Assert.Equal(1, count));
            Assert.Equal("125", catalog.Read().Watchers.Single(w => w.WatcherId == watcher).HighWaterMark);

            IReadOnlyList<Request> requests = server.Requests;
            Assert.Equal(4, requests.Count);
            Assert.Equal(["/posts.json?tags=cat_ears&page=1&limit=20", "/posts.json?tags=cat_ears&page=1&limit=20",
                "/posts.json?tags=cat_ears&page=1&limit=20", "/posts.json?tags=cat_ears&page=b106&limit=20"],
                requests.Select(request => request.Target).ToArray());
            Assert.All(requests, request =>
            {
                Assert.Equal("MeowChan/1.1.0 (+https://github.com/grassmann-it/MeowChan)", request.Headers["user-agent"]);
                Assert.False(request.Headers.ContainsKey("authorization"));
                Assert.False(request.Headers.ContainsKey("cookie"));
            });
            for (int index = 1; index < requests.Count; index++)
                Assert.Equal(interval, requests[index].At - requests[index - 1].At);
        }
        finally
        {
            try { Directory.Delete(workspace, recursive: true); } catch (IOException) { }
        }
    }

    private static string FindRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MeowChan.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root missing.");
    }

    private sealed class NoInner : IPluginHostServices
    {
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Booru metadata must not reach the ordinary host path.");
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken)
            => throw new InvalidOperationException();
    }

    private sealed class Rewriting(int port) : HttpMessageHandler
    {
        private readonly HttpClient _client = new(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None });
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri original = request.RequestUri!;
            using HttpRequestMessage forwarded = new(request.Method, new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", port)
            { Path = original.AbsolutePath, Query = original.Query }.Uri);
            foreach ((string name, IEnumerable<string> values) in request.Headers) forwarded.Headers.TryAddWithoutValidation(name, values);
            HttpResponseMessage response = await _client.SendAsync(forwarded, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.RequestMessage = request;
            return response;
        }
        protected override void Dispose(bool disposing) { if (disposing) _client.Dispose(); base.Dispose(disposing); }
    }

    private sealed record Request(string Target, Dictionary<string, string> Headers, DateTimeOffset At);

    /// <summary>Minimal HTTP/1.1 loopback server answering every request with a JSON body.</summary>
    private sealed class Loopback : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _lifetime = new();
        private readonly Func<string, string> _body;
        private readonly TimeProvider _clock;
        private readonly object _gate = new();
        private readonly List<Request> _requests = new();
        private readonly Task _loop;

        internal Loopback(TimeProvider clock, Func<string, string> body)
        {
            _clock = clock;
            _body = body;
            _listener.Start();
            _loop = RunAsync();
        }

        internal int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        internal IReadOnlyList<Request> Requests { get { lock (_gate) return _requests.ToArray(); } }

        private async Task RunAsync()
        {
            try
            {
                while (!_lifetime.IsCancellationRequested)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync(_lifetime.Token);
                    _ = HandleAsync(client);
                }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (_lifetime.IsCancellationRequested) { }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            using (NetworkStream stream = client.GetStream())
            using (StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true))
            {
                string? line = await reader.ReadLineAsync(_lifetime.Token);
                if (line is null) return;
                DateTimeOffset at = _clock.GetUtcNow();
                string target = line.Split(' ', 3) is { Length: >= 2 } parts ? parts[1] : string.Empty;
                Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
                while ((line = await reader.ReadLineAsync(_lifetime.Token)) is { Length: > 0 })
                {
                    int colon = line.IndexOf(':');
                    if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                }
                lock (_gate) _requests.Add(new Request(target, headers, at));
                byte[] body = Encoding.UTF8.GetBytes(_body(target));
                byte[] head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, _lifetime.Token);
                await stream.WriteAsync(body, _lifetime.Token);
                await stream.FlushAsync(_lifetime.Token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _lifetime.Cancel();
            _listener.Dispose();
            try { await _loop; } catch (OperationCanceledException) { }
            _lifetime.Dispose();
        }
    }
}
