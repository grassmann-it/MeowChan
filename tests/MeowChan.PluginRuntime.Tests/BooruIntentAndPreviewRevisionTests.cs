using System.Text;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;
using MeowChan.Secrets;

namespace MeowChan.PluginRuntime.Tests;

/// <summary>P53-PERF-V9: account selection published in memory (P-082) and preview inflight/budget/access revision (P-081).</summary>
public sealed partial class BooruIntentAndPreviewRevisionTests : IDisposable
{
    private const string Account = "local-tester";
    private const string Key = "MEOWCHAN-V9-KEY";

    private static readonly BooruAccountDescriptor Descriptor = new(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
        [new("login", BooruAccountFieldKind.LoginName, "Username", true),
            new("api-key", BooruAccountFieldKind.ApiKey, "API key", true)],
        BooruAccountOperations.Search | BooruAccountOperations.Watcher, null);

    private static readonly SourceDescription Source = new("danbooru", "Danbooru", new("https://metadata.test/"),
        SourceCapabilities.PostSearch, [], [new("metadata.test", HttpHostPurpose.Metadata)], new("1", []))
    { Account = Descriptor };

    private static readonly BooruSearchRequest Search = new(Source.SourceId, "cat", 1, 20);

    private readonly string _root = Directory.CreateTempSubdirectory("meowchan-v9-account-").FullName;
    private readonly BooruSecretStoreTests.FakeStore _store = new();

    [Fact]
    public async Task StableAccountSelectionIsNotReadAgainPerHop()
    {
        using ProfileLease lease = ProfileLease.Acquire(_root);
        BooruAccountBinding binding = new(lease, _store);
        BooruAccountScope scope = Scope();
        Assert.Equal(BooruAccountState.Saved, (await binding.SaveAsync(scope, Descriptor, Values())).State);
        Assert.Equal(BooruAccountState.Ready, (await binding.GrantAsync(scope, Descriptor, BooruAccountGrant.Foreground)).State);

        BooruAccountBinding.Operation operation = Capture(binding, scope);
        long reads = binding.SelectionReads;
        for (int hop = 0; hop < 20; hop++)
        {
            Assert.True(operation.IsCurrent());
            Assert.True(operation.TryPublish(() => { }));
            Assert.IsType<BooruAccountBinding.Operation>(binding.CaptureOperation(scope, Source, Context()));
        }
        Assert.Equal(reads, binding.SelectionReads);
    }

    [Fact]
    public async Task RevocationRetiresThePublishedSelectionBeforeTheNextHop()
    {
        using ProfileLease lease = ProfileLease.Acquire(_root);
        BooruAccountBinding binding = new(lease, _store);
        BooruAccountScope scope = Scope();
        await binding.SaveAsync(scope, Descriptor, Values());
        await binding.GrantAsync(scope, Descriptor, BooruAccountGrant.Foreground);

        BooruAccountBinding.Operation before = Capture(binding, scope);
        Assert.True(before.IsCurrent());
        Assert.Equal(BooruAccountState.Anonymous, (await binding.RevokeAsync(scope)).State);

        // A response or redirect hop of the old operation must not deliver after logout.
        Assert.False(before.IsCurrent());
        Assert.False(before.TryPublish(() => throw new InvalidOperationException("stale delivery")));
        BooruAccountBinding.Operation after = Capture(binding, scope);
        Assert.False(after.CanAttempt);
        Assert.Null(BooruAccountSelection.Read(lease, scope.Slot).Reference);
    }

    [Fact]
    public async Task ReplacementPublishesTheNewReferenceWithoutAFileRead()
    {
        using ProfileLease lease = ProfileLease.Acquire(_root);
        BooruAccountBinding binding = new(lease, _store);
        BooruAccountScope scope = Scope();
        await binding.SaveAsync(scope, Descriptor, Values());
        await binding.GrantAsync(scope, Descriptor, BooruAccountGrant.Foreground);
        BooruAccountBinding.Operation first = Capture(binding, scope);

        long reads = binding.SelectionReads;
        Assert.Equal(BooruAccountState.Saved, (await binding.SaveAsync(scope, Descriptor, Values("MEOWCHAN-V9-OTHER"))).State);
        Assert.False(first.IsCurrent());
        BooruAccountBinding.Operation second = Capture(binding, scope);
        Assert.True(second.IsCurrent());
        // Save itself reads once at mutation start; hops after it reuse the written value.
        Assert.True(binding.SelectionReads - reads <= 1);
        Assert.NotNull(BooruAccountSelection.Read(lease, scope.Slot).Reference);
    }

