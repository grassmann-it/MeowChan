using System.Text;
using MeowChan.PluginHost.Taggers;
using MeowChan.PluginSdk;
using MeowChan.Tags;

namespace MeowChan.PluginRuntime.Tests;

public sealed partial class TaggerContractRunnerTests
{
    private const TaggerHashFields BothHashes = TaggerHashFields.Md5 | TaggerHashFields.OsHash;

    private TaggerRegistration RegisterHashes(TaggerHashFields fields, TaggerInvoker invoke,
        IHostHttp? http = null, string? revision = "verified-build-1", NullLog? log = null)
    {
        PluginDescription plugin = new ReferenceTagger().Describe();
        TaggerDescription tagger = Assert.Single(plugin.TaggersOrEmpty()) with
        {
            ContractVersion = TaggerContract.Version,
            RequestedHashes = fields,
            SupportedMedia = TaggerMediaKind.Image | TaggerMediaKind.Video,
            SupportedMimeTypes = ["image/png", "video/mp4"],
            NetworkHosts = http is null ? [] : [new("lookup.example", HttpHostPurpose.Metadata)]
        };
        TaggerHostBinding binding = new(new PluginConfiguration("configuration-1", new SettingsSnapshot("1", []),
            new Dictionary<string, SettingsSnapshot>()), new NoResources(), log ?? new NullLog(), http, revision);
        return Assert.Single(_registry.Register(plugin with { Taggers = [tagger] }, binding, invoke));
    }

    private static TaggerBatchResult Tagged(TaggerBatchRequest batch) => new(batch.TaggerKey, batch.BatchId,
        new(ReferenceTagger.ModelId, ReferenceTagger.ModelRevision),
        batch.Items.Select(item => new TaggerItemResult(item.ItemId, TaggerItemOutcome.Tagged, [])).ToArray());

    [Fact]
    public async Task NoManifestOptInMeansNoFingerprintReadsOrFieldsEvenIfConsentIsAttempted()
    {
        TaggerJobItem item = Item("hello world"u8.ToArray(), "video/mp4", TaggerMediaKind.Video) with
        {
            Read = (_, _, _) => throw new InvalidOperationException("No host read is expected.")
        };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.None, (batch, _, _, _) =>
        {
            TaggerMediaInput input = Assert.Single(batch.Items);
            Assert.Null(input.ContentMd5);
            Assert.Null(input.OsHash);
            return Task.FromResult(Tagged(batch));
        });
        _registry.GrantHashConsent(registration, BothHashes);

