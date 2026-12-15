using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaMoreMenuPresenterTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PresenterCreatedBeforeOpeningSeesItemsAddedDuringOpening(bool overlayPopups) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups);
        MenuFlyout flyout = new();
        DropDownButton anchor = new() { Content = "More", Flyout = flyout };
        Window window = new() { Width = 600, Height = 450, Content = new StackPanel { Children = { anchor } } };
        MenuItem export = new() { Header = "Export all" };
        MenuItem ratings = new() { Header = "Manage saved ratings" };
        MenuItem[] entries = [export, ratings];
        MenuFlyoutContent.PopulateOnOpening(flyout, () =>
        {
            flyout.Items.Clear();
            foreach (MenuItem item in entries) flyout.Items.Add(item);
        });
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            ContextGestures.Click(anchor);
            Assert.True(flyout.IsOpen);
            var presenter = Assert.IsType<MenuFlyoutPresenter>(PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, anchor));
            Assert.Equal(2, flyout.Items.Count);
            Assert.Equal(2, presenter.Items.Count);
            Assert.Same(export, presenter.Items[0]);
            Assert.Same(ratings, presenter.Items[1]);
            PopupContentAssertions.ContainsText(presenter, "Export all");
            PopupContentAssertions.ContainsText(presenter, "Manage saved ratings");

            flyout.Hide();
            entries = [];
            flyout.ShowAt(anchor);
            Assert.False(flyout.IsOpen);
            Assert.Empty(window.OpenedPopups);

            entries = [ratings];
            flyout.ShowAt(anchor);
            Assert.Same(presenter, PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, anchor));
            Assert.Same(ratings, Assert.Single(presenter.Items));
        }
        finally { window.Close(); }
    });
}
