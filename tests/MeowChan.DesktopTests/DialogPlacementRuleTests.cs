using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

// Rules 2.11 and 2.12 (polish plan 04.12.2026, E2/X5): a tip covers neither its control nor the neighbour (footer tips open above the
// bar, menu tips beside the menu), and only dialogs whose content grows offer maximize (R15: never one whose height follows its content, modeless or not).
[Collection("Avalonia global state")]
public sealed class DialogPlacementRuleTests
{
    [Theory]
    [InlineData(DialogSize.S, true, false, false)]
    [InlineData(DialogSize.S, true, true, false)]
    [InlineData(DialogSize.M, true, true, false)]
    [InlineData(DialogSize.M, true, false, true)]
    [InlineData(DialogSize.L, true, false, true)]
    [InlineData(DialogSize.XL, true, false, true)]
    [InlineData(DialogSize.L, true, true, false)]
    [InlineData(DialogSize.S, false, false, true)]
    // R15: a window whose height follows its content has nothing to maximize, modeless or not (StartupFolderWindow, ProfileCopyWindow).
    [InlineData(DialogSize.M, false, true, false)]
    [InlineData(DialogSize.S, false, true, false)]
    [InlineData(DialogSize.L, false, true, false)]
    [InlineData(DialogSize.L, false, false, true)]
    public void OnlyDialogsWhoseContentGrowsOfferMaximize(DialogSize size, bool modal, bool heightToContent, bool offers) =>
        Assert.Equal(offers, DialogWindow.OffersMaximize(size, modal, heightToContent));

    [Fact]
    public void ShortListsCanGrowAndRespectManualResizing() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Window dialog = DialogWindow.Create("List", DialogSize.L, modal: false);
        DialogContentSize sizing = new();
        dialog.Show();
        try
        {
            foreach (double height in new[] { 520d, 580d })
            {
                sizing.Update(dialog, true, new Size(760, height));
                ContextGestures.Settle(dialog);
                Assert.Equal(height, dialog.ClientSize.Height);
            }
            sizing.Update(dialog, false, default);
            ContextGestures.Settle(dialog);
            Assert.Equal(WorkspaceMetrics.DialogPreferredSize(DialogSize.L), dialog.ClientSize);
            sizing.Empty(dialog, true);
            ContextGestures.Settle(dialog);
            dialog.Height = 500;
            ContextGestures.Settle(dialog);
            sizing.Empty(dialog, true);
            ContextGestures.Settle(dialog);
            Assert.Equal(500d, dialog.ClientSize.Height);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void ModalScrimCoversOnlyTheOwnerUntilClose() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Window owner = new() { Content = new Grid(), Width = 900, Height = 750 };
        Window dialog = DialogWindow.Create("List", DialogSize.L, modal: true);
        owner.Show();
        try
        {
            _ = dialog.ShowDialog(owner);
            ContextGestures.Settle(owner);
            Border scrim = Assert.Single(owner.GetVisualDescendants().OfType<Border>(), b => b.Name == "DialogOwnerScrim");
            Assert.NotNull(scrim.Background);
            Assert.False(scrim.IsHitTestVisible);
            Assert.Equal(Assert.IsType<OverlayLayer>(scrim.Parent).Bounds.Size, scrim.Bounds.Size);
            dialog.Close();
            Assert.DoesNotContain(scrim, owner.GetVisualDescendants());
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void TheFactoryAppliesTheRuleAndADialogCanDecideForItself() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Window prompt = DialogWindow.Create("Prompt", DialogSize.S, modal: true, heightToContent: true);
            Window list = DialogWindow.Create("List", DialogSize.L, modal: true);
            Window firstRun = DialogWindow.Create("First run", DialogSize.L, modal: true, maximize: false);
            Window tags = DialogWindow.Create("Tags", DialogSize.M, modal: true, maximize: true);
            Assert.False(prompt.CanMaximize);
            Assert.True(prompt.CanResize); // long languages may still widen it by its edges
            Assert.True(list.CanMaximize);
            Assert.False(firstRun.CanMaximize);
            Assert.True(tags.CanMaximize);
            Window modelessFit = DialogWindow.Create("Startup folder", DialogSize.M, modal: false, heightToContent: true);
            Window modelessList = DialogWindow.Create("Workbench", DialogSize.L, modal: false);
            Assert.False(modelessFit.CanMaximize);
            Assert.True(modelessList.CanMaximize);
            Assert.False(WindowChromePolicy.CanToggleMaximize(WindowState.Normal, prompt.CanMaximize, prompt.CanResize));
        });