    [Fact]
    public async Task LegacyDetachThroughAScopedBindingRetiresTheRootCopy()
    {
        using ProfileLease lease = ProfileLease.Acquire(_root);
        BooruAccountBinding binding = new(lease, _store);
        Assert.Equal(BooruAccountState.Ready,
            (await binding.ConfirmAsync(Scope(), Account, Encoding.UTF8.GetBytes(Key))).State);
        SourceDescription legacySource = Source with { Account = null };
        BooruAccountBinding.Operation rootOperation = Assert.IsType<BooruAccountBinding.Operation>(
            binding.CaptureOperation(Scope(), legacySource, Context()));
        Assert.True(rootOperation.IsCurrent());

        BooruAccountScope legacy = BooruAccountScope.Create("meowchan.official.danbooru", "first", "danbooru",
            "default", new Uri("https://danbooru.donmai.us/"));
        Assert.Equal(BooruAccountState.Anonymous, (await binding.RevokeAsync(legacy)).State);

        Assert.Null(BooruSecretReference.Read(lease));
        Assert.False(rootOperation.IsCurrent());
    }

    private static Dictionary<string, string> Values(string key = Key) => new() { ["login"] = Account, ["api-key"] = key };

    private static BooruAccountScope Scope() =>
        BooruAccountScope.Create("danbooru-plugin", "first", "danbooru", "default", new Uri("https://metadata.test/"));

    private static PluginOperationContext Context() => new PluginOperationContext("resource", 1).BindBooruCall(Search, default);

