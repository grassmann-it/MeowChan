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

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveReaderContextTargetTests
{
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
