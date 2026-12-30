using System.Reflection;
using Avalonia;
using Avalonia.Media;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class GalleryVideoPlayerMenuTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(1, false)]
    [InlineData(1.5, false)]
    [InlineData(1, true)]
    [InlineData(1.5, true)]
    public void CatalogIconsAndLocalizedLabelsFitThePlayerMenuAcrossBundledLanguages(double scale, bool largerText) => WithPlayer((player, anchor) =>
    {
        TopLevel.GetTopLevel(anchor)!.SetRenderScaling(scale);
        player.ObserveAudioTracks([new(1, "Original"), new(2, ""), new(3, "Commentary")], 1);
        if (largerText)
            foreach (MenuItem item in player.PlayerMenu.Items.OfType<MenuItem>()) item.FontSize = 20;

        foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            ReaderFonts.Apply(Application.Current!, language);
            Texts.SetLanguage(language);
            Assert.Equal(language, Texts.Language);
            MenuItem[] rows = Open(player, anchor);
            TopLevel popup = TopLevel.GetTopLevel(rows[0])!;
            popup.SetRenderScaling(scale);
            Settle(rows[0]);
            Assert.Equal(scale, popup.RenderScaling);
            string[] commands = ["video.speed-choose", "video.audio-track", "video.snapshot", "gallery.rotate", "video.loop"];
            MenuIconAudit.Verify("video-player", rows, VideoRates.Choices.Select((_, index) =>
                new MenuIconAudit.Exception("video-player", "GalleryVideoMenuSpeed/GalleryVideoMenuSpeedChoices." + index,
                    "Playback rate value.")).Concat(Enumerable.Range(0, 3).Select(index =>
                new MenuIconAudit.Exception("video-player", "GalleryVideoMenuAudio/GalleryVideoAudioTrack:" + (index + 1),
                    "Audio track value."))).ToArray());
            Assert.Equal(commands.Select(id => CommandCatalog.Get(id).Icon), rows.Select(MenuIcons.KeyOf));
                Assert.Equal(MenuItemToggleType.CheckBox, rows[4].ToggleType);
            MenuItem repeat = Assert.Single(rows, row => MenuIcons.KeyOf(row) == CommandCatalog.Get("video.loop").Icon);
            Assert.Equal(repeat.IsChecked, AssertChipLayout(repeat).Background != null);

            AssertLayout(rows[0], Texts.T("viewer.video.speedMenu"));
            AssertLayout(rows[1], Texts.T("viewer.video.audioTrack"));
            var menu = Assert.IsAssignableFrom<MenuBase>(rows[0].FindAncestorOfType<MenuBase>());
            Assert.InRange(menu.Bounds.Width, MenuLayout.DefaultMinimumWidth - 1, MenuLayout.DefaultMaximumWidth + 1);
            Assert.Null(rows[0].InputGesture);
            Assert.Null(rows[1].InputGesture);
            Assert.True(rows[0].Focus(NavigationMethod.Directional));
            SendKey(rows[0], Key.Right);
            Assert.True(rows[0].IsSubMenuOpen);
            Popup submenu = Assert.Single(rows[0].GetVisualDescendants().OfType<Popup>(), candidate => candidate.Name == "PART_Popup");
            PopupContentAssertions.Rendered(submenu, "Gallery video playback rates");
            var rates = AssertChoices(rows[0], VideoRates.Choices.Select(GalleryVideoPlayer.RateLabel), "1×");
            foreach (MenuItem rate in rates)
            {
                MenuStateChip chip = AssertChipLayout(rate);
                Assert.Null(chip.Background);
                Assert.Null(chip.BorderBrush);
                Border mark = Assert.Single(chip.GetVisualDescendants().OfType<Border>(), part => part.Name == "PART_CheckBar");
                Assert.Equal(rate.IsChecked, mark.IsEffectivelyVisible);
            }
            SendKey(Assert.IsType<MenuItem>(rows[0].Items[0]), Key.Left);
            Assert.False(rows[0].IsSubMenuOpen);
            Assert.True(rows[0].IsFocused);
            if (language is "de" or "ja") CaptureMenu(popup, language, scale);
            SendKey(rows[0], Key.Escape);
            Assert.False(player.PlayerMenu.IsOpen);
            Assert.True(anchor.IsFocused);
        }
    });

    [Fact]
    public void OpenMenuRelocalizesWithoutReplacingFocusedAudioChoice() => WithPlayer((player, anchor) =>
    {
        Texts.SetLanguage("en");
        player.ObserveAudioTracks([new(4, "Original"), new(9, ""), new(10, "Commentary")], 9);
        MenuItem[] rows = Open(player, anchor);
        Assert.True(rows[1].Focus(NavigationMethod.Directional));
        SendKey(rows[1], Key.Right);
        MenuItem selected = Assert.IsType<MenuItem>(rows[1].Items[1]);
        Assert.True(selected.Focus(NavigationMethod.Directional));

        Texts.SetLanguage("de");
        Settle(selected);
        Assert.True(player.PlayerMenu.IsOpen);
        Assert.True(rows[1].IsSubMenuOpen);
        Assert.True(selected.IsFocused);
        Assert.Same(selected, rows[1].Items[1]);
        Assert.Equal(Texts.T("viewer.video.speedMenu"), rows[0].Header);
        Assert.Equal(Texts.T("viewer.video.audioTrack"), rows[1].Header);
        Assert.Equal(Texts.T("viewer.video.audioTrack"), ControlAutomationPeer.CreatePeerForElement(rows[1])?.GetName());
        Assert.Equal(CommandCatalog.Label("video.snapshot"), AutomationProperties.GetName(rows[2]));
        Assert.StartsWith(CommandCatalog.Label("video.snapshot"), Assert.IsType<string>(ToolTip.GetTip(rows[2])));
        AssertChoices(rows[1], ["Original", Texts.T("viewer.video.audioTrack.item", 2), "Commentary"], Texts.T("viewer.video.audioTrack.item", 2));
    });

    [Fact]
    public void RadioChoicesReflectRateAndTrackObservationsEachTimeTheMenuOpens()
    {
        List<int> requests = [];
        WithPlayer((player, anchor) =>
        {
            Texts.SetLanguage("de");
            BooruComponentDispatcher.Wait(player.ShowAsync(UnavailableVideo("first.webm"), CancellationToken.None));
            Settle(anchor);
            EnableFakeTransport(player);
            player.ObserveAudioTracks([new(4, "Original"), new(9, ""), new(10, "Commentary")], 4);
            MenuItem[] rows = Open(player, anchor);
            MenuItem[] rates = AssertChoices(rows[0], VideoRates.Choices.Select(GalleryVideoPlayer.RateLabel), "1×");
            AssertChoices(rows[1], ["Original", Texts.T("viewer.video.audioTrack.item", 2), "Commentary"], "Original");
            Assert.True(rows[0].Focus(NavigationMethod.Directional));
            SendKey(rows[0], Key.Right);
            MenuItem faster = Assert.Single(rates, choice => Equals(choice.Header, "1,5×"));
            Assert.True(faster.Focus(NavigationMethod.Directional));
            SendKey(faster, Key.Enter);
            Assert.False(player.PlayerMenu.IsOpen);
            Assert.Equal(1.5f, player.Rate);

            rows = Open(player, anchor);
            AssertChoices(rows[0], VideoRates.Choices.Select(GalleryVideoPlayer.RateLabel), "1,5×");
            MenuItem[] tracks = AssertChoices(rows[1], ["Original", Texts.T("viewer.video.audioTrack.item", 2), "Commentary"], "Original");
            Assert.True(rows[1].Focus(NavigationMethod.Directional));
            SendKey(rows[1], Key.Right);
            Assert.True(tracks[1].Focus(NavigationMethod.Directional));
            SendKey(tracks[1], Key.Enter);
            Assert.False(player.PlayerMenu.IsOpen);
            Assert.Equal(9, Assert.Single(requests));

            rows = Open(player, anchor);
            AssertChoices(rows[1], ["Original", Texts.T("viewer.video.audioTrack.item", 2), "Commentary"], Texts.T("viewer.video.audioTrack.item", 2));

            // Show runs the real medium transition; missing verified bytes keep it off the native backend.
            BooruComponentDispatcher.Wait(player.ShowAsync(UnavailableVideo("next.webm"), CancellationToken.None));
            Settle(anchor);
            Assert.False(player.PlayerMenu.IsOpen);
            Assert.False(anchor.IsEnabled);
            Assert.Equal(1f, player.Rate);
            EnableFakeTransport(player);
            rows = Open(player, anchor);
            Assert.DoesNotContain(rows, row => row.Name == "GalleryVideoMenuAudio" || row.Tag is VideoAudioTrackChoice);
            player.PlayerMenu.Hide();

            player.ObserveAudioTracks([new(6, "Single track")], 6);
            rows = Open(player, anchor);
            Assert.DoesNotContain(rows, row => row.Name == "GalleryVideoMenuAudio" || row.Tag is VideoAudioTrackChoice);
            TopLevel popup = TopLevel.GetTopLevel(rows[0])!;
            CaptureMenu(popup, "de-single-track", popup.RenderScaling);
            player.PlayerMenu.Hide();

            player.ObserveAudioTracks([new(2, "Dub"), new(3, "Director")], 3);
            rows = Open(player, anchor);
            MenuItem[] choices = rows.Where(row => row.Tag is VideoAudioTrackChoice).ToArray();
            Assert.Equal(2, choices.Length);
            Assert.All(choices, row => Assert.Empty(row.Items));
            Assert.Equal(3, Assert.IsType<VideoAudioTrackChoice>(Assert.Single(choices, row => row.IsChecked).Tag).Id);
            Assert.Equal(Texts.T("menu.inlineChoice", Texts.T("viewer.video.audioTrack"), "Dub"), choices[0].Header);
            Assert.Equal(Texts.T("menu.inlineChoice", Texts.T("viewer.video.audioTrack"), "Director"), choices[1].Header);
        }, id =>
        {
            requests.Add(id);
            return id;
        });
    }

    [Theory]
    [InlineData("video.speed-choose", "Primary+Shift+9")]
    [InlineData("video.audio-track", "Primary+Shift+0")]
    public void SubmenuCommandsRemainBindableOnMacWithoutDefaultShortcuts(string command, string binding)
    {
        Assert.Empty(EffectiveShortcutBindings.Build(null, ShortcutPlatform.MacOS).For(command));
        ShortcutGesture gesture = ShortcutGesture.Parse(binding);
        var profile = new ShortcutBindingsSection().Set(command, [gesture]);
        var mac = EffectiveShortcutBindings.Build(profile, ShortcutPlatform.MacOS);
        ShortcutGesture effective = Assert.Single(mac.For(command));
        Assert.Equal(KeyModifiers.Meta | KeyModifiers.Shift, effective.Resolve(mac.Platform).KeyModifiers);
        Assert.Equal("⇧⌘" + binding[^1], effective.Display(mac.Platform));
        Assert.DoesNotContain(mac.Issues, issue => issue.BlocksSave);
    }

    // V10: the speaker button, the key and the menu all go through the same toggle, and the reader keeps the choice for its session from it.
    [Fact]
    public void MutingByKeyOrMenuIsReportedLikeTheSpeakerButton() => WithPlayer((player, _) =>
    {
        typeof(GalleryVideoPlayer).GetField("_audioAvailable", PrivateInstance)!.SetValue(player, true);
        var lifetime = (VideoPlaybackLifetime)typeof(GalleryVideoPlayer).GetField("_lifetime", PrivateInstance)!.GetValue(player)!;
        var request = lifetime.AcceptShow(CancellationToken.None)!;
        try
        {
            List<bool> chosen = [];
            player.MuteChosen += chosen.Add;
            bool before = player.Muted;
            BooruComponentDispatcher.Wait(player.ToggleMuteAsync());
            BooruComponentDispatcher.Wait(player.ToggleMuteAsync());
            Assert.Equal([!before, before], chosen);
        }
        finally
        {
            lifetime.FinishShow(request); // DisposeAsync waits for every accepted show.
        }
    });

    private static MenuItem[] Open(GalleryVideoPlayer player, Button anchor)
    {
        Assert.True(anchor.Focus(NavigationMethod.Tab));
        Press(anchor, Key.Enter);
        Assert.True(player.PlayerMenu.IsOpen);
        PopupContentAssertions.Rendered(player.PlayerMenu.Popup, "Gallery video options");
        return player.PlayerMenu.Items.Cast<MenuItem>().ToArray();
    }

    private static MenuItem[] AssertChoices(MenuItem parent, IEnumerable<string> labels, string selected)
    {
        MenuItem[] choices = parent.Items.Cast<MenuItem>().ToArray();
        Assert.Equal(labels, choices.Select(item => Assert.IsType<string>(item.Header)));
        Assert.All(choices, item =>
        {
            Assert.Equal(MenuItemToggleType.Radio, item.ToggleType);
            Assert.Null(item.Icon);
        });
        Assert.Equal(selected, Assert.Single(choices, item => item.IsChecked).Header);
        return choices;
    }

    private static void AssertLayout(MenuItem row, string expectedLabel)
    {
        var icon = Assert.IsType<Border>(row.Icon);
        Assert.NotNull(Assert.IsType<Avalonia.Media.ImageBrush>(icon.OpacityMask).Source);
        var header = Assert.Single(row.GetVisualDescendants().OfType<ContentPresenter>(), part => part.Name == "PART_HeaderPresenter");
        var label = Assert.IsAssignableFrom<TextBlock>(header.Child);
        Assert.Equal(expectedLabel, label.Text);
        Assert.InRange(icon.Bounds.Width, 15, 17);
        Assert.InRange(icon.Bounds.Height, 15, 17);
        Assert.True(icon.TranslatePoint(new Point(icon.Bounds.Width, 0), row)!.Value.X <= label.TranslatePoint(default, row)!.Value.X + 1);
        double required = MenuLayout.TextWidth(label, expectedLabel);
        Assert.True(required <= label.Bounds.Width + 1,
            $"{Texts.Language}: {expectedLabel} needs {required} DIP, has {label.Bounds.Width} at {label.FontSize} DIP.");
        Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed, expectedLabel);
        Control chevron = Assert.Single(row.GetVisualDescendants().OfType<Control>(), part => part.Name == "PART_ExpandIcon");
        Assert.True(chevron.IsEffectivelyVisible);
        Assert.True(label.TranslatePoint(new Point(label.Bounds.Width, 0), row)!.Value.X <= chevron.TranslatePoint(default, row)!.Value.X + 1);
        Assert.InRange(row.Bounds.Width, icon.Bounds.Width + label.Bounds.Width, MenuLayout.DefaultMaximumWidth);
    }

    private static MenuStateChip AssertChipLayout(MenuItem row)
    {
        var chip = Assert.Single(row.GetVisualDescendants().OfType<MenuStateChip>());
        var header = Assert.Single(row.GetVisualDescendants().OfType<ContentPresenter>(), part => part.Name == "PART_HeaderPresenter");
        var root = Assert.Single(row.GetVisualDescendants().OfType<Border>(), part => part.Name == "PART_LayoutRoot");
        double pixel = 1 / TopLevel.GetTopLevel(row)!.RenderScaling;
        double left = root.TranslatePoint(default, row)!.Value.X + root.BorderThickness.Left + row.Padding.Left;
        double chipLeft = chip.TranslatePoint(default, row)!.Value.X;
        double headerLeft = header.TranslatePoint(default, row)!.Value.X;
        Assert.Equal(15, row.Padding.Left);
        Assert.InRange(Math.Abs(chip.Bounds.Width - MenuLayout.ChipColumn), 0, pixel);
        Assert.InRange(Math.Abs(chipLeft - left), 0, pixel);
        Assert.InRange(Math.Abs(headerLeft - (chipLeft + chip.Bounds.Width + MenuLayout.ColumnGap)), 0, pixel);
        return chip;
    }

    private static void CaptureMenu(TopLevel popup, string language, double scale)
    {
        if (Environment.GetEnvironmentVariable("MEOWCHAN_CAPTURE_VIDEO_MENU") is not { Length: > 0 } directory) return;
        using WriteableBitmap bitmap = popup.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("The menu popup did not render a frame.");
        bitmap.Save(Path.Combine(directory, $"video-menu-{language}-{scale * 100:0}.png"), PngBitmapEncoderOptions.Default);
    }

    [Fact]
    public void ARefusedSpeedHintIsVisibleOnAnEmbeddedPlayerWithTheMinimalTransport() => WithPlayer((player, _) =>
    {
        // The reader's embedded player hides its status line when the minimal bar is installed; the hint of a refused speed must still show,
        // because the line follows its text. (The gallery's own player is the same control without that call.)
        player.UseMinimalTransport();
        typeof(GalleryVideoPlayer).GetField("_rate", PrivateInstance)!.SetValue(player, 2f);
        typeof(GalleryVideoPlayer).GetField("_rateRequest", PrivateInstance)!.SetValue(player, 7);
        TextBlock status = Assert.Single(player.TransportControl.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == "GalleryVideoStatus");
        Assert.False(status.IsVisible);
        typeof(GalleryVideoPlayer).GetMethod("OnRateRejected", PrivateInstance)!.Invoke(player, [7, 2f, 1f]);
        Settle(player);
        Assert.Equal(Texts.T("viewer.video.speedRejected", GalleryVideoPlayer.RateLabel(2f), GalleryVideoPlayer.RateLabel(1f)), status.Text);
        Assert.True(status.IsVisible);
        Assert.True(status.IsEffectivelyVisible);
        Assert.True(status.Bounds.Height > 0);
        Assert.Equal(1f, player.Rate);
    });

    private static void WithPlayer(Action<GalleryVideoPlayer, Button> test, Func<int, int?>? selectAudioTrack = null) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        // The app registers Inter (Program.cs WithInterFont); without it the theme's font list falls through to an
        // installed CJK family (PingFang SC on macOS), whose full-width Cyrillic is not what users see.
        FontManager.Current.AddFontCollection(new Avalonia.Fonts.Inter.InterFontCollection());
        var player = selectAudioTrack is null ? new GalleryVideoPlayer() : new GalleryVideoPlayer(selectAudioTrack);
        var window = new Window { Width = 640, Height = 480, Content = player, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            EnableFakeTransport(player);
            Settle(window);
            test(player, Assert.IsType<Button>(player.PlayerMenuControl));
        }
        finally
        {
            player.PlayerMenu.Hide();
            window.Close();
            BooruComponentDispatcher.Wait(player.DisposeAsync().AsTask());
        }
    });

    private static void EnableFakeTransport(GalleryVideoPlayer player) =>
        typeof(GalleryVideoPlayer).GetMethod("EnableTransport", PrivateInstance)!.Invoke(player, [true]);

    private static GalleryEntry UnavailableVideo(string file)
    {
        string directory = Path.Combine(Path.GetTempPath(), file);
        string digest = new('a', 64);
        var asset = new MediaAssetReference(digest, file, "original", file, Path.Combine(directory, file), 3,
            digest, "https://offline.invalid/" + file, file, true);
        var manifest = new MediaAssetSnapshot(directory, MediaManifestStatus.Available, 3, "fixture", []);
        var key = new GalleryAssetKey(new ResourceId("test", "gallery", "1"), directory, asset.AssetId);
        return new GalleryEntry(key, manifest, asset, null, null, false, false);
    }

    private static void Press(Control control, Key key)
    {
        var top = TopLevel.GetTopLevel(control)!;
        top.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        top.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Settle(control);
    }

    private static void SendKey(Control control, Key key)
    {
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
        Settle(control);
    }

    private static void Settle(Control control)
    {
        Dispatcher.UIThread.RunJobs();
        TopLevel.GetTopLevel(control)?.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
