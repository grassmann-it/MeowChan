using System.ComponentModel;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;
using MeowChan.Rules;

namespace MeowChan.SourceAdapter.Tests;

// P-038: a check rejected before its retry deadline repeats the local media pre-round only when its inputs
// (media, rules, target, generation, local evidence) changed. Due checks always run it.
// Real Registry -> PluginSourceThread; only the worker result is synthetic. Internals are observed by reflection.
[Collection("PerformanceDiagnostics")]
public sealed class WarmWatchAdmissionTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private const string Url = "https://boards.4chan.org/g/thread/123";
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public async Task EarlyRejectedChecksSkipIdenticalLocalRoundAndRerunAfterRuleChange()
    {
        await using Fixture f = await Fixture.OpenAsync();
        BaseThread thread = await f.AddAndSettleAsync();
        DownloadQueue queue = Assert.Single(f.Queues);

        // Due: the pre-round runs, then the worker defers the source for an hour.
        int rounds = LocalRounds(thread);
        await AssertDeferredAsync(thread.checkThreadAsync(queue));
        Assert.Equal(rounds + 1, LocalRounds(thread));
        Assert.Equal(2, f.Reads);

        // Early, unchanged: neither the worker nor the local selection runs again.
        await AssertDeferredAsync(thread.checkThreadAsync(queue));
        await AssertDeferredAsync(thread.checkThreadAsync(queue));
        Assert.Equal(rounds + 1, LocalRounds(thread));
        Assert.Equal(2, f.Reads);

        // A rule change is a new selection input: exactly one local round, still without a source read.
        await f.Content.Rules.SaveAsync([new MediaRule(MediaRuleScope.Global, sizeLimit: MediaSizeLimit.Unlimited)]).WaitAsync(Deadline);
        await AssertDeferredAsync(thread.checkThreadAsync(queue));
        Assert.Equal(rounds + 2, LocalRounds(thread));
        await AssertDeferredAsync(thread.checkThreadAsync(queue));
        Assert.Equal(rounds + 2, LocalRounds(thread));
        Assert.Equal(2, f.Reads);
    }

    [Fact]
    public async Task LostLocalEvidenceRerunsThePreRoundWithoutANewResponse()
    {
        await using Fixture f = await Fixture.OpenAsync();
        BaseThread thread = await f.AddAndSettleAsync();
        DownloadQueue queue = Assert.Single(f.Queues);
        await AssertDeferredAsync(thread.checkThreadAsync(queue));
        int rounds = LocalRounds(thread);

        // The queue reports a completed file as gone: its evidence changes, so the early check reselects it.
        Call(thread, "MarkMediaPending", "777", null, "original");
        await AssertDeferredAsync(thread.checkThreadAsync(queue));
        Assert.Equal(rounds + 1, LocalRounds(thread));
        Assert.Equal(2, f.Reads);
    }

    private static int LocalRounds(BaseThread thread) => (int)thread.GetType().GetProperty("LocalRoundsForTests", Hidden)!.GetValue(thread)!;

    private static async Task AssertDeferredAsync(Task check)
    {
        Exception error = await Assert.ThrowsAnyAsync<Exception>(() => check.WaitAsync(Deadline));
        Assert.Equal("SourceCheckDeferredException", error.GetType().Name);
    }

    private static object? Call(object owner, string name, params object?[] arguments)
    {
        MethodInfo method = owner.GetType().GetMethods(Hidden).Single(candidate => candidate.Name == name
            && candidate.GetParameters().Length == arguments.Length);
        try { return method.Invoke(owner, arguments); }
        catch (TargetInvocationException error) when (error.InnerException != null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SourceAdapterTests.TemporaryProfile _profile = new();
        private readonly MediaHttp _http = new();
        private readonly HttpClient _client;
        private readonly SourceAdapterTests.TestWorker _worker;
        private readonly List<Registry> _registries = new();
        private int _reads;
        internal int Reads => Volatile.Read(ref _reads);
        internal ProfileLease Lease { get; }
        internal ThreadContentRuntime Content { get; }
        internal PluginSourceImageBoard Source { get; }
        internal List<DownloadQueue> Queues { get; } = new();

        private Fixture()
        {
            Lease = ProfileLease.Acquire(_profile.Path);
            Content = new(_profile.Path, Lease);
            _client = new HttpClient(_http);
            _worker = new((request, _, _) => Task.FromResult(Interlocked.Increment(ref _reads) == 1
                ? Snapshot(request)
                : (ThreadReadResult)new ThreadDeferred(request.Thread, DateTimeOffset.UtcNow.AddHours(1), "fixture_deferred")));
            Source = new(_worker.Description, "4chan", _ => Task.FromResult<IPluginWorkerClient>(_worker), _client);
        }

        internal static async Task<Fixture> OpenAsync()
        {
            Fixture f = new();
            try
            {
                await f.Content.InitializeAsync().WaitAsync(Deadline);
                await f.Content.Rules.SaveAsync([]).WaitAsync(Deadline);
                object admission = typeof(ProfileLease).GetProperty("Admission", Hidden)!.GetValue(f.Lease)!;
                admission.GetType().GetMethod("CompleteStartup", Hidden)!.Invoke(admission, null);
                return f;
            }
            catch { await f.DisposeAsync(); throw; }
        }

        internal async Task<BaseThread> AddAndSettleAsync()
        {
            DownloadQueue queue = new(1, 1048576);
            Queues.Add(queue);
            Registry registry = new([Source], queue, _profile.Path, TimeSpan.FromHours(1), 3600, contentRuntime: Content);
            _registries.Add(registry);
            TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            AdmissionResult added = await registry.AddAsync(Url).WaitAsync(Deadline);
            BaseThread thread = Assert.IsAssignableFrom<BaseThread>(added.Thread);
            void Changed(object? sender, PropertyChangedEventArgs args)
            {
                if (thread.Activity is ThreadActivity.Finished or ThreadActivity.Error || thread.LastCheckFailure != null)
                    settled.TrySetResult();
            }
            thread.PropertyChanged += Changed;
            try
            {
                if (thread.Activity is not ThreadActivity.Finished) await settled.Task.WaitAsync(Deadline);
            }
            finally { thread.PropertyChanged -= Changed; }
            await thread.StopMonitoringAsync().WaitAsync(Deadline);
            await queue.WaitForIdleAsync().WaitAsync(Deadline);
            Assert.Null(thread.LastCheckFailure);
            Assert.Equal(1, Reads);
            return thread;
        }

        private static ThreadReadResult Snapshot(ThreadReadRequest request) => new MeowChan.PluginSdk.ThreadSnapshot(new SourceThreadSnapshot(
            request.Thread, new Uri(Url), "warm", SourceThreadState.Active,
            [new SourcePost("123", 0, SourceFieldPresence.Text | SourceFieldPresence.Attachments,
                Text: "warm body", TextFormat: SourceTextFormat.PlainText,
                Attachments: [new SourceAttachment(0, "777", Url: new Uri("https://i.4cdn.org/g/777.png"),
                    OriginalFileName: "777.png", Extension: ".png")])],
            new SourceValidators(EntityTag: "\"warm\"")));

        public async ValueTask DisposeAsync()
        {
            foreach (Registry registry in _registries) await registry.DisposeAsync().AsTask().WaitAsync(Deadline);
            foreach (DownloadQueue queue in Queues) await queue.StopAllAsync().WaitAsync(Deadline);
            Source.Dispose();
            await _worker.DisposeAsync();
            _client.Dispose();
            _http.Dispose();
            await Content.DisposeAsync();
            Lease.Dispose();
            _profile.Dispose();
        }
    }

    private sealed class MediaHttp : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(MeowChan.Tests.ChanImageFixture.Png) });
    }
}
