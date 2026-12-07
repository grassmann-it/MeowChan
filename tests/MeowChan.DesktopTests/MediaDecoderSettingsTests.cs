using System.Text.Json;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class MediaDecoderSettingsTests
{
    [Theory]
    [InlineData(nameof(Config.GalleryImageFileMiB), 64, 1, 256)]
    [InlineData(nameof(Config.GalleryImageMegapixels), 80, 1, 120)]
    [InlineData(nameof(Config.GalleryAnimationFileMiB), 64, 1, 128)]
    [InlineData(nameof(Config.GalleryAnimationMegapixels), 16, 1, 24)]
    [InlineData(nameof(Config.GalleryAnimationFrames), 1024, 1, 2048)]
    [InlineData(nameof(Config.VideoPreviewFileMiB), 512, 1, 2048)]
    [InlineData(nameof(Config.InspectorPosterCacheMiB), 32, 8, 256)]
    public void DecoderLimitDefaultsBoundsAndSettingsTransfer(string key, int defaultValue, int min, int max)
    {
        var property = typeof(Config).GetProperty(key)!;
        Assert.Equal(defaultValue, property.GetValue(JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)));
        Config candidate = new();
        foreach (int invalid in new[] { min - 1, max + 1 })
        {
            property.SetValue(candidate, invalid);
            Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate);
            Config clamped = candidate.Clone();
            clamped.SetMediaDecoderOptions(clamped.GetMediaDecoderOptions().Clamped());
            Assert.Equal(Math.Clamp(invalid, min, max), property.GetValue(clamped));
        }
        foreach (int valid in new[] { min, max })
        {
            property.SetValue(candidate, valid);
            candidate.Validate();
        }

        Config live = new();
        live.CopyFrom(candidate);
        Config portable = SettingsTransfer.Export(candidate).Deserialize(ConfigJsonContext.Default.Config)!;
        Config imported = new();
        imported.CopySettingsFieldsFrom(portable);
        Assert.Equal(max, property.GetValue(candidate.Clone()));
        Assert.Equal(max, property.GetValue(live));
        Assert.Equal(max, property.GetValue(imported));
    }
}
