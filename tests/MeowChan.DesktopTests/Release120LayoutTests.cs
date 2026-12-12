using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class Release120LayoutTests
{
    [Theory]
    [InlineData(960, 700, 160, false)]
    [InlineData(1380, 860, 160, true)]
    [InlineData(1920, 1040, 180, false)]
    public void DockEmptyStateFitsLocalizedContentUnderItsHeader(int width, int height, int dockHeight, bool atTop) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string language = Texts.Language, mascot = MascotStore.Mode;
            var button = new Button();
            var state = WorkspaceEmptyState.Create("DockEmpty", "", button);
            state.Classes.Add("workspace-empty-icon-state");
            state.DockHorizontal = true;
            Grid content = new() { Height = dockHeight - 48, ClipToBounds = true, Children = { state } };
            var header = new Border { Height = 48 };
            StackPanel dock = new() { Children = { header, content } };
            Grid area = new() { Children = { dock } };
            dock.VerticalAlignment = atTop ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Bottom;
            var window = new Window { Width = width, Height = height, Content = area };
            try
            {
                MascotStore.SetMode(Config.MascotModeBuiltin);
                window.Show();
                foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
                {
                    Texts.SetLanguage(code);
                    button.Content = Texts.T("emptyState.media.selectFirst");
                    state.Show(Texts.T("emptyState.media.description"), button, Texts.T("emptyState.media.noPicture"));
                    ContextGestures.Settle(window);
                    Assert.True(state.TitleText!.IsEffectivelyVisible);
                    Assert.True(button.IsEffectivelyVisible);
                    Assert.True(state.MeasureDockHeight(content.Bounds.Width) > 0);
                    foreach (Control part in state.Children.Where(part => part.IsVisible && part.Bounds.Width > 0))
                    {
                        Rect bounds = new(part.TranslatePoint(default, content)!.Value, part.Bounds.Size);
                        Assert.True(bounds.Top >= 7.5 && bounds.Bottom <= content.Bounds.Height - 7.5, $"{code}: {bounds}");
                        Assert.True(bounds.Left >= 0 && bounds.Right <= content.Bounds.Width, $"{code}: {bounds}");
                    }
                }
            }
            finally
            {
                window.Close();
                Texts.SetLanguage(language);
                MascotStore.SetMode(mascot);
            }
        });

    [Fact]
    public void LandscapeStageUsesWidthAndRetainsItsHeightThroughSmallChangesAndMissingDimensions()
    {
        double landscape = DockStageMetrics.UpdateSideAspect(0, 2);
        Assert.Equal(180, DockStageMetrics.SidePictureHeight(360, 540, landscape));
        Assert.Equal(landscape, DockStageMetrics.UpdateSideAspect(landscape, 2.1));
        Assert.Equal(landscape, DockStageMetrics.UpdateSideAspect(landscape, null));
        double portrait = DockStageMetrics.UpdateSideAspect(landscape, .8);
        Assert.Equal(540, DockStageMetrics.SidePictureHeight(360, 540, portrait));
        Assert.Equal(160, DockStageMetrics.SidePictureHeight(360, 540, 4));
    }

    [Theory]
    [InlineData(240)]
    [InlineData(360)]
    [InlineData(1380)]
    public void SharedVideoTransportKeepsSeekAndTheButtonTargetsInOneRow(int width)
    {
        Border play = new(), seek = new(), time = new() { Width = 32 }, mute = new(), speed = new(), fullscreen = new(), more = new();
        var bar = new InlineVideoBarPanel(play, seek, time, mute, extras: new(seek, mute, speed, fullscreen, more))
        {
            FullscreenAvailable = true
        };
        bar.Measure(new Size(width, 32));
        bar.Arrange(new Rect(0, 0, width, 32));
        Assert.True(seek.Bounds.Width >= 80);
        Assert.True(speed.IsVisible == (width > 400) && fullscreen.IsVisible == (width > 400));
        Rect previous = default;
        foreach (Control control in bar.Children.Where(child => child.IsVisible && child.Bounds.Width > 0).OrderBy(child => child.Bounds.X))
        {
            Assert.True(control.Bounds.X >= 0 && control.Bounds.Right <= width);
            if (previous.Width > 0) Assert.True(control.Bounds.Left >= previous.Right + 7.5);
            if (control != seek && control != time) Assert.True(control.Bounds.Width >= 32 && control.Bounds.Height == 32);
            previous = control.Bounds;
        }
    }

    [Fact]
    public void MenuGroupingKeepsEveryCommandIncludingItsDisabledSiblings()
    {
        MenuItem Command(string id, bool enabled = true) => new() { Tag = id, Header = id, IsEnabled = enabled };
        MenuItem[] originals =
        [
            Command("gallery.open"), Command("media.copy-file"), Command("media.copy-path", false), Command("media.copy-file-name", false),
            Command("media.show-in-folder"), Command("media.open-external"), Command("media.similar.find"),
            Command("media.filter.onlyThread"), Command("media.trash")
        ];
        ToolTip.SetTip(originals[2], "Several selected");
        ToolTip.SetShowOnDisabled(originals[2], true);
        IReadOnlyList<Control> layout = MediaMenuLayout.Arrange(originals, MediaMenuSurface.MediaPage, MediaMenuVariant.Standard);
        foreach (MenuItem item in layout.OfType<MenuItem>()) MediaMenuBuilder.PrepareRow(item);
        var menu = new ContextMenu { ItemsSource = layout };
        MenuItem copy = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.menu.group.copy"));
        Assert.True(MenuLayout.GetIsSubmenuManaged(copy));
        Assert.Equal(3, copy.Items.Count);
        Assert.Equal("Several selected", ToolTip.GetTip(originals[2]));
        Assert.All(originals, item => Assert.Contains(item, MediaMenuBuilder.MenuItems(menu)));
        Assert.Equal(new[]
        {
            "gallery.open", "|", "media.show-in-folder", "media.open-external", "|", "media.filter.onlyThread",
            "|", "media.menu.group.copy", "media.similar.find", "|", "media.trash"
        }, menu.Items.Select(row => row is MenuItem item ? (string)item.Tag! : "|"));
        Assert.All(originals, row => Assert.True(MediaMenuLayout.HasDeclaredPosition(row), row.Tag?.ToString()));
        Assert.Same(originals[^1], menu.Items[^1]);
    }

    [Fact]
    public void SettingsRowsRepackInDeclarationOrderWhenAFieldDisappears()
    {
        Border Field() => new()
        {
            Classes = { "settings-divider" },
            Child = new Grid { Classes = { "settings-row" }, Height = 40 }
        };
        Border first = Field(), second = Field(), third = Field(), fourth = Field();
        var panel = new SettingsFormRows { Children = { first, second, third, fourth } };
        void Layout(bool wide)
        {
            panel.SetValue(SettingsFormRows.LayoutProperty, (wide, 70d));
            panel.InvalidateMeasure();
            panel.Measure(new Size(1420, 500));
            panel.Arrange(new Rect(panel.DesiredSize));
        }
        Layout(wide: true);
        Assert.Equal(first.Bounds.Left, second.Bounds.Left);
        Assert.Equal(first.Bounds.Bottom, second.Bounds.Top);
        Assert.Equal(first.Bounds.Top, third.Bounds.Top);
        Assert.True(first.Bounds.Right < third.Bounds.Left);
        Assert.Equal(third.Bounds.Bottom, fourth.Bounds.Top);
        second.IsVisible = false;
        Layout(wide: true);
        Assert.Equal(first.Bounds.Top, third.Bounds.Top);
        Assert.True(first.Bounds.Right < third.Bounds.Left);
        Assert.Equal(third.Bounds.Left, fourth.Bounds.Left);
        Assert.Equal(third.Bounds.Bottom, fourth.Bounds.Top);
        Layout(wide: false);
        Assert.Equal(first.Bounds.Left, third.Bounds.Left);
        Assert.True(first.Bounds.Bottom <= third.Bounds.Top);
    }
}
