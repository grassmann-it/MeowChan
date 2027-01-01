using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Persistence;
using MeowChan.Testing;
using Texts = MeowChan.Desktop.Localization.Texts;

namespace MeowChan.DesktopSmoke;

// UX103 P2: archive filter drafts as a local surface over the result list.
// Private host window and catalog, so sizes, languages and themes can change
// without touching the shared reader fixture. Keyboard input is routed, not OS input.
internal static class ArchiveFilterSurfaceChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    internal static async Task RunAsync(MainWindow owner)
    {
        string directory = Path.Combine(TemporaryWorkspacePaths.TempRoot, "archive-filter-surface-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string language = Texts.Language;
        ArchivePage? page = null;
        Window? host = null;
        try
        {
            using ProfileLease lease = ProfileLease.Acquire(directory);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory, lease);
            for (int i = 0; i < 60; i++)
                await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(new ResourceId("filter", "x", i.ToString()),
                    "https://filter-surface.fixture.invalid/" + i, "Filter surface " + i.ToString("D3"), directory, true));
            page = new ArchivePage(token => ArchiveReader.OpenAsync(directory, token), (_, _) => Task.CompletedTask, _ => { }) { IsAvailable = true, ArchiveColumnModePreference = "Advanced" };
            host = new Window { Title = "Archive filter surface — diagnostic", Width = 1520, Height = 920, Content = page };
            host.Show(owner);
            host.Activate();
            await Program.WaitUntilAsync(() => host.IsActive && page.IsEffectivelyVisible && page.Bounds.Width > 0);
            Require(await page.ApplySearchSpecAsync(new ArchiveSearchSpec(text: "Filter surface", sort: ArchiveThreadSort.Title)),
                "Filter surface setup query failed.");
            // Without a selected thread the list takes the whole archive; the split checked here starts with a selection.
            ListBox rows = page.FindControl<ListBox>("ArchiveThreads")!;
            await Program.WaitUntilAsync(() => !page.IsBusy && rows.ItemCount > 0);
            rows.SelectedIndex = 0;
            foreach (ThemeVariant theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            foreach (string code in new[] { "de", "en" })
            foreach ((double width, double height) in new[] { (1520d, 920d), (1380d, 850d), (760d, 500d), (640d, 480d) })
                await CheckAsync(host, page, theme, code, width, height);
            Console.WriteLine("SMOKE archive filter surface: toggle, three result rows or overlay, fixed footer, focus in/out, Tab cycle, Escape order, apply/invalid draft, DE/EN, Light/Dark, 1520/1380/760/640 passed.");
        }
        finally
        {
            Texts.SetLanguage(language);
            page?.EndLifetime();
            host?.Close();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }

    private static async Task CheckAsync(Window host, ArchivePage page, ThemeVariant theme, string code, double width, double height)
    {
        string state = $"{theme}/{code}/{width}x{height}";
        host.RequestedThemeVariant = theme;
        Texts.SetLanguage(code);
        host.Width = width; host.Height = height;
        ToggleButton filters = page.GetVisualDescendants().OfType<ToggleButton>()
            .Single(button => Avalonia.Automation.AutomationProperties.GetAutomationId(button) == "ArchiveFilters");
        Border surface = page.FindControl<Border>("ArchiveFilterSurface")!;
        Border results = page.FindControl<Border>("ArchiveResultsSurface")!;
        Grid listPane = page.FindControl<Grid>("ArchiveListPane")!;
        GridSplitter splitter = page.FindControl<GridSplitter>("ArchiveSplitter")!;
        bool expectSplit = width >= 1000;
        Grid root = page.FindControl<Grid>("ArchiveRoot")!;
        // Both tall sizes keep the splitter visible. Its visibility alone can
        // still describe the 380 DIP list from the previous 1520 DIP window.
        double splitWidth = Math.Max(Config.ArchiveSplitWidthDefault, Math.Round(width / 4));
        TextBox search = page.FindControl<TextBox>("ArchiveSearchText")!;
        Button apply = page.FindControl<Button>("ArchiveFilterApply")!, close = surface.GetVisualDescendants().OfType<Button>()
            .Single(button => Avalonia.Automation.AutomationProperties.GetAutomationId(button) == "ArchiveFilterSurfaceClose");
        await Program.WaitUntilAsync(() =>
        {
            host.UpdateLayout();
            // The native resize can precede both the split and the 12 to 8 DIP
            // inset change. Measure the closed surface only once both have applied.
            double inset = page.Bounds.Height is > 0 and < 500 ? WorkspaceMetrics.Space8 : WorkspaceMetrics.Space12;
            return PresentationChecks.MatchesRequestedSize(host, width, height) && !page.IsBusy
                && root.IsArrangeValid && root.Margin == new Thickness(inset)
                && Math.Abs(root.Bounds.Width - (page.Bounds.Width - 2 * inset)) <= 1
                && splitter.IsEffectivelyVisible == expectSplit && listPane.IsArrangeValid
                && (!expectSplit || Math.Abs(listPane.Bounds.Width - splitWidth) <= 1)
                && results.IsArrangeValid && results.Bounds.Height > 0 && Math.Abs(results.Bounds.Width - listPane.Bounds.Width) <= 1;
        }, () => $"{state}: client={host.ClientSize}, page={page.Bounds}, busy={page.IsBusy}, splitter={splitter.IsEffectivelyVisible} (expected {expectSplit}), "
            + $"root={root.Bounds}, inset={root.Margin}, results={results.Bounds}, list={listPane.Bounds}");
        Rect Bounds(Control control) => new(control.TranslatePoint(default, host)
            ?? throw new InvalidOperationException(control.Name + " is detached."), control.Bounds.Size);
        bool Contains(Rect outer, Rect inner) => inner.Left >= outer.Left - 1 && inner.Top >= outer.Top - 1
            && inner.Right <= outer.Right + 1 && inner.Bottom <= outer.Bottom + 1;
        bool Same(Rect a, Rect b) => Math.Abs(a.Left - b.Left) <= 1 && Math.Abs(a.Top - b.Top) <= 1
            && Math.Abs(a.Right - b.Right) <= 1 && Math.Abs(a.Bottom - b.Bottom) <= 1;
        IInputElement? Focused() => host.FocusManager?.GetFocusedElement();
        bool FocusIn(Control owner) => Focused() is Visual visual && visual.GetSelfAndVisualAncestors().Contains(owner);
        void Key(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            if (Focused() is not InputElement target) throw new InvalidOperationException(state + ": no focused element for " + key);
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
        }
        Rect client = new(default, host.ClientSize);

        Require(filters.IsChecked != true && !surface.IsEffectivelyVisible, state + ": filter surface is open before the toggle.");
        Require(filters.GetVisualDescendants().OfType<Border>().Any(icon => icon.IsEffectivelyVisible
            && icon.OpacityMask is ImageBrush { Source: not null } && MenuIcons.KeyOf(icon) == "filter"),
            state + ": the filter toggle does not show the funnel.");
        Rect resultsClosed = Bounds(results);
        Require(Bounds(filters).Height <= 48, state + ": the collapsed filter toggle still reserves field height.");

        // Toggle audit, Archives: the opener stays out of keyboard focus and the header cross remains.
        Require(!filters.Focusable, state + ": the filter opener takes focus.");
        filters.IsChecked = true;
        SmokeActionClick.Execute(filters);
        await Program.WaitUntilAsync(() => { host.UpdateLayout(); return surface.IsEffectivelyVisible && FocusIn(surface); });
        Rect area = Bounds(surface), list = Bounds(listPane), resultsOpen = Bounds(results);
        ListBox threads = page.FindControl<ListBox>("ArchiveThreads")!;
        ScrollViewer scroll = page.FindControl<ScrollViewer>("ArchiveFilterSurfaceScroll")!;
        Console.WriteLine("SMOKE archive filter surface geometry: " + JsonSerializer.Serialize(new
        {
            state, scale = host.RenderScaling, surface = area.ToString(), list = list.ToString(),
            resultsClosed = resultsClosed.ToString(), resultsOpen = resultsOpen.ToString(),
            apply = Bounds(apply).ToString(), close = Bounds(close).ToString(), extent = scroll.Extent.Height, viewport = scroll.Viewport.Height
        }));
        Require(Contains(list, area) && Contains(client, area) && area.Top >= resultsClosed.Top - 1,
            state + ": filter surface leaves its list pane, the window or covers the search tools.");
        bool overlay = area.Intersects(resultsOpen);
        if (overlay)
            Require(Same(resultsOpen, resultsClosed), state + ": the overlay compressed or moved the results.");
        else
        {
            Require(area.Bottom <= resultsOpen.Top + 1 && Math.Abs(resultsOpen.Bottom - resultsClosed.Bottom) <= 1,
                state + ": the inline filter moved the bottom of the results.");
            await Program.WaitUntilAsync(() => VisibleThreadRowsBelow(threads, surface) >= 3,
                () => state + ": fewer than three full thread rows below the filter surface.");
        }
        if (height <= 500)
            Require(overlay, state + ": the filter surface did not use an overlay in the short window.");
        if (height >= 850)
            Require(!overlay, state + ": the filter surface used an overlay in the tall window.");
        Require(page.FindControl<TextBox>("ArchiveSearchText")!.IsEffectivelyVisible
            && page.FindControl<WrapPanel>("ArchiveAppliedFilters")!.IsEffectivelyVisible
            && Bounds(page.FindControl<WrapPanel>("ArchiveAppliedFilters")!).Bottom <= area.Top + 1,
            state + ": search text or applied chips are hidden by the open filter surface.");
        foreach (Button button in new[] { apply, close })
            Require(button.IsEffectivelyVisible && Contains(area, Bounds(button)) && Contains(client, Bounds(button))
                && button.DesiredSize.Width <= button.Bounds.Width + 1, state + ": " + button.Name + " is clipped.");
        // Long content scrolls inside the surface; the last field stays reachable.
        Button useDeviceZone = page.FindControl<Button>("ArchiveUseDeviceZone")!;
        TextBlock dateTitle = page.FindControl<TextBlock>("ArchiveDateTitle")!;
        Rect applyBeforeScroll = Bounds(apply), closeBeforeScroll = Bounds(close);
        Require(scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height,
            state + ": the filter fields have no usable scrolling viewport.");
        scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        await Program.WaitUntilAsync(() => { host.UpdateLayout(); return useDeviceZone.IsEffectivelyVisible && Contains(Bounds(scroll), Bounds(useDeviceZone)); });
        Require(Same(applyBeforeScroll, Bounds(apply)) && Same(closeBeforeScroll, Bounds(close)),
            state + ": scrolling the fields moved the Apply button or the header close button.");
        scroll.Offset = default;
        Require(Equals(ToolTip.GetTip(dateTitle), Texts.T("archive.dateHint")), state + ": date basis lost its help text.");
        // UX round 2 #7: every filter field has a visible label above it and the same accessible name.
        foreach (string field in new[] { "ArchiveSourceFilter", "ArchiveBoardFilter", "ArchiveStateFilter",
            "ArchiveTagMode", "ArchiveCaptureFilter", "ArchivePostsFilter", "ArchiveWorkFilter", "ArchiveSort" })
        {
            TextBlock label = page.FindControl<TextBlock>(field + "Label")!;
            Require(!string.IsNullOrWhiteSpace(label.Text)
                && Avalonia.Automation.AutomationProperties.GetName(page.FindControl<Control>(field)!) == label.Text,
                state + ": filter field " + field + " has no visible label or a different accessible name.");
        }
        // The tag field is a popover button ("Add tag…") that is labelled by the visible label above it (like the Media page's).
        TextBlock tagLabel = page.FindControl<TextBlock>("ArchiveTagChoiceLabel")!;
        MeowChan.Desktop.Controls.TagFilterPicker tagPicker = page.FindControl<MeowChan.Desktop.Controls.TagFilterPicker>("ArchiveTagChoice")!;
        Require(!string.IsNullOrWhiteSpace(tagLabel.Text) && Avalonia.Automation.AutomationProperties.GetName(tagPicker) == Texts.T("tags.filter.add")
            && ReferenceEquals(Avalonia.Automation.AutomationProperties.GetLabeledBy(tagPicker), tagLabel),
            state + ": the tag picker has no visible label or is not named \"Add tag…\".");
        Program.CaptureWindow(host, $"smoke-archive-filter-surface-{(int)width}-{code}-{theme.ToString().ToLowerInvariant()}.png");

        // Tab stays inside the open surface; Escape closes it and returns to results.
        apply.Focus(NavigationMethod.Tab);
        Key(Avalonia.Input.Key.Tab);
        await Program.WaitUntilAsync(() => FocusIn(surface) && !ReferenceEquals(Focused(), apply));
        ComboBox sort = page.FindControl<ComboBox>("ArchiveSort")!;
        sort.Focus(NavigationMethod.Tab);
        sort.IsDropDownOpen = true;
        await Program.WaitUntilAsync(() => sort.IsDropDownOpen);
        Key(Avalonia.Input.Key.Escape);
        await Program.WaitUntilAsync(() => !sort.IsDropDownOpen);
        Require(filters.IsChecked == true, state + ": Escape on an open dropdown closed the whole filter surface.");
        sort.Focus(NavigationMethod.Tab);
        Key(Avalonia.Input.Key.Escape);
        await Program.WaitUntilAsync(() => filters.IsChecked != true && !surface.IsEffectivelyVisible && FocusIn(page.ThreadListFocusTarget));

        // A programmatic open (command, invalid-draft reveal) keeps the current focus.
        search.Focus(NavigationMethod.Tab);
        filters.IsChecked = true;
        await Program.WaitUntilAsync(() => surface.IsEffectivelyVisible);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Require(ReferenceEquals(Focused(), search) || FocusIn(search), state + ": a programmatic open stole focus from the search field.");

        // An invalid draft stays open and unapplied; a valid draft applies via the existing path and closes.
        ArchiveSearchSpec applied = page.AppliedSearchSpec!;
        ArchiveDateEditor start = page.FindControl<ArchiveDateEditor>("ArchiveStartDate")!;
        start.RawText = "not-a-date";
        apply.Focus(NavigationMethod.Tab);
        SmokeActionClick.Execute(apply);
        await Program.WaitUntilAsync(() => !page.IsBusy);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Require(filters.IsChecked == true && ReferenceEquals(applied, page.AppliedSearchSpec),
            state + ": an invalid filter draft was applied or closed the surface.");
        Require(Contains(Bounds(surface), Bounds(apply)) && Contains(client, Bounds(apply)) && scroll.Viewport.Height > 0,
            state + ": the draft notice or validation clipped Apply filters or the scrolling fields.");
        start.RawText = string.Empty;
        ArchiveThreadSort target = applied.Sort == ArchiveThreadSort.Title ? ArchiveThreadSort.LatestCapture : ArchiveThreadSort.Title;
        sort.SelectedIndex = target == ArchiveThreadSort.Title ? 2 : 0;
        apply.Focus(NavigationMethod.Tab);
        SmokeActionClick.Execute(apply);
        await Program.WaitUntilAsync(() => !page.IsBusy && filters.IsChecked != true && page.AppliedSearchSpec?.Sort == target);
        await Program.WaitUntilAsync(() =>
        {
            host.UpdateLayout();
            return !surface.IsEffectivelyVisible && results.IsArrangeValid && FocusIn(page.ThreadListFocusTarget);
        });
        Require(Same(Bounds(results), resultsClosed), $"{state}: applying filters moved the results from {resultsClosed} to {Bounds(results)}.");

        // S2/S7: the badge counts one per applied chip (ArchivePage.UpdateArchiveFilterToggle), the search text's chip included: before
        // a filter is applied it counts at most that chip (the fixture's text, until an earlier state's Reset all cleared it). An applied
        // filter raises the count by one; "Reset all" behind the last chip clears search text and filters again.
        MeowChan.Desktop.Controls.FilterToggleButton badge = (MeowChan.Desktop.Controls.FilterToggleButton)filters;
        string[] chips = ArchivePage.AppliedFilterLabels(page.AppliedSearchSpec!).Select(chip => chip.Field).ToArray();
        int before = chips.Length;
        Require(chips.All(field => field == "text") && badge.Count == before && badge.IsBadgeVisible == before > 0
            && badge.BadgeText == (before > 0 ? before.ToString(System.Globalization.CultureInfo.CurrentCulture) : string.Empty),
            state + ": before a filter is applied the toggle must count only the search text chip: " + badge.Count + " [" + string.Join(",", chips) + "]");
        filters.IsChecked = true;
        await Program.WaitUntilAsync(() => surface.IsEffectivelyVisible);
        page.FindControl<ComboBox>("ArchivePostsFilter")!.SelectedIndex = 1;
        apply.Focus(NavigationMethod.Tab);
        SmokeActionClick.Execute(apply);
        await Program.WaitUntilAsync(() => !page.IsBusy && filters.IsChecked != true && page.AppliedSearchSpec?.HasPosts == true);
        Button resetAll = page.GetVisualDescendants().OfType<Button>().First(button => button.Name == "ArchiveAppliedResetAll");
        Require(badge.Count == before + 1 && badge.BadgeText == (before + 1).ToString(System.Globalization.CultureInfo.CurrentCulture)
            && badge.IsBadgeVisible && resetAll.IsEffectivelyVisible
            && Avalonia.Automation.AutomationProperties.GetName(badge) == Texts.Count("archive.filters.countName", before + 1),
            state + ": the archive filter toggle must count the applied filter and offer Reset all: " + badge.Count);
        SmokeActionClick.Execute(resetAll);
        await Program.WaitUntilAsync(() => !page.IsBusy && page.AppliedSearchSpec is { HasPosts: null } spec && string.IsNullOrEmpty(spec.Text));
        // The page removes the link from the chip row when no chip is left; a removed control keeps a stale IsEffectivelyVisible.
        bool resetShown = resetAll.IsAttachedToVisualTree() && resetAll.IsEffectivelyVisible;
        Require(badge.Count == 0 && !badge.IsBadgeVisible && !resetShown,
            state + ": Reset all must clear the applied filters and the badge: count " + badge.Count + ", badge " + badge.IsBadgeVisible + ", reset shown " + resetShown);
    }

    internal static int VisibleThreadRowsBelow(ListBox threads, Control filterSurface)
    {
        ScrollContentPresenter? viewport = threads.FindDescendantOfType<ScrollContentPresenter>();
        if (viewport == null || filterSurface.TranslatePoint(default, viewport) is not { } filterPosition) return 0;
        double top = Math.Max(0, filterPosition.Y + filterSurface.Bounds.Height);
        return threads.GetRealizedContainers().OfType<ListBoxItem>().Count(row =>
            row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.TranslatePoint(default, viewport) is { } location
            && location.Y >= top - 1 && location.Y + row.Bounds.Height <= viewport.Bounds.Height + 1);
    }
}
