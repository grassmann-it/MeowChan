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
            for (int i = 0; i <= BooruSearchMemoryStore.MaximumHistory; i++)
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
        Assert.Equal(BooruSearchMemoryStore.MaximumHistory, history.Length);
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
