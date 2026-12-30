using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;
using Texts = MeowChan.Desktop.Localization.Texts;

namespace MeowChan.DesktopSmoke;

internal static class ReaderReturnChecks
{
    internal static async Task RunAsync(MainWindow owner)
    {
        await CheckQuoteAndGalleryAsync(owner);
        await CheckCloseFocusAsync(owner);
    }

    private static async Task CheckQuoteAndGalleryAsync(MainWindow owner)
    {
        string profile = Path.Combine(TemporaryWorkspacePaths.TempRoot, "meowchan-reader-returns-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        ArchivePage? page = null;
        Window? window = null;
        ResourceId a = new("4chan", "g", "7100"), b = a with { Thread = "8100" };
        try
        {
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            CapturedThreadSnapshot Snapshot(ResourceId id, int count) => new(id,
                "https://boards.4chan.org/g/thread/" + id.Thread, "Return " + id.Thread,
                ThreadSourceState.Active, DateTimeOffset.UtcNow, profile,
                Enumerable.Range(int.Parse(id.Thread!), count).Select((number, index) => new CapturedPost(
                    number.ToString(), index, PostFieldPresence.All,
                    Html: index == 0 ? "<p>" + string.Join(" ", Enumerable.Repeat("Long saved opening post for an exact partial return anchor.", 250)) + "</p>"
                        : "<a href='#p" + id.Thread + "'>&gt;&gt;" + id.Thread + "</a> reply " + number)).ToArray());
            await catalog.CaptureAsync(Snapshot(a, 36));
            await catalog.CaptureAsync(Snapshot(b, 2));
            page = new ArchivePage(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, _ => { })
                { CanFollowLive = _ => true, ReaderRefreshAllowed = () => false };
            window = new Window { Width = 1120, Height = 820, Content = page.DetachReader(), Title = "Private reader returns" };
            window.Show(owner); page.IsAvailable = true;
            await page.LoadThreadAsync(a);
            await page.FocusPostAsync("7100");
            ListBox list = page.FindControl<ListBox>("ArchivePosts")!;
            ArchivePostRow opening = Rows().Single(row => row.Id == "7100");
            await Program.WaitUntilAsync(() => opening.BacklinkCount == 35);
            await Flush(window);
            Button counter = list.GetVisualDescendants().OfType<Button>().Single(item => item.Classes.Contains("reader-reply-toggle") && ReferenceEquals(item.DataContext, opening));
            // Reply expansion defaults to "focused post", so the focused opening post opens its first replies itself.
            await Program.WaitUntilAsync(() => opening.RepliesExpanded && opening.Replies.Count == ReaderDisplayLimits.ReplyStepDefault
                && !opening.RepliesLoading, () => $"Focused reply expansion: loaded={opening.Replies.Count}, expanded={opening.RepliesExpanded}");
            // The counter still closes and reopens them.
            Click(counter);
            await Program.WaitUntilAsync(() => !opening.RepliesExpanded);
            await Flush(window);
            counter = list.GetVisualDescendants().OfType<Button>().Single(item => item.Classes.Contains("reader-reply-toggle") && ReferenceEquals(item.DataContext, opening));
            Click(counter);
            await Program.WaitUntilAsync(() => opening.RepliesExpanded && opening.Replies.Count == ReaderDisplayLimits.ReplyStepDefault
                && !opening.RepliesLoading, () => $"Reply counter: loaded={opening.Replies.Count}, expanded={opening.RepliesExpanded}");
            while (opening.HasMoreReplies)
            {
                Button? more = null;
                // The page data can be ready before Avalonia has updated the inline reply template.
                await Program.WaitUntilAsync(() =>
                {
                    more = list.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        ReferenceEquals(button.DataContext, opening) && button.IsEffectivelyVisible
                        && AutomationProperties.GetAutomationId(button) == "ReaderMoreReplies");
                    return more?.IsEffectivelyEnabled == true;
                }, () => $"Inline reply paging: loaded={opening.Replies.Count}, more={opening.HasMoreReplies}, expanded={opening.RepliesExpanded}");
                int before = opening.Replies.Count;
                Click(more!);
                await Program.WaitUntilAsync(() => opening.Replies.Count > before && !opening.RepliesLoading);
            }
            Require(opening.Replies.Count == 35, "The reply pages did not add up to 35.");
            await Flush(window);
            ScrollViewer scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            // Leave the opening post partially above the viewport while its >20
            // reply pages remain expanded, then follow a real saved quote.
            scroll.Offset = new Vector(0, 120);
            await Flush(window);
            double top = Top(list, "7100");
            Require(top < -20, "Return fixture did not start in a partially visible opening post.");
            await page.NavigateQuoteAsync(opening.Replies[0]);
            Button back = page.FindControl<Button>("ArchiveHistoryBack")!;
            Click(back);
            await Program.WaitUntilAsync(() => Rows().Single(row => row.Id == "7100").RepliesExpanded);
            await Flush(window);
            ArchivePostRow restored = Rows().Single(row => row.Id == "7100");
            Require(restored.RepliesLoaded && restored.Replies.Count == 35 && !restored.HasMoreReplies
                && restored.Replies[^1].Quote.Origin.PostId == "7135", "Quote Back lost expanded reply pages above the first page.");
            await Program.WaitUntilAsync(() => Math.Abs(Top(list, "7100") - top) < 2);
            Require((list.SelectedItem as ArchivePostRow)?.Id == "7100", "Quote Back lost the selected opening post.");
            Console.WriteLine($"SMOKE reader return F5: expanded35 replies restored, origin top={top:F2}, actual={Top(list, "7100"):F2}.");

            Action restoreGallery = page.CaptureGalleryOrigin();
            await page.LoadThreadAsync(b);
            ArchivedThreadView shown = page.CurrentThread ?? throw new InvalidOperationException("Thread B did not load.");
            long shownRevision = shown.Summary.Revision;
            Require(shown.Summary.Id == b && shown.PostCount == 2,
                $"Thread B must start from its two-post revision. Loaded {shown.Summary.Id}, revision={shownRevision}, posts={shown.PostCount}.");
            await catalog.CaptureAsync(Snapshot(b, 5));
            long? savedRevision;
            await using (ArchiveReader reader = await ArchiveReader.OpenAsync(profile))
            {
                savedRevision = await reader.ReadThreadRevisionAsync(b);
            }
            Require(savedRevision > shownRevision,
                $"Thread B capture did not advance its revision. Shown={shownRevision}, saved={savedRevision}.");

            await page.CheckReaderUpdatesAsync();
            Button show = page.FindControl<Button>("ReaderShowNewPosts")!;
            TextBlock notice = page.FindControl<TextBlock>("ReaderNewPostsNotice")!;
            string UpdateState() => $"thread={page.CurrentThread?.Summary.Id}, shownRevision={page.CurrentThread?.Summary.Revision}, savedBRevision={savedRevision}, "
                + $"pending={page.HasPendingReaderUpdate}, notice='{notice.Text}', showVisible={show.IsEffectivelyVisible}, followLive={page.FollowLive}, "
                + $"probes={page.ReaderRevisionProbes}, threadReads={page.ReaderThreadReads}, stale={page.ReaderSummaryStaleResults}.";
            // The window's periodic check can already be in flight when the explicit poll starts.
            await Program.WaitUntilAsync(() => page.HasPendingReaderUpdate && show.IsEffectivelyVisible,
                () => "Gallery fixture did not show B's pending live update. " + UpdateState());
            Require(notice.Text == Texts.Count("reader.newPostsCount", 3), "B's pending update did not report three added posts. " + UpdateState());
            await page.SetFollowLiveAsync(true);
            Require(page.FollowLive, "Thread B did not enable follow-live before returning to A. " + UpdateState());
            Console.WriteLine("SMOKE reader return F6 before restore: " + UpdateState());
            restoreGallery();
            Require(page.CurrentThread?.Summary.Id == a, "Gallery return did not restore thread A. " + UpdateState());
            Require(!page.HasPendingReaderUpdate && !show.IsVisible, "Gallery return retained B's pending update. " + UpdateState());
            Require(!page.FollowLive, "Gallery return retained B's live-follow state. " + UpdateState());
            await page.CheckReaderUpdatesAsync();
            Require(!page.HasPendingReaderUpdate && !show.IsVisible, "Unchanged origin poll resurrected B's pending update. " + UpdateState());
            restored = Rows().Single(row => row.Id == "7100");
            Require(restored.RepliesExpanded && restored.Replies.Count == 35,
                "Gallery return lost loaded reply pages.");
            Console.WriteLine("SMOKE reader return F6: A -> capture -> B pending/follow -> restore A -> unchanged poll clears foreign state and retains35 replies.");

            IEnumerable<ArchivePostRow> Rows() => list.ItemsSource!.Cast<ArchivePostRow>();
        }
        finally
        {
            page?.EndLifetime(); window?.Close();
            Directory.Delete(profile, recursive: true);
        }
    }

