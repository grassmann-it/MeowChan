using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tags;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

// "Manage tags…" in the actual detached large reader (the page itself has no window then), after the
// FilenameSearchLargeReaderChecks pattern: production DetachReader into a real native window, managed routed clicks.
internal static partial class PrivateTagBarChecks
{
    private static async Task LargeReaderManagerJourneyAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("private-tag-manager-large-reader-");
        new Config().SaveConfig(profile);
        ResourceId first = new("4chan", "g", "5001"), second = new("4chan", "g", "5002");
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
            foreach (ResourceId id in new[] { first, second })
                await catalog.CaptureAsync(new CapturedThreadSnapshot(id, "https://boards.4chan.org/g/thread/" + id.Thread,
                    "Large reader manager fixture " + id.Thread, ThreadSourceState.NotFound, DateTimeOffset.UnixEpoch, profile,
                    [new CapturedPost(id.Thread!, 0, PostFieldPresence.All, Html: "plain")]));
        await using Fixture f = await OpenAsync(owner, profile, first);
        TagId red = (await f.Host.DefinePrivateTagAsync("red")).Tag, blue = (await f.Host.DefinePrivateTagAsync("blue")).Tag;
        await f.Host.DefinePrivateTagAsync("unused");
        await f.Host.SetThreadTagAsync(red, first, true);
        await f.Host.SetThreadTagAsync(blue, second, true);
        ArchivePage page = f.Page;
        Control frame = page.DetachReader();
        Window reader = new() { Content = frame, Width = 1120, Height = 820, ShowInTaskbar = false,
            Title = "Synthetic actual detached manage-tags reader" };
        try
        {
            reader.Show(owner);
            await page.LoadThreadAsync(first).WaitAsync(Deadline);
            await page.MediaLoadTask.WaitAsync(Deadline);
            await UntilAsync(() => reader.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(frame), reader));
            Require(!ReferenceEquals(TopLevel.GetTopLevel(page), reader) && page.CurrentThread?.Summary.Id == first,
                "The large-reader fixture did not detach the reader surface from the page.");
            T Find<T>(string name) where T : Control => frame.GetVisualDescendants().OfType<T>().Prepend(frame as T)
                .Where(control => control != null && control.Name == name).Single()!;
            void ClickIn(string name)
            {
                Button button = Find<Button>(name);
                Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, "Hidden/disabled large-reader action " + name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            ClickIn("ReaderTagsOpen");
            await f.SettleAsync();
            ClickIn("ReaderTagManage");
            await UntilAsync(() => page.TagManagerWindow?.IsVisible == true);
            TagManagerDialog manager = page.TagManagerWindow!;
            Require(ReferenceEquals(manager.Owner, reader),
                "Manage tags in the large reader did not open over the reader window.");
            string[] Listed() => manager.List.ItemsSource!.Cast<TagManagerRow>().Select(row => row.Name).ToArray();
            // Opened from the reader: narrowed to this thread, and the filter can be turned off.
            Require(manager.ScopeOnlyCheck.IsVisible && manager.ScopeOnlyCheck.IsChecked == true && Listed().SequenceEqual(new[] { "red" }),
                "The manager did not open narrowed to the open thread: " + string.Join("|", Listed()));
            manager.ScopeOnlyCheck.IsChecked = false;
            Require(Listed().Order().SequenceEqual(new[] { "blue", "red", "unused" }),
                "Unticking the thread filter did not show all tags: " + string.Join("|", Listed()));
            manager.ScopeOnlyCheck.IsChecked = true;
            Require(Listed().SequenceEqual(new[] { "red" }), "Ticking the thread filter again did not narrow the list.");
            manager.List.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await page.TagManagerTask.WaitAsync(Deadline);
            Require(page.TagManagerWindow == null && Find<Button>("ReaderTagManage").IsEffectivelyEnabled,
                "The manager did not close cleanly in the large reader.");
            // Another thread: its tags only.
            await page.LoadThreadAsync(second).WaitAsync(Deadline);
            await page.MediaLoadTask.WaitAsync(Deadline);
            ClickIn("ReaderTagManage");
            await UntilAsync(() => page.TagManagerWindow?.IsVisible == true);
            manager = page.TagManagerWindow!;
            Require(Listed().SequenceEqual(new[] { "blue" }), "The manager did not follow the open thread: " + string.Join("|", Listed()));
            manager.List.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await page.TagManagerTask.WaitAsync(Deadline);
        }
        finally { reader.Close(); }
        Console.WriteLine("SMOKE private-tags manage-large-reader: owner is the detached reader window, opened narrowed to the open thread, filter togglable, follows the thread; managed input only.");
    }
}
