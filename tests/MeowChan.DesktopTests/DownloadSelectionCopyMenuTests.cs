using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadSelectionCopyMenuTests
{
    private static readonly MethodInfo BuildDownloadMenuMethod = typeof(MainWindow)
        .GetMethod("BuildDownloadMenu", BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Fact]
    public void SelectionCopyMenuDeduplicatesAndIgnoresBlankUrlsAndDisablesWhenEmpty() => Run(async fixture =>
    {
        Texts.SetLanguage("en");
        MainWindow window = fixture.Window;
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("initial");
        DataGrid grid = fixture.Threads;
        DesktopThreadEntry[] rows =
        [
            Thread(1, "https://downloads.invalid/a/thread/1"),
            Thread(2, "https://downloads.invalid/a/thread/2"),
            Thread(3, "https://downloads.invalid/a/thread/1"),
            Thread(4, "   ")
        ];
        fixture.ShowRows(rows, []);
        fixture.Select(1, 2, 3, 4);

        ContextMenu menu = Assert.IsType<ContextMenu>(grid.ContextMenu);
        BuildDownloadMenuMethod.Invoke(window, [grid, menu]);
        MenuItem copyItem = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "selection.copy-links"));
        Assert.True(copyItem.IsEnabled);
        Assert.Equal("Copy link(s) (2)", copyItem.Header);

        string expected = "https://downloads.invalid/a/thread/1" + Environment.NewLine + "https://downloads.invalid/a/thread/2";
        copyItem.Command!.Execute(null);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        while (await clipboard.TryGetTextAsync() != expected)
            await Task.Delay(10, deadline.Token);
        Assert.Equal(expected, await clipboard.TryGetTextAsync());

        // Selecting only the blank-URL row disables selection.copy-links.
        fixture.Select(4);
        BuildDownloadMenuMethod.Invoke(window, [grid, menu]);
        MenuItem disabledCopy = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "selection.copy-links"));
        Assert.False(disabledCopy.IsEnabled);
    });

    [Theory]
    [InlineData("en", "Barebones")]
    [InlineData("en", "Simple")]
    [InlineData("en", "Advanced")]
    [InlineData("de", "Barebones")]
    [InlineData("de", "Simple")]
    [InlineData("de", "Advanced")]
    [InlineData("ru", "Barebones")]
    [InlineData("ru", "Simple")]
    [InlineData("ru", "Advanced")]
    [InlineData("pl", "Barebones")]
    [InlineData("pl", "Simple")]
    [InlineData("pl", "Advanced")]
    public void CopyListUrlsRemainsReachableAt760DipAcrossLongLanguages(string language, string mode) => Run(fixture =>
    {
        Texts.SetLanguage(language);
        try
        {
            MainWindow window = fixture.Window;
            ActionToolBar toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
            Button copy = fixture.Find<Button>("CopyListUrlsButton");
            fixture.ShowRows([Thread(1, "https://downloads.invalid/a/thread/1"), Thread(2, "https://downloads.invalid/a/thread/2")], []);
            fixture.CallWindow("LocalizeWorkspace");
            BooruReviewTestPlatform.Resize(window, 760);
            fixture.Layout();
            Assert.Equal(760, window.ClientSize.Width);

            Button intake = fixture.Find<Button>("DownloadsIntakeMenuButton");
            MenuFlyout menu = Assert.IsType<MenuFlyout>(intake.Flyout);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => CommandBindings.ActionId(item) == "watch.copy-all-links");
            bool overflow = toolbar.OverflowHost!.Children.Contains(copy);
            Assert.Equal(!overflow, toolbar.DirectHost!.Children.Contains(copy));
            Assert.Equal(overflow, toolbar.More!.IsVisible);
            Assert.Equal(Texts.T("downloads.copyListUrls", 2), AutomationProperties.GetName(copy));
            Assert.True(copy.IsEnabled && copy.Focusable);
            Button reachable = overflow ? toolbar.More! : copy;
            Assert.True(reachable.IsEffectivelyVisible && reachable.IsEnabled && reachable.Focusable);
            Point? rightEdge = reachable.TranslatePoint(new Point(reachable.Bounds.Width, 0), window);
            Assert.NotNull(rightEdge);
            Assert.InRange(rightEdge.Value.X, reachable.Bounds.Width, window.Bounds.Width + 1);
            return Task.CompletedTask;
        }
        finally
        {
            Texts.SetLanguage("en");
        }
    }, workspaceMode: mode);
}
