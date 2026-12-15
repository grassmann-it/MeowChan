namespace MeowChan.Tests;

// The first checks of restored watches run half a second apart, never wider than the window. The former fixed 20
// seconds squeezed the first checks of a few hundred watches into one burst. The window is a setting of the desktop
// host now and two minutes by default; a small profile starts exactly as before.
public sealed class RestoreStartWindowTests
{
    [Fact]
    public void TheDefaultWindowKeepsRestoredWatchesOfALargeProfileApart()
    {
        Assert.Equal((120, 0, 900), (Registry.RestoreStartWindowSecondsDefault, Registry.RestoreStartWindowSecondsMinimum,
            Registry.RestoreStartWindowSecondsMaximum));
        Assert.Equal(TimeSpan.FromSeconds(120), Registry.DefaultRestoreStartWindow);

        // Up to 241 watches keep the half second.
        TimeSpan[] fits = Delays(Registry.DefaultRestoreStartWindow, 241);
        Assert.Equal(TimeSpan.FromSeconds(120), fits[^1]);
        Assert.All(Enumerable.Range(1, 240), index => Assert.Equal(TimeSpan.FromMilliseconds(500), fits[index] - fits[index - 1]));

        // 288 watches share the window: about 0.42 seconds apart, where 20 seconds left 0.07.
        TimeSpan[] large = Delays(Registry.DefaultRestoreStartWindow, 288);
        Assert.Equal(TimeSpan.Zero, large[0]);
        Assert.Equal(TimeSpan.FromSeconds(120), large[^1]);
        Assert.All(Enumerable.Range(1, 287), index => Assert.InRange(large[index] - large[index - 1],
            TimeSpan.FromMilliseconds(418), TimeSpan.FromMilliseconds(419)));
        TimeSpan[] former = Delays(TimeSpan.FromSeconds(20), 288);
        Assert.InRange(former[1] - former[0], TimeSpan.FromMilliseconds(69), TimeSpan.FromMilliseconds(70));

        // A small profile never used the whole window and is unaffected.
        Assert.Equal(Delays(TimeSpan.FromSeconds(20), 41), Delays(Registry.DefaultRestoreStartWindow, 41));
        // Zero keeps the immediate start of every watch.
        Assert.Null(RestoreStartRamp<int>.Create(TimeSpan.Zero, Enumerable.Range(0, 288)));
    }

    private static TimeSpan[] Delays(TimeSpan window, int count)
    {
        RestoreStartRamp<int> ramp = RestoreStartRamp<int>.Create(window, Enumerable.Range(0, count))!;
        return Enumerable.Range(0, count).Select(index => ramp.Take(index)!.Value).ToArray();
    }
}
