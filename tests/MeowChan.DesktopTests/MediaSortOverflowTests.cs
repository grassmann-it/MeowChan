using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaSortOverflowTests
{
    [Theory]
    [InlineData("media.sort", "media.sort.by")]
    [InlineData("media.shuffle", "media.shuffle")]
    public void CommandsAllowCustomMediaShortcutsWithoutTakingADefault(string id, string label)
    {
        CommandDefinition command = CommandCatalog.Get(id);
        Assert.Equal(label, command.LabelKey);
        Assert.Empty(command.DefaultGestures);
        Assert.Equal(["media"], command.ExecutionContexts);
        var overrides = new ShortcutBindingsSection().Set(id, [ShortcutGesture.Parse("Primary+Shift+Y")]);
        var bindings = EffectiveShortcutBindings.Build(overrides, ShortcutPlatform.Windows);
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Y, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift }, id, "media"));
    }

    [Theory]
    [InlineData(WorkView.Barebones)]
    [InlineData(WorkView.Advanced)]
    public void SortMovesAsAGroupAndKeepsItsCommandsAndFocus(WorkView view) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("The toolbar does not load the library.")) { IsAvailable = true };
        Window window = new() { Content = page, Width = 1920, Height = 800 };
        try
        {
            page.ApplyWorkView(view, viewChanged: true);
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Grid row = page.ToolbarRow;
            PrefixedComboBox sort = row.GetVisualDescendants().OfType<PrefixedComboBox>().Single(c => c.Name == "MediaSort");
            Button more = row.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "MediaMore");
            Button shuffleButton = row.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "MediaShuffle");
            MenuFlyout menu = Assert.IsType<MenuFlyout>(more.Flyout);
            void Resize(int width)
            {
                row.MaxWidth = width;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal(width, row.Bounds.Width);
                Assert.True(page.NameFilter.IsEffectivelyVisible && page.NameFilter.Bounds.Width > 0);
                bool inlineShuffle = page.Sort == MediaLibrarySort.Random && view == WorkView.Advanced
                    && width >= MediaToolbarLayout.ReducedWidth;
                Assert.Equal(inlineShuffle, shuffleButton.IsEffectivelyVisible);
                Assert.Equal(sort.IsEffectivelyVisible && !inlineShuffle, page.SortDirectionButton.IsEffectivelyVisible);
                Assert.Equal(!sort.IsEffectivelyVisible, page.HeaderMoreIds.Contains("media.sort"));
            }

            int narrow = 316, wide = 760;
            Resize(narrow);
            Assert.False(sort.IsEffectivelyVisible);
            Resize(wide);
            Assert.True(sort.IsEffectivelyVisible);
            while (wide - narrow > 1)
            {
                int mid = (wide + narrow) / 2;
                Resize(mid);
                if (sort.IsEffectivelyVisible) wide = mid;
                else narrow = mid;
            }
            Resize(wide);
            Assert.True(page.SortDirectionButton.Focus(NavigationMethod.Tab));
            Resize(narrow);
            Assert.True(more.IsFocused);
            Resize(wide);
            Assert.True(page.SortDirectionButton.IsFocused);
            Resize(316);
            Assert.True(more.IsEffectivelyVisible);
            page.OpenSortByShortcut();
            Dispatcher.UIThread.RunJobs();
            MenuItem submenu = Assert.Single(menu.Items.OfType<MenuItem>(), i => CommandBindings.ActionId(i) == "media.sort");
            Assert.True(submenu.IsSubMenuOpen);
            MenuItem Choice(string key) => submenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, Texts.T(key)));
            Assert.True(Choice("media.sort.captured").IsChecked);
            Assert.True(Choice("media.sort.direction.descending").IsChecked);
            Choice("media.sort.direction.ascending").Command!.Execute(null);
            Assert.Equal(MediaLibrarySortDirection.Reversed, page.SortDirection);
            Choice("media.sort.random").Command!.Execute(null);
            menu.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(MediaLibrarySort.Random, page.Sort);
            Assert.True(page.CanShuffle);
            menu.ShowAt(more);
            Dispatcher.UIThread.RunJobs();
            submenu = Assert.Single(menu.Items.OfType<MenuItem>(), i => CommandBindings.ActionId(i) == "media.sort");
            Assert.True(Choice("media.sort.random").IsChecked);
            Assert.DoesNotContain(submenu.Items, i => i is Separator);
            MenuItem shuffle = Assert.Single(menu.Items.OfType<MenuItem>(), i => CommandBindings.ActionId(i) == "media.shuffle");
            int count = page.PresentCount;
            shuffle.Command!.Execute(null);
            Assert.Equal(count + 1, page.PresentCount);
            menu.Hide();
            Dispatcher.UIThread.RunJobs();
            page.ShuffleByShortcut();
            Assert.Equal(count + 2, page.PresentCount);
            Resize(1200);
            Assert.True(sort.IsEffectivelyVisible);
            Assert.DoesNotContain("media.sort", page.HeaderMoreIds);
            Assert.Equal(view == WorkView.Barebones, page.HeaderMoreIds.Contains("media.toolbar.shuffle"));
            page.RestoreSort(MediaLibrarySort.Name, MediaLibrarySortDirection.Default);
            Assert.False(page.CanShuffle);
            page.OpenSortByShortcut();
            Assert.True(sort.IsDropDownOpen);
            Resize(316);
            Assert.False(sort.IsDropDownOpen);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });
}
