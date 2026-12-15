using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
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
    public void MenuGroupingKeepsEveryCommandIncludingItsDisabledSiblings() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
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
        });

    [Theory]
    [InlineData(960, 708)]
    [InlineData(1380, 876)]
    [InlineData(1920, 876)]
    [InlineData(2560, 876)]
    public void SettingsRowsRepackInDeclarationOrderWhenAFieldDisappears(double width, double formWidth) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using SettingsEditor editor = new(new Config { DownloadPath = profile.Path }) { IsAvailable = true };
            Window window = new() { Width = width, Height = 900, Content = editor };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                // The first appearance group contains these adjacent production fields.
                Control theme = editor.FindControl<Control>("ThemeInput")!;
                StackPanel form = theme.GetLogicalAncestors().OfType<StackPanel>()
                    .First(panel => panel.Children.OfType<Border>().Count() >= 4);
                Border[] rows = form.Children.OfType<Border>().Where(row => row.IsVisible).Take(4).ToArray();
                Assert.Equal(4, rows.Length);
                Rect[] original = rows.Select(row => new Rect(row.TranslatePoint(default, form)!.Value, row.Bounds.Size)).ToArray();
                for (int i = 1; i < rows.Length; i++)
                {
                    Assert.Equal(original[0].X, original[i].X);
                    Assert.True(original[i - 1].Y < original[i].Y);
                    Assert.Equal(original[i - 1].Bottom + form.Spacing, original[i].Y, 1);
                }
                Assert.Equal(formWidth, editor.FindControl<Grid>("SettingsContentLayout")!.Bounds.Width, 0);
                Assert.Equal(Math.Min(1088, width - 40), editor.FindControl<Grid>("SettingsFormLayout")!.Bounds.Width, 0);

                rows[1].IsVisible = false;
                ContextGestures.Settle(window);
                Assert.Equal(original[1].Y, rows[2].TranslatePoint(default, form)!.Value.Y, 1);
                rows[1].IsVisible = true;
                ContextGestures.Settle(window);
                Assert.Equal(rows, form.Children.OfType<Border>().Where(row => row.IsVisible).Take(4));
                Assert.Equal(original, rows.Select(row => new Rect(row.TranslatePoint(default, form)!.Value, row.Bounds.Size)));
            }
            finally { window.Close(); }
        });
}
