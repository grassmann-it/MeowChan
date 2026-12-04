using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveReaderContextTargetTests
{
    [Fact]
    public async Task PinnedReferenceSurvivesFilteringAnotherPostAndClearsWhenItIsHidden()
    {
        using ReaderArchiveTestFixture archive = new();
        using TempDirectory settings = new();
        using ProfileLease lease = ProfileLease.Acquire(settings.Path);
        var (filters, _) = PostFilterDialogModelTests.Open(lease, settings.Path);
        await filters.LoadAsync();
        ResourceId thread = new("4chan", "g", "100");
        var view = await archive.CaptureAsync(thread, "Reference post",
            [new("100", 0, PostFieldPresence.All, Html: "Pinned content"),
             new("101", 1, PostFieldPresence.All, Html: "Unrelated content")]);

        archive.Run(page =>
        {
            page.IsAvailable = true;
            page.PostFilters = filters;
            Window window = new() { Width = 1700, Height = 920, Content = page };
            window.Show();
            try
            {
                ReaderArchiveTestFixture.Load(page, view);
                ContextGestures.Settle(window);
                ListBox list = page.FindControl<ListBox>("ArchivePosts")!;
                ListBoxItem post = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>(),
                    item => item.IsEffectivelyVisible && item.DataContext is ArchivePostRow { Id: "100" });
                var body = post.GetVisualDescendants().OfType<ReaderBodyTextBlock>().First();
                ContextGestures.RightClick(body);
                ContextMenu menu = Assert.IsType<ContextMenu>(page.PostMenu);
                Assert.True(menu.IsOpen);
                Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == "post.pin-reference").Activate();
                var pane = page.FindControl<Border>("ReaderReferencePane")!;
                var reference = page.FindControl<ReaderBodyTextBlock>("ReaderReferenceBody")!;
                Assert.True(pane.IsEffectivelyVisible);
                Assert.Equal("Pinned content", reference.Document?.Text.Trim());

                ApplyFilter("Unrelated content");
                Assert.True(pane.IsEffectivelyVisible);
                Assert.Equal("Pinned content", reference.Document?.Text.Trim());
                Assert.Equal("100", Assert.Single(list.ItemsSource!.Cast<ArchivePostRow>()).Id);

                PostFilterSnapshot hidden = ApplyFilter("Pinned content");
                Assert.False(pane.IsEffectivelyVisible);
                Assert.Null(reference.Document);
                Guid rule = Assert.Single(hidden.Rules, item => item.Pattern == "Pinned content").Id;
                BooruComponentDispatcher.Wait(filters.RemoveRuleAsync(rule));
                SettleProjection();
                Assert.Equal("100", Assert.Single(list.ItemsSource!.Cast<ArchivePostRow>()).Id);
                Assert.Null(reference.Document);

                PostFilterSnapshot ApplyFilter(string text)
                {
                    var result = BooruComponentDispatcher.Wait(filters.AddRuleAsync(
                        new(PostFilterField.Text, PostFilterMatch.Contains, text, PostFilterAction.Hide, false)));
                    Assert.Null(reference.Document);
                    SettleProjection();
                    return result;
                }

                void SettleProjection()
                {
                    BooruComponentDispatcher.Wait(page.WaitForReaderViewAsync());
                    ContextGestures.Settle(window);
                }
            }
            finally { window.Close(); }
        }, hosted: true);
    }

    [Fact]
    public async Task ListContextTargetsItsRowWhileTheReaderGalleryTargetsTheOpenThread()
    {
        using ReaderArchiveTestFixture archive = new();
        ResourceId readerThread = new("4chan", "g", "100");
        ResourceId listThread = new("4chan", "g", "101");
        const string listTitle = "List context target";
        await archive.CaptureAsync(readerThread, "Open reader target", [new("100", 0, PostFieldPresence.All, Html: "Open reader")]);
        await archive.CaptureAsync(listThread, listTitle, [new("101", 0, PostFieldPresence.All, Html: "List row")]);

        archive.Run(page =>
        {
            page.IsAvailable = true;
            List<ResourceId> galleryTargets = [];
            page.OpenGallery = (id, _, _) =>
            {
                galleryTargets.Add(id);
                return Task.CompletedTask;
            };
            var window = new Window { Width = 1460, Height = 920, Content = page };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                BooruComponentDispatcher.Wait(page.ActivateAsync());
                BooruComponentDispatcher.Wait(page.LoadThreadAsync(readerThread));
                Layout();

                ListBox list = page.FindControl<ListBox>("ArchiveThreads")!;
                ListBoxItem row = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>(),
                    item => item.IsEffectivelyVisible && item.DataContext is ArchiveThreadRow thread && thread.Summary.Id == listThread);
                TextBlock title = Assert.Single(row.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == listTitle);
                ContextMenu menu = Assert.Single(row.GetVisualDescendants().OfType<Control>()
                    .Select(control => control.ContextMenu).OfType<ContextMenu>());
                Point point = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), window)!.Value;
                OpenRowMenu();
                Assert.Equal(listThread, Assert.IsType<ArchiveThreadRow>(Assert.Single(list.SelectedItems!.Cast<object>())).Summary.Id);

                MenuItem gallery = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "gallery.open"));
                gallery.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(listThread, Assert.Single(galleryTargets));
                menu.Close();

                OpenRowMenu();
                TopLevel popupRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(
                    menu.Items.OfType<MenuItem>().First(item => item.IsEffectivelyVisible)));
                popupRoot.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                popupRoot.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Layout();
                Assert.False(menu.IsOpen);
                Assert.Equal(readerThread, page.CurrentThread?.Summary.Id);

                Button readerGallery = page.FindControl<Button>("ArchiveOpenGallery")!;
                Assert.True(readerGallery.IsEffectivelyVisible && readerGallery.IsEnabled);
                readerGallery.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(new[] { listThread, readerThread }, galleryTargets);

                void OpenRowMenu()
                {
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    Layout();
                    Assert.True(menu.IsOpen);
                }

                void Layout()
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
            }
            finally
            {
                window.Close();
            }
        }, hosted: true);
    }
}
