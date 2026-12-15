using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaPageToolbarOverflowTests
{
    [Fact]
    public void ThePageMenuUsesTheMediaFocusCommandAndItsMacGesture() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: true);
        MediaPage page = new(_ => throw new InvalidOperationException("The menu does not load the library.")) { IsAvailable = true };
        Window window = new() { Content = page, Width = 1200, Height = 750 };
        try
        {
            window.Show();
            window.Activate();
            window.UpdateLayout();
            Button more = page.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaMore");
            Assert.True(more.Focus(NavigationMethod.Tab));
            MenuFlyout menu = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
            menu.ShowAt(more);
            Dispatcher.UIThread.RunJobs();
            MenuItem focus = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "MediaFocus");
            string id = Assert.IsType<string>(CommandBindings.ActionId(focus));
            Assert.Equal("media.focus-mode", id);

            var rebound = new ShortcutBindingsSection().Set(id, [ShortcutGesture.Parse("Primary+Shift+Y")]);
            var bindings = EffectiveShortcutBindings.Build(rebound, ShortcutPlatform.MacOS);
            ShortcutGesture gesture = Assert.Single(bindings.For(id));
            Assert.True(ShortcutHelp.ActsHere(id, gesture, "media", bindings));
            CommandBindings.SetMenuGesture(focus, gesture, ShortcutPlatform.MacOS);
            Assert.Equal("⇧⌘Y", MenuShortcutText.GetText(focus));
            Assert.Equal(gesture.Resolve(ShortcutPlatform.MacOS), focus.InputGesture);
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Y, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift }, id, "media"));

            focus.Command!.Execute(null);
            Assert.True(page.IsFocusMode);
            Assert.False(more.IsEffectivelyVisible);
            Assert.True(page.FocusExitButton.Focus(NavigationMethod.Tab));
            page.SetFocusMode(false);
            Assert.Same(more, window.FocusManager!.GetFocusedElement());
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void LayoutFlyoutRendersItsSettings() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("The layout menu does not load the library.")) { IsAvailable = true };
        Window window = new() { Content = page, Width = 1440, Height = 750 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Button layout = SidePanelDesignTests.ById<Button>(page, "MediaLayout");
            ContextGestures.Click(layout);
            PopupContentAssertions.Rendered(Assert.IsType<Flyout>(layout.Flyout).Popup, "Media layout");
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void TheMenuSeparatesNavigationBulkActionsAndManagement() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        Texts.Initialize();
        Texts.SetLanguage("en");
        MediaPage page = new(_ => throw new InvalidOperationException("The menu does not load the library."))
        {
            HasFooterNavigation = true,
            OpenTaggingPage = () => true,
            OpenTagQueueWalk = () => Task.CompletedTask,
            AddToTagQueue = _ => throw new InvalidOperationException("The test only opens the menu."),
            TagServices = new(() => new(PrivateTagLoadState.Unavailable, null, null),
                (_, _, _, _) => throw new InvalidOperationException(), (_, _, _, _, _) => throw new InvalidOperationException()),
            OpenMediaFoldersRequested = () => { }
        };
        page.AttachCollections(new MediaCollectionStore(lease));
        page.AttachAlbums(new MediaAlbumStore(lease), (_, _, _, _) => Task.CompletedTask, () => { });
        page.AttachBooruOverflow(() => true, () => { });
        page.ApplyWorkView(WorkView.Barebones, viewChanged: true);
        Window window = new() { Content = page, Width = 1200, Height = 750 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Button more = page.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaMore");
            MenuFlyout flyout = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
            flyout.ShowAt(more);
            Assert.True(flyout.IsOpen);
            PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, more);
            List<List<MenuItem>> groups = [new()];
            foreach (object? item in flyout.Items)
            {
                if (item is Separator) groups.Add(new List<MenuItem>());
                else groups[^1].Add(Assert.IsType<MenuItem>(item));
            }
            Assert.Equal(4, groups.Count);
            Assert.Equal(new[] { "media.toolbar.collections", "media.toolbar.albums", "media.toolbar.queue-walk" },
                groups[0].Select(item => Assert.IsType<string>(item.Tag)));
            Assert.Equal(Texts.T("command.media.queue.open"), groups[0][2].Header);
            Assert.Equal("layers", MenuIcons.KeyOf(groups[0][0]));
            Assert.Equal("book-open", MenuIcons.KeyOf(groups[0][1]));
            Assert.Equal(4, groups[1].Count(item => item.Name != "MediaMenuSection"));
            Assert.All(groups[1].Where(item => item.Name != "MediaMenuSection"), item => Assert.StartsWith("All matches: ", Assert.IsType<string>(item.Header)));
            Assert.Equal(new[] { "MediaRefresh", "MediaFolders", "MediaFormatsAndSizes" }, groups[2].Select(item => item.Name));
            Assert.Equal(new[] { Texts.T("media.toolbar.viewMenu"), Texts.T("media.toolbar.focusMode") }, groups[3].Select(item => item.Header));
            Assert.True(page.HeaderMoreIds.SequenceEqual(new[]
            {
                "media.toolbar.collections", "media.toolbar.albums", "media.toolbar.queue-walk",
                "media.toolbar.queue-all", "media.toolbar.tag-all", "media.toolbar.stamp-all", "media.toolbar.export-all",
                "media.toolbar.refresh", "media.toolbar.folders", "media.toolbar.size-overview", "media.toolbar.focus"
            }));
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });
}
