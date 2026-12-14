using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruViewFlyoutTests
{
    [Fact]
    public void ResetRestoresNewProfileTileInfoAndRespectsLockAndListMode() =>
        BooruMediaSidebarTests.InWindow((harness, model, view, window) =>
        {
            harness.Serve(pages: 1, perPage: 3);
            view.SetResultView(BooruResultView.Grid, save: false);
            BooruMediaSidebarTests.Search(model, view);
            ContextGestures.Settle(window);
            var trigger = Assert.Single(view.GetVisualDescendants().OfType<Button>(), b => b.Name == "BooruViewButton");
            var flyout = Assert.IsType<Flyout>(trigger.Flyout);
            List<BooruTileInfo> saved = [];
            view.SaveTileInfo = saved.Add;
            List<BooruTileFit> savedFit = [];
            view.SaveTileFit = savedFit.Add;
            Open();
            var fit = Editor<ToggleButton>("booru.tiles.fit.letterbox");
            var crop = Editor<ToggleButton>("booru.tiles.fit.crop");
            Control surface = Assert.IsAssignableFrom<Control>(flyout.Content);
            Assert.Same(fit.GetVisualParent(), crop.GetVisualParent());
            Assert.True(fit.Bounds.X < crop.Bounds.X);
            double seam = DesignTokenContract.PhysicalHairlineDip(LayoutHelper.GetLayoutScale(surface));
            Assert.Equal(seam, fit.Bounds.Right - crop.Bounds.Left, precision: 3);
            Assert.Equal(new Config().BooruTileFit == "Crop", crop.IsChecked);
            ContextGestures.Click(fit);
            Assert.True(Editor<ToggleButton>("booru.tiles.fit.letterbox").IsChecked);
            Assert.False(Editor<ToggleButton>("booru.tiles.fit.crop").IsChecked);
            Assert.Equal(BooruTileFit.Letterbox, Assert.Single(savedFit));
            Assert.Equal("Hover", new Config().BooruTileInfo);
            Assert.True(Choice("hover").IsChecked);
            ContextGestures.Click(Choice("off"));
            Assert.True(Choice("off").IsChecked);
            Assert.Equal(BooruTileInfo.Off, Assert.Single(saved));
            ContextGestures.Click(Editor<Button>("booru.view.reset"));
            ContextGestures.Settle(window);
            Assert.False(flyout.IsOpen);
            Assert.Equal(new[] { BooruTileInfo.Off, BooruTileInfo.Hover }, saved);

            Open();
            Assert.True(Choice("hover").IsChecked);
            Assert.False(Choice("off").IsChecked);
            ContextGestures.Click(Choice("off"));
            flyout.Hide();
            view.SetMediaSidebarLayoutLock(true, save: false);
            Open();
            Button locked = Editor<Button>("booru.view.reset");
            Assert.False(locked.IsEnabled);
            locked.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(flyout.IsOpen);
            Assert.True(Choice("off").IsChecked);
            Assert.Equal(new[] { BooruTileInfo.Off, BooruTileInfo.Hover, BooruTileInfo.Off }, saved);
            flyout.Hide();

            view.SetResultView(BooruResultView.List, save: false);
            Open();
            Assert.DoesNotContain(surface.GetVisualDescendants().OfType<Control>(), control =>
                AutomationProperties.GetAutomationId(control)?.StartsWith("booru.tiles.", StringComparison.Ordinal) == true);
            Assert.Equal(new[] { BooruTileInfo.Off, BooruTileInfo.Hover, BooruTileInfo.Off }, saved);
            flyout.Hide();

            void Open()
            {
                ContextGestures.Settle(window);
                ContextGestures.Click(trigger);
                ContextGestures.Settle(window);
                Assert.True(flyout.IsOpen);
                Assert.Same(trigger, flyout.Target);
            }

            ToggleButton Choice(string value) => Editor<ToggleButton>("booru.tiles.info." + value);
            T Editor<T>(string id) where T : Control =>
                Assert.Single(Assert.IsAssignableFrom<Control>(flyout.Content).GetVisualDescendants().OfType<T>(),
                    control => AutomationProperties.GetAutomationId(control) == id);
        });
}
