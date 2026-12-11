using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class WorkspaceToolTipTests
{
    [Fact]
    public void SavedMediaActionTooltipStaysOpenWithoutDimmingTheOtherActions() =>
        SavedMediaReaderTests.Run((page, window) =>
        {
            TransientPopupPolicy.Install();
            page.ArchiveColumnModePreference = WorkViewSetting.AdvancedName;
            page.OpenMediaGallery = (_, _, _) => Task.CompletedTask;
            page.AddToTagQueue = _ => Task.FromResult(string.Empty);
            page.FindControl<ListBox>("ArchiveMediaTiles")!.SelectedIndex = 0;
            ContextGestures.Settle(window);

            ActionToolBar bar = page.FindControl<ActionToolBar>("ReaderMediaActions")!;
            // The profile can fit more of the saved-media actions with icon-only labels.
            Assert.True(bar.SetLabelLayout(ToolbarLayout.Default with { Labels = ToolbarLabels.Icons }));
            ContextGestures.Settle(window);
            Button gallery = page.FindControl<Button>("ArchiveMediaSelectionGallery")!;
            Panel host = bar.DirectHost!;
            Assert.Contains(gallery, host.Children);
            Button[] siblings = host.Children.OfType<Button>().Where(button => button != gallery && button.IsEffectivelyVisible).ToArray();
            Assert.Contains(siblings, button => button.Name == "ArchiveMediaSelectionExport");
            double[] idleOpacity = Opacity();
            CheckHover(window, gallery, tipBounds =>
            {
                Assert.Equal(idleOpacity, Opacity());
                Assert.All(siblings, button => Assert.False(tipBounds.Intersects(Bounds(button, window))));
            });

            double[] Opacity() => [bar.Opacity, host.Opacity, .. siblings.SelectMany(button => button.GetSelfAndVisualDescendants())
                .Select(visual => visual.Opacity)];
        }, gridPreference: true);

    [Fact]
    public void FooterTitleBarAndToolbarTooltipsStayOpenClearOfTheirButtons() =>
        DownloadWindowFixture.Run(fixture =>
        {
            fixture.Layout();
            Window window = fixture.Window;
            Button footer = fixture.Find<Button>("SettingsNavigationButton");
            Button title = fixture.Find<Button>("BrandAboutButton");
            CheckHover(window, footer, tip => Assert.True(tip.Bottom <= Bounds(footer, window).Top - 6));
            CheckHover(window, title, tip => Assert.True(tip.Top >= Bounds(title, window).Bottom + 6));
            fixture.ShowThreads([DownloadWindowFixture.Thread(1)]);
            CheckHover(window, fixture.Find<Button>("DownloadFilterButton"));
            return Task.CompletedTask;
        }, preparePlatform: TransientPopupPolicy.Install);

    [Theory]
    [InlineData("footer-band")]
    [InlineData("workspace-dialog-footer")]
    [InlineData("gallery-footer-tips")]
    [InlineData("tip-above")]
    public void TheCurrentFooterOrAnchorClassChoosesTheSideWhenBothSidesFit(string marker) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        Button anchor = new() { Content = "Action" };
        StackPanel children = new() { Children = { anchor } };
        Border footer = new() { Child = children, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Control marked = marker switch
        {
            "gallery-footer-tips" => children,
            "tip-above" => anchor,
            _ => footer
        };
        ToolTip.SetTip(anchor, "Tooltip");
        Window window = new() { Width = 480, Height = 300, Content = footer, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            CheckHover(window, anchor, tip => Assert.True(tip.Top >= Bounds(anchor, window).Bottom + 6));
            marked.Classes.Add(marker);
            CheckHover(window, anchor, tip => Assert.True(tip.Bottom <= Bounds(anchor, window).Top - 6));
            marked.Classes.Remove(marker);
            CheckHover(window, anchor, tip => Assert.True(tip.Top >= Bounds(anchor, window).Bottom + 6));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TooltipUsesTheOtherSideIfThePreferredSideHasNoSpace(bool anchorAtTop) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups: false);
            TransientPopupPolicy.Install();
            Button anchor = new()
            {
                Content = "Action", HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = anchorAtTop ? VerticalAlignment.Top : VerticalAlignment.Bottom
            };
            if (anchorAtTop) ViewportToolTip.OpenAbove(anchor);
            ToolTip.SetTip(anchor, "Tooltip");
            Window window = new() { Width = 400, Height = 200, Content = anchor, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                CheckHover(window, anchor, tip =>
                {
                    Rect button = Bounds(anchor, window);
                    Assert.True(anchorAtTop ? tip.Top >= button.Bottom + 6 : tip.Bottom <= button.Top - 6);
                    Assert.True(new Rect(window.ClientSize).Contains(tip));
                });
            }
            finally { window.Close(); }
        });

    internal static Rect Bounds(Visual visual, Window window) =>
        new Rect(visual.Bounds.Size).TransformToAABB(visual.TransformToVisual(window)!.Value);

    internal static void CheckHover(Window window, Button anchor, Action<Rect>? checkBounds = null)
    {
        Assert.NotNull(ToolTip.GetTip(anchor));
        Assert.True(anchor.IsEffectivelyVisible && anchor.IsEffectivelyEnabled);
        ToolTip.SetShowDelay(anchor, 0);
        window.MouseMove(new Point(-1, -1));
        ContextGestures.Settle(window);
        Rect button = Bounds(anchor, window);
        Assert.True(button.Width > 2 && button.Height > 2);
        int exits = 0, openings = 0;
        anchor.PointerExited += (_, _) => exits++;
        ToolTip.AddToolTipOpeningHandler(anchor, (_, _) => openings++);

        window.MouseMove(button.Center);
        ContextGestures.Settle(window);
        Assert.True(ToolTip.GetIsOpen(anchor));
        Popup popup = Assert.Single(window.OpenedPopups, item => item.PlacementTarget == anchor && item.Child is ToolTip);
        ToolTip tip = Assert.IsType<ToolTip>(popup.Child);
        OverlayPopupHost host = Assert.IsType<OverlayPopupHost>(tip.FindAncestorOfType<OverlayPopupHost>());
        Assert.True(popup.IsUsingOverlayLayer);
        Assert.False(popup.IsHitTestVisible);
        Assert.False(host.IsHitTestVisible);
        AssertOpen();

        window.InvalidateArrange();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        ContextGestures.Settle(window);
        AssertOpen();
        window.MouseMove(button.Center + new Point(1, 0));
        ContextGestures.Settle(window);
        AssertOpen();

        window.MouseMove(new Point(-1, -1));
        ContextGestures.Settle(window);
        Assert.False(ToolTip.GetIsOpen(anchor));
        Assert.Equal(1, exits);

        void AssertOpen()
        {
            Assert.True(anchor.IsPointerOver);
            Assert.True(ToolTip.GetIsOpen(anchor));
            Assert.True(popup.IsOpen);
            Assert.Equal(1, openings);
            Assert.Equal(0, exits);
            Rect bounds = Bounds(host, window);
            Rect anchorBounds = Bounds(anchor, window);
            Assert.True(bounds.Width > 0 && bounds.Height > 0);
            Assert.False(bounds.Intersects(anchorBounds));
            Assert.True(bounds.Bottom <= anchorBounds.Top - 6 || bounds.Top >= anchorBounds.Bottom + 6,
                $"Tooltip {bounds}, button {anchorBounds}");
            checkBounds?.Invoke(bounds);
        }
    }
}