        Assert.Equal(1, (await Runner().RunAsync(Job(registration, [item]))).Tagged);
    }

    [Fact]
    public async Task OnlyTheExactActiveHashAndNetworkConsentsPermitHashReadsAndDisclosure()
    {
        RecordingHttp http = new();
        int reads = 0, calls = 0;
        TaggerJobItem item = Item("hello world"u8.ToArray(), "video/mp4", TaggerMediaKind.Video) with
        {
            Read = (offset, count, _) =>
            {
                reads++;
                return Task.FromResult("hello world"u8.Slice((int)offset, count).ToArray());
            }
        };
        async Task<TaggerBatchResult> Invoke(TaggerBatchRequest batch, PluginCallContext context,
            IProgress<TaggerBatchProgress>? progress, CancellationToken ct)
        {
            Assert.Equal("5eb63bbbe01eeed093cb22bb8f5acdc3", batch.Items[0].ContentMd5);
            Assert.Equal("d3e392dee38cd4df", batch.Items[0].OsHash);
            Assert.IsType<HostHttpResponse>(await context.Http.SendAsync(new(ReferenceTagger.PluginId, HostHttpMethod.Get,
                new Uri("https://lookup.example/posts?md5=" + batch.Items[0].ContentMd5)), ct));
            calls++;
            return Tagged(batch);
        }
        TaggerRegistration registration = RegisterHashes(BothHashes, Invoke, http);
        _registry.GrantNetworkConsent(registration);
        _registry.GrantHashConsent(registration, TaggerHashFields.Md5);
        Assert.Equal(TaggerJobStatus.ConsentRequired, (await Runner().RunAsync(Job(registration, [item]))).Status);
        Assert.Equal(0, reads);
        Assert.Equal(0, calls);
        Assert.Empty(http.Requests);

        _registry.RevokeNetworkConsent(registration);
        _registry.GrantHashConsent(registration, BothHashes);
        Assert.False(_registry.MayRun(registration));
        _registry.GrantNetworkConsent(registration);
        Assert.Equal(1, (await Runner().RunAsync(Job(registration, [item]))).Tagged);
        Assert.Equal(1, calls);
        Assert.Equal(3, reads);
        Assert.Single(http.Requests);

        _registry.Unregister(registration.PluginId);
        TaggerRegistration updated = RegisterHashes(BothHashes, Invoke, http);
        _registry.GrantNetworkConsent(updated);
        _registry.GrantHashConsent(registration, BothHashes);
        Assert.False(_registry.MayRun(updated));

        _registry.Unregister(updated.PluginId);
        TaggerRegistration unverified = RegisterHashes(BothHashes, Invoke, revision: null);
        _registry.GrantHashConsent(unverified, BothHashes);
        Assert.False(_registry.MayRun(unverified));
    }

    [Fact]
    public async Task OsHashMatchesStashAndOnlyReadsEligibleVideos()
    {
        // Published Stash oshash_test.go vectors, plus zero padding, overflow and the exact 8-byte cutoff.
        byte[] regular = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("this is a test", 1 << 15)));
        byte[] tail = new byte[128 * 1024];
        "this is dumb"u8.CopyTo(tail.AsSpan(tail.Length - 12));
        (byte[] Bytes, string? Hash, TaggerMediaKind Kind)[] vectors =
        [
            (regular, "6a0eba04654d0b9b", TaggerMediaKind.Video),
            (tail, "d5d6ddd820756920", TaggerMediaKind.Video),
            ("hello world"u8.ToArray(), "d3e392dee38cd4df", TaggerMediaKind.Video),
            (new byte[9], "0000000000000009", TaggerMediaKind.Video),
            (Enumerable.Repeat((byte)255, 65536).ToArray(), "000000000000c000", TaggerMediaKind.Video),
            (new byte[8], null, TaggerMediaKind.Video),
            ("hello"u8.ToArray(), null, TaggerMediaKind.Video),
            ("image bytes"u8.ToArray(), null, TaggerMediaKind.Image)
        ];
        List<(long Offset, int Count)> reads = [];
        TaggerJobItem[] items = vectors.Select(vector => Item(vector.Bytes,
            vector.Kind == TaggerMediaKind.Video ? "video/mp4" : "image/png", vector.Kind) with
        {
            Read = (offset, count, _) =>
            {
                reads.Add((offset, count));
                return Task.FromResult(vector.Bytes.AsSpan((int)offset, count).ToArray());
            }
        }).ToArray();
        _store.Settings = TagSuggestionSettings.Default with { BatchSize = vectors.Length };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.OsHash, (batch, _, _, _) =>
        {
            Assert.Equal(vectors.Select(vector => vector.Hash), batch.Items.Select(input => input.OsHash));
            Assert.All(batch.Items, input => Assert.Null(input.ContentMd5));
            return Task.FromResult(Tagged(batch));
        });
        _registry.GrantHashConsent(registration, TaggerHashFields.OsHash);

        TaggerJobItem empty = Item([], "video/mp4", TaggerMediaKind.Video);
        TaggerJobResult result = await Runner().RunAsync(Job(registration, items.Append(empty)));
        Assert.Equal((vectors.Length, 1), (result.Tagged, result.Excluded));
        Assert.Equal(new (long, int)[] { (0, 65536), (regular.Length - 65536, 65536), (0, 65536), (65536, 65536),
            (0, 8), (3, 8), (0, 8), (1, 8), (0, 65536), (0, 65536) }, reads);
    }

    [Fact]
    public async Task FileMd5SharesTheReadBudgetWithThePlugin()
    {
        int reads = 0;
        TaggerJobItem item = Item(new byte[65537]) with
        {
            Read = (_, count, _) => { reads++; return Task.FromResult(new byte[count]); }
        };
        _store.Settings = TagSuggestionSettings.Default with { BatchReadCount = 2 };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, async (batch, context, _, ct) =>
        {
            TaggerMediaInput input = Assert.Single(batch.Items);
            Assert.Equal("0b76eb861bbfc3afd2905c01d37b320c", input.ContentMd5);
            Assert.Null(input.OsHash);
            await Assert.ThrowsAsync<InvalidOperationException>(() => context.Images.ReadImageAsync(input.AssetToken, 0, 1, ct));
            return Tagged(batch);
        });
        _registry.GrantHashConsent(registration, TaggerHashFields.Md5);

        Assert.Equal(1, (await Runner().RunAsync(Job(registration, [item]))).Tagged);
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData(1, 65537, 1, false)] // read count
    [InlineData(17, 1024 * 1024 + 1, 16, false)] // cumulative bytes
    [InlineData(17, 65537, 1, true)] // short host read
    public async Task IncompleteHashPreparationNeverInvokesThePlugin(int budget, int length, int expectedReads, bool shortRead)
    {
        int reads = 0, calls = 0;
        NullLog log = new();
        _store.Settings = TagSuggestionSettings.Default with { BatchReadCount = budget, BatchReadMiB = 1 };
        TaggerJobItem item = Item(new byte[length]) with
        {
            Read = (_, count, _) => { reads++; return Task.FromResult(new byte[shortRead ? count - 1 : count]); }
        };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, (batch, _, _, _) =>
        {
            calls++;
            return Task.FromResult(Tagged(batch));
        }, log: log);
        _registry.GrantHashConsent(registration, TaggerHashFields.Md5);

        TaggerJobResult result = await Runner().RunAsync(Job(registration, [item]));
        Assert.Equal((TaggerJobStatus.Completed, 0, 1), (result.Status, result.Tagged, result.Failed));
        Assert.Equal(expectedReads, reads);
        Assert.Equal(0, calls);
        Assert.Empty(_store.Load().Runs);
        Assert.Equal(["A tagger batch could not prepare its fingerprints."], log.Messages);
    }

    [Fact]
    public async Task RevokingHashConsentStopsWaitingForAReadAndDiscardsItsLateBytes()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        TaggerJobItem item = Item([1]) with { Read = (_, _, _) => { started.SetResult(); return release.Task; } };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, (batch, _, _, _) =>
        {
            calls++;
            return Task.FromResult(Tagged(batch));
        });
        _registry.GrantHashConsent(registration, TaggerHashFields.Md5);
        Task<TaggerJobResult> running = Runner().RunAsync(Job(registration, [item]));
        try
        {
            await started.Task.WaitAsync(Bound);
            _registry.RevokeHashConsent(registration);
            _registry.GrantHashConsent(registration, TaggerHashFields.Md5);
            Assert.Equal(TaggerJobStatus.ConsentRequired, (await running.WaitAsync(Bound)).Status);
        }
        finally { release.TrySetResult([1]); }
        Assert.Equal(0, calls);
        Assert.Empty(_store.Load().Runs);
    }

    [Fact]
    public async Task ProductiveRevisionConsentAppliesToTheNextRegistrationOfThatRevisionOnly()
    {
        int reads = 0, calls = 0;
        TaggerJobItem item = Item([1]) with { Read = (_, _, _) => { reads++; return Task.FromResult(new byte[] { 1 }); } };
        TaggerInvoker invoke = (batch, _, _, _) => { calls++; return Task.FromResult(Tagged(batch)); };

        TaggerRegistration denied = RegisterHashes(TaggerHashFields.Md5, invoke);
        Assert.Equal(TaggerJobStatus.ConsentRequired, (await Runner().RunAsync(Job(denied, [item]))).Status);
        Assert.Equal((0, 0), (reads, calls));
        _registry.Unregister(denied.PluginId);

        Assert.True(_registry.GrantHashConsent(denied.PluginId, denied.Tagger.Key, "verified-build-1", TaggerHashFields.Md5));
        TaggerRegistration granted = RegisterHashes(TaggerHashFields.Md5, invoke);
        Assert.Equal(1, (await Runner().RunAsync(Job(granted, [item]))).Tagged);
        Assert.Equal((1, 1), (reads, calls));
        _registry.Unregister(granted.PluginId);

        TaggerRegistration otherRevision = RegisterHashes(TaggerHashFields.Md5, invoke, revision: "verified-build-2");
        Assert.False(_registry.MayRun(otherRevision));
        _registry.Unregister(otherRevision.PluginId);

        TaggerRegistration wrongFields = RegisterHashes(BothHashes, invoke);
        Assert.False(_registry.MayRun(wrongFields));
    }

    [Fact]
    public async Task RevokingRevisionConsentDuringPreparationStopsTheHandOver()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        TaggerJobItem item = Item([1]) with { Read = (_, _, _) => { started.TrySetResult(); return release.Task; } };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, (batch, _, _, _) => { calls++; return Task.FromResult(Tagged(batch)); });
        _registry.GrantHashConsent(registration.PluginId, registration.Tagger.Key, "verified-build-1", TaggerHashFields.Md5);
        Task<TaggerJobResult> running = Runner().RunAsync(Job(registration, [item]));
        try
        {
            await started.Task.WaitAsync(Bound);
            _registry.RevokeHashConsent(registration.PluginId, registration.Tagger.Key, "verified-build-1");
            Assert.Equal(TaggerJobStatus.ConsentRequired, (await running.WaitAsync(Bound)).Status);
        }
        finally { release.TrySetResult([1]); }
        Assert.Equal(0, calls);
        Assert.Empty(_store.Load().Runs);
    }

    [Fact]
    public async Task RemoteMediaNeedsAPositiveReleaseAndARevocationStopsReadsAndHandOver()
    {
        int reads = 0, calls = 0;
        bool released = true;
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, (batch, _, _, _) => { calls++; return Task.FromResult(Tagged(batch)); });
        _registry.GrantHashConsent(registration.PluginId, registration.Tagger.Key, "verified-build-1", TaggerHashFields.Md5);
        TaggerJobItem remote = Item([1]) with
        {
            Origin = TaggerMediaOrigin.Remote,
            Read = (_, _, _) => { reads++; released = false; return Task.FromResult(new byte[] { 1 }); }
        };

        TaggerJobResult unreleased = await Runner().RunAsync(Job(registration, [remote]));
        Assert.Equal((1, 0, 0, 0), (unreleased.Excluded, unreleased.Tagged, reads, calls));

        TaggerJobResult revoked = await Runner().RunAsync(Job(registration, [remote with { Release = () => released }]));
        Assert.Equal((0, 1, 0), (revoked.Tagged, reads, calls));
        Assert.Equal(1, revoked.Failed);
        Assert.Empty(_store.Load().Runs);
    }
}