    private static BooruAccountBinding.Operation Capture(BooruAccountBinding binding, BooruAccountScope scope) =>
        Assert.IsType<BooruAccountBinding.Operation>(binding.CaptureOperation(scope, Source, Context()));

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

public sealed partial class BooruIntentAndPreviewRevisionTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [Fact]
    public async Task TwoEqualPreviewMissesShareOneGet()
    {
        using HeldPreviews handler = new();
        using HttpClient transport = new(handler);
        using MeowChan.PluginHost.Http.BooruPreviewHttp previews = new(transport, PreviewSource(), productVersion: "1.2.0");
        using CancellationTokenSource deadline = new(Deadline);
        Uri url = new("https://cdn.example.test/a.png");

        Task<byte[]?> first = previews.LoadAsync(url, deadline.Token);
        Task<byte[]?> second = previews.LoadAsync(url, deadline.Token);
        Assert.Equal(1, previews.RequestCount);
        handler.Release.TrySetResult();

        Assert.Equal(Png, await first.WaitAsync(deadline.Token));
        Assert.Equal(Png, await second.WaitAsync(deadline.Token));
        Assert.Equal(1, handler.Requests);
        Assert.Equal(Png, await previews.LoadAsync(url, deadline.Token));
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task CancellingOneWaiterLeavesTheOtherAndTheLastLeaverEndsTheTransfer()
    {
        using HeldPreviews handler = new();
        using HttpClient transport = new(handler);
        using MeowChan.PluginHost.Http.BooruPreviewHttp previews = new(transport, PreviewSource(), productVersion: "1.2.0");
        using CancellationTokenSource deadline = new(Deadline);
        using CancellationTokenSource firstCaller = new();
        using CancellationTokenSource secondCaller = new();
        Uri url = new("https://cdn.example.test/b.png");

        Task<byte[]?> first = previews.LoadAsync(url, firstCaller.Token);
        Task<byte[]?> second = previews.LoadAsync(url, secondCaller.Token);
        firstCaller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(deadline.Token));
        Assert.False(handler.Canceled.Task.IsCompleted);
        Assert.False(second.IsCompleted);

        secondCaller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(deadline.Token));
        await handler.Canceled.Task.WaitAsync(deadline.Token);
        Assert.Equal(1, handler.Requests);
        Assert.Equal(0, previews.CachedPreviewBytes);
    }

    [Fact]
    public async Task ThePreviewCacheIsBoundedByBytesAndZeroKeepsNone()
    {
        using ImmediatePreviews handler = new();
        using HttpClient transport = new(handler);
        using MeowChan.PluginHost.Http.BooruPreviewHttp previews = new(transport, PreviewSource(), productVersion: "1.2.0")
        {
            PreviewCacheBytes = Png.Length * 2L
        };
        for (int index = 0; index < 3; index++)
            Assert.Equal(Png, await previews.LoadAsync(new($"https://cdn.example.test/{index}.png")));
        Assert.Equal(Png.Length * 2L, previews.CachedPreviewBytes);
        Assert.Equal(3, handler.Requests);
        Assert.Equal(Png, await previews.LoadAsync(new("https://cdn.example.test/2.png")));
        Assert.Equal(3, handler.Requests);
        Assert.Equal(Png, await previews.LoadAsync(new("https://cdn.example.test/0.png")));
        Assert.Equal(4, handler.Requests);

        previews.PreviewCacheBytes = 0;
        Assert.Equal(0, previews.CachedPreviewBytes);
        Assert.Equal(Png, await previews.LoadAsync(new("https://cdn.example.test/0.png")));
        Assert.Equal(0, previews.CachedPreviewBytes);
        Assert.Equal(5, handler.Requests);
    }

    [Fact]
    public async Task AnAccessChangeRetiresKeptAndInflightPreviews()
    {
        using HeldPreviews handler = new();
        using HttpClient transport = new(handler);
        using MeowChan.PluginHost.Http.BooruPreviewHttp previews = new(transport, PreviewSource(), productVersion: "1.2.0");
        using CancellationTokenSource deadline = new(Deadline);
        Uri url = new("https://cdn.example.test/c.png");

        Task<byte[]?> before = previews.LoadAsync(url, deadline.Token);
        previews.InvalidateAccess(); // logout between redirect/response and delivery
        Assert.Null(await before.WaitAsync(deadline.Token));
        // Keep the first response blocked until the transport itself observes cancellation.
        await handler.Canceled.Task.WaitAsync(deadline.Token);
        Assert.Equal(0, previews.CachedPreviewBytes);

        Assert.Equal(Png, await previews.LoadAsync(url, deadline.Token));
        Assert.Equal(2, handler.Requests);
        previews.InvalidateAccess();
        Assert.Equal(0, previews.CachedPreviewBytes);
        Assert.Equal(Png, await previews.LoadAsync(url, deadline.Token));
        Assert.Equal(3, handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AccessRevocationRetiresEverySharedWaiterAndInvalidatesWarmHits(bool sample)
    {
        using HeldPreviews handler = new();
        using HttpClient transport = new(handler);
        using MeowChan.PluginHost.Http.BooruPreviewHttp previews = new(transport, PreviewSource(), productVersion: "1.2.0");
        using CancellationTokenSource deadline = new(Deadline);
        Uri url = new("https://cdn.example.test/revoked.png");
        Task<byte[]?> Load() => sample
            ? previews.LoadSampleAsync(url, 1024, 1024, deadline.Token)
            : previews.LoadAsync(url, deadline.Token);

        Task<byte[]?> first = Load();
        Task<byte[]?> second = Load();
        Assert.Equal(1, handler.Requests);
        previews.InvalidateAccess();
        handler.Release.TrySetResult();
        Assert.All(await Task.WhenAll(first, second).WaitAsync(deadline.Token), bytes => Assert.Null(bytes));

        Assert.Equal(Png, await Load());
        Assert.Equal(Png, await Load());
        Assert.Equal(2, handler.Requests);
        previews.InvalidateAccess();
        Assert.Equal(0, previews.CachedPreviewBytes);
        Assert.Equal(0, previews.CachedSampleBytes);
        Assert.Equal(Png, await Load());
        Assert.Equal(3, handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevocationAfterFlightCompletionStillDropsTheResult(bool sample)
    {
        using ImmediatePreviews handler = new();
        using HttpClient transport = new(handler);
        Action? revoke = null;
        using MeowChan.PluginHost.Http.BooruPreviewHttp previews = new(transport, PreviewSource(), productVersion: "1.2.0")
        {
            BeforeFlightDelivery = () => Interlocked.Exchange(ref revoke, null)?.Invoke()
        };
        revoke = previews.InvalidateAccess;
        using CancellationTokenSource deadline = new(Deadline);
        Uri url = new("https://cdn.example.test/completed.png");
        Task<byte[]?> Load() => sample
            ? previews.LoadSampleAsync(url, 1024, 1024, deadline.Token)
            : previews.LoadAsync(url, deadline.Token);

        Assert.Null(await Load());
        Assert.Equal(1, handler.Requests);
        Assert.Equal(Png, await Load());
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task ASampleTakesTheNextFreeSlotAheadOfQueuedThumbnails()
    {
        using OrderedPreviews handler = new();
        using HttpClient transport = new(handler);
        using MeowChan.PluginHost.Http.BooruPreviewHttp previews = new(transport, PreviewSource(), productVersion: "1.2.0");
        using CancellationTokenSource deadline = new(Deadline);

        Task<byte[]?> a = previews.LoadAsync(new("https://cdn.example.test/a.png"), deadline.Token);
        Task<byte[]?> b = previews.LoadAsync(new("https://cdn.example.test/b.png"), deadline.Token);
        Task<byte[]?> queuedThumbnail = previews.LoadAsync(new("https://cdn.example.test/t.png"), deadline.Token);
        Task<byte[]?> sample = previews.LoadSampleAsync(new("https://cdn.example.test/s.png"), 1024 * 1024, 1024 * 1024, deadline.Token);
        Assert.Equal(2, previews.RequestCount);

        handler.ReleaseOne("/a.png");
        await a.WaitAsync(deadline.Token);
        await handler.WaitForStartAsync(3, deadline.Token);
        Assert.Equal("/s.png", handler.Started[2]);
        handler.ReleaseAll();
        await Task.WhenAll(b, queuedThumbnail, sample).WaitAsync(deadline.Token);
    }

    [Fact]
    public async Task AccountChangesNotifyPreviewOwners()
    {
        using ProfileLease lease = ProfileLease.Acquire(_root);
        BooruAccountBinding binding = new(lease, _store);
        int changes = 0;
        binding.SelectionChanged += () => Interlocked.Increment(ref changes);
        BooruAccountScope scope = Scope();
        await binding.SaveAsync(scope, Descriptor, Values());
        int afterSave = Volatile.Read(ref changes);
        Assert.True(afterSave >= 1);
        await binding.RevokeAsync(scope);
        Assert.True(Volatile.Read(ref changes) >= afterSave + 2); // at the start of revocation and after it
    }

    private static SourceDescription PreviewSource() => new("example-booru", "Example booru", new("https://booru.example.test/"),
        SourceCapabilities.PostSearch, [], [new("cdn.example.test", HttpHostPurpose.PreviewMedia)], new("1", []));

    private static HttpResponseMessage Image(HttpRequestMessage request) =>
        new(System.Net.HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(Png) };

    private sealed class ImmediatePreviews : HttpMessageHandler
    {
        private int _requests;
        internal int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            return Task.FromResult(Image(request));
        }
    }

    private sealed class HeldPreviews : HttpMessageHandler
    {
        private int _requests;
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Requests => Volatile.Read(ref _requests);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int index = Interlocked.Increment(ref _requests);
            try
            {
                // Only the first transfer of a test is held; later ones answer at once.
                if (index == 1) await Release.Task.WaitAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return Image(request);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Canceled.TrySetResult();
                throw;
            }
        }
    }

    private sealed class OrderedPreviews : HttpMessageHandler
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, TaskCompletionSource> _held = new(StringComparer.Ordinal);
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal List<string> Started { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
            {
                Started.Add(request.RequestUri!.AbsolutePath);
                _held[request.RequestUri.AbsolutePath] = held;
            }
            await Task.WhenAny(held.Task, _all.Task).Unwrap().WaitAsync(cancellationToken);
            return Image(request);
        }

        internal void ReleaseOne(string path)
        {
            lock (_sync) _held[path].TrySetResult();
        }

        internal void ReleaseAll() => _all.TrySetResult();

        internal async Task WaitForStartAsync(int count, CancellationToken token)
        {
            while (true)
            {
                lock (_sync) if (Started.Count >= count) return;
                await Task.Delay(10, token);
            }
        }
    }
}
