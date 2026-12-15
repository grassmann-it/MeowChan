using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopSmoke;

// The large reader starts with the media sidebar on the right. It follows the selected post, can mirror to the left
// or dock below the posts, and returns focus to the posts on Escape.
internal static class ReaderMediaSidebarChecks
{
    internal static async Task RunAsync(MainWindow window, bool headerOnly = false)
    {
        window.Width = 1600; window.Height = 960;
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Archive);
        ArchivePage page = window.ArchivePage;
        await Program.WaitUntilAsync(() => !page.IsBusy && page.FindControl<ListBox>("ArchiveThreads")!.ItemCount > 0);
        page.FindControl<TextBox>("ArchiveSearchText")!.Text = "Reader UX";
        await page.ApplySearchAsync();
        page.FindControl<ListBox>("ArchiveThreads")!.SelectedIndex = 0;
        await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentThread != null);
        // The large reader snapshots embedded media; do not detach before its load completes.
        await page.MediaLoadTask;
        Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
        int embeddedColumn = Grid.GetColumn(pane);
        Require(page.ReaderMedia.Sidebar, "The media sidebar is not on by default.");
        Require(page.ReaderViewOptionIds.Contains("reader.sidebar.toggle"), "The reader has no media sidebar switch.");

        Click(page.FindControl<Button>("ArchiveReadPosts")!);
        ContentControl host = window.FindControl<ContentControl>("ReaderHost")!;
        await Program.WaitUntilAsync(() => host.IsVisible && !page.IsBusy);
        await page.MediaLoadTask;
        Require(ReaderUxChecks.HostsLargeReader(host, page), "The large reader layout did not host both the thread list and the media frame.");
        Grid layout = (Grid)host.Content!;
        Grid frame = (Grid)pane.Parent!;
        Control threads = page.FindControl<Control>("ArchiveListPane")!;
        // On by default: the large reader shows the sidebar at once. It is switched off once for the plain-pane checks and back on below.
        await Program.WaitUntilAsync(() => page.IsMediaSidebarShown && page.MediaSidebar!.IsEffectivelyVisible);
        ReaderMediaSidebar sidebar = page.MediaSidebar!;
        T Find<T>(string id) where T : Control => sidebar.GetVisualDescendants().OfType<T>()
            .Single(control => AutomationProperties.GetAutomationId(control) == id);
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
        // A post with media: its picture (or an explaining placeholder) shows, decoded through the gallery cache.
        ArchivePostRow[] rows = posts.Items.OfType<ArchivePostRow>().ToArray();
        ArchivePostRow? withMedia = rows.FirstOrDefault(row => row.ShowsMedia);
        Require(withMedia != null, "The reader fixture has no post with media.");
        posts.SelectedItem = withMedia;
        await Program.WaitUntilAsync(() => page.MediaSidebarTask.IsCompleted);
        await Task.Delay(ReaderMediaSidebarRules.FollowIntervalMs * 2);
        await page.MediaSidebarTask;
        Require(sidebar.Shown != null || sidebar.StatusText.Length > 0, "The sidebar shows neither the medium nor a reason.");
        // W112-72, Fable variant A §§1 and 2.1: “Position vorn in der Dateizeile, keine Pill”.
        Require(sidebar.HeaderLine.Contains(withMedia!.Id, StringComparison.Ordinal) && !sidebar.HeaderLine.Contains('\n', StringComparison.Ordinal),
            "The sidebar header does not name the post.");
        void CheckHeaderGeometry(bool requireSingleRow)
        {
            Control header = Find<Control>("ReaderMediaSidebarHeaderRow");
            Button gallery = Find<Button>("ReaderMediaSidebarOpen"), closeButton = Find<Button>("ReaderMediaSidebarClose");
            TextBlock position = Find<TextBlock>("ReaderMediaSidebarPosition");
            Require(gallery.IsEffectivelyVisible && closeButton.IsEffectivelyVisible, "The header lost its gallery button or its cross.");
            Rect InHeader(Control control) => new(control.TranslatePoint(default, header)!.Value, control.Bounds.Size);
            Rect title = InHeader(Find<TextBlock>("ReaderMediaSidebarHeading")), positionBounds = InHeader(position), close = InHeader(closeButton);
            Require(!Find<TextBlock>("ReaderMediaSidebarMeta").IsEffectivelyVisible, "File details must start closed.");
            bool belowTitle = positionBounds.Top >= title.Bottom - 1;
            // Fable overlay spec §2: a 32 DIP control row and a 16 DIP metadata
            // line when wrapped. The bar padding is outside this control.
            Require(Math.Abs(header.Bounds.Height - (belowTitle ? 48 : 32)) <= 1,
                $"The reader header has the wrong height for its visible rows: {header.Bounds.Height} DIP.");
            Require(!requireSingleRow || !belowTitle, "The wide reader header did not fit in one row.");
            Require(position.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(position.Text) && positionBounds.Width > 0
                && Math.Abs(title.Left) <= 1 && Math.Abs(close.Right - header.Bounds.Width) <= 1
                && (belowTitle ? Math.Abs(positionBounds.Left) <= 1 : title.Right <= positionBounds.Left + 1),
                "The reader header title, position and close button are misaligned.");
            if (belowTitle) return;

            Button[] actions = [Find<Button>("ReaderMediaSidebarFavorite"), Find<Button>("ReaderMediaSidebarRateAndTag"), Find<Button>("ReaderMediaSidebarInfoToggle"),
                gallery, Find<Button>("ReaderMediaSidebarSettings"), closeButton];
            double firstActionLeft = actions.Where(action => action.IsEffectivelyVisible).Min(action => InHeader(action).Left);
            Require(positionBounds.Right <= firstActionLeft + 1, "The reader header position overlaps the first visible action button.");
        }

        await Flush();
        CheckHeaderGeometry(requireSingleRow: false);
        ReaderMediaPreferences headerPreferences = page.ReaderMedia;
        try
        {
            // Fable overlay spec §9.5 uses 831 DIP to exercise the single-row header.
            page.ApplyReaderMediaPreferences(headerPreferences with { SidebarWidth = 831 });
            await Flush();
            CheckHeaderGeometry(requireSingleRow: true);
        }
        finally { page.ApplyReaderMediaPreferences(headerPreferences); }
        await Flush();
        using (MediaNativeInput native = new(window))
        {
            await native.MoveAsync(sidebar.Frame);
            await Program.WaitUntilAsync(() => sidebar.Close.Opacity == 1);
            Program.CaptureWindow(window, "smoke-reader-media-sidebar-header.png");
        }
        Require(!sidebar.FactsFlyout.IsOpen && !sidebar.Details.IsEffectivelyVisible, "The reader starts with both edit surfaces closed.");
        Rect mediaFrame = sidebar.Frame.Bounds;
        Click(sidebar.InfoToggle);
        await Program.WaitUntilAsync(() => sidebar.FactsFlyout.IsOpen);
        Require(sidebar.Frame.Bounds == mediaFrame, "File details reduce the height available to the image.");
        Click(sidebar.InfoToggle);
        await Flush();
        Button edit = Find<Button>("ReaderMediaSidebarRateAndTag");
        Click(edit);
        await Program.WaitUntilAsync(() => QuickTagPopover.Current?.Anchor == edit);
        QuickTagPopover.Current!.Close();
        await Program.WaitUntilAsync(() => sidebar.LiveText.Contains(withMedia!.Id, StringComparison.Ordinal));
        if (headerOnly) return;

        page.ToggleMediaSidebar();
        await Program.WaitUntilAsync(() => !page.IsMediaSidebarShown);
        Require(KeyboardNavigation.GetTabNavigation(threads.IsEffectivelyVisible ? layout : pane) == KeyboardNavigationMode.Cycle,
            "Without the sidebar the reader lost its Tab cycle.");

        // R11/RL1: while the sidebar is off and the reader wide enough, its row in the settings popover names the shortcut (and nothing turned it on).
        await ReaderSettingsProbe.CheckGearRoutesAsync(page, window);
        ViewFlyout settings = await ReaderSettingsProbe.OpenAsync(page);
        Require(ReaderSettingsProbe.Switch(settings, "reader.sidebar.toggle") is { IsChecked: false, IsEnabled: true },
            "View does not expose the available, switched-off media sidebar.");
        await ReaderSettingsProbe.CloseAsync(page);
        Require(!page.ReaderMedia.Sidebar && !page.IsMediaSidebarShown, "The discovery hint turned the sidebar on.");
        try
        {
            page.ToggleMediaSidebar();
            await Program.WaitUntilAsync(() => page.IsMediaSidebarShown && page.MediaSidebar!.IsEffectivelyVisible);
            Require(page.FocusedMediaPresentedElsewhere, "The inline enlargement did not step back for the sidebar.");
            Require(KeyboardNavigation.GetTabNavigation(threads.IsEffectivelyVisible ? layout : frame) == KeyboardNavigationMode.Cycle
                && KeyboardNavigation.GetTabNavigation(pane) == KeyboardNavigationMode.Continue, "Tab does not reach the sidebar.");
            Require(Grid.GetColumn(sidebar) == 2 && Grid.GetColumn(pane) == 0, "The default side is not right.");
            await CheckFullHeightAsync(sidebar, frame);
            using (MediaNativeInput native = new(window))
            {
                await native.MoveAsync(sidebar.Frame);
                await Program.WaitUntilAsync(() => sidebar.Close.Opacity == 1 && sidebar.Close.IsHitTestVisible);
                await native.MoveAsync(posts);
                await Program.WaitUntilAsync(() => sidebar.Close.Opacity == 1 && sidebar.Close.IsHitTestVisible);
            }
            // The column takes its width in the next layout pass after the sidebar is shown.
            ColumnDefinition side = frame.ColumnDefinitions[2];
            await Program.WaitUntilAsync(() => Math.Abs(side.ActualWidth - page.ReaderMedia.SidebarWidth) <= 1,
                () => "The sidebar does not have its configured width: column " + side.ActualWidth + " (" + side.Width
                    + ", min " + side.MinWidth + ", max " + side.MaxWidth + "), configured " + page.ReaderMedia.SidebarWidth
                    + ", frame " + frame.Bounds.Size + ", sidebar " + sidebar.Bounds.Size + ", window " + window.Bounds.Size);

            posts.SelectedItem = withMedia;

            // Held ↓: many selection changes, at most one decode start per interval; the sidebar ends on the last selected post.
            int start = Array.IndexOf(rows, withMedia);
            for (int index = start; index < Math.Min(rows.Length, start + 20); index++) posts.SelectedIndex = index;
            await Task.Delay(ReaderMediaSidebarRules.FollowIntervalMs * 3);
            await page.MediaSidebarTask;
            ArchivePostRow last = (ArchivePostRow)posts.SelectedItem!;
            await Program.WaitUntilAsync(() => sidebar.LiveText.Contains(last.Id, StringComparison.Ordinal));
            if (last.IsStub || last.HasMediaHiddenLine)
                Require(sidebar.StatusText == Texts.T("reader.sidebar.hidden", last.Id), "The hidden post shows no reason.");
            else if (!last.HasAttachments)
            {
                ScrollViewer detail = Find<ScrollViewer>("ReaderSidebarPostDetail");
                Require(detail.IsEffectivelyVisible && AutomationProperties.GetName(detail) == Texts.T("reader.sidebar.postDetail", last.Id),
                    "The sidebar does not show the selected text post.");
                Require(Find<ReaderBodyTextBlock>("ReaderSidebarPostBody") is { IsEffectivelyVisible: true } body
                    && ReferenceEquals(body.Document, last.BodyDocument), "A post without media did not show its text in the sidebar.");
            }

            // R11: several files in one post: the strip shows all of them (at most the configured number), the current one is marked and
            // counted, a click or Enter on a thumbnail shows that file, a single-file post has no strip.
            ArchivePostRow? several = rows.FirstOrDefault(row => row.ShowsMedia && row.Attachments.Count > 1);
            if (several != null)
            {
                posts.SelectedItem = several;
                await Program.WaitUntilAsync(() => page.MediaSidebarTask.IsCompleted);
                await Task.Delay(ReaderMediaSidebarRules.FollowIntervalMs * 2);
                await page.MediaSidebarTask;
                await page.MediaSidebarStripTask;
                int count = several.Attachments.Count;
                Require(sidebar.StripVisible && sidebar.StripIndexes.Count == count, "The strip does not show all files of a post with several media.");
                Require(sidebar.StripCurrent == page.MediaSidebarIndex && sidebar.Strip.SelectedIndex >= 0, "The strip does not mark the current file.");
                // No overlay arrows and no "2 / 3" counter over the medium, also for a post with several media (the strip and Alt+Shift+Left/Right step).
                Require(!HasOverlayNavigation(sidebar), "A post with several media shows overlay arrows or a counter over the medium.");
                Require(sidebar.StripCounterText == ReaderMediaMultiRules.CounterText(page.MediaSidebarIndex, count), "The strip counter is wrong.");
                int next = Math.Min(count - 1, page.MediaSidebarIndex + 1);
                sidebar.Strip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, Source = sidebar.Strip });
                await Program.WaitUntilAsync(() => page.MediaSidebarIndex == next);
                await page.MediaSidebarTask;
                Require(sidebar.StripCurrent == next && sidebar.StripCounterText == ReaderMediaMultiRules.CounterText(next, count),
                    "Choosing the next thumbnail did not move the mark and the counter.");
                page.SelectMediaSidebarIndex(0);
                await Program.WaitUntilAsync(() => page.MediaSidebarIndex == 0 && sidebar.StripCurrent == 0);
                // M4/N7: the grid flag of the row is what the panel reads; a row is a grid only with little text AND two tiles that fit the column.
                if (several.MediaGrid)
                    Require(ReaderMediaMultiRules.UseGrid(page.ReaderMedia, count, several.Body, several.MediaWidth) && several.MediaWidth > 0
                        && several.Attachments.All(row => row.ThumbnailWidth == ReaderMediaMultiRules.TileWidth(several.MediaWidth)),
                        "A post with several images and little text is not laid out as a grid.");
                else
                    Require(!ReaderMediaMultiRules.UseGrid(page.ReaderMedia, count, several.Body) || several.MediaWidth == 0 || !ReaderMediaMultiRules.TilesFit(several.MediaWidth),
                        "A post that fits the grid rules must be a grid.");
            }
            ArchivePostRow? single = rows.FirstOrDefault(row => row.ShowsMedia && row.Attachments.Count == 1);
            if (single != null)
            {
                posts.SelectedItem = single;
                await Program.WaitUntilAsync(() => page.MediaSidebarTask.IsCompleted);
                await Task.Delay(ReaderMediaSidebarRules.FollowIntervalMs * 2);
                await page.MediaSidebarTask;
                Require(!sidebar.StripVisible && sidebar.StripCounterText.Length == 0, "A post with one file shows a strip.");
                Require(!HasOverlayNavigation(sidebar), "A post with one file shows overlay arrows or a counter.");
            }

            // Mirror the sidebar to the left.
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { SidebarRight = false });
            await Flush();
            Require(Grid.GetColumn(sidebar) == 0 && Grid.GetColumn(pane) == 2, "The sidebar did not move to the left.");
            await CheckFullHeightAsync(sidebar, frame);
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { SidebarRight = true });

            ReaderMediaPreferences widthPreferences = page.ReaderMedia;
            page.ApplyReaderMediaPreferences(page.ReaderMedia with
            {
                SidebarWidth = ReaderDisplayPreferences.MediaSidebarWidthMaximum,
                SidebarMinimumReaderWidth = ReaderDisplayPreferences.MediaSidebarReaderWidthMaximum
            });
            await Program.WaitUntilAsync(() => page.IsMediaSidebarShown && page.IsMediaSidebarAtBottom);
            ToggleButton toggle = page.FindControl<ToggleButton>("ReaderMediaSidebarToggle")!;
            Require(toggle.IsEnabled && toggle.Parent is SidebarToggleGroup group && Ursa.Controls.ToolBar.GetOverflowMode(group) == Ursa.Controls.OverflowMode.Never,
                "The narrow reader lost its sidebar switch.");
            page.ApplyReaderMediaPreferences(page.ReaderMedia with
            {
                SidebarWidth = widthPreferences.SidebarWidth,
                SidebarMinimumReaderWidth = widthPreferences.SidebarMinimumReaderWidth
            });
            await Program.WaitUntilAsync(() => page.IsMediaSidebarShown && !page.IsMediaSidebarAtBottom);
            Require(toggle.IsEffectivelyVisible && toggle.IsEnabled,
                "The sidebar toggle did not return to the direct toolbar when enough width became available.");

            // RD-01: while the sidebar is shown, pane and sidebar keep their one shared Tab cycle (the frame cycles, the pane continues into it).
            Require(KeyboardNavigation.GetTabNavigation(threads.IsEffectivelyVisible ? layout : frame) == KeyboardNavigationMode.Cycle
                && KeyboardNavigation.GetTabNavigation(pane) == KeyboardNavigationMode.Continue, "Pane and sidebar did not share one Tab cycle.");
            // D55: in the large reader, Escape returns from the reader even when focus sits in the sidebar (without turning the sidebar preference off).
            Require(sidebar.Frame.Focus(NavigationMethod.Tab), "The sidebar media frame could not take focus.");
            await Flush();
            KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = sidebar.Frame };
            sidebar.Frame.RaiseEvent(escape);
            await Program.WaitUntilAsync(() => !host.IsVisible);
            Require(escape.Handled && page.ReaderMedia.Sidebar,
                "Escape in the sidebar did not close the large reader or switched the sidebar preference off.");
            // Re-open the large reader to verify the live close control switches the sidebar off and gives the pane its own Tab cycle back.
            Click(page.FindControl<Button>("ArchiveReadPosts")!);
            await Program.WaitUntilAsync(() => host.IsVisible && !page.IsBusy && page.IsMediaSidebarShown);
            using (MediaNativeInput native = new(window))
                await native.ClickAsync(Find<Button>("ReaderMediaSidebarClose"));
            await Program.WaitUntilAsync(() => !page.IsMediaSidebarShown);
            Require(KeyboardNavigation.GetTabNavigation(threads.IsEffectivelyVisible ? layout : pane) == KeyboardNavigationMode.Cycle,
                "The reader did not get its Tab cycle back when the sidebar was switched off.");
        }
        finally
        {
            if (page.ReaderMedia.Sidebar) page.ToggleMediaSidebar();
        }
        Click(page.FindControl<Button>("ArchiveCloseReader")!);
        await Program.WaitUntilAsync(() => !host.IsVisible);
        Require(pane.Parent == page.FindControl<Grid>("ArchiveSplit") && Grid.GetColumn(pane) == embeddedColumn,
            "The pane did not return to its archive split column.");
        await CheckArchiveViewAsync(page, pane, posts);
        CheckDisabledGalleryTagsTooltip(window);
        await ReaderSettingsProbe.CheckDisposalAsync(window);
        Console.WriteLine("SMOKE reader media sidebar: on by default, compact header with the gallery button, no overlay arrows or counter (strip for several media), framed large reader, View-menu switch, follow with throttle, live region, several-file strip with counter, grid layout, discovery hint, right side, narrow-width overflow, Escape and return, archive view (Always) passed.");
    }

    private static void CheckDisabledGalleryTagsTooltip(Window owner)
    {
        GallerySidePanel panel = new(new PanelCloseButton("Close"));
        Window fixture = new() { Content = panel, Width = 400, Height = 240, ShowInTaskbar = false };
        string reason = Texts.T("archive.notSaved");
        try
        {
            fixture.Show(owner);
            panel.SetTagsAvailable(false, reason);
            ToggleButton tags = panel.TagsButton;
            Require(tags.IsEffectivelyVisible && !tags.IsEffectivelyEnabled && ToolTip.GetShowOnDisabled(tags)
                && ToolTip.GetTip(tags) as string == reason, "The disabled Gallery Tags segment does not expose its reason on hover.");
        }
        finally { fixture.Close(); }
    }

    // "Always": the archive view shows the full-height sidebar beside the posts and their header, with the same following and width rules;
    // its switch there chooses Always or Large reader only, and a narrow reader moves the disabled toggle into overflow.
    private static async Task CheckArchiveViewAsync(ArchivePage page, Grid pane, ListBox posts)
    {
        Border content = page.FindControl<Border>("ArchiveReaderContent")!;
        ReaderMediaPreferences before = page.ReaderMedia;
        try
        {
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { SidebarWidth = ReaderDisplayPreferences.MediaSidebarWidthMinimum });
            Require(!page.IsMediaSidebarShown, "The archive view showed the sidebar while it is set to the large reader only.");
            page.ToggleMediaSidebar();
            await Program.WaitUntilAsync(() => page.IsMediaSidebarShown && page.IsMediaSidebarInArchiveView && page.MediaSidebar!.IsEffectivelyVisible);
            ReaderMediaSidebar sidebar = page.MediaSidebar!;
            Require(page.ReaderMedia.Sidebar && page.ReaderMedia.SidebarAlways, "The archive view's switch did not choose Always.");
            Require(sidebar.Parent == pane && Grid.GetRow(sidebar) == 0 && Grid.GetRowSpan(sidebar) == pane.RowDefinitions.Count
                && Grid.GetColumn(sidebar) == (page.ReaderMedia.SidebarRight ? 2 : 0)
                && Grid.GetColumn(content) == (page.ReaderMedia.SidebarRight ? 0 : 2), "The sidebar does not span the archive reader beside its posts column.");
            foreach (bool right in new[] { false, true })
            {
                page.ApplyReaderMediaPreferences(page.ReaderMedia with { SidebarRight = right });
                await CheckFullHeightAsync(sidebar, pane);
                Require(Grid.GetColumn(sidebar) == (right ? 2 : 0) && Grid.GetColumn(content) == (right ? 0 : 2),
                    "The archive sidebar did not preserve its side columns.");
            }
            Require(page.FocusedMediaPresentedElsewhere, "The inline enlargement did not step back for the archive view's sidebar.");
            if (posts.Items.OfType<ArchivePostRow>().FirstOrDefault(row => row.ShowsMedia) is { } withMedia)
            {
                posts.SelectedItem = withMedia;
                await Task.Delay(ReaderMediaSidebarRules.FollowIntervalMs * 2);
                await page.MediaSidebarTask;
                await Program.WaitUntilAsync(() => sidebar.LiveText.Contains(withMedia.Id, StringComparison.Ordinal));
            }
            page.ApplyReaderMediaPreferences(page.ReaderMedia with
            {
                SidebarWidth = ReaderDisplayPreferences.MediaSidebarWidthMaximum,
                SidebarMinimumReaderWidth = ReaderDisplayPreferences.MediaSidebarReaderWidthMaximum
            });
            await Program.WaitUntilAsync(() => page.IsMediaSidebarShown && page.IsMediaSidebarAtBottom);
            ToggleButton toggle = page.FindControl<ToggleButton>("ReaderMediaSidebarToggle")!;
            Require(toggle.IsEnabled && toggle.Parent is SidebarToggleGroup group && Ursa.Controls.ToolBar.GetOverflowMode(group) == Ursa.Controls.OverflowMode.Never,
                "The narrow archive view lost its sidebar switch.");
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { SidebarWidth = ReaderDisplayPreferences.MediaSidebarWidthMinimum });
            await Program.WaitUntilAsync(() => page.IsMediaSidebarShown && !page.IsMediaSidebarAtBottom);
            page.ToggleMediaSidebar();
            await Program.WaitUntilAsync(() => !page.IsMediaSidebarShown);
            Require(page.ReaderMedia.Sidebar && !page.ReaderMedia.SidebarAlways, "Hiding the archive view's sidebar took it from the large reader.");
        }
        finally { page.ApplyReaderMediaPreferences(page.ReaderMedia with
        {
            SidebarWidth = before.SidebarWidth,
            SidebarMinimumReaderWidth = before.SidebarMinimumReaderWidth,
            SidebarRight = before.SidebarRight
        }); }
    }

    private static async Task CheckFullHeightAsync(ReaderMediaSidebar sidebar, Grid host)
    {
        await Program.WaitUntilAsync(() => host.Bounds.Height > 0 && sidebar.Frame.Bounds.Height > 0
            && Math.Abs(sidebar.Bounds.Height - host.Bounds.Height) <= 1);
        // The overlay spec allows the header bars to hide while the pointer is away.
        sidebar.RevealBars();
        await Flush();
        Require(sidebar.TranslatePoint(default, host) is { Y: >= -1 and <= 1 }, "The sidebar does not start at the host's top.");
        Require(HeaderControlsReachable(sidebar, out string headerState),
            "The sidebar header controls are missing their top inset or are unreachable. " + headerState);
        Require(sidebar.HeaderRow.Bounds.Height >= WorkspaceMetrics.InputHeight - 1,
            $"The sidebar header is shorter than a control row: {sidebar.HeaderRow.Bounds.Height} DIP.");
        Require(sidebar.Padding == new Thickness(8), "The reader sidebar lost its four-sided inset.");
        Control details = sidebar.Details;
        Control last = details.IsVisible ? details : sidebar.Card;
        Require(last.TranslatePoint(default, sidebar)!.Value.Y + last.Bounds.Height + sidebar.Padding.Bottom <= sidebar.Bounds.Height + 1,
            "The sidebar does not fill its height below the header.");
        Console.WriteLine($"SMOKE sidebar full-height: host={host.Name}, side={Grid.GetColumn(sidebar)}, hostHeight={host.Bounds.Height}, paneHeight={sidebar.Bounds.Height}, mediaHeight={sidebar.Frame.Bounds.Height}");
        if (TopLevel.GetTopLevel(sidebar) is Window window)
            Program.CaptureWindow(window, $"smoke-reader-full-height-{host.Name}-{Grid.GetColumn(sidebar)}.png");
    }

    internal static bool HeaderControlsReachable(ReaderMediaSidebar sidebar, out string state, Control? readerHeader = null)
    {
        // Fable overlay spec §§1–2: the docked bar starts at the 8 DIP panel inset.
        // An overlay bar starts at the media frame. Both have 4 DIP of inner padding.
        Control? header = sidebar.GetVisualDescendants().OfType<Control>()
            .SingleOrDefault(control => AutomationProperties.GetAutomationId(control) == "ReaderMediaSidebarHeaderRow");
        Button? close = sidebar.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(button => AutomationProperties.GetAutomationId(button) == "ReaderMediaSidebarClose");
        double? barTop = header != null && sidebar.FrameArea.IsVisualAncestorOf(header)
            ? sidebar.FrameArea.TranslatePoint(default, sidebar)?.Y : 8;
        double? headerTop = header?.TranslatePoint(default, sidebar)?.Y;
        Rect? closeBounds = close?.TranslatePoint(default, sidebar) is Point closeOrigin
            ? new Rect(closeOrigin, close.Bounds.Size) : null;
        state = $"barTop={barTop}; headerTop={headerTop}; headerVisible={header?.IsEffectivelyVisible}; "
            + $"close={closeBounds}; sidebar={sidebar.Bounds.Size}.";
        if (header is not { IsEffectivelyVisible: true } || headerTop == null
            || close is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsHitTestVisible: true }
            || closeBounds is not { Width: > 0, Height: > 0 } position
            || !new Rect(sidebar.Bounds.Size).Inflate(1).Contains(position)) return false;
        if (readerHeader != null)
        {
            // The detached dock stage shares the reader's first row. Its 28 DIP close
            // button is centred in that row, independent of the old overlay padding.
            double? rowTop = readerHeader.TranslatePoint(default, sidebar)?.Y;
            state += $" readerTop={rowTop}, height={header.Bounds.Height}.";
            return readerHeader.IsEffectivelyVisible && rowTop.HasValue && Math.Abs(rowTop.Value) <= 1
                && Math.Abs(headerTop.Value - rowTop.Value) <= 1
                && Math.Abs(header.Bounds.Height - DockStageMetrics.HeaderHeight) <= 1
                && Math.Abs(readerHeader.Bounds.Height - WorkspaceMetrics.InputHeight) <= 1
                && Math.Abs(position.Height - DockStageMetrics.CompactControl) <= 1
                && Math.Abs(position.Center.Y - rowTop.Value - readerHeader.Bounds.Height / 2) <= 1;
        }
        return barTop.HasValue && Math.Abs(headerTop.Value - barTop.Value - 4) <= 1
            && Math.Abs(position.Top - barTop.Value - 4) <= 1;
    }

    // The sidebar has no arrows and no counter over the medium (named controls of the old overlay).
    private static bool HasOverlayNavigation(ReaderMediaSidebar sidebar) => sidebar.GetVisualDescendants().OfType<Control>()
        .Any(control => control.Name is "ReaderMediaSidebarPrevious" or "ReaderMediaSidebarNext" or "ReaderMediaSidebarCounter" or "ReaderMediaSidebarCounterText");

    private static async Task Flush() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    private static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(control is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
