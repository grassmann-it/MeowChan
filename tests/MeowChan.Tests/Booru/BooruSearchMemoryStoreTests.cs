using System.Text.Json;
using MeowChan.Booru;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class BooruSearchMemoryStoreTests
{
    private static readonly BooruSearchMemoryScope Scope = new(DanbooruPostReference.ProviderId, "fixture");

    [Fact]
    public async Task HistoryAndPinsAreScopedBoundedAndIndependentAcrossAReopen()
    {
        using TempDirectory profile = new();
        BooruSearchMemoryScope otherInstance = Scope with { Instance = "other" };
        BooruSearchMemoryScope otherSource = Scope with { Source = "gelbooru" };
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            BooruSearchMemoryStore store = new(lease);
            for (int i = 0; i <= 20; i++)
                await store.RememberAsync(Scope, $"tag_{i}");
            await store.RememberAsync(Scope, "tag_5");
            await store.RememberAsync(otherInstance, "other_instance");
            await store.RememberAsync(otherSource, "other_source");
            await store.PinAsync(Scope, "red_fox");
            await store.PinAsync(Scope, "RED_FOX");
            await Assert.ThrowsAsync<ArgumentException>(() => store.PinAsync(Scope, "rating:g"));
            await Assert.ThrowsAsync<ArgumentException>(() => store.PinAsync(Scope, "red fox"));
            await store.RememberAsync(Scope, "md5:0123456789abcdef0123456789abcdef");
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile.Path);
        BooruSearchMemoryStore read = new(reopened);
        string[] history = await read.ReadAsync(Scope, pins: false);
        Assert.Equal(20, history.Length);
        Assert.Equal("tag_5", history[0]);
        Assert.DoesNotContain("tag_0", history);
        Assert.Equal(["other_instance"], await read.ReadAsync(otherInstance, pins: false));
        Assert.Equal(["other_source"], await read.ReadAsync(otherSource, pins: false));
        Assert.Equal(["red_fox"], await read.ReadAsync(Scope, pins: true));
        Assert.Empty(await read.ReadAsync(otherInstance, pins: true));
        Assert.DoesNotContain("tag_5", await read.RemoveAsync(Scope, pins: false, "tag_5"));
        Assert.Empty(await read.ClearHistoryAsync(Scope));
        Assert.Equal(["red_fox"], await read.ReadAsync(Scope, pins: true));
        Assert.Equal(["other_instance"], await read.ReadAsync(otherInstance, pins: false));
        Assert.False(File.Exists(Path.Combine(profile.Path, BooruSearchMemoryStore.HistoryFileName + ".bak")));
    }

    [Fact]
    public async Task FiftySearchesSurviveAReopenAndLoweringToTenKeepsTheNewest()
    {
        using TempDirectory profile = new();
        BooruSearchMemoryLimits limits = new(50, 12, 32);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            BooruSearchMemoryStore store = new(lease, () => limits);
            for (int i = 0; i <= 50; i++)
                await store.RememberAsync(Scope, $"tag_{i}");
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile.Path);
        BooruSearchMemoryStore read = new(reopened, () => limits);
        string[] newestFirst = Enumerable.Range(1, 50).Reverse().Select(i => $"tag_{i}").ToArray();
        Assert.Equal(newestFirst, await read.ReadAsync(Scope, pins: false));

        string path = Path.Combine(profile.Path, BooruSearchMemoryStore.HistoryFileName);
        string saved = File.ReadAllText(path);
        limits = limits with { History = 10 };
        Assert.Equal(newestFirst[..10], await read.ReadAsync(Scope, pins: false));
        Assert.Equal(saved, File.ReadAllText(path));
        Assert.Equal((string[])["tag_51", .. newestFirst[..9]], await read.RememberAsync(Scope, "tag_51"));
        limits = limits with { History = 50 };
        Assert.Equal((string[])["tag_51", .. newestFirst[..9]], await read.ReadAsync(Scope, pins: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OversizedHistoryIsTrimmedOnlyIfTheWholeFileIsValid(bool invalidTail)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        string[] entries = Enumerable.Range(1, 50).Reverse().Select(i => $"tag_{i}").ToArray();
        if (invalidTail) entries[^1] = entries[0];
        File.WriteAllText(Path.Combine(profile.Path, BooruSearchMemoryStore.HistoryFileName), JsonSerializer.Serialize(new
        {
            version = 1,
            sections = new[] { new { source = Scope.Source, instance = Scope.Instance, entries } }
        }));

        BooruSearchMemoryStore store = new(lease);
        if (invalidTail)
            await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(Scope, pins: false));
        else
            Assert.Equal(entries[..20], await store.ReadAsync(Scope, pins: false));
    }

    [Fact]
    public async Task ReducingPinAndScopeLimitsKeepsRecentPinsAndScopesWithoutChangingFullPinBehavior()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruSearchMemoryLimits limits = new(20, 50, 51);
        BooruSearchMemoryStore store = new(lease, () => limits);
        for (int i = 1; i <= 50; i++)
        {
            await store.PinAsync(Scope, $"tag_{i}");
            var other = Scope with { Instance = $"fixture-{i}" };
            await store.PinAsync(other, "fox");
            await store.RememberAsync(other, "fox");
        }
        Assert.Equal(50, (await store.ReadAsync(Scope, pins: true)).Length);
        Assert.Equal(["fox"], await store.ReadAsync(Scope with { Instance = "fixture-1" }, pins: true));
        // The last change in the main instance moves it to the front of the pin file.
        await store.RemoveAsync(Scope, pins: true, "tag_1");
        await store.PinAsync(Scope, "tag_51");
        limits = limits with { Pins = 10, Scopes = 10 };
        Assert.Equal(Enumerable.Range(42, 10).Select(i => $"tag_{i}"), await store.ReadAsync(Scope, pins: true));
        Assert.Equal(["fox"], await store.ReadAsync(Scope with { Instance = "fixture-50" }, pins: true));
        Assert.Empty(await store.ReadAsync(Scope with { Instance = "fixture-41" }, pins: true));
        Assert.Equal(["fox"], await store.ReadAsync(Scope with { Instance = "fixture-41" }, pins: false));
        Assert.Empty(await store.ReadAsync(Scope with { Instance = "fixture-40" }, pins: false));

        var pinLimit = await Assert.ThrowsAsync<BooruPinnedTagLimitException>(() => store.PinAsync(Scope, "new_tag"));
        Assert.Equal(10, pinLimit.Limit);
        Assert.False(pinLimit.Scopes);
        var scopeLimit = await Assert.ThrowsAsync<BooruPinnedTagLimitException>(() =>
            store.PinAsync(Scope with { Instance = "overflow" }, "fox"));
        Assert.Equal(10, scopeLimit.Limit);
        Assert.True(scopeLimit.Scopes);
    }

    [Fact]
    public async Task UnsupportedHistoryRemainsUntouchedAndCantBlockPins()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        string path = Path.Combine(profile.Path, BooruSearchMemoryStore.HistoryFileName);
        const string future = """{"version":99,"sections":[]}""";
        File.WriteAllText(path, future);
        BooruSearchMemoryStore store = new(lease);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.RememberAsync(Scope, "fox"));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ClearHistoryAsync(Scope));
        Assert.Equal(future, File.ReadAllText(path));
        Assert.Equal(["fox"], await store.PinAsync(Scope, "fox"));
        Assert.True(BooruSearchMemoryStore.IsLocalSnapshotResidue(BooruSearchMemoryStore.HistoryFileName));
        Assert.False(BooruSearchMemoryStore.IsLocalSnapshotResidue(BooruSearchMemoryStore.PinsFileName));
    }
}
