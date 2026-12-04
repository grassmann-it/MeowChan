using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Ratings;

namespace MeowChan.DesktopSmoke;

// MEOWCHAN_MEDIA_PAGE_ONLY, S3: the media toolbar is one row in two groups (search and filters left, the order right), the chosen order is
// handed to the shell for saving (and a saved one is restored without saving again), the random order is not kept, "show missing files"
// is a filter (field of the section, chip in the chip row), the less important tools move under More on a narrow page while the order
// stays, and the tag count / rating keys are made for the presentation off the UI thread. Behaviour of the real controls (the pure
// parts are unit tests: MediaSortToolbarContractTests). Private host window and profile; managed input only.
internal static partial class MediaPageChecks
{
    private static async Task SortToolbarAsync(MainWindow owner, string profile)
    {
        new Config().SaveConfig(profile);
        await SeedAsync(profile);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(Deadline);
        string language = Texts.Language;
        Texts.SetLanguage("en");
        List<(MediaLibrarySort Sort, MediaLibrarySortDirection Direction)> saved = new();
        MediaPage page = new(host.OpenArchiveReaderAsync) { SaveSortAsync = (sort, direction) => { saved.Add((sort, direction)); return Task.CompletedTask; } };
        // This fixture sweeps the toolbar's own width. The page journey covers the default open media panel.
        page.ApplyLayout(page.PageLayout with { Panel = false }, save: false);
        Window window = new() { Width = 1100, Height = 800, Content = page, Title = "Media sort toolbar — diagnostic", ShowInTaskbar = false };
        try
        {
            window.Show(owner);
            window.Activate();
            page.IsAvailable = true;
            await page.ActivateAsync().WaitAsync(Deadline);
            Require(page.Tiles.Count == 3, "The sort toolbar fixture must give three tiles: " + page.Tiles.Count);
            ComboBox sort = C<ComboBox>(page, "MediaSort");
            Button direction = C<Button>(page, "MediaSortDirection"), refresh = C<Button>(page, "MediaRefresh"), layout = C<Button>(page, "MediaLayout"), more = C<Button>(page, "MediaMore");
            Control search = C<Control>(page, "MediaNameFilter"), filters = C<Control>(page, "MediaFilters");
            Button focus = C<Button>(page, "MediaFocus");
            MenuFlyout menu = (MenuFlyout)more.Flyout!;
            (Button Button, string Id, Func<MenuItem, bool> Matches)[] adaptive =
            [
                (layout, "media.toolbar.layout", item => item.Name == "MediaLayoutSubmenu"),
                (focus, "media.toolbar.focus", item => CommandBindings.ActionId(item) == "media.focus-mode"),
                (refresh, "media.toolbar.refresh", item => Equals(item.Tag, "media.toolbar.refresh"))
            ];
            string[] Order() => page.ShownEntries.Select(entry => entry.Thread.Thread + ":" + (entry.PostId ?? "-")).ToArray();

            // Layout: search, filters and the order in one group on the left, the view tools on the right, in one row.
            double X(Control control) => control.TranslatePoint(default, page.ToolbarRow)!.Value.X;
            double Y(Control control) => control.TranslatePoint(default, page.ToolbarRow)!.Value.Y;
            // N6: every tool the stage still shows (the last one is More) lies inside the row; nothing is cut off at its right edge.
            void RequireToolbarFits(string stage)
            {
                page.UpdateLayout();
                foreach (Control tool in new Control[] { search, filters, sort, direction, more })
                    Require(!tool.IsVisible || X(tool) + tool.Bounds.Width <= page.ToolbarRow.Bounds.Width + 0.5,
                        "The " + stage + " toolbar must show " + tool.Name + " completely: right edge " + (X(tool) + tool.Bounds.Width) + " of " + page.ToolbarRow.Bounds.Width);
                foreach (Control tool in new Control[] { C<ToggleButton>(page, "MediaBooruMode"), C<ToggleButton>(page, "MediaPanelToggle"), layout, focus, refresh })
                    Require(!tool.IsVisible || X(tool) + tool.Bounds.Width <= page.ToolbarRow.Bounds.Width + 0.5,
                        "The " + stage + " toolbar must show " + tool.Name + " completely.");
            }
            async Task CheckAdaptiveActionsAsync(string stage, bool allInline = false)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                RequireToolbarFits(stage);
                IReadOnlyList<string> overflow = page.HeaderMoreIds;
                Require(overflow.Distinct().Count() == overflow.Count && more.IsEffectivelyVisible == (overflow.Count > 0),
                    $"The {stage} toolbar must show More exactly when it has unique entries: {string.Join(",", overflow)}.");

                foreach (var (button, id, _) in adaptive)
                {
                    bool inline = button.IsEffectivelyVisible;
                    Require((inline ? 1 : 0) + overflow.Count(entry => entry == id) == 1 && (!allInline || inline),
                        $"The {stage} toolbar gave {id} the wrong placement: inline={inline}, More=[{string.Join(",", overflow)}].");
                }

                Require((!focus.IsEffectivelyVisible || refresh.IsEffectivelyVisible)
                    && (!refresh.IsEffectivelyVisible || layout.IsEffectivelyVisible),
                    $"The {stage} toolbar must yield Focus, then Refresh, then Layout.");

                if (!more.IsEffectivelyVisible) return;
                menu.ShowAt(more);
                try
                {
                    await UntilAsync(() => menu.IsOpen && menu.Items.OfType<MenuItem>()
                        .Any(item => item.IsEffectivelyVisible && item.Bounds.Width > 0 && item.Bounds.Height > 0));
                    MenuItem[] visible = menu.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyVisible).ToArray();
                    Require(visible.Length == overflow.Count, $"The {stage} More popup must show every overflow action exactly once.");
                    int previousIndex = -1;
                    foreach (var (button, id, matches) in adaptive)
                    {
                        int expectedCopies = button.IsEffectivelyVisible ? 0 : 1;
                        Require(visible.Count(matches) == expectedCopies, $"The {stage} More popup lost or duplicated {id}.");
                        if (expectedCopies == 0) continue;
                        int index = Array.FindIndex(visible, item => matches(item));
                        Require(index > previousIndex, $"The {stage} More popup reordered {id}.");
                        previousIndex = index;
                    }
                }
                finally { menu.Hide(); }
                await UntilAsync(() => !menu.IsOpen);
            }

