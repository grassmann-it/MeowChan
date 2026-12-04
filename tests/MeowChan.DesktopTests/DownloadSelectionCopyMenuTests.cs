using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using MeowChan.Desktop;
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
    public void CopySessionUrlsRemainsReachableAt760DipAcrossLongLanguages(string language, string mode) => Run(fixture =>
    {
        Texts.SetLanguage(language);
        try
        {
            MainWindow window = fixture.Window;
            ActionToolBar toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
            Button copy = fixture.Find<Button>("CopyAllUrlsButton");
            fixture.ShowRows([Thread(1, "https://downloads.invalid/a/thread/1"), Thread(2, "https://downloads.invalid/a/thread/2")], []);
            fixture.CallWindow("LocalizeWorkspace");
            BooruReviewTestPlatform.Resize(window, 760);
            fixture.Layout();
            Assert.Equal(760, window.ClientSize.Width);

            bool direct = toolbar.DirectHost!.Children.Contains(copy);
            bool inOverflow = toolbar.OverflowHost!.Children.Contains(copy);
            Assert.True(direct ^ inOverflow,
                $"Expected watch.copy-all-links to appear either directly or in overflow for {language}/{mode} at 760 DIP (direct={direct}, inOverflow={inOverflow}).");
            Assert.Equal(Texts.T("downloads.copySessionUrls", 2), AutomationProperties.GetName(copy));
            Assert.True(copy.IsEnabled);
            Assert.True(copy.Focusable);

            if (direct)
            {
                Point? rightEdge = copy.TranslatePoint(new Point(copy.Bounds.Width, 0), toolbar);
                Assert.NotNull(rightEdge);
                Assert.InRange(rightEdge.Value.X, copy.Bounds.Width, toolbar.Bounds.Width + 1);
            }
            else
            {
                Assert.True(toolbar.More!.IsVisible);
                Assert.True(toolbar.More.IsEnabled);
                Assert.True(toolbar.More.Focusable);
            }
            return Task.CompletedTask;
        }
        finally
        {
            Texts.SetLanguage("en");
        }
    }, workspaceMode: mode);
}
