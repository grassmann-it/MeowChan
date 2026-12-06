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
                (refresh, "media.toolbar.refresh", item => Equals(item.Tag, "media.toolbar.refresh")),
                (layout, "media.toolbar.layout", item => item.Name == "MediaLayoutSubmenu"),
                (focus, "media.toolbar.focus", item => CommandBindings.ActionId(item) == "media.focus-mode")
            ];
            void Select(MediaLibrarySort criterion) => sort.SelectedItem = sort.Items.OfType<MediaPage.SortChoice>().Single(choice => choice.Value == criterion);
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
            async Task CheckAdaptiveActionsAsync(string stage)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                RequireToolbarFits(stage);
                IReadOnlyList<string> overflow = page.HeaderMoreIds;
                Require(overflow.Distinct().Count() == overflow.Count && more.IsEffectivelyVisible == (overflow.Count > 0),
                    $"The {stage} toolbar must show More exactly when it has unique entries: {string.Join(",", overflow)}.");

                foreach (var (button, id, _) in adaptive)
                {
                    bool inline = button.IsEffectivelyVisible;
                    Require((inline ? 1 : 0) + overflow.Count(entry => entry == id) == 1,
                        $"The {stage} toolbar gave {id} the wrong placement: inline={inline}, More=[{string.Join(",", overflow)}].");
                }

                Require(!focus.IsEffectivelyVisible && !refresh.IsEffectivelyVisible,
                    $"The {stage} page must put Focus and Refresh in the title menu by default.");

                if (!more.IsEffectivelyVisible) return;
                menu.ShowAt(more);
                try
                {
                    await UntilAsync(() => menu.IsOpen && menu.Items.OfType<MenuItem>()
                        .Any(item => item.IsEffectivelyVisible && item.Bounds.Width > 0 && item.Bounds.Height > 0));
                    MenuItem[] visible = menu.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyVisible && item.Name != "MediaMenuSection").ToArray();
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

            Control tags = C<Control>(page, "MediaBooruMode"), panel = C<Control>(page, "MediaPanelToggle");
            Control[] inline = [search, filters, tags, panel, layout, sort, direction];
            Require(inline.Zip(inline.Skip(1)).All(pair => X(pair.First) + pair.First.Bounds.Width <= X(pair.Second) + 0.5)
                && Math.Abs(X(direction) + direction.Bounds.Width - page.ToolbarRow.Bounds.Width) < 0.5,
                "The toolbar must read search, filters, tags, panel, layout, criterion and direction at the grid edge.");
            Require(inline.Select(Y).Max() - inline.Select(Y).Min() <= 8 && Y(more) < Y(search),
                "The toolbar must be one row below the page menu at 1100 wide.");
            Require(X(tags) - (X(filters) + filters.Bounds.Width) >= MediaToolbarLayout.GroupGap - 0.5,
                "The filter toggle and the view group must retain their group gap.");
            Require(new Control[] { sort, direction, more }.All(control => Math.Abs(control.Bounds.Height - 32) < 0.6),
                "The toolbar and menu opener are 32 dip high.");
            string[] fixedMenu = ["media.toolbar.export-all", "media.toolbar.refresh", "media.toolbar.manage-ratings", "media.toolbar.size-overview", "media.toolbar.focus"];
            Require(page.HeaderMoreIds.SequenceEqual(fixedMenu), "Default page menu order: " + string.Join(",", page.HeaderMoreIds));
            Require(sort.ItemCount == Enum.GetValues<MediaLibrarySort>().Length - 1, "The criterion box must offer a single capture criterion.");

            // Direction: off for the shuffle, and Reversed is the exact mirror of the default order.
            Select(MediaLibrarySort.Name);
            string[] byName = Order();
            Require(direction.IsEnabled && byName.Length == 3, "A named order must have a direction.");
            direction.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(page.SortDirection == MediaLibrarySortDirection.Reversed && Order().SequenceEqual(byName.Reverse()),
                "Reversed must be the mirror of the default order: " + string.Join(",", byName) + " / " + string.Join(",", Order()));
            Select(MediaLibrarySort.Random);
            Require(!direction.IsEnabled && C<Button>(page, "MediaShuffle").IsEffectivelyVisible
                && !page.HeaderMoreIds.Contains("media.toolbar.shuffle"), "The wide toolbar must offer Shuffle in place of a sort direction.");
            Select(MediaLibrarySort.Name);

            // What the user chose is handed over for saving (the shell writes it as a direct preference, except the random order: the last other choice stays).
            Require(saved.SequenceEqual([(MediaLibrarySort.Name, MediaLibrarySortDirection.Default), (MediaLibrarySort.Name, MediaLibrarySortDirection.Reversed),
                (MediaLibrarySort.Random, MediaLibrarySortDirection.Reversed), (MediaLibrarySort.Name, MediaLibrarySortDirection.Reversed)]),
                "The page must report every choice: " + string.Join(";", saved.Select(item => item.Sort + "/" + item.Direction)));
            Require(MediaSortPreference.Format(MediaLibrarySort.Random) == "ByThread"
                && MediaSortPreference.Format(MediaLibrarySort.Random, MediaLibrarySortDirection.Reversed) == "Default", "Random must not be saved.");
            Select(MediaLibrarySort.Captured);
            if (page.SortDirection != MediaLibrarySortDirection.Default) direction.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            // Restoring a saved order starts the page with it and saves nothing again; the random order and a stale value fall back.
            int before = saved.Count;
            page.RestoreSort(MediaLibrarySort.Size, MediaLibrarySortDirection.Reversed);
            Require(sort.SelectedItem is MediaPage.SortChoice { Value: MediaLibrarySort.Size } && page.SortDirection == MediaLibrarySortDirection.Reversed && saved.Count == before,
                "A restored order must apply without a save.");
            page.RestoreSort(MediaLibrarySort.Random, MediaLibrarySortDirection.Reversed);
            Require(sort.SelectedItem is MediaPage.SortChoice { Value: MediaLibrarySort.Captured } && page.SortDirection == MediaLibrarySortDirection.Default && saved.Count == before,
                "A restored random order must read as the default order.");
            Require(Order().SequenceEqual(["200:200", "100:100", "100:-"]), "The default order is by thread: " + string.Join(",", Order()));
            string[] captured = Order();
            foreach (MediaLibrarySort restored in new[] { MediaLibrarySort.ByThread, MediaLibrarySort.Captured })
                foreach (MediaLibrarySortDirection orderDirection in Enum.GetValues<MediaLibrarySortDirection>())
                {
                    page.RestoreSort(restored, orderDirection);
                    page.RefreshUserData();
                    await page.PresentTask.WaitAsync(Deadline);
                    Require(Order().SequenceEqual(orderDirection == MediaLibrarySortDirection.Reversed ? captured.Reverse() : captured)
                        && saved.Count == before, "Both capture preferences must restore the same sequence without a save.");
                }
            page.RestoreSort(MediaLibrarySort.ByThread, MediaLibrarySortDirection.Default);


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
            Require(sort.IsEffectivelyVisible && direction.IsEffectivelyVisible && search.IsEffectivelyVisible
                && filters.IsEffectivelyVisible && more.IsEffectivelyVisible && !refresh.IsVisible,
                "At 640 DIP the finding and sorting controls must remain reachable.");
            Require(sort.MinWidth == MediaToolbarLayout.NarrowSortMinWidth && search is { MinWidth: MediaToolbarLayout.SearchMinWidth }
                && X(sort) + sort.Bounds.Width <= page.ToolbarRow.Bounds.Width + 0.5, "The compact row must fit and keep the search at its minimum and shrink the order to its narrow minimum.");
            Require(!((PrefixedComboBox)sort).ShowsPrefix && !((PrefixedComboBox)sort).PrefixDrawn && C<ToggleButton>(page, "MediaBooruMode").IsVisible
                && C<ToggleButton>(page, "MediaPanelToggle").IsVisible && !page.SidebarLabelsShown,
                "The compact row must drop the Sort prefix and keep both sidebar icons.");
            await CheckAdaptiveActionsAsync("compact (640)");
            Select(MediaLibrarySort.Random);
            // The page presents in the background here (BackgroundPresentEntries = 0); the view re-applies the tools after that.
            await Program.WaitUntilAsync(() => page.HeaderMoreIds.LastOrDefault() == "media.toolbar.shuffle",
                () => "The compact Page menu must end with Shuffle again: " + string.Join(",", page.HeaderMoreIds));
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
            Select(MediaLibrarySort.Captured);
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
            await CheckAdaptiveActionsAsync("wide (1100)");
            Require(page.HeaderMoreIds.SequenceEqual(fixedMenu),
                "The wide fixture must keep only its fixed actions in More: " + string.Join(",", page.HeaderMoreIds));

            // The tag count and rating keys are made with the presentation: from this many entries on, off the UI thread (here: always).
            MediaLibraryEntry two = page.Snapshot!.Entries.Single(entry => entry.Thread.Thread == "200"), one = page.Snapshot.Entries.Single(entry => entry.PostId == "100");
            page.ReadUserData = () => new MediaLibraryUserData(null, [], [new MediaRatingEntry(MediaLibraryFilterEngine.AssetKey(one)!, 3), new MediaRatingEntry(MediaLibraryFilterEngine.AssetKey(two)!, 5)]);
            page.RefreshUserData();
            int runs = page.PresentRunCount;
            Select(MediaLibrarySort.Rating);
            await page.PresentTask.WaitAsync(Deadline);
            Require(page.PresentRunCount > runs && Order().SequenceEqual(["200:200", "100:100", "100:-"]), "Rating order: best first, unrated last: " + string.Join(",", Order()));
            direction.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await page.PresentTask.WaitAsync(Deadline);
            Require(Order().SequenceEqual(["100:100", "200:200", "100:-"]), "Reversed rating order keeps the unrated last: " + string.Join(",", Order()));
            Select(MediaLibrarySort.TagCount);
            await page.PresentTask.WaitAsync(Deadline);
            Require(Order().Length == 3, "Tag count without readable tags must still show every tile.");
            Console.WriteLine("SMOKE media sort toolbar: raster-edge sorting, ordered page menu, compact shuffle, and saved sort compatibility.");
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
