using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GalleryVideoHintTests
{
    [Fact]
    public void VolumeHintTracksTheClampedWheelStepInEveryLanguage() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string language = Texts.Language;
        try
        {
            Texts.Initialize();
            await using var player = new GalleryVideoPlayer(0, forceSoftwareVideo: true);
            Control mute = player.TransportControl.GetLogicalDescendants().OfType<Control>().Single(c => c.Name == "GalleryVideoMute");
            foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
            {
                Texts.SetLanguage(code);
                Assert.Equal(code, Texts.Language);
                Assert.Contains("{0}", Texts.Own("viewer.video.volumeHelp"));
                foreach (int value in new[] { 12, 100 })
                {
                    player.ConfigureVolumeWheelStep(value);
                    string tip = Assert.IsType<string>(ToolTip.GetTip(mute));
                    Assert.Contains("±" + Math.Min(25, value), tip);
                    Assert.Equal(tip, AutomationProperties.GetHelpText(mute));
                }
            }
        }
        finally { Texts.SetLanguage(language); }
    });
}
