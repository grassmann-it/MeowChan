using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Tests;

/// <summary>Carbon: the page's kept manifest views are bounded by count and estimated memory, least recently used first.</summary>
public sealed class MediaManifestCacheBudgetTests
{
    [Fact]
    public async Task TheLeastRecentlyUsedViewsLeaveBeyondTheViewBudget()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        MediaManifestCache cache = new(Opener(opens), budget: new MediaManifestBudget(3, long.MaxValue));
        foreach (string directory in new[] { "a", "b", "c" }) await cache.OpenAsync(directory);
        await cache.OpenAsync("a"); // a is now the most recently used
        await cache.OpenAsync("d"); // evicts b

        Assert.Equal(3, cache.KeptForTests.Views);
        Assert.Equal(1, cache.KeptForTests.Evictions);
        await cache.OpenAsync("a");
        await cache.OpenAsync("c");
        await cache.OpenAsync("d");
        Assert.All(new[] { "a", "c", "d" }, directory => Assert.Equal(1, opens[directory]));
        await cache.OpenAsync("b");
        Assert.Equal(2, opens["b"]);
    }

    [Fact]
    public async Task TheMemoryBudgetKeepsTheMostRecentViewsThatFit()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        long one = Snapshot("x").EstimatedBytes;
        MediaManifestCache cache = new(Opener(opens), budget: new MediaManifestBudget(100, 2 * one));
        foreach (string directory in new[] { "a", "b", "c", "d" }) await cache.OpenAsync(directory);

        Assert.Equal(2, cache.KeptForTests.Views);
        Assert.Equal(2 * one, cache.KeptForTests.Bytes);
        await cache.OpenAsync("d");
        Assert.Equal(1, opens["d"]);
        await cache.OpenAsync("a");
        Assert.Equal(2, opens["a"]);
    }

    [Fact]
    public async Task AViewTooLargeForTheBudgetIsReturnedButNeverRetained()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        MediaManifestCache tiny = new(Opener(opens), budget: new MediaManifestBudget(100, 1));
        Assert.NotNull(await tiny.OpenAsync("e"));
        Assert.Equal(0, tiny.KeptForTests.Views);
        Assert.Equal(0, tiny.KeptForTests.Bytes);
        Assert.NotNull(await tiny.OpenAsync("e"));
        Assert.Equal(2, opens["e"]);
    }

    [Fact]
    public async Task IndexReadsAreNeverKeptAndBudgetsFromSettingsFallBackWhenOutOfRange()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        MediaManifestCache cache = new(Opener(opens));
        for (int index = 0; index < 10; index++) await cache.ReadAsync("index-" + index);
        Assert.Equal(0, cache.KeptForTests.Views);

        Assert.Equal(MediaManifestBudget.Default, MediaManifestBudget.FromMebibytes(0));
        Assert.Equal(MediaManifestBudget.Default, MediaManifestBudget.FromMebibytes(100_000));
        Assert.Equal(16L * 1024 * 1024, MediaManifestBudget.FromMebibytes(16).MaximumBytes);
    }

    private static Func<string, CancellationToken, Task<MediaAssetSnapshot>> Opener(Dictionary<string, int> opens) => (directory, _) =>
    {
        lock (opens) opens[directory] = opens.GetValueOrDefault(directory) + 1;
        return Task.FromResult(Snapshot(directory));
    };

    private static MediaAssetSnapshot Snapshot(string directory) =>
        new(directory, MediaManifestStatus.Available, 4, "generation-" + directory, Array.Empty<MediaAssetReference>());
}