            Require(X(search) < X(filters) && X(filters) + filters.Bounds.Width < X(sort) && X(sort) + sort.Bounds.Width <= X(direction)
                && X(direction) + direction.Bounds.Width <= X(refresh) && X(refresh) + refresh.Bounds.Width <= X(more),
                "The toolbar must read search, filters, order, direction, then the view tools: refresh, more.");
            Require(new[] { search, filters, sort, direction, refresh, more }.Select(Y).Max() - new[] { search, filters, sort, direction, refresh, more }.Select(Y).Min() <= 8,
                "The toolbar must be one row at 1100 wide.");
            // UX review 17.11.2026: the filter toggle keeps at least the group gap from the order (the order stands on the right since 16.11.).
            Require(X(sort) - (X(filters) + filters.Bounds.Width) >= MediaToolbarLayout.GroupGap - 0.5,
                "The filter toggle must keep the group gap from the order: " + (X(sort) - (X(filters) + filters.Bounds.Width)));
            Require(new Control[] { sort, direction, refresh, more }.All(control => Math.Abs(control.Bounds.Height - 32) < 0.6),
                "The tools of the row are 32 dip high.");
            Require(!C<Button>(page, "MediaExportAll").IsVisible && !C<Button>(page, "MediaManageRatings").IsVisible
                && page.HeaderMoreIds.SequenceEqual(["media.toolbar.export-all", "media.toolbar.size-overview", "media.toolbar.manage-ratings"]),
                "Export all and the ratings manager belong under More in every view: " + string.Join(",", page.HeaderMoreIds));
            // Tom 15.11.: More is shown exactly while something sits under it, and its menu is filled from that same list.
            Require(more.IsVisible == page.HeaderMoreIds.Count > 0 && more.IsVisible, "More must be shown while Export all and the ratings manager sit under it.");
            Require(sort.ItemCount == Enum.GetValues<MediaLibrarySort>().Length, "The criterion box must offer every sort criterion.");

            // Direction: off for the shuffle, and Reversed is the exact mirror of the default order.
            sort.SelectedIndex = (int)MediaLibrarySort.Name;
            string[] byName = Order();
            Require(direction.IsEnabled && byName.Length == 3, "A named order must have a direction.");
            direction.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(page.SortDirection == MediaLibrarySortDirection.Reversed && Order().SequenceEqual(byName.Reverse()),
                "Reversed must be the mirror of the default order: " + string.Join(",", byName) + " / " + string.Join(",", Order()));
            sort.SelectedIndex = (int)MediaLibrarySort.Random;
            Require(!direction.IsEnabled && C<Button>(page, "MediaShuffle").IsEffectivelyVisible
                && !page.HeaderMoreIds.Contains("media.toolbar.shuffle"), "The wide toolbar must offer Shuffle in place of a sort direction.");
            sort.SelectedIndex = (int)MediaLibrarySort.Name;

