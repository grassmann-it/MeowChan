using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruResultStatusWorkTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuingOneOriginalKeepsTheCardsAndUpdatesOnlyItsStatus(bool grid) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 20);
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 820, Height = 620 };
        try
        {
            window.Show();
            page.View.RestoreResultView(grid ? BooruResultView.Grid : BooruResultView.List, MediaTileSize.Medium);
            page.View.RestoreMediaSidebar(false);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            ContextGestures.Settle(window);

            Control[] before = Cards();
            Assert.Equal(20, before.Length);
            Control last = before[^1];
            last.BringIntoView();
            Assert.True(last.Focus(NavigationMethod.Tab));
            ContextGestures.Settle(window);
            ScrollViewer scroll = SidePanelDesignTests.ById<ScrollViewer>(page, "BooruResultScroll");
            CheckBox selection = SidePanelDesignTests.ById<CheckBox>(last, "BooruSelect:120");
            selection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(selection.IsChecked);
            Image? preview = null;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                preview = last.GetVisualDescendants().OfType<Image>()
                    .SingleOrDefault(image => AutomationProperties.GetAutomationId(image) == "BooruPreview:120");
                return preview?.Source is not null;
            }, "the focused preview");
            Image picture = Assert.IsType<Image>(preview);
            var bitmap = picture.Source;
            var offset = scroll.Offset;
            Assert.True(offset.Y > 0);
            string?[] help = before.Select(AutomationProperties.GetHelpText).ToArray();

            BooruComponentDispatcher.Wait(page.Model.Search.LoadOriginalAsync("120"));
            ContextGestures.Settle(window);

            Control[] after = Cards();
            Assert.Equal(20, after.Length);
            Assert.Equal(0, after.Where((card, index) => !ReferenceEquals(card, before[index])).Count());
            Assert.Single(after.Where((card, index) => AutomationProperties.GetHelpText(card) != help[index]));
            Assert.NotEqual(help[^1], AutomationProperties.GetHelpText(last));
            Assert.Same(last, window.FocusManager!.GetFocusedElement());
            Assert.Equal(offset, scroll.Offset);
            Assert.True(selection.IsChecked);
            Assert.Same(bitmap, picture.Source);
            Assert.Equal(BooruRowLoad.Queued, page.Model.Search.View.Rows[^1].Load);
            if (grid)
                Assert.False(SidePanelDesignTests.ById<Button>(last, BooruWorkbenchView.LoadPrefix + "120").IsEnabled);
            else
                Assert.True(SidePanelDesignTests.ById<Button>(last, BooruWorkbenchView.CancelLoadPrefix + "120").IsEnabled);

            harness.Queue.States["120"] = BooruLocalState.Loaded;
            harness.Queue.SavedLengths["120"] = 1024;
            harness.Queue.RaiseLocalStatesChanged();
            ContextGestures.Settle(window);
            Assert.Equal(BooruRowLoad.AlreadyLoaded, page.Model.Search.View.Rows[^1].Load);
            Assert.Same(last, Cards()[^1]);
            Assert.True(last.GetVisualDescendants().OfType<Border>().Single(mark => mark.Name == "BooruResultLocal:120").IsVisible);

            page.Model.Search.SetLoadFilter(BooruLoadFilter.Saved);
            ContextGestures.Settle(window);
            Assert.Equal("BooruResult:120", Assert.Single(Cards()).Name);
        }
        finally { window.Close(); }

        Control[] Cards() => page.GetVisualDescendants().OfType<Control>()
            .Where(control => control.Name?.StartsWith("BooruResult:", StringComparison.Ordinal) == true).ToArray();
    });
}
