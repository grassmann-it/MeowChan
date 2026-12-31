using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;

namespace MeowChan.DesktopSmoke;

internal static class ReaderStabilityChecks
{
    private static readonly ResourceId Thread = new("4chan", "g", "9998");

    internal static Task SeedAsync(ArchiveCatalog catalog, string media)
    {
        CapturedPost[] posts = Enumerable.Range(1000, 168).Select((post, ordinal) => new CapturedPost(
            post.ToString(), ordinal, PostFieldPresence.All,
            Html: "<p>Reader mixed post " + post + ". " + string.Join(" ", Enumerable.Repeat(
                "Variable reader text remains selectable and locally readable.", 1 + ordinal * 37 % 160)) + "</p>",
            Attachments: ordinal % 3 == 0
                ? new[] { new CapturedAttachment(0, "shared", OriginalFileName: "reader.png") }
                : Array.Empty<CapturedAttachment>())).ToArray();
        return SeedCoreAsync();
        async Task SeedCoreAsync()
        {
            posts = await StrictMediaFixture.BindAsync(media, Thread, posts);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(Thread,
                "https://boards.4chan.org/g/thread/9998", "Reader mixed navigation", ThreadSourceState.Archived,
                DateTimeOffset.UtcNow, media, posts));
        }
    }

    internal static async Task RunAsync(MainWindow window)
    {
        double width = window.Width, height = window.Height;
        PixelPoint position = window.Position;
        Exception? failureBeforeCleanup = null;
        try { await RunCoreAsync(window); }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                // Keep the following fullscreen/close scenario in its own native
                // geometry, particularly when 2× makes our wide fixture oversized.
                window.Width = width; window.Height = height;
                window.Position = position;
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in ReaderStabilityChecks: " + exception));
        }
    }

    private static async Task RunCoreAsync(MainWindow window)
    {
        window.Width = 1915; window.Height = 1045;
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Archive);
        ArchivePage page = window.ArchivePage;
        await Program.WaitUntilAsync(() => !page.IsBusy);
        page.FindControl<TextBox>("ArchiveSearchText")!.Text = "Reader mixed navigation";
        await page.ApplySearchAsync();
        page.FindControl<ListBox>("ArchiveThreads")!.SelectedIndex = 0;
        Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
        KeyboardNavigationMode originalTab = KeyboardNavigation.GetTabNavigation(pane);
        Button readPosts = page.FindControl<Button>("ArchiveReadPosts")!;
        // Selecting a row starts the inline preview asynchronously at this width.
        // The real Read handler refuses busy input; wait for its enabled state,
        // rather than losing the only click while that preview is still loading.
        await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread?.Summary.Id == Thread
            && readPosts.IsEffectivelyEnabled,
            () => $"reader selection readiness: busy={page.IsBusy}, thread={page.CurrentThread?.Summary.Id}, readEnabled={readPosts.IsEffectivelyEnabled}");
        Click(readPosts);
        ContentControl host = window.FindControl<ContentControl>("ReaderHost")!;
        await Program.WaitUntilAsync(() => host.IsVisible && !page.IsBusy && page.CurrentThread?.Summary.Id == Thread);
        await page.MediaLoadTask;
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;

        await CheckDelayedReplyCountsAsync(window, page, posts);

        object? items = posts.ItemsSource;
        await page.FocusPostAsync("1050");
        page.ShowReaderNavigation();
        Button nextPost = window.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == "ReaderNextPost");
        // Reader navigation buttons are pointer actions. Keyboard navigation starts at the selected post.
        Require(!nextPost.Focus() && posts.IsKeyboardFocusWithin, "The post navigator took focus from the working list.");
        await Navigate(Key.Down, "1051");
        Require((posts.SelectedItem as ArchivePostRow)?.Id == "1051" && ReferenceEquals(items, posts.ItemsSource),
            "Down did not continue from the selected post in the same list.");
        Visible(posts, "1051", "continuous-down");

        await page.FocusPostAsync("1000");
        posts.SelectedItem = posts.ItemsSource!.Cast<ArchivePostRow>().ElementAt(1);
        Require(page.FindControl<Button>("ReaderPreviousPost")!.IsEnabled, "Native selection did not update previous-post availability.");
        posts.SelectedIndex = 0;
        Require(!page.FindControl<Button>("ReaderPreviousPost")!.IsEnabled, "Native first-post selection left previous-post enabled.");

        // Events originate at the actually focused list descendant. Assert
        // geometry after a Loaded pass and again after Background settles.
        for (int index = 1; index < 168; index++) await Navigate(Key.Down, (1000 + index).ToString());
        for (int index = 166; index >= 0; index--) await Navigate(Key.Up, (1000 + index).ToString());
        Require(posts.ItemsPanelRoot is VirtualizingPanel, "Reader navigation disabled virtualization.");
        int realized = posts.GetRealizedContainers().Count();
        Require(realized is > 0 and < 50, $"Mixed reader realized {realized} cards after navigation.");

        ScrollViewer wheelTarget = posts.GetVisualDescendants().OfType<ScrollViewer>().First();
        using (Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true))
        {
            Point point = wheelTarget.TranslatePoint(new Point(40, 40), window)!.Value;
            wheelTarget.RaiseEvent(new PointerWheelEventArgs(wheelTarget, pointer, window, point, 0,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other),
                KeyModifiers.None, new Vector(0, -6)));
        }
        await Flush(window);
        for (int count = 0; count < 20; count++) Press(posts, Key.Down);
        await page.ReaderNavigationTask;
        await Flush(window);
        Require((posts.SelectedItem as ArchivePostRow)?.Id == "1020", "Rapid reader arrows lost or duplicated a navigation step.");
        Visible(posts, "1020", "wheel then rapid arrows");

        // B8-R9: a jump ends when the user takes over. A wheel turn right after the jump started must not be pulled back by a
        // later pass of the same jump.
        await page.FocusPostAsync("1040");
        await Flush(window);
        ScrollViewer jumpScroll = posts.GetVisualDescendants().OfType<ScrollViewer>().First();
        Task userJump = page.FocusPostAsync("1002");
        using (Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true))
        {
            Point point = wheelTarget.TranslatePoint(new Point(40, 40), window)!.Value;
            wheelTarget.RaiseEvent(new PointerWheelEventArgs(wheelTarget, pointer, window, point, 0,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other),
                KeyModifiers.None, new Vector(0, -1)));
        }
        double afterWheel = jumpScroll.Offset.Y;
        await userJump;
        await Flush(window);
        Require(Math.Abs(jumpScroll.Offset.Y - afterWheel) <= 1,
            $"A jump kept scrolling after the user turned the wheel (offset {afterWheel} became {jumpScroll.Offset.Y}).");

        // Review 2026-11-15: a step between posts shows no intermediate frame (the presenter's scroll anchoring), and Tab scrolls.
        await ReaderScrollFrameChecks.RunAsync(window, page, posts);

        // Native scopes must still own their arrows in the detached reader.
        TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
        TabItem header = tabs.GetVisualDescendants().OfType<TabItem>().First();
        Require(page.ReaderArrowBelongsToNativeControl(header), "Tab header lost native arrows.");
        string? selection = (posts.SelectedItem as ArchivePostRow)?.Id;
        Press(header, Key.Right);
        await Flush(window);
        Require((posts.SelectedItem as ArchivePostRow)?.Id == selection, "Header arrows changed the reader post.");
        tabs.SelectedIndex = 1;
        foreach (Control media in new Control[] { page.FindControl<ListBox>("ArchiveMediaTiles")!, page.FindControl<DataGrid>("ArchiveMediaGrid")! })
        {
            Require(page.ReaderArrowBelongsToNativeControl(media), "Media list lost native arrows.");
            Press(media, Key.Down);
            await Flush(window);
            Require((posts.SelectedItem as ArchivePostRow)?.Id == selection, "Media arrows changed the reader post.");
        }
        tabs.SelectedIndex = 0;
        foreach (double width in new[] { 480d, 760d, 900d, 1915d })
        {
            window.Width = width;
            await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, window.Height));
            await Flush(window);
            await page.FocusPostAsync("1048");
            await Flush(window);
            ArchivePostRow mediaRow = posts.ItemsSource!.Cast<ArchivePostRow>().Single(row => row.Id == "1048");
            ReaderPostLayout layout = posts.ContainerFromItem(mediaRow)!.GetVisualDescendants().OfType<ReaderPostLayout>().Single();
            // Media beside the text needs the thumbnail, its padding and the body's room: the default 96 DIP thumbnail
            // from max(400, 96 + room) on, the fixed 64 DIP edge below that.
            double room = layout.GetValue(ReaderPostLayout.LargeReaderProperty) ? 16 + 384 : 28 + 332;
            double edge = layout.Bounds.Width >= Math.Max(400, ReaderDisplayPreferences.ReaderThumbnailWidthDefault + room)
                ? ReaderDisplayPreferences.ReaderThumbnailWidthDefault : WorkspaceMetrics.PostThumbnailEdge;
            bool beside = layout.Bounds.Width >= edge + room;
            Console.WriteLine("SMOKE responsive reader layout: " + System.Text.Json.JsonSerializer.Serialize(new
            {
                requestedWidth = width, requestedHeight = window.Height,
                client = window.ClientSize.ToString(), frame = window.FrameSize?.ToString(),
                windowBounds = window.Bounds.ToString(), scale = window.RenderScaling,
                layoutBounds = layout.Bounds.ToString(), layoutDesired = layout.DesiredSize.ToString(),
                mediaBounds = layout.Children[0].Bounds.ToString(), mediaDesired = layout.Children[0].DesiredSize.ToString(),
                bodyBounds = layout.Children[1].Bounds.ToString(), bodyDesired = layout.Children[1].DesiredSize.ToString(),
                largeReader = layout.GetValue(ReaderPostLayout.LargeReaderProperty), beside,
                mediaCapped = layout.Children[0].Bounds.Width <= 376 + 1,
                bodyMatchesThreshold = beside ? layout.Children[1].Bounds.X > 0
                    : layout.Children[1].Bounds.X == 0 && layout.Children[1].Bounds.Y > 0
            }));
            Require(layout.Children[0].Bounds.Width <= 376 + 1
                && (beside ? layout.Children[1].Bounds.X > 0 : layout.Children[1].Bounds.X == 0 && layout.Children[1].Bounds.Y > 0),
                "Responsive post layout did not preserve its threshold or capped media measure.");
            await Navigate(Key.Down, "1049");
            await Navigate(Key.Down, "1050");
            await Navigate(Key.Up, "1049");
        }
        Click(page.FindControl<Button>("ArchiveCloseReader")!);
        await Flush(window);
        Require(KeyboardNavigation.GetTabNavigation(pane) == originalTab,
            "Attach retained the detached reader's Tab-cycle override.");
        // This lifecycle checks the pane's own override. With the sidebar shown,
        // the enclosing frame correctly owns the cycle instead; explicitly choose
        // pane-only layout here, after the unchanged sidebar/navigation coverage.
        ReaderMediaPreferences previousMedia = ReaderSmokeSetup.Choose(page, sidebar: false);
        bool readerListShown = page.ReaderLargeThreadListShownPreference;
        page.ReaderLargeThreadListShownPreference = false;
        Exception? tabFailure = null;
        try
        {
            // A deliberately set pre-existing value must survive another lifecycle.
            pane.SetValue(KeyboardNavigation.TabNavigationProperty, KeyboardNavigationMode.Continue);
            Click(page.FindControl<Button>("ArchiveReadPosts")!);
            await Program.WaitUntilAsync(() => host.IsVisible);
            Require(!page.IsThreadListVisible && KeyboardNavigation.GetTabNavigation(pane) == KeyboardNavigationMode.Cycle,
                "The detached reader without side panels must own its Tab cycle.");
            Click(page.FindControl<Button>("ArchiveCloseReader")!);
            Require(KeyboardNavigation.GetTabNavigation(pane) == KeyboardNavigationMode.Continue,
                "Attach lost a pre-existing local Tab value.");
            pane.ClearValue(KeyboardNavigation.TabNavigationProperty);
        }
        catch (Exception error) { tabFailure = error; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(tabFailure, () =>
            {
                pane.ClearValue(KeyboardNavigation.TabNavigationProperty);
                page.ReaderLargeThreadListShownPreference = readerListShown;
                ReaderSmokeSetup.Restore(page, previousMedia);
                return Task.CompletedTask;
            }, error => Console.Error.WriteLine("SMOKE cleanup failed restoring reader Tab fixture: " + error));
        }
        Console.WriteLine("SMOKE mixed reader stability: 168 variable posts, all forward/backward boundaries, settled target visibility, native scopes, continuous scrolling, selection availability, virtualized realization and reversible Tab scope passed.");

        async Task Navigate(Key key, string expected)
        {
            Control focused = window.FocusManager!.GetFocusedElement() as Control ?? posts;
            if (!focused.GetSelfAndVisualAncestors().Contains(posts)) focused = posts;
            Press(focused, key);
            await page.ReaderNavigationTask;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Loaded);
            await Program.WaitUntilAsync(() => (posts.SelectedItem as ArchivePostRow)?.Id == expected);
            // Loaded continuations must complete before the first assertion.
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Loaded);
            Visible(posts, expected, key + " loaded");
            await Program.WaitUntilAsync(() => VisibleRows(posts).All(row => row.BacklinkCount.HasValue));
            await Flush(window);
            Visible(posts, expected, key + " settled");
        }
    }

    private static async Task CheckDelayedReplyCountsAsync(MainWindow window, ArchivePage page, ListBox posts)
    {
        // The sidebar reads the selected post's reply page independently of viewport count publication.
        ReaderMediaPreferences originalMedia = ReaderSmokeSetup.Choose(page, sidebar: false);
        var previous = page.BeforeInlineReplyCountsPublicationAsync;
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Resize(900);
            await page.FocusPostAsync("1048");
            await Resize(1915);
            await page.FocusPostAsync("1050");
            await Program.WaitUntilAsync(() => VisibleRows(posts).All(row => row.BacklinkCount.HasValue));
            await Flush(window);
            page.BeforeInlineReplyCountsPublicationAsync = async (thread, _, token) =>
            {
                if (thread != Thread) return;
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            };
            // Navigation uses the refreshed list while the viewport's counts are held.
            await page.LoadThreadAsync(Thread, resetPage: false).WaitAsync(TimeSpan.FromSeconds(10));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await page.FocusPostAsync("1049").WaitAsync(TimeSpan.FromSeconds(10));
            await Flush(window);
            Require(VisibleRows(posts).All(row => !row.BacklinkCount.HasValue),
                "Delayed-count fixture did not hold count publication for the thread.");
            Require((posts.SelectedItem as ArchivePostRow)?.Id == "1049", "Delayed counts changed the selected target.");
            Visible(posts, "1049", "reply counts held");
            Console.WriteLine("SMOKE delayed reply counts: initial target visible; releasing counts.");
            release.TrySetResult();
            await Program.WaitUntilAsync(() => VisibleRows(posts).All(row => row.BacklinkCount.HasValue));
            await Flush(window);
            Require((posts.SelectedItem as ArchivePostRow)?.Id == "1049", "Count publication changed the selected target.");
            Visible(posts, "1049", "reply counts settled");
            Console.WriteLine("SMOKE delayed reply counts: settled target visible.");
        }
        finally
        {
            release.TrySetResult();
            page.BeforeInlineReplyCountsPublicationAsync = previous;
            ReaderSmokeSetup.Restore(page, originalMedia);
        }
        async Task Resize(double width)
        {
            double height = window.Bounds.Height;
            window.Width = width;
            await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
            await Flush(window);
        }
    }

    private static void Visible(ListBox posts, string expected, string phase)
    {
        Control? target = posts.GetRealizedContainers().FirstOrDefault(card => card.DataContext is ArchivePostRow row && row.Id == expected);
        ScrollContentPresenter viewport = posts.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
        Point? point = target?.TranslatePoint(default, viewport);
        Require(target != null && point is Point p && p.Y >= -1 && p.Y < viewport.Bounds.Height && p.Y + target.Bounds.Height > 0,
            $"Mixed reader target {expected} is invisible ({phase}); target={point}, height={target?.Bounds.Height}, viewport={viewport.Bounds.Height}.");
    }

    private static IEnumerable<ArchivePostRow> VisibleRows(ListBox posts) => posts.GetRealizedContainers()
        .Where(card => card.TranslatePoint(default, posts) is { } top && top.Y < posts.Bounds.Height && top.Y + card.Bounds.Height > 0)
        .Select(card => card.DataContext).OfType<ArchivePostRow>();

    private static async Task Flush(Window window)
    {
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Loaded);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        window.UpdateLayout();
    }
    private static void Press(Control control, Key key) { control.Focus(); control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key }); }
    private static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(control is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