            // What the user chose is handed over for saving (the shell writes it as a direct preference, except the random order: the last other choice stays).
            Require(saved.SequenceEqual([(MediaLibrarySort.Name, MediaLibrarySortDirection.Default), (MediaLibrarySort.Name, MediaLibrarySortDirection.Reversed),
                (MediaLibrarySort.Random, MediaLibrarySortDirection.Reversed), (MediaLibrarySort.Name, MediaLibrarySortDirection.Reversed)]),
                "The page must report every choice: " + string.Join(";", saved.Select(item => item.Sort + "/" + item.Direction)));
            Require(MediaSortPreference.Format(MediaLibrarySort.Random) == "ByThread"
                && MediaSortPreference.Format(MediaLibrarySort.Random, MediaLibrarySortDirection.Reversed) == "Default", "Random must not be saved.");
            sort.SelectedIndex = 0;
            if (page.SortDirection != MediaLibrarySortDirection.Default) direction.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            // Restoring a saved order starts the page with it and saves nothing again; the random order and a stale value fall back.
            int before = saved.Count;
            page.RestoreSort(MediaLibrarySort.Size, MediaLibrarySortDirection.Reversed);
            Require(sort.SelectedIndex == (int)MediaLibrarySort.Size && page.SortDirection == MediaLibrarySortDirection.Reversed && saved.Count == before,
                "A restored order must apply without a save.");
            page.RestoreSort(MediaLibrarySort.Random, MediaLibrarySortDirection.Reversed);
            Require(sort.SelectedIndex == (int)MediaLibrarySort.ByThread && page.SortDirection == MediaLibrarySortDirection.Default && saved.Count == before,
                "A restored random order must read as the default order.");
            Require(Order().SequenceEqual(["200:200", "100:100", "100:-"]), "The default order is by thread: " + string.Join(",", Order()));

            // The missing-files switch is a filter: a field of the section and a chip of the active filters, not part of the toolbar row.
            CheckBox missing = C<CheckBox>(page, "MediaShowMissing");
            Require(missing.GetVisualAncestors().Any(ancestor => ancestor.Name == "MediaFilterSurface") || missing.GetLogicalAncestors().OfType<Control>().Any(ancestor => ancestor.Name == "MediaFilterSurface"),
                "Show missing files must be a field of the filter section.");
            Require(!page.ToolbarRow.GetVisualDescendants().Contains(missing), "Show missing files must not sit in the toolbar row.");
            Require(page.ActiveFilterCount == 0 && !page.FilterChips.IsVisible, "No filter must be active at the start.");
            missing.IsChecked = true;
            string[] Chips() => page.FilterChips.Children.OfType<Ursa.Controls.ClosableTag>().Select(tag => ArchivePage.FilterTagLabel(tag)).ToArray();
            Require(page.ShownEntries.Count == 4 && page.ActiveFilterCount == 1 && page.FilterChips.IsVisible
                && Chips().SequenceEqual([Texts.T("media.filter.missingChip")]),
                "Switching it on must add the chip and show the missing file: " + string.Join(",", Chips()));
            Require(page.FilterResetAll.IsVisible, "Reset all must be offered beside the missing-files chip.");
            Texts.SetLanguage("de");
            await UntilAsync(() => Chips().SequenceEqual(["Mit fehlenden Dateien"]));
            Texts.SetLanguage("en");
            await UntilAsync(() => Chips().SequenceEqual([Texts.T("media.filter.missingChip")]));
            page.ResetFilters();
            Require(missing.IsChecked != true && page.ShownEntries.Count == 3 && page.ActiveFilterCount == 0, "Reset must switch the missing files off.");