    private static async Task CheckCloseFocusAsync(MainWindow window)
    {
        Size originalClient = window.ClientSize;
        PixelPoint position = window.Position;
        Exception? failureBeforeCleanup = null;
        try { await CheckCloseFocusCoreAsync(window); }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                // The wide focus fixture must not become the following gallery
                // fullscreen check's normal origin on a smaller scaled desktop.
                window.Width = originalClient.Width; window.Height = originalClient.Height;
                window.Position = position;
                await Program.WaitUntilAsync(() => MatchesClient(window, originalClient));
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in ReaderReturnChecks: " + exception));
        }
    }

    private static async Task CheckCloseFocusCoreAsync(MainWindow window)
    {
        // Use the actual MainWindow detach/attach/close path. The embedded reader
        // already has a visible anchor before opening the large reader.
        Size preferred = new(1915, 1045);
        WindowStartupFit target = ReaderUxChecks.SetFittedReaderWindow(window, preferred);
        window.Activate();
        string Geometry() => $"preferred={preferred}, fitted={target.Client}, client={window.ClientSize}, frame={window.FrameSize}, "
            + $"position={window.Position}, scale={window.RenderScaling}, workingArea={window.Screens.ScreenFromWindow(window)?.WorkingArea}.";
        await Program.WaitUntilAsync(() => MatchesClient(window, target.Client), () => "Large reader fixture size: " + Geometry());
        Size frame = window.FrameSize ?? window.ClientSize;
        Require(window.Screens.ScreenFromWindow(window) is { } screen
            && frame.Width * window.RenderScaling <= screen.WorkingArea.Width + 1
            && frame.Height * window.RenderScaling <= screen.WorkingArea.Height + 1,
            "Large reader fixture frame exceeds its working area: " + Geometry());
        Console.WriteLine("SMOKE reader return F8 geometry: " + Geometry());
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Archive);
        ArchivePage page = window.ArchivePage;
        await Program.WaitUntilAsync(() => !page.IsBusy);
        await page.LoadThreadAsync(new ResourceId("4chan", "g", "1000"));
        await page.FocusPostAsync("1000");
        await page.MediaLoadTask;
        await Flush(window);
        await page.InlineReplyCountsTask;
        await Flush(window);
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
        ScrollViewer scroll = (ScrollViewer)posts.Scroll!;
        await Program.WaitUntilAsync(() => posts.IsEffectivelyVisible && scroll.Viewport.Height > 0
            && scroll.Extent.Height > scroll.Viewport.Height && double.IsFinite(Top(posts, "1000")),
            () => $"Opening post not ready: client={window.ClientSize}, scale={window.RenderScaling}, extent={scroll.Extent}, "
                + $"viewport={scroll.Viewport}, offset={scroll.Offset}, anchor={page.CurrentReaderAnchor}.");
        // Move the card's measured top to -42 DIP. Its initial inset depends on native layout.
        const double partialTop = -42;
        double initialTop = Top(posts, "1000");
        double requestedOffset = scroll.Offset.Y + initialTop - partialTop;
        scroll.Offset = new Vector(scroll.Offset.X, requestedOffset);
        await Flush(window);
        double expectedTop = Top(posts, "1000");
        string? expectedSelection = (posts.SelectedItem as ArchivePostRow)?.Id;
        Require(expectedTop < -20 && expectedSelection == "1000"
            && page.CurrentReaderAnchor is { PostId: "1000", Top: < -20 },
            $"Large reader focus fixture did not retain a nonzero partial origin anchor. Initial top={initialTop:F2}, "
            + $"requested offset={requestedOffset:F2}, actual offset={scroll.Offset}, top={expectedTop:F2}, anchor={page.CurrentReaderAnchor}, "
            + $"selected={expectedSelection}, client={window.ClientSize}, scale={window.RenderScaling}, extent={scroll.Extent}, viewport={scroll.Viewport}.");
        TextBox origin = page.FindControl<TextBox>("ArchiveSearchText")!;
        Require(origin.IsEffectivelyVisible && origin.IsEffectivelyEnabled && origin.Focus(),
            $"Large reader origin could not receive focus: visible={origin.IsEffectivelyVisible}, enabled={origin.IsEffectivelyEnabled}, page={page.Bounds}, active={window.IsActive}.");
        MethodInfo open = typeof(MainWindow).GetMethod("OpenLargeReader", BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(Control)], null)!;
        open.Invoke(window, [origin]);
        await Flush(window);
        Click(page.FindControl<Button>("ArchiveCloseReader")!);
        bool immediate = ReferenceEquals(window.FocusManager?.GetFocusedElement(), origin);
        await Flush(window);
        await Flush(window);
        await Program.WaitUntilAsync(() => Math.Abs(Top(posts, "1000") - expectedTop) < 2
            && (posts.SelectedItem as ArchivePostRow)?.Id == expectedSelection);
        object? focused = window.FocusManager?.GetFocusedElement();
        bool final = ReferenceEquals(focused, origin);
        Console.WriteLine($"SMOKE reader return F8: immediateOrigin={immediate}, settledOrigin={final}, finalType={focused?.GetType().Name}, top={expectedTop:F2}/{Top(posts, "1000"):F2}, selected={expectedSelection}/{(posts.SelectedItem as ArchivePostRow)?.Id}.");
        if (Environment.GetEnvironmentVariable("MEOWCHAN_EXPECT_FOCUS_RACE") == "1")
            Require(immediate && !final, "Expected pre-fix anchor/focus race was not reproduced dynamically.");
        else Require(final, "Delayed reader anchor restore replaced the intended origin focus.");

        await CheckListOriginFocusAsync(window, page, open);
    }

    // O2-01: an origin that is the thread list itself (Enter) or a row of it (double-click) takes no focus back by itself; the selected row does.
    private static async Task CheckListOriginFocusAsync(MainWindow window, ArchivePage page, MethodInfo open)
    {
        Control list = page.ThreadListFocusTarget;
        if (list is not (ListBox { SelectedItem: not null } or DataGrid { SelectedItem: not null }))
        {
            Console.WriteLine("SMOKE reader return O2-01: skipped, the archive list shows no selected row.");
            return;
        }
        open.Invoke(window, [list]);
        await Flush(window);
        Click(page.FindControl<Button>("ArchiveCloseReader")!);
        await Flush(window);
        await Flush(window);
        object? focused = window.FocusManager?.GetFocusedElement();
        Console.WriteLine($"SMOKE reader return O2-01: focus after closing a reader opened from the list: {focused?.GetType().Name ?? "null"}.");
        Require(list.IsKeyboardFocusWithin, "Closing a large reader opened from the thread list lost keyboard focus (O2-01).");
    }

    private static double Top(ListBox list, string id) => list.GetVisualDescendants().OfType<ListBoxItem>()
        .Where(item => item.DataContext is ArchivePostRow row && row.Id == id)
        .Select(item => item.TranslatePoint(default, list)?.Y ?? double.NaN).DefaultIfEmpty(double.NaN).Single();
    private static bool MatchesClient(Window window, Size size)
    {
        window.UpdateLayout();
        return PresentationChecks.MatchesRequestedSize(window, size.Width, size.Height);
    }
    private static async Task Flush(Window window)
    {
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Loaded);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    }
    private static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(control is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
