using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;
using Texts = MeowChan.Desktop.Localization.Texts;

namespace MeowChan.DesktopSmoke;

// The embedded reader in a private profile exercises the action group and the view controls, including the Threads switch.
// The same page is then detached to check the large reader's view controls.
//   reader-toolbar-order        the bar's order and groups at 1380 in all three work views, the lines between groups (and none for a group that moved
//                               under More), Full screen and sidebar switches docked at the right, and all actions direct when the row fits
//   reader-toolbar-read-icon    Large reader carries external-link (the catalog has no expand arrow), the gear, tags and thread their icons
//   reader-settings-sections    the popover's sections, session rows, media rows and a conditional row
//   reader-settings-session-dot a view filter of the session puts the accent dot on the gear (and its tip and accessible name), switching off removes it
//   reader-toolbar-760          Simple and Barebones overflow, and the gear opens its popover from More in Barebones
// Captures wanted from the central run (also written here): smoke-reader-toolbar-<width>-<view>-<theme>.png for 1380 and 760, the three work views, light
// and dark, plus smoke-reader-settings-popover-<theme>.png.
internal static class ReaderToolbarChecks
{
    private const string ThreadId = "7400";

    private static readonly string[] Views = ["Barebones", "Simple", "Advanced"];

    internal static async Task RunAsync(MainWindow owner)
    {
        ThemeVariant? theme = Application.Current!.RequestedThemeVariant;
        string profile = Path.Combine(TemporaryWorkspacePaths.TempRoot, "meowchan-reader-toolbar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        ProfileLease lease = ProfileLease.Acquire(profile);
        ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        ResourceId id = new("4chan", "g", ThreadId);
        Window? window = null;
        ArchivePage? page = null;
        try
        {
            CapturedPost[] posts = Enumerable.Range(0, 12).Select(index => new CapturedPost((7400 + index).ToString(), index, PostFieldPresence.All,
                PostedAt: DateTimeOffset.UnixEpoch.AddMinutes(index), Html: "<p>Reader toolbar post " + (7400 + index) + ".</p>",
                Attachments: index % 2 == 0 ? new[] { new CapturedAttachment(0, "media-" + (7400 + index), OriginalFileName: "picture-" + (7400 + index) + ".png") } : null)).ToArray();
            await catalog.CaptureAsync(new CapturedThreadSnapshot(id, "https://boards.4chan.org/g/thread/" + ThreadId, "Reader toolbar " + ThreadId,
                ThreadSourceState.Active, DateTimeOffset.UtcNow, profile, posts));
            page = new ArchivePage(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, _ => { });
            Config config = new();
            page.QuickSettingsHost = ReaderSettingsProbe.StandIn(config);
            window = new Window { Width = 1380, Height = 820, Content = page, Title = "Private reader toolbar" };
            window.Show(owner);
            page.IsAvailable = true;
            await page.LoadThreadAsync(id);
            await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread != null);
            await SizeAsync(page, window, "Advanced", 1380);
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1")
            {
                await CheckPostReferenceAsync(page, window, catalog, id, profile, posts);
                page.AttachPrivateTags(owner.SessionHost);
                await CheckThreadToolsOverflowKeysAsync(page, window);
            }

            await CheckOrderAsync(page, window);
            Console.WriteLine("SMOKE reader-toolbar-order: actions and separators follow their groups, with Full screen and the sidebar switches docked at the right in all three views.");
            CheckReadIcon(page);
            Console.WriteLine("SMOKE reader-toolbar-read-icon: Large reader carries external-link; the gear, Tags and Thread carry their icons.");
            await CheckLocalizedResizeAsync(page, window);
            await CheckSectionsAsync(page, config);
            Console.WriteLine("SMOKE reader-settings-sections: sections, session rows, media rows and the conditional side row passed.");
            await CheckSessionDotAsync(page, window);
            Console.WriteLine("SMOKE reader-settings-session-dot: an active view filter marks the gear (dot, tip, accessible name), switching it off clears it.");
            await CheckNarrowAsync(page, window);
            Console.WriteLine("SMOKE reader-toolbar-760: Read and Gallery stay on the bar, and the Barebones gear opens its popover from More.");
            await CheckSidebarHostTransitionsAsync(page, window);
            Console.WriteLine("SMOKE reader-toolbar-right-edge: Full screen precedes Media with the thread list shown, hidden or unavailable, including the detached reader and a wide media sidebar.");
            await SizeAsync(page, window, "Advanced", 1380);
            ActionToolBar bar = Bar(page);
            Require(!Named(page, "ArchiveThreadListToggle").IsVisible && !Named(page, "ArchiveReadPosts").IsVisible,
                "The detached reader shows an embedded-only action.");
            CheckSeparators(bar, Named(page, "ArchiveOpenGallery"), () => "detached Reader at 1380");
            string headerState = "sidebar hidden";
            await Program.WaitUntilAsync(() => page.MediaSidebar is { IsEffectivelyVisible: true } sidebar
                && ReaderMediaSidebarChecks.HeaderControlsReachable(sidebar, out headerState),
                () => "The detached reader's media header controls are missing their top inset or are unreachable. " + headerState);
            await CaptureThemesAsync(window, "smoke-reader-toolbar-detached-1380-advanced");
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = theme;
            page?.EndLifetime();
            window?.Close();
            await catalog.DisposeAsync();
            lease.Dispose();
            Directory.Delete(profile, recursive: true);
        }
    }

