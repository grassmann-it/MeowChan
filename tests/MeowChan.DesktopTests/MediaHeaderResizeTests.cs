using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaHeaderResizeTests
{
    [Theory]
    [InlineData("MediaFocus", "media.toolbar.focus", "en")]
    [InlineData("MediaRefresh", "media.toolbar.refresh", "de")]
    [InlineData("MediaLayout", "media.toolbar.layout", "fr")]
    public void BarebonesMovesTheOriginalToolAtTheRowBoundaryAndRetainsKeyboardFocus(string name, string id, string language) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            Texts.SetLanguage(language);
            MediaPage page = new(_ => throw new InvalidOperationException("The toolbar does not read the library.")) { IsAvailable = true };
            Window window = new() { Width = 1920, Height = 750, Content = page };
            try
            {
                page.ApplyWorkView(WorkView.Barebones, viewChanged: true);
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Button tool = page.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);
                Button more = page.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaMore");
                MenuFlyout menu = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
                void Layout(double width)
                {
                    page.ToolbarRow.MaxWidth = width;
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.Equal(width, page.ToolbarRow.Bounds.Width);
                }

                int narrow = 560, wide = 949;
                Layout(narrow);
                Assert.False(tool.IsEffectivelyVisible);
                Layout(wide);
                Assert.True(tool.IsEffectivelyVisible);
                while (wide - narrow > 1)
                {
                    int mid = (wide + narrow) / 2;
                    Layout(mid);
                    if (tool.IsEffectivelyVisible) wide = mid;
                    else narrow = mid;
                }
                int boundary = wide;
                Layout(boundary);
                StackPanel Group(string groupName) => page.ToolbarRow.Children.OfType<StackPanel>().Single(group => group.Name == groupName);
                PrefixedComboBox sort = Group("MediaToolbarSort").Children.OfType<PrefixedComboBox>().Single();
                double natural = page.NameFilter.MinWidth + page.ToolbarRow.ColumnDefinitions[2].MinWidth + Group("MediaToolbarQuery").DesiredSize.Width
                    + Group("MediaToolbarSort").DesiredSize.Width - (sort.ShowsPrefix ? sort.PrefixRoom : 0) + Group("MediaToolbarEnd").DesiredSize.Width;
                Assert.InRange(natural, boundary - 0.99, boundary);
                for (int pass = 0; pass < 3; pass++)
                {
                    if (pass == 1) Layout(1200);
                    if (pass == 2) Layout(560);
                    Layout(boundary);
                    Assert.True(tool.IsEffectivelyVisible);
                    page.ApplyWorkView(WorkView.Barebones, viewChanged: false);
                    Layout(boundary);
                    Assert.True(tool.IsEffectivelyVisible);
                    Assert.DoesNotContain(id, page.HeaderMoreIds);
                }
                Assert.True(tool.IsEffectivelyVisible && tool.Focus(NavigationMethod.Tab));
                Assert.DoesNotContain(id, page.HeaderMoreIds);
                Layout(boundary - 1);
                Assert.False(tool.IsEffectivelyVisible);
                Assert.Single(page.HeaderMoreIds, entry => entry == id);
                if (name == "MediaFocus")
                {
                    // Dropping focus alone frees enough room for both of the other measured actions.
                    Assert.True(Group("MediaToolbarEnd").Children.OfType<Button>().Single(button => button.Name == "MediaRefresh").IsEffectivelyVisible);
                    Assert.True(Group("MediaToolbarEnd").Children.OfType<Button>().Single(button => button.Name == "MediaLayout").IsEffectivelyVisible);
                    Assert.DoesNotContain("media.toolbar.refresh", page.HeaderMoreIds);
                    Assert.DoesNotContain("media.toolbar.layout", page.HeaderMoreIds);
                }
                Assert.Same(more, window.FocusManager!.GetFocusedElement());
                Layout(boundary);
                Assert.Same(tool, window.FocusManager.GetFocusedElement());

                Layout(boundary - 1);
                menu.ShowAt(more);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                MenuItem entry = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "MediaLayoutSubmenu" && name == "MediaLayout"
                    || Equals(item.Tag, id) || name == "MediaFocus" && CommandBindings.ActionId(item) == "media.focus-mode");
                Assert.True(entry.Focus(NavigationMethod.Tab));
                Layout(boundary);
                Assert.False(menu.IsOpen);
                Assert.DoesNotContain(id, page.HeaderMoreIds);
                Assert.True(tool.IsEffectivelyVisible);
                Assert.Same(tool, window.FocusManager.GetFocusedElement());
                Assert.Equal(page.HeaderMoreIds.Count > 0, more.IsVisible);

                Layout(boundary - 1);
                Assert.True(page.NameFilter.Focus(NavigationMethod.Tab));
                Assert.True(more.Focus(NavigationMethod.Tab));
                Layout(boundary);
                Assert.Same(more, window.FocusManager.GetFocusedElement());

                Assert.True(page.NameFilter.Focus(NavigationMethod.Tab));
                Layout(boundary - 1);
                Layout(boundary);
                Assert.True(page.NameFilter.IsKeyboardFocusWithin);
            }
            finally
            {
                window.Close();
                page.EndLifetime();
                Texts.SetLanguage(previousLanguage);
            }
        });
}
