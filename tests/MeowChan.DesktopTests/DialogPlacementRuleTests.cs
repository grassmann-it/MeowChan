using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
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
                window.UpdateLayout();
                Assert.Equal(PlacementMode.Top, ToolTip.GetPlacement(discard));
                Assert.Equal(PlacementMode.Top, ToolTip.GetPlacement(save));
                Assert.True(ToolTip.GetVerticalOffset(discard) < 0);
                Assert.Equal(PlacementMode.Top, ToolTip.GetPlacement(elsewhere));
                Assert.Contains(ViewportToolTip.AboveClass, elsewhere.Classes);
                Assert.NotEqual(PlacementMode.Top, ToolTip.GetPlacement(plain));

                ToolTip.SetIsOpen(discard, true);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(tip.IsAttachedToVisualTree());
                Point top = tip.TranslatePoint(default, window)!.Value;
                double bottom = top.Y + tip.Bounds.Height;
                double barTop = discard.TranslatePoint(default, window)!.Value.Y;
                Assert.True(bottom <= barTop, $"tip bottom {bottom} overlaps the footer buttons at {barTop}");
                Assert.True(bottom <= save.TranslatePoint(default, window)!.Value.Y);
                ToolTip.SetIsOpen(discard, false);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AMenuItemTipOpensBesideTheMenu() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MenuItem entry = new() { Header = "Show last results", IsEnabled = false };
            MenuItem topLevel = new() { Header = "Downloads", Items = { entry } };
            ToolTip.SetTip(entry, "No results yet in this session.");
            Window window = new() { Width = 400, Height = 300, Content = new Menu { Items = { topLevel } }, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();
                topLevel.IsSubMenuOpen = true;
                window.UpdateLayout();
                Assert.Equal(PlacementMode.Right, ToolTip.GetPlacement(entry));
                Assert.True(ToolTip.GetHorizontalOffset(entry) > 0);
                Assert.NotEqual(PlacementMode.Right, ToolTip.GetPlacement(topLevel));
            }
            finally { window.Close(); }
        });
}
