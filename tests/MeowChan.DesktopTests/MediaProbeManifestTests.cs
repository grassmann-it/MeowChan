using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

/// <summary>Carbon: the sound check and the orientation filter must not pin every thread manifest in the page cache.</summary>
public sealed class MediaProbeManifestTests
{
    [Fact]
    public async Task ABackgroundPassRemembersOnlyItsLastViewsAndKeepsNothingInThePageCache()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        MediaManifestCache cache = new((directory, _) =>
        {
            lock (opens) opens[directory] = opens.GetValueOrDefault(directory) + 1;
            return Task.FromResult(new MediaAssetSnapshot(directory, MediaManifestStatus.Available, 4, "g-" + directory,
                Array.Empty<MediaAssetReference>()));
        });
        MediaPage.RecentManifestViews pass = new(cache, remembered: 2);

        await pass.ReadAsync("thread-1", default);
        await pass.ReadAsync("thread-1", default);
        await pass.ReadAsync("thread-2", default);
        await pass.ReadAsync("thread-1", default);
        await pass.ReadAsync("thread-3", default); // forgets thread-2, the least recently used
        await pass.ReadAsync("thread-2", default);

        Assert.Equal(1, opens["thread-1"]);
        Assert.Equal(2, opens["thread-2"]);
        Assert.Equal(0, cache.KeptForTests.Views);

        // A view a tile already keeps is reused by the pass instead of being read again.
        await cache.OpenAsync("tile");
        await new MediaPage.RecentManifestViews(cache).ReadAsync("tile", default);
        Assert.Equal(1, opens["tile"]);
    }
}