    private static async Task CheckThreadToolsOverflowKeysAsync(ArchivePage page, Window window)
    {
        ActionToolBar bar = Bar(page);
        var posts = page.FindControl<ListBox>("ArchivePosts")!;
        using MediaNativeInput input = new(window);
        try
        {
            await SizeAsync(page, window, "Advanced", 1920);
            foreach (string name in new[] { "ReaderFindOpen", "ReaderTagsOpen" })
            {
                Button button = Named(page, name);
                Require(OnBar(bar, button) && button.Focusable && button.IsTabStop && button.Focus(NavigationMethod.Tab),
                    name + " is not a focusable direct action at wide width.");
            }

            // Constrain the actual Reader toolbar below the point where even high-priority Find fits.
            bar.MaxWidth = 280;
            await SizeAsync(page, window, "Barebones", 760);
            foreach ((string opener, string field) in new[] { ("ReaderFindOpen", "ReaderFindQuery"), ("ReaderTagsOpen", "ReaderTagInput") })
            {
                Button button = Named(page, opener);
                var editor = page.FindControl<Control>(field)!;
                ToggleButton more = bar.More!;
                Require(UnderMore(bar, button) && more.IsEffectivelyVisible && more.Focus(NavigationMethod.Tab),
                    opener + " is not offered under the narrow Reader's More.");
                await input.KeyAsync(MediaNativeInput.Space);
                await Program.WaitUntilAsync(() => more.IsChecked == true && bar.OverflowHost?.Children.Any(item => item.IsKeyboardFocusWithin) == true);
                for (int step = 0; step < bar.Items.Count && !button.IsFocused; step++)
                    await input.KeyAsync(MediaNativeInput.Down);
                Require(button.IsFocused, opener + " was skipped by keyboard navigation under More.");

                await input.KeyAsync(MediaNativeInput.Space);
                await Program.WaitUntilAsync(() => editor.IsKeyboardFocusWithin && more.IsChecked != true,
                    () => opener + " did not move focus into its editor and close More.");
                await input.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => posts.IsKeyboardFocusWithin && !editor.IsEffectivelyVisible,
                    () => opener + " did not return focus to posts after Escape.");
            }
        }
        finally
        {
            bar.MaxWidth = double.PositiveInfinity;
            await SizeAsync(page, window, "Advanced", 1380);
        }
        Console.WriteLine("SMOKE reader-toolbar-thread-tools: native Space and Down reach Find and Tags under More; Escape returns to posts.");
    }

    private static async Task CheckPostReferenceAsync(ArchivePage page, Window window, ArchiveCatalog catalog,
        ResourceId thread, string profile, CapturedPost[] posts)
    {
        const string pinPost = "7401";
        const string updatedText = "Updated reference after a local reload.";
        var layout = page.FindControl<Grid>("ReaderReferenceLayout")!;
        var pane = page.FindControl<Border>("ReaderReferencePane")!;
        var body = page.FindControl<ReaderBodyTextBlock>("ReaderReferenceBody")!;
        var toggle = page.FindControl<Button>("ReaderReferenceToggle")!;
        var postSurface = page.FindControl<Grid>("ReaderPostSurface")!;
        var list = page.FindControl<ListBox>("ArchivePosts")!;
        using MediaNativeInput input = new(window);
        bool ThreadSelected(string post) => list.SelectedItem is ArchivePostRow row && row.Id == post;
        bool ReferenceTextIs(string text) => body.Document?.Text.Trim() == text;

        await UsePostMenuAsync(expectedLabel: "reader.reference.pin");
        await Program.WaitUntilAsync(() => pane.IsEffectivelyVisible && ReferenceTextIs("Reader toolbar post 7401."));
        Require(layout.Bounds.Width >= 760 && Grid.GetColumn(pane) == 1 && pane.Bounds.Width > 0
            && list.IsEffectivelyEnabled && postSurface.Bounds.Width > 0 && !toggle.IsEffectivelyVisible,
            "The wide reference does not sit alongside an enabled thread.");
        await page.FocusPostAsync("7402");
        await Program.WaitUntilAsync(() => ThreadSelected("7402") && ReferenceTextIs("Reader toolbar post 7401."));
        Program.CaptureWindow(window, "smoke-reader-post-reference-wide.png");

        await SizeAsync(page, window, "Advanced", 760);
        await Program.WaitUntilAsync(() => layout.Bounds.Width < 760 && toggle.IsEffectivelyVisible && !pane.IsEffectivelyVisible);
        await input.ClickAsync(toggle);
        await Program.WaitUntilAsync(() => pane.IsEffectivelyVisible && Grid.GetColumn(pane) == 0
            && !postSurface.IsEffectivelyEnabled && ReferenceTextIs("Reader toolbar post 7401."));
        await input.ClickAsync(toggle);
        await Program.WaitUntilAsync(() => !pane.IsEffectivelyVisible && postSurface.IsEffectivelyEnabled);

        CapturedPost[] updated = [.. posts.Select(post => post.PostId == pinPost ? post with { Html = "<p>" + updatedText + "</p>" } : post)];
        await catalog.CaptureAsync(new CapturedThreadSnapshot(thread, "https://boards.4chan.org/g/thread/" + ThreadId,
            "Reader toolbar " + ThreadId, ThreadSourceState.Active, DateTimeOffset.UtcNow, profile, updated));
        await page.LoadThreadAsync(thread, resetPage: false);
        await Program.WaitUntilAsync(() => !page.IsBusy && toggle.IsEffectivelyVisible);
        await input.ClickAsync(toggle);
        await Program.WaitUntilAsync(() => pane.IsEffectivelyVisible && ReferenceTextIs(updatedText));
        await input.ClickAsync(toggle);
        await Program.WaitUntilAsync(() => !pane.IsEffectivelyVisible && postSurface.IsEffectivelyEnabled);

        await UsePostMenuAsync(expectedLabel: "reader.reference.unpin");
        await Program.WaitUntilAsync(() => !toggle.IsEffectivelyVisible && !pane.IsEffectivelyVisible && body.Document == null);
        await SizeAsync(page, window, "Advanced", 1380);
        Console.WriteLine("SMOKE reader-post-reference: native post menu pin/unpin, wide pane beside a different selected post, compact switch, renewed text after catalog reload.");

        async Task UsePostMenuAsync(string expectedLabel)
        {
            await page.FocusPostAsync(pinPost);
            Control? card = null;
            await Program.WaitUntilAsync(() => ThreadSelected(pinPost)
                && list.SelectedItem is { } row && (card = list.ContainerFromItem(row) as Control) is { IsEffectivelyVisible: true });
            ReaderBodyTextBlock source = card!.GetVisualDescendants().OfType<ReaderBodyTextBlock>().First();
            await input.RightClickAsync(source);
            await Program.WaitUntilAsync(() => page.PostMenu?.IsOpen == true);
            MenuItem action = page.PostMenu!.Items.OfType<MenuItem>()
                .Single(item => AutomationProperties.GetAutomationId(item) == "post.pin-reference");
            Require(Equals(action.Header, Texts.T(expectedLabel)), "The actual post menu offered the wrong reference action.");
            await input.ClickAsync(action);
        }
    }

    // Use the real shell for the existing open/close delegates and focus return, with managed input only.
    internal static async Task CheckContinueFromHiddenListAsync(MainWindow window, ResourceId thread)
    {
        await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Archive);
        ArchivePage page = window.ArchivePage;
        ContentControl host = window.FindControl<ContentControl>("ReaderHost")!;
        Control list = page.FindControl<Control>("ArchiveListPane")!;
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
        Button open = Named(page, "ArchiveReadPosts"), close = Named(page, "ArchiveCloseReader"), back = Named(page, "ArchiveBackButton");
        string language = Texts.Language;
        bool hidden = page.ArchiveThreadListHiddenPreference;
        async Task ResizeAsync(double width)
        {
            window.Width = width;
            window.Height = 920;
            await Program.WaitUntilAsync(() => { window.UpdateLayout(); return PresentationChecks.MatchesRequestedSize(window, width, 920); });
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
        bool LabelIs(string label) => OnBar(Bar(page), open)
            && open.Content is StackPanel { Children: [Border, TextBlock text] } && text.Text == label
            && AutomationProperties.GetName(open) == label;
        bool OnReadingPost() => page.CurrentThread?.Summary.Id == thread && posts.SelectedItem is ArchivePostRow { Id: "1005" };

        try
        {
            Texts.SetLanguage("en");
            await page.ReaderLocalizationTask;
            page.ArchiveLayoutPreference = "List";
            page.ArchiveThreadListHiddenPreference = false;
            await ResizeAsync(1520);
            await Program.WaitUntilAsync(() => !page.IsBusy && list.IsEffectivelyVisible);
            await page.LoadThreadAsync(thread);
            await page.MediaLoadTask;
            await page.FocusPostAsync("1005");
            await Program.WaitUntilAsync(() => OnReadingPost() && LabelIs("Reader"),
                () => "The shown list did not retain the compact reader action and selected post.");

            page.ArchiveThreadListHiddenPreference = true;
            foreach ((string code, string label) in new[] { ("en", "Continue in the large reader"), ("de", "Im großen Reader weiterlesen") })
            {
                Texts.SetLanguage(code);
                await page.ReaderLocalizationTask;
                await Program.WaitUntilAsync(() => LabelIs(label));
                string? shortcut = CommandCatalog.ShortcutTooltipDisplay("reader.expand", "reader");
                string tip = shortcut is null ? label : label + " · " + shortcut;
                Require(page.IsThreadListHiddenBySwitch && !list.IsEffectivelyVisible && !back.IsEffectivelyVisible
                    && Equals(ToolTip.GetTip(open), tip) && AutomationProperties.GetHelpText(open) == tip,
                    $"The {code} reader action did not match its hidden-list presentation.");
            }

            Require(open.Focus(), "Could not focus the existing reader action.");
            SmokeActionClick.Execute(open);
            await Program.WaitUntilAsync(() => host.IsVisible && page.IsLargeReader && !page.IsBusy && OnReadingPost(),
                () => "The existing reader action did not open the same post in the large reader.");
            Require(!open.IsVisible && close.IsEffectivelyVisible && close.Focus(), "The detached reader did not offer just its own way back.");
            SmokeActionClick.Execute(close);
            await Program.WaitUntilAsync(() => !host.IsVisible && !page.IsLargeReader && OnReadingPost()
                && LabelIs("Im großen Reader weiterlesen") && ReferenceEquals(window.FocusManager?.GetFocusedElement(), open),
                () => "Closing the large reader did not restore the post and focus to the existing action.");
            Require(page.IsThreadListHiddenBySwitch && !list.IsEffectivelyVisible, "Closing the reader reopened the thread list.");

            await ResizeAsync(760);
            Require(LabelIs("Reader") && back.IsEffectivelyVisible && !page.CanToggleThreadList,
                "The narrow reader did not keep its compact action and separate way back.");
            SmokeActionClick.Execute(back);
            await Program.WaitUntilAsync(() => list.IsEffectivelyVisible && !open.IsEffectivelyVisible);
        }
        finally
        {
            page.ArchiveThreadListHiddenPreference = hidden;
            Texts.SetLanguage(language);
            await page.ReaderLocalizationTask;
        }
        Console.WriteLine("SMOKE reader-continue-hidden-list: EN/DE action, same post in the large reader, focus back to the action and narrow list navigation.");
    }

    private static async Task SizeAsync(ArchivePage page, Window window, string view, double width)
    {
        page.ArchiveColumnModePreference = view;
        window.Width = width; window.Height = 820;
        await Program.WaitUntilAsync(() => { window.UpdateLayout(); return PresentationChecks.MatchesRequestedSize(window, width, 820); },
            () => "window " + window.Bounds.Size + " is not " + width + " x 820");
        for (int pass = 0; pass < 3; pass++) await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        Require(page.ReaderWorkView.ToString() == view, "The reader is laid out for " + page.ReaderWorkView + ", not " + view + ".");
    }

    private static ActionToolBar Bar(ArchivePage page) => page.FindControl<ActionToolBar>("ReaderToolbar")!;
    private static Button Named(ArchivePage page, string name) => page.FindControl<Button>(name)!;

    private static bool OnBar(ActionToolBar bar, Control item) =>
        bar.OverflowHost?.Children.Contains(item) != true && item.IsVisible && item.IsEffectivelyVisible && item.Bounds.Width > 0;

    private static bool UnderMore(ActionToolBar bar, Control item) => bar.OverflowHost?.Children.Contains(item) == true;

    private static async Task CheckSidebarHostTransitionsAsync(ArchivePage page, Window window)
    {
        ReaderMediaPreferences preferences = page.ReaderMedia;
        Button threads = Named(page, "ArchiveThreadListToggle");
        Control list = page.FindControl<Control>("ArchiveListPane")!;
        try
        {
            page.ApplyReaderMediaPreferences(preferences with { Sidebar = true, SidebarAlways = true, SidebarRight = true, SidebarWidth = 800 });
            foreach ((double width, bool hideList, bool listAvailable) in new[]
            {
                (1920d, true, true), (1380d, false, true), (1080d, false, true), (760d, false, false), (1920d, false, true)
            })
            {
                page.ArchiveThreadListHiddenPreference = hideList;
                await SizeAsync(page, window, "Advanced", width);
                string context = $"embedded Reader at {width} DIP, thread list {(hideList ? "hidden by switch" : "automatic")}";
                Require(OnBar(Bar(page), threads) == listAvailable && list.IsEffectivelyVisible == (listAvailable && !hideList),
                    $"Unexpected thread list or Threads switch visibility in the {context}.");
                CheckRightEdge(page, context);
            }

            // The narrower embedded reader has live overflow while the sidebar and thread list are both shown.
            // Detach at the same width so restored actions have to rejoin the toolbar in the large reader.
            ActionToolBar bar = Bar(page);
            Require(page.IsMediaSidebarShown && bar.More?.IsEffectivelyVisible == true,
                "The embedded Reader must show its media sidebar and More before detaching.");
            window.Content = page.DetachReader();
            foreach (double width in new[] { 1920d, 760d, 1920d })
            {
                await SizeAsync(page, window, "Advanced", width);
                Require(!Named(page, "ArchiveThreadListToggle").IsVisible && page.IsMediaSidebarShown == (width == 1920),
                    $"Unexpected sidebar or Threads switch visibility in the detached Reader at {width} DIP.");
                CheckRightEdge(page, $"detached Reader at {width} DIP");
            }
            Program.CaptureWindow(window, "smoke-reader-toolbar-detached-1920-media-right.png");
        }
        finally
        {
            page.ArchiveThreadListHiddenPreference = false;
            page.ApplyReaderMediaPreferences(preferences);
        }
    }

    internal static void CheckRightEdge(ArchivePage page, string context)
    {
        ActionToolBar bar = Bar(page);
        Button fullscreen = Named(page, "ArchiveReaderFullscreen");
        Button media = Named(page, "ReaderMediaSidebarToggle");
        Require(OnBar(bar, fullscreen) && OnBar(bar, media), $"Full screen and Media must both be on the toolbar at {context}.");
        ActionToolBarPanel panel = PanelOf(bar, fullscreen);
        double rightEdge = bar.More is { IsEffectivelyVisible: true } more
            ? more.TranslatePoint(default, bar)!.Value.X - more.Margin.Left
            : bar.Bounds.Width;
        Require(media.Parent is SidebarToggleGroup group && panel.Children.Contains(group)
            && Math.Abs(group.Bounds.Left - fullscreen.Bounds.Right - ActionToolBarPanel.ItemGap) <= 1
            && Math.Abs(group.Bounds.Center.Y - fullscreen.Bounds.Center.Y) <= 1
            && media.TranslatePoint(new Point(media.Bounds.Width, 0), bar) is { } edge
            && Math.Abs(edge.X - rightEdge) <= 1,
            $"Full screen must immediately precede the sidebar group and Media must end the row at {context}. "
            + $"Toolbar: {string.Join(", ", panel.Children.Where(item => item.IsVisible).Select(item => $"{item.Name} {item.Bounds}"))}.");
    }

    private static async Task CheckOrderAsync(ArchivePage page, Window window)
    {
        ActionToolBar bar = Bar(page);
        string[] order = ["ArchiveReadPosts", "ArchiveOpenGallery", "ReaderFindOpen", "ReaderTagsOpen", "ExportArchiveButton", "ReaderThreadOpen", "ReaderSettingsOpen"];
        foreach (string view in Views)
        {
            await SizeAsync(page, window, view, 1920);
            Control[] offered = bar.Items.OfType<Control>().Where(item => item.IsVisible && !ActionToolBar.GetOmitted(item)).ToArray();
            Require(offered.All(item => OnBar(bar, item)) && bar.More?.IsEffectivelyVisible != true,
                $"{view} at 1920 did not keep all {offered.Length} offered actions inline beside the thread list "
                + $"(toolbar {bar.Bounds.Width:0.##} DIP): {UnplacedActions(bar, offered)}.");
            Dictionary<Control, double> inlineWidths = offered.ToDictionary(item => item, item => item.DesiredSize.Width);
            double fullWidth = InlineWidth(offered);
            Require(fullWidth <= bar.Bounds.Width + 0.5, $"The full toolbar clips at 1920 in {view}: {fullWidth:0.##} > {bar.Bounds.Width:0.##} DIP.");

            await SizeAsync(page, window, view, 1380);
            string Describe() => $"{view} at {window.ClientSize}, toolbar {bar.Bounds.Width:0.##} DIP";
            await CheckReachabilityAsync(bar, offered, Describe);
            // Both widths show the same sidebar labels. Use widths measured on the wide inline controls, including group gaps.
            if (fullWidth <= bar.Bounds.Width - 0.5)
            {
                Require(offered.All(item => OnBar(bar, item)) && bar.More?.IsEffectivelyVisible != true,
                    $"All actions fit in {Describe()}, but {UnplacedActions(bar, offered)}.");
            }

            ReaderWorkViewChecks.RequireOverflowFollowsPolicy(page, bar, Describe);
            // What is on the bar stands in the order of the spec, on one row, left to right.
            Button[] shown = order.Select(name => Named(page, name)).Where(button => OnBar(bar, button)).ToArray();
            Require(shown.Length >= 2 && shown.Zip(shown.Skip(1)).All(pair => pair.First.Bounds.Left < pair.Second.Bounds.Left && pair.First.Bounds.Top == pair.Second.Bounds.Top),
                "The bar's order is wrong in " + Describe() + ": " + string.Join(", ", shown.Select(button => button.Name + "@" + button.Bounds.Left)));
            CheckRightEdge(page, Describe());
            Require(OnBar(bar, Named(page, "ArchiveReadPosts")) && OnBar(bar, Named(page, "ArchiveOpenGallery")), "Read and Gallery left the bar in " + Describe() + ".");
            if (view == "Advanced")
            {
                Control[] regularActions = offered.Where(item => !item.GetValue(ActionToolBar.PreferOverflowProperty)).ToArray();
                double regularWidth = InlineWidth(regularActions) + bar.MoreWidth();
                Console.WriteLine($"SMOKE reader-toolbar-fit: {Describe()}; all {fullWidth:0.##} DIP, "
                    + $"ordinary actions with More {regularWidth:0.##} DIP; {UnplacedActions(bar, offered)}.");
                if (regularWidth <= bar.Bounds.Width - 0.5)
                    Require(order.All(name => OnBar(bar, Named(page, name))),
                        $"All seven core actions fit in {Describe()}, but {UnplacedActions(bar, offered)}.");
                Button threads = Named(page, "ArchiveThreadListToggle");
                Button media = Named(page, "ReaderMediaSidebarToggle");
                Require(OnBar(bar, threads), "The Threads switch is missing in " + Describe());
                Require(threads.Content is "Threads" && media.Content is "Media", "The sidebar buttons are missing their short labels.");
                Require(ReferenceEquals(threads.Parent, media.Parent), "The sidebar switches are not joined in " + Describe());
            }
            CheckSeparators(bar, Named(page, "ArchiveReadPosts"), Describe);
            await CaptureThemesAsync(window, "smoke-reader-toolbar-1380-" + view.ToLowerInvariant());

            double InlineWidth(IEnumerable<Control> items)
            {
                double width = 0;
                Control? previous = null;
                foreach (Control item in items)
                {
                    width += ActionToolBarPanel.LeadingGap(previous, item) + inlineWidths[item];
                    previous = item;
                }
                return width;
            }
        }
        // The lines follow the groups on the bar: Barebones keeps Read and Gallery (one group), so no line stands between them.
        await SizeAsync(page, window, "Barebones", 1380);
        ActionToolBarPanel panel = PanelOf(bar, Named(page, "ArchiveReadPosts"));
        Require(Named(page, "ArchiveOpenGallery") is { } gallery && OnBar(bar, gallery)
            && !panel.GroupSeparators.Any(line => line.X > Named(page, "ArchiveReadPosts").Bounds.Left && line.X < gallery.Bounds.Right),
            "A line stands between Read and Gallery.");
        await SizeAsync(page, window, "Advanced", 1380);
    }

    private static string UnplacedActions(ActionToolBar bar, IEnumerable<Control> offered)
        => "off the bar: " + string.Join(", ", offered.Where(item => !OnBar(bar, item)).Select(item => item.Name));

    private static async Task CheckReachabilityAsync(ActionToolBar bar, Control[] offered, Func<string> describe)
    {
        Control[] overflow = offered.Where(item => UnderMore(bar, item)).ToArray();
        Require(offered.All(item => OnBar(bar, item) != UnderMore(bar, item)),
            $"An offered action must appear on exactly one surface in {describe()}: {UnplacedActions(bar, offered)}.");
        ToggleButton more = bar.More!;
        Require(more.IsEffectivelyVisible == (overflow.Length > 0),
            $"More visibility does not match the offered overflow actions in {describe()}.");
        if (overflow.Length == 0) return;

        Require(more.Focus(), $"Could not focus More in {describe()}.");
        more.IsChecked = true;
        await Program.WaitUntilAsync(() => overflow.All(item => item.IsEffectivelyVisible && item.Bounds.Width > 0),
            () => $"An action was not shown in the open More in {describe()}.");
        Control? focused = null;
        foreach (Control item in overflow.Where(item => item.IsEffectivelyEnabled))
        {
            Require(item.Focusable && item.Focus(NavigationMethod.Directional) && item.IsFocused,
                $"The enabled overflow action {item.Name} cannot receive keyboard focus in {describe()}.");
            focused = item;
        }
        if (focused == null)
        {
            more.IsChecked = false;
            return;
        }
        focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await Program.WaitUntilAsync(() => more.IsChecked != true && more.IsFocused,
            () => $"Escape did not close More and return focus in {describe()}.");
    }

    private static ActionToolBarPanel PanelOf(ActionToolBar bar, Control onBar) =>
        bar.GetVisualDescendants().OfType<ActionToolBarPanel>().First(panel => panel.Children.Contains(onBar));

    // Check the docked edge and the separators between adjacent visible groups.
    private static void CheckSeparators(ActionToolBar bar, Control anchor, Func<string> describe)
    {
        ActionToolBarPanel panel = PanelOf(bar, anchor);
        Control[] shown = panel.Children.Where(child => child.IsVisible && child.Bounds.Width > 0).ToArray();
        if (ActionToolBar.GetEnd(shown[^1]))
            Require(Math.Abs(panel.Bounds.Width - shown[^1].Bounds.Right) <= 1, "The view group is off the right edge in " + describe());
        IReadOnlyList<int> starts = ActionToolBarPanel.GroupStarts(shown.Select(ActionToolBar.GetGroup).ToArray(), shown.Select(_ => true).ToArray());
        int[] separated = starts.Where(index => !ActionToolBar.GetEnd(shown[index])
            || shown[index].Bounds.Left - shown[index - 1].Bounds.Right <= ActionToolBarPanel.GroupGap + 0.5).ToArray();
        Require(panel.GroupSeparators.Count == separated.Length, "The bar draws " + panel.GroupSeparators.Count + " lines for " + separated.Length + " adjacent group changes in " + describe()
            + ": " + string.Join(", ", shown.Select(item => item.Name + "/" + ActionToolBar.GetGroup(item))));
        for (int index = 0; index < separated.Length; index++)
        {
            Rect line = panel.GroupSeparators[index];
            Control before = shown[separated[index] - 1], after = shown[separated[index]];
            Require(line.X >= before.Bounds.Right - 1 && line.Right <= after.Bounds.X + 1, "A line is not between " + before.Name + " and " + after.Name + " in " + describe() + ": " + line);
        }
    }

    private static void CheckReadIcon(ArchivePage page)
    {
        Require(Named(page, "ArchiveReadPosts").Content is StackPanel { Children: [Border { OpacityMask: ImageBrush icon }, TextBlock] }
            && ReferenceEquals(icon.Source, CommandBindings.IconMask("external-link")), "Large reader does not show its external-link icon before its text.");
        Require(IconButtons.KeyOf(Named(page, "ReaderSettingsOpen")) == "settings", "The gear does not carry the settings icon.");
        Require(IconButtons.KeyOf(Named(page, "ReaderTagsOpen")) == "tag", "Tags do not carry the tag icon: " + IconButtons.KeyOf(Named(page, "ReaderTagsOpen")));
        ActionToolBar bar = Bar(page);
        string[] twins = bar.Items.OfType<Button>().Where(button => IconButtons.KeyOf(button) == "external-link").Select(button => button.Name ?? "?").ToArray();
        Require(twins.Length == 0, "A reader bar button still carries the external-link of 'Open source in browser': " + string.Join(", ", twins));
        Require(Named(page, "ArchiveOpenGallery").Content is StackPanel { Children: [Border { OpacityMask: ImageBrush gallery }, TextBlock] }
            && !ReferenceEquals(gallery.Source, CommandBindings.IconMask("external-link")), "Read and Gallery carry the same icon.");
    }

    private static async Task CheckSectionsAsync(ArchivePage page, Config config)
    {
        QuickSettingsSurface surface = await ReaderSettingsProbe.OpenAsync(page);
        // R15: the sections sit on three tabs; a heading stands only over rows that are shown, and only on the tab that is shown.
        // The Thread section holds the live switch, which the page offers for a watched thread.
        string[] Headings() => surface.SectionHeadings.Where(heading => heading.IsVisible).Select(heading => heading.Text ?? "").ToArray();
        void RequireHeadings(string tab, string[] keys)
        {
            string[] expectedHeadings = keys.Select(key => Texts.T("quicksettings.reader.section." + key)).ToArray();
            string[] shown = Headings();
            Require(shown.SequenceEqual(expectedHeadings), "The popover's sections on the " + tab + " tab are " + string.Join(" | ", shown) + ", expected " + string.Join(" | ", expectedHeadings));
        }
        Require(surface.TabButtons.Select(tab => tab.Id).SequenceEqual(new[] { "display", "media", "video" }) && surface.ActiveTabId == "display",
            "The popover does not open on its first tab of three.");
        RequireHeadings("display", new[] { "view", "text" }
            .Concat(ReaderSettingsProbe.Row(surface, "watch.follow-live").IsEffectivelyVisible ? new[] { "thread" } : []).ToArray());
        Require(surface.SessionCommandIds.Take(3).SequenceEqual(new[] { "reader.view.media-only", "reader.view.hide-media", "reader.view.conversation" })
            && surface.SessionCommandIds.Contains("watch.follow-live"), "The session rows are " + string.Join(", ", surface.SessionCommandIds));
        Require(surface.EditorOf(ReaderQuickSettings.MediaClickFieldId) != null, "The popover has no row for what a click on a medium does.");
        Require(surface.EditorOf(SettingsFieldId.ReaderMediaSidebar) != null && surface.EditorOf(SettingsFieldId.ReaderPostWidth) != null, "Media sidebar or post width row is missing.");
        Require(ReaderQuickSettings.Fields.Count == surface.Editors.Count, "The popover has " + surface.Editors.Count + " setting rows, the layout " + ReaderQuickSettings.Fields.Count + ".");
        Require(surface.SelectTab("media"), "The media tab is missing.");
        RequireHeadings("media", new[] { "media" });
        // A row that depends on another switch is shown only while it is on.
        config.ReaderMediaSidebar = false; surface.SyncFromConfig();
        Require(!surface.IsRowShown(SettingsFieldId.ReaderMediaSidebarSide), "The sidebar side row is shown while the sidebar is off.");
        config.ReaderMediaSidebar = true; surface.SyncFromConfig();
        Require(surface.IsRowShown(SettingsFieldId.ReaderMediaSidebarSide), "The sidebar side row is hidden while the sidebar is on.");
        config.ReaderMediaSidebar = false; surface.SyncFromConfig();
        Require(surface.SelectTab("video"), "The video tab is missing.");
        RequireHeadings("video", new[] { "postVideo", "sidebarVideo" });
        Require(surface.SelectTab("display") && surface.ActiveTabId == "display", "The popover did not return to its first tab.");
        await CaptureThemesAsync(TopLevel.GetTopLevel(page) as Window, "smoke-reader-settings-popover");
        await ReaderSettingsProbe.CloseAsync(page);
    }

    private static async Task CheckSessionDotAsync(ArchivePage page, Window window)
    {
        Button gear = Named(page, "ReaderSettingsOpen");
        Avalonia.Controls.Shapes.Ellipse? Dot() => gear.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().FirstOrDefault(dot => dot.Name == "ReaderSettingsDot");
        Require(!page.IsReaderSettingsMarked && Dot() is not { IsVisible: true }, "The gear is marked without a view filter.");
        QuickSettingsSurface surface = await ReaderSettingsProbe.OpenAsync(page);
        CheckBox onlyMedia = ReaderSettingsProbe.Switch(surface, "reader.view.media-only");
        onlyMedia.IsChecked = true;
        await Program.WaitUntilAsync(() => page.IsReaderSettingsMarked && !page.IsProjectionPending, () => "the gear was not marked after 'Only posts with media'");
        await page.WaitForReaderViewAsync();
        await ReaderSettingsProbe.CloseAsync(page);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        Require(Dot() is { IsVisible: true } dot && dot.Bounds.Width > 0, "The gear shows no accent dot while a view filter is on.");
        string active = Texts.T("reader.settings.active");
        Require(ToolTip.GetTip(gear) is string tip && tip.Contains(active, StringComparison.Ordinal)
            && Avalonia.Automation.AutomationProperties.GetName(gear).Contains(active, StringComparison.Ordinal),
            "The marked gear does not say why in its tip and accessible name.");
        await CaptureThemesAsync(window, "smoke-reader-settings-dot");
        // The same switch from the shortcut route clears it again, and the open popover would follow.
        Require(page.ToggleReaderViewOption("reader.view.media-only"), "The view option is not registered.");
        await Program.WaitUntilAsync(() => !page.IsReaderSettingsMarked && !page.IsProjectionPending, () => "the gear stayed marked after switching the filter off");
        await page.WaitForReaderViewAsync();
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        Require(Dot() is not { IsVisible: true } && !(ToolTip.GetTip(gear) as string ?? "").Contains(active, StringComparison.Ordinal), "The gear is still marked after the filter went off.");
    }

    private static async Task CheckNarrowAsync(ArchivePage page, Window window)
    {
        ActionToolBar bar = Bar(page);
        foreach ((string view, double width) in new[] { ("Simple", 760d), ("Barebones", 1380d), ("Barebones", 760d) })
        {
            await SizeAsync(page, window, view, width);
            string Describe() => view + " at " + width;
            ReaderWorkViewChecks.RequireOverflowFollowsPolicy(page, bar, Describe);
            Require(OnBar(bar, Named(page, "ArchiveReadPosts")) && OnBar(bar, Named(page, "ArchiveOpenGallery")), "Read and Gallery are not on the bar in " + Describe() + ".");
            CheckRightEdge(page, Describe());
            if (view == "Barebones" && width == 760)
                Require(UnderMore(bar, Named(page, "ReaderSettingsOpen")) && bar.More?.IsEffectivelyVisible == true,
                    "The 760 DIP fixture does not exercise the gear under More in " + Describe() + ".");
            CheckSeparators(bar, Named(page, "ArchiveReadPosts"), Describe);
            await CaptureThemesAsync(window, "smoke-reader-toolbar-" + (int)width + "-" + view.ToLowerInvariant());
        }
        // Under More the gear opens the same popover, anchored at More.
        Button gear = Named(page, "ReaderSettingsOpen");
        bar.More!.IsChecked = true;
        await Program.WaitUntilAsync(() => { window.UpdateLayout(); return gear.IsAttachedToVisualTree() && gear.Bounds.Width > 0; }, () => "the gear is not shown in the opened More popup");
        Require(gear.Focus(NavigationMethod.Directional), "The gear cannot receive keyboard focus under More.");
        SmokeActionClick.Execute(gear);
        await Program.WaitUntilAsync(() => page.IsQuickSettingsOpen && ReferenceEquals(page.ReaderQuickSettings?.Flyout.Target, bar.More),
            () => "the gear under More did not open its popover on More");
        await ReaderSettingsProbe.CloseAsync(page);
        bar.More.IsChecked = false;
        await SizeAsync(page, window, "Advanced", 1380);
    }

    private static async Task CheckLocalizedResizeAsync(ArchivePage page, Window window)
    {
        string language = Texts.Language;
        ReaderMediaPreferences mediaPreferences = page.ReaderMedia;
        ActionToolBar bar = Bar(page);
        Button media = Named(page, "ReaderMediaSidebarToggle");
        try
        {
            // Keep the sidebar narrow so the post column gets enough room for the translated labels on resize.
            page.ApplyReaderMediaPreferences(mediaPreferences with { SidebarWidth = Config.ReaderMediaSidebarWidthMinimum });
            Texts.SetLanguage("pl");
            await page.ReaderLocalizationTask;
            foreach (double width in new[] { 1520d, 760d, 1520d })
            {
                await SizeAsync(page, window, "Advanced", width);
                string Describe() => $"Polish at {width}";
                ReaderWorkViewChecks.RequireOverflowFollowsPolicy(page, bar, Describe);
                CheckSeparators(bar, Named(page, "ArchiveOpenGallery"), Describe);
                Require(media.Content is "Multimedia" && OnBar(bar, media), "The translated Media action is missing in " + Describe());
                Require(media.Parent is SidebarToggleGroup group && (width == 760 ? !group.ShowLabels : group.ShowLabels),
                    "The sidebar group did not switch between icons and labels in " + Describe());
                CheckRightEdge(page, Describe());
                if (width == 760) Program.CaptureWindow(window, "smoke-reader-toolbar-760-advanced-pl.png");
            }
        }
        finally
        {
            page.ApplyReaderMediaPreferences(mediaPreferences);
            Texts.SetLanguage(language);
            await page.ReaderLocalizationTask;
        }
    }

    private static async Task CaptureThemesAsync(Window? window, string name)
    {
        if (window == null) return;
        foreach ((ThemeVariant variant, string suffix) in new[] { (ThemeVariant.Dark, "dark"), (ThemeVariant.Light, "light") })
        {
            Application.Current!.RequestedThemeVariant = variant;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Program.CaptureWindow(window, name + "-" + suffix + ".png");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
