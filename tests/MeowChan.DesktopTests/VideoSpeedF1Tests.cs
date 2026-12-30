using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

// 1.2.2 package F1 (video speed): contracts of the speed keys in the reader, the stages and the player.
public sealed class VideoSpeedF1Tests
{
    private static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null && !File.Exists(Path.Combine(directory, "MeowChan.sln"))) directory = Path.GetDirectoryName(directory);
        return directory ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(RepositoryRoot(), relative));

    private static string Between(string text, string start, string end)
    {
        int from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        int to = text.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(to > from, end);
        return text[from..to];
    }

    [Fact]
    public void V1_TheReaderTakesAVideoKeyOnlyForAVideoThatCanActOnIt()
    {
        string route = Between(Source("Desktop/Views/Archive/ArchivePage.InlineVideo.cs"), "private bool TryRouteReaderVideoKey", "// The sidebar's own focus");
        // The same target the activation resolves (CanOfferInPost / the sidebar), with a live player; otherwise the key is left alone and no message follows.
        Assert.Contains("ReaderVideoTarget(snapshot, choice) is not { IsLive: true }) return false", route);
        Assert.DoesNotContain("snapshot.Views[choice.Index] == null", route);
        string reader = Source("Desktop/Views/Archive/ArchivePage.Reader.cs");
        string activation = Between(reader, "if (ReaderVideoTarget(snapshot, choice)", "await slot.ExecuteAsync(videoAction)");
        Assert.Contains("handedOff = true; return;", activation);
    }

    [Fact]
    public void V2_TheSpeedKeysAreOnlyXAndCOnEveryPlatformAndTheBracketsTriggerNothing()
    {
        // Tom's decision of 26.12.2026: X and C are the only default keys of video.speed-down / -up; [ and ] are no second key, no alias, nothing hidden.
        Assert.Equal(52, MeowChan.Desktop.Commands.EffectiveShortcutBindings.DefaultsRevision);
        foreach (MeowChan.Desktop.Commands.ShortcutPlatform platform in Enum.GetValues<MeowChan.Desktop.Commands.ShortcutPlatform>())
        {
            var bindings = MeowChan.Desktop.Commands.EffectiveShortcutBindings.Build(null, platform);
            foreach ((string id, string letter) in new[] { ("video.speed-down", "X"), ("video.speed-up", "C") })
            {
                Assert.Equal(new[] { letter }, MeowChan.Desktop.Commands.EffectiveShortcutBindings.Defaults(MeowChan.Desktop.Commands.CommandCatalog.Get(id), platform).Select(g => g.Key).ToArray());
                Assert.Equal(new[] { letter }, bindings.For(id).Select(g => g.Key).ToArray());
                Assert.Equal(new[] { letter }, MeowChan.Desktop.Commands.CommandCatalog.TooltipGestures(id, macOS: platform == MeowChan.Desktop.Commands.ShortcutPlatform.MacOS, null, bindings));
            }
            // The bare brackets belong to no command by default (the Booru tab keys are Primary+Shift+[ / ]).
            foreach (string bracket in new[] { "OemOpenBrackets", "OemCloseBrackets" })
                Assert.DoesNotContain(MeowChan.Desktop.Commands.CommandCatalog.All, c => bindings.For(c.Id).Any(g => g.Key == bracket && g.Modifiers.Count == 0));
            var reset = MeowChan.Desktop.Commands.CommandCatalog.TooltipGestures("video.speed-reset", macOS: platform == MeowChan.Desktop.Commands.ShortcutPlatform.MacOS, null, bindings);
            Assert.Equal(platform == MeowChan.Desktop.Commands.ShortcutPlatform.MacOS ? "⇧⌫" : "Shift+Backspace", Assert.Single(reset));
        }
        // The Mac collision of [ ] (Option+5 / Option+6 on a German layout) with the tag suggestions 5 and 6 is gone with the brackets.
        var mac = MeowChan.Desktop.Commands.EffectiveShortcutBindings.Build(null, MeowChan.Desktop.Commands.ShortcutPlatform.MacOS);
        var speedKeys = new[] { "video.speed-down", "video.speed-up" }.SelectMany(id => mac.For(id)).ToList();
        foreach (string suggestion in new[] { "tags.quick.suggestion-5", "tags.quick.suggestion-6" })
            foreach (var gesture in mac.For(suggestion))
                Assert.DoesNotContain(speedKeys, s => s.Key == gesture.Key && s.Modifiers.OrderBy(m => m).SequenceEqual(gesture.Modifiers.OrderBy(m => m)));
        Assert.DoesNotContain("IsBareBracket", Source("Desktop/Commands/CommandCatalog.cs"));
    }

    [Fact]
    public void V6_TheRefusedSpeedFallsBackAndTheNewestRequestOwnsThePlayer()
    {
        string player = Source("Desktop/GalleryVideoPlayer.cs");
        string apply = Between(player, "private void ApplyRate()", "internal static string RateLabel");
        Assert.Contains("playback.Player.SetRate(rate) >= 0", apply);           // LibVLC's -1 is no longer discarded
        Assert.Contains("Volatile.Read(ref _rateRequest) != request", apply);   // a request overtaken before the native semaphore skips itself
        Assert.Contains("_rate = actual;", apply);                              // the display falls back to the speed in effect
        Assert.Contains("viewer.video.speedRejected", apply);
        Assert.Contains("_loopJumpTimer.Stop();", Between(player, "private void SetRate(float rate)", "private int _rateRequest"));
    }

    [Theory]
    [InlineData("cs")] [InlineData("es")] [InlineData("fr")] [InlineData("it")] [InlineData("ja")]
    [InlineData("ko")] [InlineData("pl")] [InlineData("pt-BR")] [InlineData("ru")] [InlineData("zh-Hans")]
    public void V6_TheRefusedSpeedHintExistsInEveryPackWithBothPlaceholders(string code)
    {
        string pack = Source("Desktop/Localization/Packs/" + code + ".json");
        string line = pack.Split('\n').Single(text => text.Contains("\"viewer.video.speedRejected\"", StringComparison.Ordinal));
        Assert.Contains("{0}", line);
        Assert.Contains("{1}", line);
        Assert.Contains("{1}", Source("Desktop/Localization/R08dViewerCatalog.cs"));
    }

    [Fact]
    public void V5_TheSpeedMenuKeyOpensAtTheSpeedButtonWhenThePlayerMenuButtonIsHidden()
    {
        string open = Between(Source("Desktop/GalleryVideoPlayer.Transport.cs"), "internal void OpenSpeedMenu()", "private bool CanSaveFrame");
        Assert.Contains("!_playerMenuButton.IsEffectivelyVisible && !_speed.IsEffectivelyVisible) return;", open);
        Assert.Contains("if (_speed.IsEffectivelyVisible) _speedMenu.Open(_speed);", open);
    }

    [Theory]
    [InlineData(Key.X, KeyModifiers.None, -1)]
    [InlineData(Key.C, KeyModifiers.None, 1)]
    [InlineData(Key.Back, KeyModifiers.Shift, 0)]
    public void V3_TheStageSpeedKeysReadTheBindings(Key key, KeyModifiers modifiers, int step)
    {
        Assert.Equal(step, StageVideoKeys.SpeedStep(new KeyEventArgs { Key = key, KeyModifiers = modifiers, Source = new Border() }));
        Assert.Null(StageVideoKeys.SpeedStep(new KeyEventArgs { Key = key, KeyModifiers = modifiers, Source = new TextBox() }));
        Assert.Null(StageVideoKeys.SpeedStep(new KeyEventArgs { Key = key, KeyModifiers = modifiers, Source = new Border() }, _ => true));
    }

    [Fact]
    public void V3_TaggingStagesAndBooruRouteTheSpeedKeysToTheirRunningPlayer()
    {
        string tagging = Source("Desktop/Views/Tagging/TaggingPage.Commands.cs");
        Assert.Equal(2, tagging.Split("StageVideoKeys.TryRoute(e, _panelVideo, MediaPanelKeys.TaggingClaims)").Length - 1);
        Assert.Contains("StageVideoKeys.TryRoute(e, InspectorMediaStageVideo, InspectorStageOwnerClaims)", Source("Desktop/Shell/MainWindow.InspectorMediaStage.cs"));
        Assert.Contains("StageVideoKeys.TryRoute(e, _video, OwnerClaims)", Source("Desktop/Controls/DialogMediaStage.cs"));
        Assert.Contains("_playback?.TryRouteSpeed(e)", Source("Desktop/Views/Booru/BooruMediaSidebar.cs"));
        Assert.Contains("_playback?.TryRouteSpeed(e)", Source("Desktop/Views/Booru/BooruGalleryPanel.cs"));
        // The result viewer window no longer swallows the speed keys before its composed viewer sees them.
        string window = Source("Desktop/Views/Booru/BooruResultViewerWindow.cs");
        Assert.Contains("\"video.speed-down\", \"video.speed-up\", \"video.speed-reset\", \"video.speed-choose\"", window);
        Assert.Contains("SpeedCommands.Any(", window);
    }

    [Fact]
    public void V4_TheDownloadsStageMenuHostLeavesTheSpeedButtonItsOwnMenu()
    {
        string stage = Source("Desktop/Shell/MainWindow.InspectorMediaStage.cs");
        Assert.Contains("bool InStage(object? source) => !FromPost(source) && !MeowChan.Desktop.StageVideoKeys.IsSpeedControl(source)", stage);
        Assert.Contains("acceptSource: InStage", stage);
        Assert.Contains("\"GalleryVideoSpeed\"", Source("Desktop/StageVideoKeys.cs"));
        Assert.Contains("Name = \"GalleryVideoSpeed\"", Source("Desktop/GalleryVideoPlayer.cs"));
    }

    [Fact]
    public void V3Astra_TheReaderMediaMenuLeavesTheSpeedButtonItsOwnMenu()
    {
        string commands = Source("Desktop/Views/Archive/ArchivePage.MediaCommands.cs");
        string handler = Between(commands, "private void OnArchiveMediaContextRequested", "ArchiveAttachmentView? attachmentView");
        Assert.Contains("if (StageVideoKeys.IsSpeedControl(source)) return;", handler);
    }
}