            // A narrow page moves the focus-mode tool (M4, first entry) and Refresh (and the shuffle) under More; the order, direction,
            // search and filters stay.
            page.BackgroundPresentEntries = 0;
            window.Width = 640;
            await UntilAsync(() => page.ToolbarLevel == MediaToolbarLayout.Level.Compact);
            Require(sort.IsEffectivelyVisible && direction.IsEffectivelyVisible && search.IsEffectivelyVisible && filters.IsEffectivelyVisible && more.IsEffectivelyVisible
                && !refresh.IsVisible && page.HeaderMoreIds.SequenceEqual(["media.toolbar.layout", "media.toolbar.focus", "media.toolbar.refresh", "media.toolbar.export-all", "media.toolbar.size-overview", "media.toolbar.manage-ratings"]),
                "At 640 the order must stay and Refresh and Layout must be under More: " + string.Join(",", page.HeaderMoreIds));
            Require(sort.MinWidth == MediaToolbarLayout.NarrowSortMinWidth && search is { MinWidth: MediaToolbarLayout.SearchMinWidth }
                && X(sort) + sort.Bounds.Width <= page.ToolbarRow.Bounds.Width + 0.5, "The compact row must fit and keep the search at its minimum and shrink the order to its narrow minimum.");
            Require(!((PrefixedComboBox)sort).ShowsPrefix && !((PrefixedComboBox)sort).PrefixDrawn && C<ToggleButton>(page, "MediaBooruMode").IsVisible
                && C<ToggleButton>(page, "MediaPanelToggle").IsVisible && !page.SidebarLabelsShown,
                "The compact row must drop the Sort prefix and keep both sidebar icons.");
            await CheckAdaptiveActionsAsync("compact (640)");
            sort.SelectedIndex = (int)MediaLibrarySort.Random;
            // The page presents in the background here (BackgroundPresentEntries = 0); the view re-applies the tools after that.
            await Program.WaitUntilAsync(() => page.HeaderMoreIds.SequenceEqual(["media.toolbar.layout", "media.toolbar.focus", "media.toolbar.refresh", "media.toolbar.shuffle", "media.toolbar.export-all", "media.toolbar.size-overview", "media.toolbar.manage-ratings"]),
                () => "While the order is random the narrow row must also hold Shuffle again under More: " + string.Join(",", page.HeaderMoreIds));
            window.Width = 760;
            await UntilAsync(() => Math.Abs(page.Bounds.Width - 760) < 0.5);
            await page.PresentTask;
            await CheckAdaptiveActionsAsync("compact (760)");
            Require(!C<Button>(page, "MediaShuffle").IsEffectivelyVisible, "At 760 DIP Shuffle must be offered through More.");
            menu.ShowAt(more);
            MenuItem shuffle = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Texts.T("media.shuffle")));
            await UntilAsync(() => menu.IsOpen && shuffle.IsEffectivelyVisible && shuffle.Bounds.Width > 0);
            int presentations = page.PresentCount;
            int requests = page.PresentRunCount;
            SmokeActionClick.Execute(shuffle);
            await page.PresentTask;
            Require(page.PresentRunCount == requests + 1 && page.PresentCount == presentations + 1
                && page.Sort == MediaLibrarySort.Random && page.Tiles.Count == 3,
                "Shuffle from More must present the same three tiles once in random order.");
            menu.Hide();
            Console.WriteLine($"SMOKE media Shuffle at 760 DIP: invoked through More at measured row width {page.ToolbarRow.Bounds.Width:0.##}.");
            sort.SelectedIndex = 0;
            window.Width = MediaToolbarLayout.CompactWidth + 80; // inside the Reduced stage whatever the page padding is
            await UntilAsync(() => page.ToolbarLevel == MediaToolbarLayout.Level.Reduced);
            PrefixedComboBox prefixed = (PrefixedComboBox)sort;
            await page.PresentTask.WaitAsync(Deadline);
            await CheckAdaptiveActionsAsync("reduced (" + window.Width + ")");
            Require(Math.Abs(sort.MinWidth - PrefixedComboBox.MinWidthFor(MediaToolbarLayout.SortMinWidth, prefixed.ShowsPrefix, prefixed.PrefixRoom)) < 0.5,
                "The Reduced stage must preserve the order's value width and reserve room for the prefix when shown: " + sort.MinWidth);
            Require(C<ToggleButton>(page, "MediaBooruMode").IsEffectivelyVisible && prefixed.ShowsPrefix && prefixed.PrefixDrawn,
                "This Reduced width must keep the Sort prefix and the Booru mode switch.");

            await ToolbarBoundariesAsync(page, window, stage => CheckAdaptiveActionsAsync(stage));
            window.Width = 1100;
            await UntilAsync(() => Math.Abs(page.Bounds.Width - 1100) < 0.5 && page.ToolbarLevel == MediaToolbarLayout.Level.Wide);
            await CheckAdaptiveActionsAsync("wide (1100)", allInline: true);
            Require(page.HeaderMoreIds.SequenceEqual(["media.toolbar.export-all", "media.toolbar.size-overview", "media.toolbar.manage-ratings"]),
                "The wide fixture must keep only its fixed actions in More: " + string.Join(",", page.HeaderMoreIds));

            // The tag count and rating keys are made with the presentation: from this many entries on, off the UI thread (here: always).
            MediaLibraryEntry two = page.Snapshot!.Entries.Single(entry => entry.Thread.Thread == "200"), one = page.Snapshot.Entries.Single(entry => entry.PostId == "100");
            page.ReadUserData = () => new MediaLibraryUserData(null, [], [new MediaRatingEntry(MediaLibraryFilterEngine.AssetKey(one)!, 3), new MediaRatingEntry(MediaLibraryFilterEngine.AssetKey(two)!, 5)]);
            page.RefreshUserData();
            int runs = page.PresentRunCount;
            sort.SelectedIndex = (int)MediaLibrarySort.Rating;
            await page.PresentTask.WaitAsync(Deadline);
            Require(page.PresentRunCount > runs && Order().SequenceEqual(["200:200", "100:100", "100:-"]), "Rating order: best first, unrated last: " + string.Join(",", Order()));
            direction.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await page.PresentTask.WaitAsync(Deadline);
            Require(Order().SequenceEqual(["100:100", "200:200", "100:-"]), "Reversed rating order keeps the unrated last: " + string.Join(",", Order()));
            sort.SelectedIndex = (int)MediaLibrarySort.TagCount;
            await page.PresentTask.WaitAsync(Deadline);
            Require(Order().Length == 3, "Tag count without readable tags must still show every tile.");
            Console.WriteLine("SMOKE media sort toolbar [en]: one row with search and filters left and the order, direction, refresh and More right (32 dip), export all and ratings under More, every criterion offered, no direction for the shuffle, reversed is the exact mirror, each choice is handed over for saving (random as the default order) and a restored order applies without a save, the missing-files switch is a filter field with a chip (DE/EN) and reset clears it, at 640 and at measured stage boundaries Focus, Refresh and Layout each have one visible owner, Shuffle works from More at 760, and all measured actions return inline at 1100, rating order is computed off the UI thread (best first, unrated last, reversed keeps unrated last).");
        }
        finally { Texts.SetLanguage(language); page.EndLifetime(); window.Close(); }
    }

    private static async Task ToolbarBoundariesAsync(MediaPage page, Window window, Func<string, Task> checkActions)
    {
        Control row = page.ToolbarRow;

        async Task SetMeasuredRowWidthAsync(double target)
        {
            // The header margin and the native frame make a requested window width an unreliable proxy for the toolbar row.
            // Correct the requested width from the row's actual DIP bounds until the target is measured by Avalonia.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                page.UpdateLayout();
                double delta = target - row.Bounds.Width;
                if (Math.Abs(delta) <= 0.5) break;
                double before = row.Bounds.Width;
                window.Width += delta;
                // Window bounds can settle to an adjacent whole DIP. Wait for the real row to move, then correct from its new measurement.
                await UntilAsync(() => Math.Abs(row.Bounds.Width - before) > 0.5);
            }
            page.UpdateLayout();
            Require(Math.Abs(row.Bounds.Width - target) <= 1,
                "The smoke could not place the real toolbar row at " + target + " dip: measured " + row.Bounds.Width + ".");
            await UntilAsync(() => page.ToolbarLevel == MediaToolbarLayout.For(row.Bounds.Width));
        }

        async Task CheckBoundaryAsync(double target, MediaToolbarLayout.Level level)
        {
            await SetMeasuredRowWidthAsync(target);
            double measured = row.Bounds.Width;
            Require(page.ToolbarLevel == level && page.ToolbarLevel == MediaToolbarLayout.For(measured),
                "At a measured toolbar row width of " + measured + " dip the stage must be " + level + ", not " + page.ToolbarLevel + ".");
            await checkActions($"{level} (measured {measured:0.##} DIP)");
        }

        // These stage thresholds govern the sort controls. Focus, Refresh and Layout fit against the actual row.
        await CheckBoundaryAsync(MediaToolbarLayout.ReducedWidth + 1, MediaToolbarLayout.Level.Wide);
        await CheckBoundaryAsync(MediaToolbarLayout.ReducedWidth - 1, MediaToolbarLayout.Level.Reduced);
        await CheckBoundaryAsync(MediaToolbarLayout.CompactWidth + 1, MediaToolbarLayout.Level.Reduced);
        await CheckBoundaryAsync(MediaToolbarLayout.CompactWidth - 1, MediaToolbarLayout.Level.Compact);
    }
}