    [Fact]
    public void FooterTipsOpenAboveTheBarAndClearOfTheButtons() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TransientPopupPolicy.Install();
            Button discard = new() { Name = "Discard", Content = "Discard draft" };
            Button save = new() { Name = "Save", Content = "Save" };
            ToolTip tip = new() { Content = "Discard the unsaved changes of this section and keep the saved settings." };
            ToolTip.SetTip(discard, tip);
            Border footer = DialogFooter.Build(save, [discard]);
            Button elsewhere = ViewportToolTip.OpenAbove(new Button { Content = "Bar action" });
            Button plain = new() { Content = "Plain" };
            Grid frame = DialogFrame.Build(null, new StackPanel { Children = { elsewhere, plain } }, footer);
            Window window = new() { Width = 640, Height = 360, Content = frame, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                window.UpdateLayout();
                Assert.True(ViewportToolTip.PrefersAbove(discard));
                Assert.True(ViewportToolTip.PrefersAbove(save));
                Assert.True(ViewportToolTip.PrefersAbove(elsewhere));
                Assert.Contains(ViewportToolTip.AboveClass, elsewhere.Classes);
                Assert.False(ViewportToolTip.PrefersAbove(plain));
                Assert.Same(ViewportToolTip.Place, ToolTip.GetCustomPopupPlacementCallback(plain));

                WorkspaceToolTipTests.CheckHover(window, discard, bounds =>
                {
                    Assert.True(tip.IsAttachedToVisualTree());
                    Assert.True(bounds.Bottom <= WorkspaceToolTipTests.Bounds(discard, window).Top - 6);
                    Assert.True(bounds.Bottom <= WorkspaceToolTipTests.Bounds(save, window).Top - 6);
                });
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AMenuItemTipOpensBesideTheMenu() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TransientPopupPolicy.Install();
            MenuItem entry = new() { Header = "Show last results", IsEnabled = false };
            MenuItem topLevel = new() { Header = "Downloads", Items = { entry } };
            ToolTip.SetTip(entry, "No results yet in this session.");
            ToolTip.SetShowOnDisabled(entry, true);
            ToolTip.SetShowDelay(entry, 0);
            Window window = new() { Width = 720, Height = 300, Content = new Menu { Items = { topLevel } }, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                window.UpdateLayout();
                topLevel.IsSubMenuOpen = true;
                ContextGestures.Settle(window);
                Assert.Equal(PlacementMode.Custom, ToolTip.GetPlacement(entry));
                Assert.Same(ViewportToolTip.PlaceBeside, ToolTip.GetCustomPopupPlacementCallback(entry));
                Assert.Same(ViewportToolTip.Place, ToolTip.GetCustomPopupPlacementCallback(topLevel));

                Rect row = WorkspaceToolTipTests.Bounds(entry, window);
                window.MouseMove(row.Center);
                ContextGestures.Settle(window);
                Assert.True(ToolTip.GetIsOpen(entry));
                Popup submenu = Assert.Single(window.OpenedPopups);
                PopupContentAssertions.Rendered(submenu, "Menu bar submenu");
                Popup popup = Assert.Single(submenu.OpenedPopups, item => item.PlacementTarget == entry);
                var tip = Assert.IsType<ToolTip>(PopupContentAssertions.Rendered(popup, "Menu item tooltip"));
                Rect bounds = WorkspaceToolTipTests.Bounds(tip, window);
                Assert.True(bounds.Left >= row.Right + 6);
            }
            finally { window.Close(); }
        });
}
