using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

/// <summary>
/// P-042 / P-065: the disk budget of persisted image tiles and the release delay of unused decoded pixel buffers are
/// settings with a default, a minimum and a maximum. Profiles saved before 1.2.0 have neither field and get the defaults.
/// </summary>
public sealed class ImageMemorySettingsTests
{
    [Fact]
    public void AProfileSavedBeforeTheFieldsExistedLoadsTheDefaults()
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"), "{\"RecheckTimer\":120,\"GalleryImageCacheMiB\":512}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(120, loaded.RecheckTimer);
        Assert.Equal(512, loaded.GalleryImageCacheMiB);
        Assert.Equal(128, loaded.ImageTileDiskCacheMiB);
        Assert.Equal(30, loaded.PixelBufferReleaseSeconds);
        Assert.Equal(Config.ImageTileDiskCacheMiBDefault, loaded.ImageTileDiskCacheMiB);
        Assert.Equal(Config.PixelBufferReleaseSecondsDefault, loaded.PixelBufferReleaseSeconds);
    }

    [Fact]
    public void StoredValuesIncludingZeroSurviveSaveAndReload()
    {
        using TempDirectory directory = new();
        new Config { ImageTileDiskCacheMiB = 0, PixelBufferReleaseSeconds = 0 }.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal((0, 0), (loaded.ImageTileDiskCacheMiB, loaded.PixelBufferReleaseSeconds));
        Config portable = SettingsTransfer.CreatePortableSnapshot(new Config { ImageTileDiskCacheMiB = 2048, PixelBufferReleaseSeconds = 600 });
        Assert.Equal((2048, 600), (portable.ImageTileDiskCacheMiB, portable.PixelBufferReleaseSeconds));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(128, true)]
    [InlineData(2048, true)]
    [InlineData(-1, false)]
    [InlineData(2049, false)]
    public void TheTileDiskBudgetIsValidatedAgainstItsRange(int value, bool valid)
    {
        Config candidate = new() { ImageTileDiskCacheMiB = value };
        if (valid) candidate.Validate();
        else Assert.Throws<ArgumentOutOfRangeException>(() => candidate.Validate());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(30, true)]
    [InlineData(600, true)]
    [InlineData(-1, false)]
    [InlineData(601, false)]
    public void ThePixelBufferReleaseDelayIsValidatedAgainstItsRange(int value, bool valid)
    {
        Config candidate = new() { PixelBufferReleaseSeconds = value };
        if (valid) candidate.Validate();
        else Assert.Throws<ArgumentOutOfRangeException>(() => candidate.Validate());
    }
}
