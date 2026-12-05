using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.OfficialSources.FourChan;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace MeowChan.SourceAdapter.Tests;

public sealed class ValidatorRestartTests(ITestOutputHelper output)
{
    [Fact]
    public async Task LegacyProfileUpgradesAndAll148WatchesRevalidateAfterColdRestart()
    {
        const int watches = 148;
        using SourceAdapterTests.TemporaryProfile profile = new();
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
            using SqliteConnection connection = new(new SqliteConnectionStringBuilder
                { DataSource = catalog.DatabasePath, Pooling = false }.ToString());
            connection.Open();
            using SqliteCommand drop = connection.CreateCommand();
            drop.CommandText = "DROP TABLE archive_watch_validators";
            drop.ExecuteNonQuery(); // Same archive format as before the additive table.
        }

        Assert.Equal((watches, 0), await CheckProfileAsync(firstRun: true));
        Assert.Equal((0, watches), await CheckProfileAsync(firstRun: false));

        async Task<(int Ok, int Unchanged)> CheckProfileAsync(bool firstRun)
        {
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            await using ThreadContentRuntime content = new(profile.Path, lease);
            await content.InitializeAsync();
            Clock clock = new();
            using ConditionalTransport handler = new();
            using HttpClient client = new(handler, disposeHandler: false);
            FourChanPlugin plugin = new();
            var description = plugin.Describe();
            using PluginHostHttp host = new(client, new RequestPolicyState(clock), description.Sources);
            await using SourceAdapterTests.TestWorker worker = new((request, operation, token) => plugin.ReadThreadAsync(request,
                new PluginCallContext(null!, new OperationHttp(host, operation), null!, null!, null!), token));
            using PluginSourceImageBoard provider = new(description, "4chan", _ => Task.FromResult<IPluginWorkerClient>(worker));
            await using DownloadQueue scheduled = new(1, 1 << 20);
            await scheduled.SetPausedAsync(true);
            await using Registry registry = new([provider], scheduled, Path.Combine(profile.Path, "media"), TimeSpan.FromHours(1), 3600,
                new SessionStore(profile.Path, lease), contentRuntime: content, workStore: new WorkStateStore(profile.Path, lease));
            await registry.StartAsync(lease);

            if (firstRun)
                for (int id = 1000; id < 1000 + watches; id++)
                    Assert.Equal(AdmissionStatus.Added, (await registry.AddAsync($"https://boards.4chan.org/g/thread/{id}")).Status);

            Assert.Equal(watches, registry.Threads.Count);
            await using DownloadQueue manual = new(1, 1 << 20, timeProvider: clock);
            try
            {
                foreach (IThread thread in registry.Threads)
                {
                    clock.Advance();
                    await thread.checkThreadAsync(manual);
                    Assert.Equal("Captured title", thread.Title);
                }
            }
            finally { await manual.StopAllAsync(); }

            output.WriteLine($"{(firstRun ? "Legacy profile" : "Cold restart")}: {handler.Ok} HTTP 200, {handler.Unchanged} HTTP 304");
            return (handler.Ok, handler.Unchanged);
        }
    }

    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_ticks);
        internal void Advance() => _ticks += TimeSpan.FromSeconds(15).Ticks;
    }

    private sealed class OperationHttp(PluginHostHttp http, PluginOperationContext operation) : IHostHttp
    {
        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
            => http.SendAsync(request, operation, cancellationToken);
    }

    private sealed class ConditionalTransport : HttpMessageHandler
    {
        private static readonly DateTimeOffset Modified = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        internal int Ok { get; private set; }
        internal int Unchanged { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("a.4cdn.org", request.RequestUri!.Host);
            string id = Path.GetFileNameWithoutExtension(request.RequestUri.AbsolutePath);
            Assert.True(int.TryParse(id, CultureInfo.InvariantCulture, out _));
            EntityTagHeaderValue tag = new($"\"thread-{id}\"", isWeak: true);
            if (request.Headers.IfNoneMatch.Count != 0 || request.Headers.IfModifiedSince != null)
            {
                Assert.Equal(tag, Assert.Single(request.Headers.IfNoneMatch));
                Assert.Equal(Modified, request.Headers.IfModifiedSince);
                Unchanged++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            }

            Ok++;
            HttpResponseMessage response = new(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"posts\":[{\"no\":" + id + ",\"sub\":\"Captured title\",\"com\":\"opening post\"}]}")
            };
            response.Headers.ETag = tag;
            response.Content.Headers.LastModified = Modified;
            return Task.FromResult(response);
        }
    }
}
