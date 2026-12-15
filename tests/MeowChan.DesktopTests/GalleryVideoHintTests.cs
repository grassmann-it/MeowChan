using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Views.Shortcuts;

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

    [Fact]
    public void JumpLabelsShowTheConfiguredSecondsInHelpAndOnTheTimeline() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string language = Texts.Language;
        try
        {
            Texts.Initialize();
            await using var player = new GalleryVideoPlayer();
            Control seek = player.TransportControl.GetLogicalDescendants().OfType<Control>().Single(c => c.Name == "GalleryVideoSeek");
            string[] ids = ["video.seek-back", "video.seek-forward", "video.seek-back-far", "video.seek-forward-far"];
            var config = new Config { GalleryVideoSeekShortSeconds = 13, GalleryVideoSeekFarSeconds = 87 };
            using var editor = new ShortcutBindingsEditor { VideoSteps = config.GetVideoStepLimitOptions };
            foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
            {
                Texts.SetLanguage(code);
                Assert.Equal(code, Texts.Language);
                editor.ApplyContext(new ShortcutHelpContext(ShortcutGroups.Gallery, ids));
                player.ConfigureSeekJumps(config.GetVideoStepLimitOptions());
                player.ConfigureSeekStep(17);
                string tip = Assert.IsType<string>(ToolTip.GetTip(seek));
                Assert.Equal(tip, AutomationProperties.GetHelpText(seek));
                Assert.Contains("17", tip);
                string help = editor.PlainText;
                foreach (string id in ids)
                {
                    string label = editor.Model.Rows.Single(r => r.CommandId == id).Label;
                    Assert.Contains(Texts.Own(CommandCatalog.Get(id).LabelKey)!, label);
                    Assert.Contains(id.EndsWith("-far", StringComparison.Ordinal) ? "87" : "13", label);
                    Assert.Contains(label, tip);
                    Assert.Contains(label, help);
                }
                (config.GalleryVideoSeekShortSeconds, config.GalleryVideoSeekFarSeconds) = (14, 88);
                player.ConfigureSeekJumps(config.GetVideoStepLimitOptions());
                Assert.Contains("88", AutomationProperties.GetHelpText(seek));
                (config.GalleryVideoSeekShortSeconds, config.GalleryVideoSeekFarSeconds) = (13, 87);
            }
        }
        finally { Texts.SetLanguage(language); }
    });
}
