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
