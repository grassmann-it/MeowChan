using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Testing;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopSmoke;

// Inside the registered "media-page" journey (MEOWCHAN_MEDIA_PAGE_ONLY), Tom's screencast 17.11.2026 ("switching to the Media page is buggy; at
// full width Filters is too close to Sort; things must not jump around"). In native windows with offline media:
//  (a) the search, the filter toggle and the order keep their bounds whatever the selection line says (nothing, 1, 12 selected, the index
//      being built), (b) adjacent actions keep the toolbar item gap, Sort moves to More when necessary and the paired panel
//      switches stay at the right edge from 616 to 1896 DIP in all 12 languages, (c) the selection actions keep their x during rebuilds,
//  (d) a re-present caused by data (own state, a rebuilt index) keeps the scroll anchor, the selected tile's place on screen and the
//      thumbnails it already shows (no "Loading image…" over a cached preview).
// MEOWCHAN_MEDIA_HEADER_CAPTURES=<directory> runs the header and filtered gallery checks and writes the header images (Light/Dark, EN/DE, 760 to 1920 dip) and a
// bounds table there (evidence for the review); without it the check runs in the journey with its assertions only.
internal static partial class MediaPageChecks
{
    private const int StabilityThreads = 20, StabilityFilesPerThread = 55;
    private static readonly double[] CaptureWidths = [760, 800, 920, 1099, 1100, 1280, 1440, 1920];
    private static readonly double[] SweepRowWidths = [616, 640, 700, 760, 800, 869, 870, 900, 949, 950, 1000, 1075, 1099, 1100, 1200, 1416, 1680, 1896];

    internal static string? HeaderCaptureDirectory => Environment.GetEnvironmentVariable("MEOWCHAN_MEDIA_HEADER_CAPTURES") is { Length: > 0 } directory ? directory : null;

    // The 20 threads of 55 files, and a newer thread of 7 files whose media folder is moved aside until part (d) brings it back: the next
    // rebuild then puts 7 new tiles in front of everything (by thread, newest first), as an archive that captured more since the last visit.
    private static async Task<(string Hidden, string Shown)> SeedStabilityAsync(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        string late = string.Empty;
        for (int thread = 0; thread <= StabilityThreads; thread++)
        {
            string id = (1000 + thread).ToString(CultureInfo.InvariantCulture), directory = Path.Combine(profile, "media", "s" + id);
            ResourceId resource = new("media-fixture", "g", id);
            // One bound file per thread (the post's attachment), the others are files of the thread without a post: every file is a tile.
            (string, string, string?)[] files = Enumerable.Range(0, thread == StabilityThreads ? 7 : StabilityFilesPerThread)
                .Select(file => ("st-" + id + "-" + file.ToString("00", CultureInfo.InvariantCulture) + ".png", "s" + id + "f" + file, file == 0 ? id : (string?)null)).ToArray();
            CapturedAttachment bound = await WriteAsync(directory, resource, files);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(resource, "https://offline.invalid/" + id, "Stable " + id,
                ThreadSourceState.Archived, new DateTimeOffset(2026, 10, 1 + thread, 0, 0, 0, TimeSpan.Zero), directory,
                [new CapturedPost(id, 0, PostFieldPresence.All, Html: "op", Attachments: [bound])]));
            late = directory;
        }
        Directory.Move(late, late + ".later");
        return (late + ".later", late);
    }

    private sealed record HeaderBounds(double Row, double SearchX, double SearchW, double FiltersX, double FiltersW, double SortLeft, double SortRight, double[] Buttons, string Level)
    {
        internal double Gap => SortLeft - (FiltersX + FiltersW);
    }

    private static async Task ToolbarWidthSweepAsync(MainWindow owner, List<string> failures, List<string> table)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        string profile = TemporaryWorkspacePaths.CreateDirectory("media-page-header-toolbar-");
        new Config().SaveConfig(profile);
        await SeedAsync(profile);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(Deadline);
        Require(host.GetPrivateTagSnapshot().State == PrivateTagLoadState.Ready, "The toolbar fixture needs its private tag store.");
        MediaPage page = new(host.OpenArchiveReaderAsync)
        {
            ReadUserData = () => new(null, [], []), TagServices = host.SelectionTagServices(),
            AddToTagQueue = _ => Task.FromResult(string.Empty), OpenGallery = (_, _) => Task.CompletedTask,
            ExportOriginals = (_, _, _) => Task.CompletedTask
        };
        page.AttachAlbums(host.MediaAlbums, (_, _, _, _) => Task.CompletedTask, () => { });
        Window window = new()
        {
            Width = 1440, Height = 760, Content = page, Title = "Media toolbar width sweep — diagnostic",
            ShowInTaskbar = false, RequestedThemeVariant = ThemeVariant.Light
        };
        string language = Texts.Language;
        try
        {
            Texts.SetLanguage("en");
            window.Show(owner);
            page.IsAvailable = true;
            await page.ActivateAsync().WaitAsync(Deadline);
            Require(page.Tiles.Count == 3 && page.Grid.Selection.Count == 0,
                "The toolbar sweep needs a populated grid with three tiles and no selection.");

            Control row = page.ToolbarRow;
            Control search = C<Control>(page, "MediaNameFilter"), filters = C<Control>(page, "MediaFilters"), direction = C<Control>(page, "MediaSortDirection");
            Control sort = C<Control>(page, "MediaSort"), tags = C<Control>(page, "MediaBooruMode");
            Control media = C<Control>(page, "MediaPanelToggle"), more = C<Control>(page, "MediaMore");
            Panel order = C<Panel>(page, "MediaToolbarSort");
            Button[] buttons = HeaderProbeButtons(page);
            Control layout = C<Control>(page, "MediaLayout");
            Control title = C<Control>(page, "MediaTitleBar");
            Dictionary<string, double> wideSearch = new();

            // (b): change the native window once per target width. A language that changes the measured row may still need a correction.
            foreach (double target in SweepRowWidths)
            {
                await SetToolbarRowWidthAsync(window, page, target);
                foreach (LanguageInfo info in Texts.Languages)
                {
                    Texts.SetLanguage(info.Code);
                    await Dispatcher.UIThread.InvokeAsync(page.UpdateLayout, DispatcherPriority.Background);
                    await UntilAsync(() => AutomationName(sort) == Texts.T("media.sort.by"));
                    await SetToolbarRowWidthAsync(window, page, target);
                    HeaderBounds bounds = MeasureHeaderBounds(page, search, filters, order, direction, buttons);
                    Require(Same(bounds.Row, target) && page.ToolbarLevel == MediaToolbarLayout.For(bounds.Row),
                        info.Code + ": the measured toolbar width " + F(bounds.Row) + " must match the target " + F(target) + ".");
                    RecordHeaderBounds(table, info.Code + "-sweep-" + target.ToString(CultureInfo.InvariantCulture), "none", bounds);
                    string cell = info.Code + " row " + F(bounds.Row);
                    const double gap = ActionToolBarPanel.ItemGap;
                    if (!Same(bounds.SearchX, 0) || !Same(bounds.FiltersX - bounds.SearchX - bounds.SearchW, gap)
                        || bounds.SearchW < MediaToolbarLayout.SearchMinWidth - 0.5)
                        failures.Add($"{cell}: invalid search bounds {bounds.SearchX}+{bounds.SearchW}, filter at {bounds.FiltersX}.");
                    // SearchMaxWidth is the preferred width for the sidebar label tier.
                    // Once the labels fit, the search receives the entire extra width.
                    if (target == 1680) wideSearch[info.Code] = bounds.SearchW;
                    if (target == 1896 && (bounds.SearchW <= MediaToolbarLayout.SearchMaxWidth
                        || !Same(bounds.SearchW - wideSearch[info.Code], 1896 - 1680)))
                        failures.Add($"{cell}: expected 216 DIP of extra search width, got {wideSearch[info.Code]} to {bounds.SearchW}.");
                    int sortItems = page.HeaderMoreIds.Count(id => id == "media.sort");
                    if (order.IsEffectivelyVisible)
                    {
                        if (!sort.IsEffectivelyVisible || !direction.IsEffectivelyVisible || sortItems != 0
                            || !Same(bounds.Gap, gap) || !Same(X(direction, row) - X(sort, row) - sort.Bounds.Width, gap)
                            || bounds.SortRight > X(more, row) + 0.5)
                            failures.Add($"{cell}: Sort and direction must follow Filters at {gap} DIP intervals before More.");
                    }
                    else if (sortItems != 1 || sort.IsEffectivelyVisible || direction.IsEffectivelyVisible
                        || !more.IsEffectivelyEnabled || bounds.FiltersX + bounds.FiltersW + gap > X(more, row) + 0.5)
                        failures.Add($"{cell}: narrow rows must offer Sort exactly once in More, clear of Filters.");

                    // The sidebar toggles are joined at the end of the row. The outside
                    // switch follows the tag pane, with a shared one-pixel seam.
                    bool tagsRight = page.PageLayout.TagListSide == MediaTagListSide.Right;
                    Control first = tagsRight ? media : tags, last = tagsRight ? tags : media;
                    if (!tags.IsEffectivelyVisible || !media.IsEffectivelyVisible || !more.IsEffectivelyVisible || !layout.IsEffectivelyVisible
                        || !ReferenceEquals(more.Parent, title) || first.Parent is not SidebarToggleGroup pair
                        || !pair.Children.SequenceEqual(new[] { first, last })
                        || !first.Classes.Contains("segment-first") || !last.Classes.Contains("segment-last")
                        || !Same(X(more, row) + more.Bounds.Width, X(title, row) + title.Bounds.Width)
                        || !Same(X(layout, row) - X(more, row) - more.Bounds.Width, gap)
                        || !Same(X(first, row) - X(layout, row) - layout.Bounds.Width, gap)
                        || !Same(X(last, row), X(first, row) + first.Bounds.Width - 1)
                        || !Same(X(last, row) + last.Bounds.Width, bounds.Row))
                        failures.Add($"{cell}: expected More, View and joined sidebar switches at the right edge. "
                            + $"More ends at {X(more, row) + more.Bounds.Width}, View {X(layout, row)}+{layout.Bounds.Width}, "
                            + $"switches {X(first, row)}+{first.Bounds.Width} and {X(last, row)}+{last.Bounds.Width}.");

                }
            }
            Console.WriteLine($"SMOKE media toolbar width sweep measured {table.Count} language/width cells over {page.Tiles.Count} tiles in {elapsed.Elapsed.TotalSeconds:F1}s.");
            await CheckSelectionOverflowFocusAsync(page);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
            Texts.SetLanguage(language);
        }
    }

    private static async Task CheckSelectionOverflowFocusAsync(MediaPage page)
    {
        const int narrow = 440, wide = 1440;
        Control row = C<Control>(page, "MediaSelectionRow");
        Button more = C<Button>(page, "MediaSelectionMore");
        Button clear = C<Button>(page, "MediaSelectionClear");
        Panel actions = C<Panel>(page, "MediaSelectionActions");
        async Task LayoutAsync(int width)
        {
            row.MaxWidth = width;
            await SettleHeaderAsync(page);
            Require(Same(row.Bounds.Width, width), "Selection focus fixture must measure its requested row width.");
        }

        Texts.SetLanguage("en");
        page.Grid.Selection.SelectRange(0, 1);
        await LayoutAsync(wide);
        Button[] wideActions = actions.Children.OfType<Button>().Where(button => button != more && button.IsEffectivelyVisible).ToArray();
        await LayoutAsync(narrow);
        Button displaced = wideActions.First(button => page.SelectionMoreIds.Contains(WorkViewElement.GetId(button)!));
        await LayoutAsync(wide);
        Require(displaced.Focus(NavigationMethod.Tab), "The wider selection row must let the secondary command take focus.");
        await LayoutAsync(narrow);
        Require(!displaced.IsEffectivelyVisible && more.IsFocused && more.Flyout?.IsOpen == false,
            "The displaced command must hand keyboard focus to the closed selection menu.");
        await LayoutAsync(wide);
        Require(displaced.IsFocused, "When the command returns inline it must recover focus from the closed menu.");

        await LayoutAsync(narrow);
        Require(more.IsFocused && clear.Focus(NavigationMethod.Tab), "At narrow width Clear must remain manually focusable.");
        await LayoutAsync(wide);
        Require(clear.IsFocused && displaced.IsEffectivelyVisible, "A deliberate focus move to Clear must survive widening.");
        await LayoutAsync(narrow);
        MenuFlyout menu = (MenuFlyout)more.Flyout!;
        menu.ShowAt(more);
        Require(menu.IsOpen, "The selection menu must open at the narrow width.");
        page.Grid.Selection.Select(2);
        Require(!menu.IsOpen, "Changing the selection must close a menu opened for the previous selection.");
        page.Grid.Selection.Clear();
        Require(!row.IsEffectivelyVisible, "Clearing the selection hides its entire toolbar.");
    }

    private static Button[] HeaderProbeButtons(MediaPage page) =>
        new[] { "MediaSelectionQueue", "MediaSelectionTag", "MediaSelectionGallery", "MediaSelectionExport", "MediaSelectionClear" }
            .Select(name => C<Button>(page, name)).ToArray();

    private static double X(Control control, Visual to) => control.TranslatePoint(default, to)!.Value.X;

    private static HeaderBounds MeasureHeaderBounds(MediaPage page, Control search, Control filters, Panel order, Control direction, IReadOnlyList<Button> buttons)
    {
        page.UpdateLayout();
        Control row = page.ToolbarRow;
        double sortLeft = order.IsEffectivelyVisible ? X(order.Children.First(child => child.IsEffectivelyVisible), row) : double.NaN;
        double sortRight = direction.IsEffectivelyVisible ? X(direction, row) + direction.Bounds.Width : double.NaN;
        return new(row.Bounds.Width, X(search, row), search.Bounds.Width, X(filters, row), filters.Bounds.Width, sortLeft, sortRight,
            buttons.Select(button => button.IsEffectivelyVisible ? Math.Round(X(button, page), 1) : double.NaN).ToArray(), page.ToolbarLevel.ToString());
    }

    private static void RecordHeaderBounds(List<string> table, string cell, string state, HeaderBounds bounds) =>
        table.Add(string.Join(",", cell, state, F(bounds.Row), bounds.Level, F(bounds.SearchX), F(bounds.SearchX + bounds.SearchW),
            F(bounds.FiltersX), F(bounds.FiltersX + bounds.FiltersW), F(bounds.SortLeft), F(bounds.SortRight), F(bounds.Gap), string.Join(" ", bounds.Buttons.Select(F))));

    private static async Task SettleHeaderAsync(MediaPage page)
    {
        for (int turn = 0; turn < 3; turn++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            page.UpdateLayout();
        }
    }

    private static async Task SetHeaderWindowWidthAsync(Window window, MediaPage page, double width)
    {
        if (Math.Abs(window.Width - width) >= 0.5 || Math.Abs(window.Bounds.Width - width) >= 1)
        {
            window.Width = width;
            await UntilAsync(() => Math.Abs(window.Bounds.Width - width) < 1);
        }
        await SettleHeaderAsync(page);
    }

    private static async Task SetToolbarRowWidthAsync(Window window, MediaPage page, double target)
    {
        Control row = page.ToolbarRow;
        if (Same(row.Bounds.Width, target)) return;
        await SetHeaderWindowWidthAsync(window, page, target + 24);
        // The automatic side panel takes a share of the page, so the row grows by less than the window: correct by the measured rate.
        double rate = 1;
        for (int attempt = 0; attempt < 4 && Math.Abs(row.Bounds.Width - target) > 0.5; attempt++)
        {
            double windowBefore = window.Width, rowBefore = row.Bounds.Width;
            double missing = target - row.Bounds.Width;
            // The last pixels are walked one at a time: the panel's own rounding makes a scaled step overshoot.
            await SetHeaderWindowWidthAsync(window, page,
                window.Width + (Math.Abs(missing) <= 2 ? Math.Sign(missing) : Math.Round(missing / rate)));
            if (Math.Abs(window.Width - windowBefore) >= 20)
                rate = Math.Clamp((row.Bounds.Width - rowBefore) / (window.Width - windowBefore), 0.5, 1);
        }
        await UntilAsync(() => page.ToolbarLevel == MediaToolbarLayout.For(row.Bounds.Width));
        await SettleHeaderAsync(page);
    }

    private static async Task HeaderStabilityAsync(MainWindow owner, string? captures)
    {
        List<string> failures = new(), table = new(), sweepTable = new();
        // Sweep with a small, populated grid before opening the large page. Each language change re-presents the live grid.
        await ToolbarWidthSweepAsync(owner, failures, sweepTable);

        string profile = TemporaryWorkspacePaths.CreateDirectory("media-page-header-stability-");
        new Config().SaveConfig(profile);
        (string hiddenThread, string shownThread) = await SeedStabilityAsync(profile);
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(Deadline);
        Require(host.GetPrivateTagSnapshot().State == PrivateTagLoadState.Ready, "The stability fixture needs its private tag store.");
        string language = Texts.Language;
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool holding = false;
        MediaLibraryUserData userData = new(null, [], []);
        MediaPage page = new(host.OpenArchiveReaderAsync, async (directory, token) =>
        {
            if (holding) await hold.Task.WaitAsync(token); // holds a rebuild open: the selection line then says that the index is being built
            return await MediaAssetReader.OpenAsync(directory, token);
        })
        {
            ReadUserData = () => userData, TagServices = host.SelectionTagServices(),
            AddToTagQueue = _ => Task.FromResult(string.Empty), OpenGallery = (_, _) => Task.CompletedTask,
            ExportOriginals = (_, _, _) => Task.CompletedTask
        };
        page.AttachAlbums(host.MediaAlbums, (_, _, _, _) => Task.CompletedTask, () => { });
        Window window = new() { Width = 1440, Height = 760, Content = page, Title = "Media header stability — diagnostic", ShowInTaskbar = false };
        if (captures != null) Directory.CreateDirectory(captures);
        try
        {
            Texts.SetLanguage("en");
            window.Show(owner);
            page.IsAvailable = true;
            await page.ActivateAsync().WaitAsync(Deadline);
            Require(page.Tiles.Count == StabilityThreads * StabilityFilesPerThread, "The stability fixture must give 1100 tiles: " + page.Tiles.Count);
            Control row = page.ToolbarRow;
            Control header = row.GetVisualAncestors().OfType<StackPanel>().First(panel => panel.Classes.Contains("workspace-page-header"));
            Control search = C<Control>(page, "MediaNameFilter"), filters = C<Control>(page, "MediaFilters"), direction = C<Control>(page, "MediaSortDirection");
            Control sort = C<Control>(page, "MediaSort");
            Control more = C<Control>(page, "MediaMore");
            Panel order = C<Panel>(page, "MediaToolbarSort");
            Button[] buttons = HeaderProbeButtons(page);
            Button tagMatches = C<Button>(page, "MediaStampTagAll");
            TextBlock matchScope = C<TextBlock>(page, "MediaMatchesScope");
            TextBlock status = C<TextBlock>(page, "MediaStatus");
            Control statusRow = C<Control>(page, "MediaStatusRow"), chipRow = C<Control>(page, "MediaFilterChipRow");

            Task SettleAsync() => SettleHeaderAsync(page);
            Task SetWindowWidthAsync(double width) => SetHeaderWindowWidthAsync(window, page, width);
            HeaderBounds Measure() => MeasureHeaderBounds(page, search, filters, order, direction, buttons);

            // (e) The selection line is one line (counter and actions share one y) and the grid does not move when the selection starts: its card's top
            // is where it was with nothing selected (coordinator 17.11.: a wrap at the first selection is exactly the jump being removed).
            Panel actions = C<Panel>(page, "MediaSelectionActions");
            Control selectionRow = C<Control>(page, "MediaSelectionRow"), selectionEnd = C<Control>(page, "MediaSelectionEnd");
            TextBlock selectionCount = C<TextBlock>(page, "MediaSelectionStatus");
            Button clear = buttons[^1], selectionMore = C<Button>(page, "MediaSelectionMore");
            Button gallery = C<Button>(page, "MediaSelectionGallery");
            Button copyTable = C<Button>(page, "MediaSelectionCopyTable"), addAlbum = C<Button>(page, "MediaSelectionAddToAlbum");
            Control reason = C<Control>(page, "MediaSelectionReason");
            IEnumerable<Control> VisibleSelectionControls() => actions.Children.Concat([reason, selectionCount, clear]).Where(child => child.IsEffectivelyVisible);
            Control gridCard = C<Control>(page, "MediaGridSurface");
            double GridTop() { page.UpdateLayout(); return gridCard.TranslatePoint(default, page)!.Value.Y; }
            void CheckGridTop(string cell, string state, double expected)
            {
                double actual = GridTop();
                if (!Same(actual, expected))
                    failures.Add("(e) " + cell + " " + state + ": the grid moved from " + F(expected) + " to " + F(actual) + ".");
            }
            void RequireOneLine(string cell, string state, double gridTopNone)
            {
                page.UpdateLayout();
                double[] ys = VisibleSelectionControls().Select(child => Math.Round(child.TranslatePoint(new Point(0, child.Bounds.Height / 2), page)!.Value.Y)).Distinct().ToArray();
                if (ys.Length != 1)
                    failures.Add("(e) " + cell + " " + state + ": the selection line wrapped onto " + ys.Length + " lines (under More: "
                        + string.Join(",", page.SelectionActionsMovedByWidth.Select(control => control.Name)) + ")");
                if (!Same(X(clear, selectionRow) + clear.Bounds.Width, selectionRow.Bounds.Width)
                    || X(selectionCount, selectionRow) + selectionCount.Bounds.Width > X(clear, selectionRow)
                    || X(actions, selectionRow) + actions.Bounds.Width > X(selectionEnd, selectionRow)
                    || !Same(X(actions, selectionRow), 0)
                    || AutomationName(clear) != Texts.T("media.selection.clear"))
                    failures.Add("(e) " + cell + " " + state + ": selection actions, count and compact Clear are not in their expected left-to-right order.");
                CheckGridTop(cell, state, gridTopNone);
            }

            void Capture(string name)
            {
                if (captures == null) return;
                page.UpdateLayout();
                SaveRegion(header, Path.Combine(captures, name + ".png"));
            }

            void Record(string cell, string state, HeaderBounds bounds) => RecordHeaderBounds(table, cell, state, bounds);

            async Task SelectAsync(int count)
            {
                page.Grid.Selection.Clear();
                if (count == 1) page.Grid.Selection.Select(0);
                else if (count > 1) page.Grid.Selection.SelectRange(0, count - 1);
                await SettleAsync();
            }

            string ExpectedSelectionStatus(int count) => MediaPage.FormatSelectionStatus(count, 0,
                page.SelectedTiles.Sum(tile => tile.Entry.Presence == MediaLibraryPresence.Present && tile.Entry.Length is > 0 and long length ? length : 0L));

            // (a) and (c): the four states of the selection line over one row width, captured.
            async Task StatesAsync(string code, string theme, double width)
            {
                window.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                if (Texts.Language != code) Texts.SetLanguage(code);
                await SetWindowWidthAsync(width);
                await UntilAsync(() => AutomationName(C<Control>(page, "MediaSort")) == Texts.T("media.sort.by"));
                string cell = code + "-" + theme + "-" + width.ToString(CultureInfo.InvariantCulture);
                await SelectAsync(0);
                HeaderBounds none = Measure(); Record(cell, "none", none); double gridTopNone = GridTop(); Capture("header-" + cell + "-none");
                string? readyScope = matchScope.Text;
                string pendingScope = Texts.T("media.matches.updating");
                Require(!chipRow.IsEffectivelyVisible && !string.IsNullOrEmpty(readyScope) && readyScope != pendingScope && tagMatches.IsEnabled,
                    cell + ": the settled fixture must have a match count, allow tagging matches and omit the chip row without filters.");
                await SelectAsync(1);
                HeaderBounds one = Measure(); Record(cell, "one", one); RequireOneLine(cell, "one", gridTopNone); Capture("header-" + cell + "-one");
                if (width == 1920)
                {
                    // Copy table belongs to More by default. Localized secondary
                    // commands may also need More when the automatic panel is open.
                    const string copyId = "media.selection.copy-table";
                    Button export = C<Button>(page, "MediaSelectionExport");
                    bool OfferedOnce(Button action, string id) => (action.IsEffectivelyVisible ? 1 : 0)
                        + page.SelectionMoreIds.Count(entry => entry == id) == 1;
                    Require(!copyTable.IsEffectivelyVisible && page.SelectionMoreIds.Count(id => id == copyId) == 1
                        && selectionMore.IsEffectivelyVisible && OfferedOnce(addAlbum, "media.selection.album-add")
                        && OfferedOnce(export, "media.selection.export") && gallery.IsEffectivelyVisible,
                        cell + ": the original layout must offer Album, Export and Copy table once each.");
                    string[] originalMore = page.SelectionMoreIds.ToArray();
                    MediaPageLayout originalPanels = page.PageLayout;
                    ToolbarLayoutSet original = ToolbarCustomization.Current;
                    try
                    {
                        page.ApplyLayout(originalPanels with
                        {
                            TagList = false, Panel = false,
                            PanelClosedWide = originalPanels.PanelClosedWide.Set(page.CurrentWorkView, true)
                        }, save: false);
                        await SettleAsync();
                        Require(!page.IsPanelShown && !page.TagSidebar.IsEffectivelyVisible
                            && addAlbum.IsEffectivelyVisible && export.IsEffectivelyVisible
                            && !copyTable.IsEffectivelyVisible && page.SelectionMoreIds.Contains(copyId)
                            && actions.Children.Count(child => child.IsEffectivelyVisible && child != selectionMore) > 3,
                            cell + ": the full-width row must show Album and Export and keep Copy table under More.");
                        RequireOneLine(cell, "full width", gridTopNone);
                        ToolbarLayout pinned = new(ToolbarLabels.Icons, [], [new(copyId, ToolbarPlacement.Bar, true)]);
                        ToolbarCustomization.Load(original.With("MediaToolbar", pinned).Format());
                        page.ApplyToolbarLayouts();
                        await SettleAsync();
                        Require(copyTable.IsEffectivelyVisible && !page.SelectionMoreIds.Contains(copyId)
                            && addAlbum.IsEffectivelyVisible && actions.Children.Count(child => child.IsEffectivelyVisible && child != selectionMore) > 3,
                            cell + ": the wide row must show the pinned Copy table action beside Album.");
                        RequireOneLine(cell, "pinned", gridTopNone);
                    }
                    finally
                    {
                        ToolbarCustomization.Load(original.Format());
                        page.ApplyToolbarLayouts();
                        page.ApplyLayout(originalPanels, save: false);
                        await SettleAsync();
                    }
                    Require(!copyTable.IsEffectivelyVisible && page.SelectionMoreIds.SequenceEqual(originalMore),
                        cell + ": restoring the toolbar and panels changed the contents of More.");
                    RequireOneLine(cell, "restored", gridTopNone);
                }
                if (width is 760 or 800)
                    Require(gallery.IsEffectivelyVisible && gallery.Classes.Contains("primary")
                        && (copyTable.IsEffectivelyVisible ^ page.SelectionMoreIds.Contains("media.selection.copy-table")),
                        cell + ": Gallery stays primary and Copy table has one reachable placement.");
                Require(!matchScope.IsEffectivelyVisible, cell + ": the selection row must not include the result scope.");
                await SelectAsync(2);
                Require(C<Button>(page, "MediaSelectionContactSheet").IsEffectivelyVisible
                    ^ page.SelectionMoreIds.Contains("media.selection.contact-sheet"), cell + ": Contact sheet has one reachable placement.");
                await SelectAsync(12);
                HeaderBounds twelve = Measure(); Record(cell, "twelve", twelve); RequireOneLine(cell, "twelve", gridTopNone); Capture("header-" + cell + "-twelve");
                Require(buttons[0].IsEffectivelyVisible && buttons[0].Classes.Contains("primary"), cell + ": selecting several tiles prioritizes the queue.");
                await SelectAsync(1);
                double gridTopOne = GridTop();
                holding = true;
                ClickRaise(C<Button>(page, "MediaRefresh"));
                Require(!page.BuildTask.IsCompleted, cell + ": the fixture must hold the rebuild open.");
                await UntilAsync(() => !tagMatches.IsEnabled && !buttons[1].IsEnabled && !buttons[3].IsEnabled);
                await SettleAsync();
                HeaderBounds building = Measure(); Record(cell, "building", building); RequireOneLine(cell, "building", gridTopOne); Capture("header-" + cell + "-building");
                if (matchScope.IsEffectivelyVisible || !reason.IsEffectivelyVisible)
                    failures.Add("(e) " + cell + ": the index-building message must be shown without an additional match status.");
                await SelectAsync(0);
                CheckGridTop(cell, "building with no selection", gridTopNone);
                await SelectAsync(1);
                RequireOneLine(cell, "selecting while building", gridTopOne);
                holding = false;
                hold.SetResult();
                await page.BuildTask.WaitAsync(Deadline);
                await page.PresentTask.WaitAsync(Deadline);
                hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await SettleAsync();
                RequireOneLine(cell, "after rebuilding", gridTopOne);
                if (matchScope.Text != readyScope || !tagMatches.IsEnabled)
                    failures.Add("(e) " + cell + ": the settled match count and tagging action did not return after rebuilding.");
                foreach ((string state, HeaderBounds other) in new[] { ("one", one), ("twelve", twelve), ("building", building) })
                    if (!Same(none.SearchX, other.SearchX) || !Same(none.SearchW, other.SearchW) || !Same(none.FiltersX, other.FiltersX)
                        || !SamePlacement(none.SortLeft, other.SortLeft) || !SamePlacement(none.SortRight, other.SortRight))
                        failures.Add("(a) " + cell + ": the toolbar moved between nothing selected and " + state + ": search " + F(none.SearchX) + "+" + F(none.SearchW) + " vs "
                            + F(other.SearchX) + "+" + F(other.SearchW) + ", filters " + F(none.FiltersX) + " vs " + F(other.FiltersX) + ", order " + F(none.SortLeft) + ".." + F(none.SortRight)
                            + " vs " + F(other.SortLeft) + ".." + F(other.SortRight));
                for (int index = 0; index < buttons.Length; index++)
                    if (!double.IsNaN(one.Buttons[index]) && !Same(one.Buttons[index], building.Buttons[index]))
                        failures.Add("(c) " + cell + ": " + buttons[index].Name + " moved from " + F(one.Buttons[index]) + " to " + F(building.Buttons[index]) + " with the building reason.");
                if (none.Gap >= 0 && !Same(none.Gap, ActionToolBarPanel.ItemGap))
                    failures.Add(cell + ": Filters and Sort must share one item gap.");
            }

            foreach (double width in CaptureWidths)
                foreach (string code in width is 800 or 1280 or 1920 ? new[] { "en", "de", "fr" } : new[] { "en" })
                    foreach (string theme in new[] { "Light", "Dark" })
                        await StatesAsync(code, theme, width);
            window.RequestedThemeVariant = ThemeVariant.Light;
            await SelectAsync(0);

            // Same client, different center widths. Exercise the result caption with both sidebars open in EN and DE.
            MediaPageLayout originalLayout = page.PageLayout;
            TimeSpan originalDebounce = page.NameFilter.Debounce;
            using MediaNativeInput? native = OperatingSystem.IsLinux()
                && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1" ? new(window) : null;
            foreach (string code in new[] { "en", "de" })
            {
                await SetWindowWidthAsync(1920);
                Texts.SetLanguage(code);
                MediaPageLayout split = originalLayout with { TagList = true, Panel = true };
                page.ApplyLayout(split, save: false);
                await SelectAsync(0);
                Require(page.TagSidebar.IsEffectivelyVisible && page.IsPanelShown && !chipRow.IsEffectivelyVisible,
                    code + ": the wide comparison needs both sidebars and no active filters.");
                Require(matchScope.IsEffectivelyVisible && matchScope.GetVisualAncestors().Contains(statusRow),
                    code + ": the match caption must be in the status row before selecting.");
                Capture("matches-" + code + "-wide-none");
                page.NameFilter.Debounce = TimeSpan.FromMinutes(1);
                page.NameFilter.Text = "st-1000-";
                await SettleAsync();
                Require(matchScope.IsEffectivelyVisible && matchScope.Text == Texts.T("media.matches.updating") && !tagMatches.IsEnabled,
                    code + ": a pending query must replace the previous number and suspend all-match tags.");
                page.NameFilter.FlushQuery();
                await page.PresentTask.WaitAsync(Deadline);
                await SettleAsync();
                string countText = StabilityFilesPerThread.ToString("N0", Texts.Culture);
                string filteredScope = Texts.T("media.matches.taggable", countText, countText);
                string filteredStatus = CountPhrases.MediaFilterSummary(StabilityFilesPerThread, StabilityThreads * StabilityFilesPerThread);
                // With all 55 hits taggable the status shows the result count once.
                // The exact taggable count is on the action and its overflow entry.
                bool HasFilteredCounts() => status.Text?.StartsWith(filteredStatus, StringComparison.Ordinal) == true
                    && string.IsNullOrEmpty(matchScope.Text) && !matchScope.IsEffectivelyVisible
                    && tagMatches.IsEnabled && AutomationProperties.GetHelpText(tagMatches)?.StartsWith(filteredScope, StringComparison.Ordinal) == true;
                Require(chipRow.IsEffectivelyVisible && status.IsEffectivelyVisible && HasFilteredCounts(),
                    $"{code}: expected filter chip, {filteredStatus} and {filteredScope}, got chip={chipRow.IsEffectivelyVisible}, "
                    + $"status={status.Text}, caption={matchScope.Text}, action={AutomationProperties.GetHelpText(tagMatches)}.");

                int mediumCenter = (int)((MediaToolbarLayout.CompactWidth + MediaToolbarLayout.ReducedWidth) / 2);
                int mediumPanel = (int)(window.ClientSize.Width - Config.MediaTagListWidthMaximum - MediaPageLayoutPlan.BodyChrome
                    - MediaPanelColumns.PanelChrome - mediumCenter);
                MediaPageLayout medium = split with { TagListWidth = Config.MediaTagListWidthMaximum, PanelWidth = mediumPanel };
                MediaPageLayout compact = medium with { PanelWidth = mediumPanel + 100 };
                MediaPageLayout narrow = medium with { PanelWidth = Config.MediaPanelWidthMaximum };
                foreach ((MediaPageLayout layout, MediaToolbarLayout.Level level, bool overflow) in new[]
                         { (split, MediaToolbarLayout.Level.Wide, false), (medium, MediaToolbarLayout.Level.Reduced, false),
                           (compact, MediaToolbarLayout.Level.Compact, false), (narrow, MediaToolbarLayout.Level.Compact, true) })
                {
                    page.ApplyLayout(layout, save: false);
                    await SelectAsync(0);
                    double baseline = GridTop();
                    string cell = "matches-" + code + "-" + level.ToString().ToLowerInvariant() + (overflow ? "-more" : "");
                    Require(page.TagSidebar.IsEffectivelyVisible && page.IsPanelShown && page.ToolbarLevel == level,
                        cell + ": the stage must follow the actual center width with both sidebars open.");
                    double rasterRight = X(gridCard, page) + gridCard.Bounds.Width;
                    Require(Same(X(row, page) + row.Bounds.Width, rasterRight), cell + ": toolbar and raster right edges differ.");
                    if (overflow)
                    {
                        Require(!order.IsEffectivelyVisible && !direction.IsEffectivelyVisible && more.IsEffectivelyVisible
                            && X(more, page) >= X(row, page) && X(more, page) + more.Bounds.Width <= rasterRight
                            && page.HeaderMoreIds.Count(id => id == "media.sort") == 1,
                            $"{cell}: with both panels at maximum width Sort and its directions must move to More ({row.Bounds.Width} DIP).");
                    }
                    else
                    {
                        Require(sort.IsEffectivelyVisible && direction.IsEffectivelyVisible && X(direction, page) >= X(row, page)
                            && X(direction, page) + direction.Bounds.Width <= rasterRight && !page.HeaderMoreIds.Contains("media.sort")
                            && Same(X(direction, page), X(sort, page) + sort.Bounds.Width + ActionToolBarPanel.ItemGap),
                            $"{cell}: the direction must follow Sort in the {row.Bounds.Width} DIP toolbar.");
                    }
                    foreach (int count in new[] { 0, 1, 12 })
                    {
                        await SelectAsync(count);
                        Require(page.Grid.Selection.Count == count && HasFilteredCounts()
                            && page.Tiles.Count == StabilityFilesPerThread && page.StampScopeTotal == StabilityFilesPerThread,
                            cell + ": selection changes cannot affect filter or taggable counts.");
                        bool visible = status.IsEffectivelyVisible;
                        Require(visible == (count == 0), cell + ": the result count must give way to the selection row.");
                        if (count > 0)
                        {
                            RequireOneLine(cell, count.ToString(CultureInfo.InvariantCulture), baseline);
                            Require(!visible && !statusRow.IsEffectivelyVisible && matchScope.GetVisualAncestors().Contains(statusRow),
                                cell + ": the result caption must stay in the result row while a selection is active.");
                        }
                        Console.WriteLine("SMOKE media matches " + System.Text.Json.JsonSerializer.Serialize(new
                        {
                            cell, selected = count, center = row.Bounds.Width, tags = page.TagSidebar.IsEffectivelyVisible, viewer = page.IsPanelShown,
                            matches = page.StampScopeTotal, taggable = countText, captionVisible = visible
                        }));
                        Capture(cell + "-" + count.ToString(CultureInfo.InvariantCulture));
                        if (native != null && level == MediaToolbarLayout.Level.Wide && count == 1)
                        {
                            Button last = actions.Children.OfType<Button>().Last(button => button.IsEffectivelyVisible && button != selectionMore);
                            Require(last.Focus(NavigationMethod.Tab), code + ": the last inline action must be keyboard reachable.");
                            await native.KeyAsync(MediaNativeInput.Tab);
                            await UntilAsync(() => selectionMore.IsFocused);
                        }
                    }
                }

                Require(page.HeaderMoreIds.Contains("media.toolbar.tag-all") && !page.SelectionMoreIds.Contains("media.toolbar.tag-all"),
                    code + ": the all-match action belongs to toolbar More in compact view.");
                if (native != null)
                {
                    Require(selectionMore.Focus(NavigationMethod.Tab), code + ": the selection overflow must be keyboard reachable.");
                    await native.KeyAsync(MediaNativeInput.Tab);
                    await UntilAsync(() => clear.IsFocused);
                }
                Button headerMore = (Button)more;
                Require(headerMore.Focus(NavigationMethod.Tab) && headerMore.Flyout is MenuFlyout, code + ": toolbar More must be keyboard reachable.");
                MenuFlyout menu = (MenuFlyout)headerMore.Flyout!;
                if (native != null) await native.KeyAsync(MediaNativeInput.Enter);
                else menu.ShowAt(headerMore);
                await UntilAsync(() => menu.IsOpen);
                MenuItem sortMenu = menu.Items.OfType<MenuItem>().Single(item => item.Name == "MediaSortSubmenu");
                MenuItem[] directions = sortMenu.Items.OfType<MenuItem>().Where(item => item.GroupName == "MediaSortDirection").ToArray();
                Require(sortMenu.IsEffectivelyVisible && sortMenu.IsEffectivelyEnabled
                    && directions.Select(item => item.Header).SequenceEqual(new object[] {
                        Texts.T("media.sort.direction.ascending"), Texts.T("media.sort.direction.descending") })
                    && directions.All(item => item.ToggleType == MenuItemToggleType.Radio && item.Command?.CanExecute(item.CommandParameter) == true)
                    && directions.Count(item => item.IsChecked) == 1
                    && Equals(directions.Single(item => item.IsChecked).Header, AutomationProperties.GetName(direction)),
                    code + ": More must expose both sort directions and mark the same direction as the toolbar.");
                MenuItem tagAll = menu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == "MediaStampTagAll");
                Require(tagAll.IsEnabled && AutomationProperties.GetHelpText(tagAll)?.Contains(filteredScope, StringComparison.Ordinal) == true,
                    code + ": the full match scope must still be available through the all-match action.");
                if (native != null)
                {
                    await native.KeyAsync(MediaNativeInput.Escape);
                    await UntilAsync(() => !menu.IsOpen && ReferenceEquals(window.FocusManager?.GetFocusedElement(), headerMore));
                }
                else menu.Hide();
                Require(page.Grid.Selection.Count == 12, code + ": closing More must preserve the selection.");

                await SetWindowWidthAsync(760);
                Require(page.ToolbarLevel == MediaToolbarLayout.Level.Compact && page.Grid.Selection.Count == 12,
                    code + ": the selection must survive narrowing to the supported minimum.");
                // SelectRange works on the model. Arrange its active tile in the narrowed viewport
                // before testing native traversal, just as a selection made on screen would be.
                int activeIndex = page.Grid.SelectedIndex;
                Require(activeIndex is >= 0 and < 12, code + ": the selected tile was lost on resize.");
                page.Grid.ScrollIntoView(activeIndex);
                await SettleAsync();
                Require(page.Grid.ContainerFromIndex(activeIndex) is ListBoxItem
                    { IsSelected: true, IsEffectivelyVisible: true, Focusable: true, IsTabStop: true, Bounds.Height: > 0 },
                    $"{code}: tile {activeIndex} is not available for Tab in the {page.Grid.Bounds} grid.");
                ListBoxItem? FocusedTile() => page.Grid.IsKeyboardFocusWithin ? window.FocusManager?.GetFocusedElement() as ListBoxItem : null;
                if (native != null)
                {
                    Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), headerMore), code + ": More must keep its focus while narrowing.");
                    // The grid precedes the header in the tab order. Keep the 24-key budget,
                    // including the step to the tile's predecessor and the forward return.
                    const int tabBudget = 24;
                    int steps = 0;
                    while (FocusedTile() == null && steps < tabBudget - 2)
                    {
                        await native.ShiftKeyAsync(MediaNativeInput.Tab);
                        steps++;
                    }
                    ListBoxItem? tile = FocusedTile();
                    Require(tile is { DataContext: MediaLibraryTileRow } && page.Grid.Selection.Count == 12,
                        $"{code}: Shift+Tab did not reach a tile with all 12 selections from More. Focus is {window.FocusManager?.GetFocusedElement()}.");
                    await native.ShiftKeyAsync(MediaNativeInput.Tab);
                    Require(window.FocusManager?.GetFocusedElement() is Control previous && !ReferenceEquals(previous, tile),
                        code + ": Shift+Tab did not reach the tile's predecessor.");
                    await native.KeyAsync(MediaNativeInput.Tab);
                    Require(ReferenceEquals(FocusedTile(), tile)
                        && page.Grid.Selection.SelectedIndexes.Order().SequenceEqual(Enumerable.Range(0, 12)),
                        $"{code}: Tab did not return to the same tile and selection in {steps + 2} steps.");
                }
                else
                {
                    // The list itself is not focusable. The product's focus helper resolves its current tile.
                    page.FocusGrid();
                    await UntilAsync(() => FocusedTile() != null);
                }
                ListBoxItem? focused = FocusedTile();
                Require(focused != null && page.Grid.Selection.Count == 12,
                    $"{code}: Tab must reach a tile with the 12 selections intact. Focus is {window.FocusManager?.GetFocusedElement()}, grid {page.Grid.Bounds}, selected {page.Grid.Selection.Count}.");
                if (native != null) await native.KeyAsync(MediaNativeInput.Escape);
                else focused!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                await SettleAsync();
                Require(page.Grid.Selection.Count == 0 && ReferenceEquals(FocusedTile(), focused),
                    code + ": Escape must clear the selection and leave focus on its tile.");
                Console.WriteLine($"SMOKE media matches keyboard {code}: 760 DIP, {native?.Backend ?? "managed input"}, selection cleared with tile focus preserved.");

                page.NameFilter.Text = string.Empty;
                page.NameFilter.FlushQuery();
                await page.PresentTask.WaitAsync(Deadline);
            }

            async Task NarrowSelectionQueueAsync()
            {
                const string locale = "es", queueAction = "media.selection.queue";
                Require(Texts.Languages.Any(language => language.Code == locale), "The narrow selection fixture requires the bundled Spanish pack.");
                Texts.SetLanguage(locale);
                page.ApplyLayout(originalLayout with
                {
                    TagList = true, Panel = true, TagListWidth = Config.MediaTagListWidthMaximum, PanelWidth = Config.MediaPanelWidthMaximum
                }, save: false);
                await SetWindowWidthAsync(760);
                Button queue = buttons[0];
                string? localizedQueue = Texts.Own("media.selection.queue");
                Require(localizedQueue != null && localizedQueue.Length > "Add to tagging queue".Length,
                    "The Spanish queue label must exercise a longer translation.");
                await UntilAsync(() => Equals(queue.Content, localizedQueue));
                page.NameFilter.Text = "st-1000-";
                page.NameFilter.FlushQuery();
                await page.PresentTask.WaitAsync(Deadline);
                await SettleAsync();
                Require(Same(window.ClientSize.Width, 760) && page.ToolbarLevel == MediaToolbarLayout.Level.Compact
                    && page.Tiles.Count == StabilityFilesPerThread && page.Grid.Selection.Count == 0,
                    "The Spanish selection fixture must start at 760 DIP with a compact, filtered grid and no selection.");

                int[] picked = [0, 2, 4];
                TagQueueKey[] expected = picked.Select(index => TagQueueKeys.Of(page.Tiles[index].Entry)
                    ?? throw new InvalidOperationException("The selected fixture tile needs a queue key.")).ToArray();
                Require(expected.Distinct().Count() == picked.Length && (host.GetTagQueue()?.Count ?? 0) == 0,
                    "The fixture needs three distinct saved occurrences and an empty queue.");
                foreach (int index in picked) page.Grid.Selection.Select(index);
                await SettleAsync();
                Control frame = C<Control>(page, "MediaSelectionEndFrame");
                bool inlineQueue = queue.IsEffectivelyVisible;
                double centerWidth = selectionRow.Bounds.Width;
                Require(ReferenceEquals(selectionCount.Parent, selectionEnd) && ReferenceEquals(clear.Parent, selectionEnd)
                    && ReferenceEquals(frame.Parent, selectionEnd) && frame.IsEffectivelyVisible
                    && selectionCount.Text == ExpectedSelectionStatus(picked.Length)
                    && clear.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Quitar selección")
                    && Equals(ToolTip.GetTip(clear), "Quitar selección")
                    && AutomationName(clear) == Texts.Own("media.selection.clear")
                    && X(actions, selectionRow) + actions.Bounds.Width <= X(selectionEnd, selectionRow) + 0.5
                    && X(selectionCount, selectionRow) + selectionCount.Bounds.Width <= X(clear, selectionRow) + 0.5
                    && Same(X(clear, selectionRow) + clear.Bounds.Width, selectionRow.Bounds.Width)
                    && VisibleSelectionControls().Select(control => Math.Round(control.TranslatePoint(new Point(0, control.Bounds.Height / 2), selectionRow)!.Value.Y)).Distinct().Count() == 1,
                    "The Spanish counter and Clear must share a frame at the right edge, beside a single row of selection actions.");
                Capture("selection-es-760-queue");

                page.AddToTagQueue = entries => TagQueueActions.AddAsync(host, entries);
                if (inlineQueue)
                {
                    Require(ReferenceEquals(actions.Children.First(control => control.IsEffectivelyVisible), queue) && Same(X(queue, selectionRow), 0),
                        "The inline queue must begin at the left edge.");
                    if (native != null) await native.ClickAsync(queue);
                    else ClickRaise(queue);
                }
                else
                {
                    Require(page.SelectionMoreIds.Contains(queueAction) && selectionMore.Focus(NavigationMethod.Tab),
                        "The queue must remain reachable through selection More when moved by width.");
                    MenuFlyout menu = (MenuFlyout)selectionMore.Flyout!;
                    if (native != null) await native.KeyAsync(MediaNativeInput.Enter);
                    else menu.ShowAt(selectionMore);
                    await UntilAsync(() => menu.IsOpen);
                    MenuItem queueItem = menu.Items.OfType<MenuItem>().Single(item => item.Tag as string == queueAction);
                    Require(queueItem.IsEnabled, "The queue entry in selection More must be enabled.");
                    if (native != null) await native.ClickAsync(queueItem);
                    else
                    {
                        queueItem.Command!.Execute(queueItem.CommandParameter);
                        menu.Hide();
                    }
                    await UntilAsync(() => !menu.IsOpen);
                }
                await UntilAsync(() => host.GetTagQueue() is { Count: > 0 } && queue.IsEnabled);
                Require(host.GetTagQueue()!.Items.Select(item => item.Key).SequenceEqual(expected) && page.Grid.Selection.Count == picked.Length,
                    "Queue must commit exactly the three selected occurrence keys in grid order and preserve the selection.");

                if (native != null)
                {
                    Control lastAction = actions.Children.Last(control => control.IsEffectivelyVisible && control.IsEnabled);
                    Require(lastAction.Focus(NavigationMethod.Tab), "The last selection action must be keyboard reachable.");
                    await native.KeyAsync(MediaNativeInput.Tab);
                    await UntilAsync(() => clear.IsFocused);
                    await native.KeyAsync(MediaNativeInput.Enter);
                }
                else
                {
                    Require(clear.Focus(NavigationMethod.Tab), "Clear must be focusable.");
                    ClickRaise(clear);
                }
                await UntilAsync(() => page.Grid.Selection.Count == 0 && page.Grid.IsKeyboardFocusWithin
                    && window.FocusManager?.GetFocusedElement() is ListBoxItem { DataContext: MediaLibraryTileRow { Index: 0 } });
                Require(host.GetTagQueue()!.Items.Select(item => item.Key).SequenceEqual(expected), "Clear must preserve the committed queue.");
                string queued = string.Join(", ", expected.Select(key => key.AssetId));
                Console.WriteLine($"SMOKE media selection queue {locale}: 760 DIP client, {F(centerWidth)} DIP selection row, {native?.Backend ?? "managed input"}, "
                    + $"inline={inlineQueue}, queued assets [{queued}] in grid order, Clear preserved the queue and returned focus to the first tile.");

                page.AddToTagQueue = _ => Task.FromResult(string.Empty);
                page.NameFilter.Text = string.Empty;
                page.NameFilter.FlushQuery();
                await page.PresentTask.WaitAsync(Deadline);
            }

            await NarrowSelectionQueueAsync();
            page.NameFilter.Debounce = originalDebounce;
            page.ApplyLayout(originalLayout, save: false);
            await SettleAsync();

            table.AddRange(sweepTable);
            Texts.SetLanguage("en");
            await UntilAsync(() => AutomationName(C<Control>(page, "MediaSort")) == Texts.T("media.sort.by"));

            // PKG-A evidence: selection counts are independent of window widths. The minimum
            // supported shell client width is 760 dip (MainWindow.axaml), not the 640-dip stress width.
            List<string> counterTable = new() { "language,width,count,actualCount,lines,gridX,gridY,gridWidth,gridHeight,gridDelta,clearText,accessibleName" };
            foreach (double width in new double[] { 760, 1099, 1100 })
            {
                await SetWindowWidthAsync(width);
                foreach (string code in new[] { "en", "de" })
                {
                    Texts.SetLanguage(code);
                    await Dispatcher.UIThread.InvokeAsync(page.UpdateLayout, DispatcherPriority.Background);
                    if (Math.Abs(window.ClientSize.Width - width) >= 0.5) await SetWindowWidthAsync(width);
                    Require(Math.Abs(window.ClientSize.Width - width) < 0.5, "Counter capture client width differs from requested dip width");
                    await SelectAsync(0);
                    Rect GridBounds() => new(gridCard.TranslatePoint(default, page)!.Value, gridCard.Bounds.Size);
                    Rect baseline = GridBounds();
                    foreach (int count in new[] { 1, 9, 10, 99, 100, 999, 1000, 1099, 1100 })
                    {
                        await SelectAsync(count);
                        string cell = code + "-counter-" + count + "-width-" + width;
                        Require(Math.Abs(window.ClientSize.Width - width) < 0.5, cell + ": the measured client width differs from the target.");
                        Require(page.Grid.Selection.Count == count, cell + ": selection fixture did not select the requested count");
                        RequireOneLine(cell, count.ToString(CultureInfo.InvariantCulture), baseline.Y);
                        Control[] visible = VisibleSelectionControls().ToArray();
                        int lines = visible.Select(child => Math.Round(child.TranslatePoint(new Point(0, child.Bounds.Height / 2), page)!.Value.Y)).Distinct().Count();
                        if (lines != 1) failures.Add(cell + ": actions and trailing state do not share one line");
                        Rect actual = GridBounds();
                        double delta = new[] { Math.Abs(actual.X - baseline.X), Math.Abs(actual.Y - baseline.Y), Math.Abs(actual.Width - baseline.Width), Math.Abs(actual.Height - baseline.Height) }.Max();
                        if (delta > 0.5) failures.Add(cell + ": grid bounds shifted from " + baseline + " to " + actual);
                        if (selectionCount.Text != ExpectedSelectionStatus(count))
                            failures.Add(cell + ": the selection count and size are not formatted for this language");
                        if (visible.Any(control => control.TranslatePoint(default, selectionRow) is not { } at || at.X < -0.5 || at.X + control.Bounds.Width > selectionRow.Bounds.Width + 0.5))
                            failures.Add(cell + ": selection controls overflow the available width");
                        counterTable.Add(string.Join(",", code, F(width), count, page.Grid.Selection.Count, lines, F(actual.X), F(actual.Y), F(actual.Width), F(actual.Height), F(delta), clear.Content, AutomationName(clear)));
                        if (captures != null && count is 1099 or 1100)
                            SaveRegion(page, Path.Combine(captures, cell + ".png"));
                    }
                }
            }
            if (captures != null) File.WriteAllLines(Path.Combine(captures, "counter-bounds.csv"), counterTable);
            Texts.SetLanguage("en");
            await SelectAsync(0);

            // (d): a data re-present with the grid scrolled deep and a tile selected.
            await SetWindowWidthAsync(1440);
            await AnchorAcrossRefreshAsync(page, captures, failures, ratings => userData = new(null, [], ratings), () => Directory.Move(hiddenThread, shownThread), SettleAsync);

            if (captures != null)
            {
                File.WriteAllText(Path.Combine(captures, "bounds.csv"), "cell,state,row,level,searchX,searchRight,filtersX,filtersRight,sortLeft,sortRight,gap,buttonsX\n"
                    + string.Join("\n", table) + "\n");
                File.WriteAllText(Path.Combine(captures, "failures.txt"), string.Join("\n", failures) + "\n");
            }
            Require(failures.Count == 0, "Media header/grid stability: " + failures.Count + " failure(s):\n" + string.Join("\n", failures.Take(40)));
            Console.WriteLine("SMOKE media header stability [12 languages]: search, filters and order keep their bounds with nothing, 1 and 12 selected and while the index is built; the filters keep >= "
                + ActionToolBarPanel.ItemGap + " dip from Sort on the same line; the selection buttons keep their x with the building reason; a data re-present keeps the scroll anchor, the selected tile's place and its shown thumbnails.");
        }
        finally
        {
            if (holding) { holding = false; hold.TrySetResult(); }
            Texts.SetLanguage(language);
            page.EndLifetime();
            window.Close();
        }
    }

    private static bool SamePlacement(double before, double after) =>
        double.IsNaN(before) ? double.IsNaN(after) : Same(before, after);

    // The region as the window draws it (its background included): the whole window is rendered, then the region's pixels are copied out.
    private static void SaveRegion(Control region, string path)
    {
        if (TopLevel.GetTopLevel(region) is not Window window) return;
        double scale = window.RenderScaling;
        Vector dpi = new(96 * scale, 96 * scale);
        using RenderTargetBitmap full = new(PixelSize.FromSize(window.ClientSize, scale), dpi);
        full.Render(window);
        Point origin = region.TranslatePoint(default, window) ?? default;
        PixelRect rect = PixelRect.FromRect(new Rect(origin, region.Bounds.Size), scale).Intersect(new PixelRect(full.PixelSize));
        if (rect.Width <= 0 || rect.Height <= 0) return;
        using WriteableBitmap crop = new(rect.Size, dpi, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        using (Avalonia.Platform.ILockedFramebuffer buffer = crop.Lock())
            full.CopyPixels(rect, buffer.Address, buffer.RowBytes * rect.Height, buffer.RowBytes);
        crop.Save(path);
    }

    private static string? AutomationName(Control control) => Avalonia.Automation.AutomationProperties.GetName(control);

    private static bool Same(double a, double b) => Math.Abs(a - b) <= 0.5;

    private static string F(double value) => double.IsNaN(value) ? "-" : value.ToString("0.#", CultureInfo.InvariantCulture);

    private static async Task AnchorAcrossRefreshAsync(MediaPage page, string? captures, List<string> failures,
        Action<IReadOnlyList<MediaRatingEntry>> setRatings, Action revealLaterThread, Func<Task> settle)
    {
        ListBox grid = page.Grid;
        MediaTilePanel panel = grid.GetVisualDescendants().OfType<MediaTilePanel>().First();
        string loading = Texts.T("archive.loadingThumbnail");
        // The realized tiles that stand in the grid's visible area (Ursa keeps a buffer of realized rows above and below it).
        IEnumerable<(ListBoxItem Item, MediaLibraryTileRow Row)> Realized() => grid.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(item => item.IsEffectivelyVisible && item.DataContext is MediaLibraryTileRow && item.TranslatePoint(default, grid) is { } at
                && at.Y + item.Bounds.Height > 0 && at.Y < grid.Bounds.Height)
            .Select(item => (item, (MediaLibraryTileRow)item.DataContext!));
        bool ShowsLoading(ListBoxItem item) => item.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == loading);
        bool Cached(MediaLibraryTile tile)
        {
            if (MediaTileThumbnails.TryGetCached(tile) is not { } bitmap) return false;
            MediaTileThumbnails.Release(bitmap);
            return true;
        }
        Point? OnScreen(int index) => index >= 0 && grid.ContainerFromIndex(index) is Control { IsVisible: true } container ? container.TranslatePoint(default, grid) : null;
        int IndexOf(MediaLibraryTileKey key) => Enumerable.Range(0, page.Tiles.Count).FirstOrDefault(index => MediaLibraryTileKey.Of(page.Tiles[index]) == key, -1);
        string P(Point? point) => point is { } value ? F(value.X) + "/" + F(value.Y) : "none";
        void Capture(string name)
        {
            if (captures == null) return;
            page.UpdateLayout();
            SaveRegion(page, Path.Combine(captures, name + ".png"));
        }

        // reordered: the refresh moves tiles (a rating under the rating order, new tiles in front); then only the selected tile's line (on screen)
        // or the former top tile's line (selection out of view) must stay where it was, not the anchor's position number.
        async Task CheckAsync(string label, bool selectedOnScreen, bool reordered, Func<Task> refresh)
        {
            grid.Selection.Clear();
            await settle();
            panel.RestoreAnchor(60, 0); // deep in the grid
            await settle();
            (int Index, double Offset) before = panel.CaptureAnchor() ?? throw new InvalidOperationException("No anchor after scrolling.");
            int columns = panel.Columns;
            // On screen: the last tile of the second visible line (a shift by one tile wraps it into the next line); otherwise a tile far above the view.
            int selected = selectedOnScreen ? before.Index + 2 * columns - 1 : 2;
            grid.Selection.Select(selected);
            await settle();
            panel.RestoreAnchor(before.Index, before.Offset); // the ListBox scrolls to a new selection; put the view back where it was
            await settle();
            before = panel.CaptureAnchor()!.Value;
            MediaLibraryTileKey selectedKey = MediaLibraryTileKey.Of(page.Tiles[selected]), topKey = MediaLibraryTileKey.Of(page.Tiles[before.Index]);
            Point? selectedAt = OnScreen(selected), topAt = OnScreen(before.Index);
            await UntilAsync(() => Realized().All(item => !ShowsLoading(item.Item)));
            Capture("grid-" + label + "-before");
            // Taken before the refresh: a load that is still running may store its preview in the cache from its own thread meanwhile.
            HashSet<MediaLibraryTileKey> cachedBefore = page.Tiles.Where(Cached).Select(MediaLibraryTileKey.Of).ToHashSet();
            await refresh();
            // Right after the swap (same dispatcher turn, after layout): no cached preview may show the loading placeholder.
            page.UpdateLayout();
            string[] flashing = Realized().Where(item => ShowsLoading(item.Item) && cachedBefore.Contains(MediaLibraryTileKey.Of(item.Row.Tile)))
                .Select(item => (item.Row.Name ?? "?") + "@" + P(item.Item.TranslatePoint(default, grid))).ToArray();
            if (flashing.Length > 0)
                failures.Add("(d) " + label + ": " + flashing.Length + " realized tile(s) with a cached preview show the loading placeholder after the re-present: " + string.Join(", ", flashing.Take(6)));
            await settle();
            Capture("grid-" + label + "-after");
            (int Index, double Offset)? after = panel.CaptureAnchor();
            int now = IndexOf(selectedKey), top = IndexOf(topKey);
            if (!reordered && (after is not { } kept || kept.Index != before.Index || Math.Abs(kept.Offset - before.Offset) > 0.5))
                failures.Add("(d) " + label + ": the scroll anchor moved from " + before.Index + "/" + F(before.Offset) + " to " + (after is { } a ? a.Index + "/" + F(a.Offset) : "none"));
            if (now < 0 || !grid.Selection.SelectedIndexes.Contains(now) || grid.Selection.Count != 1)
                failures.Add("(d) " + label + ": the selected tile must stay selected (now at " + now + ", selected " + string.Join(",", grid.Selection.SelectedIndexes) + ").");
            else if (selectedOnScreen && (OnScreen(now) is not { } at || selectedAt is not { } was || Math.Abs(at.Y - was.Y) > 0.5 || (!reordered && Math.Abs(at.X - was.X) > 0.5)))
                failures.Add("(d) " + label + ": the selected tile moved on screen from " + P(selectedAt) + " to " + P(OnScreen(now)));
            if (!selectedOnScreen && (OnScreen(top) is not { } line || topAt is not { } wasTop || Math.Abs(line.Y - wasTop.Y) > 0.5))
                failures.Add("(d) " + label + ": the tile at the top of the view moved from " + P(topAt) + " to " + P(OnScreen(top)) + " (index " + before.Index + " -> " + top + ")");
        }

        // Own state changed (a favorite, a tag elsewhere): the page re-reads it and presents again (PF-05); nothing moves.
        await CheckAsync("userdata", selectedOnScreen: true, reordered: false, () => { setRatings([]); page.RefreshUserData(); return Task.CompletedTask; });
        // The index was rebuilt (every activation does it) without changes: with the selected tile out of view, and on screen.
        await CheckAsync("rebuild", selectedOnScreen: false, reordered: false, async () =>
        {
            await page.RebuildAsync().WaitAsync(Deadline);
            await page.PresentTask.WaitAsync(Deadline);
        });
        await CheckAsync("rebuild-selected", selectedOnScreen: true, reordered: false, async () =>
        {
            await page.RebuildAsync().WaitAsync(Deadline);
            await page.PresentTask.WaitAsync(Deadline);
        });
        // Under the rating order a new rating moves a tile from the end to the front: every tile after it shifts by one.
        ComboBox sort = C<ComboBox>(page, "MediaSort");
        sort.SelectedItem = sort.Items.OfType<MediaPage.SortChoice>().Single(choice => choice.Value == MediaLibrarySort.Rating);
        await page.PresentTask.WaitAsync(Deadline);
        await settle();
        await CheckAsync("rating", selectedOnScreen: true, reordered: true, () =>
        {
            MediaLibraryEntry last = page.Tiles[^1].Entry;
            setRatings([new MediaRatingEntry(MediaLibraryFilterEngine.AssetKey(last)!, 5)]);
            page.RefreshUserData();
            return page.PresentTask;
        });
        sort.SelectedItem = sort.Items.OfType<MediaPage.SortChoice>().Single(choice => choice.Value == MediaLibrarySort.Captured);
        await page.PresentTask.WaitAsync(Deadline);
        await settle();
        // The archive captured a newer thread since the last visit: the rebuilt index puts its 7 tiles in front of everything.
        await CheckAsync("rebuild-inserted", selectedOnScreen: false, reordered: true, async () =>
        {
            int count = page.Tiles.Count;
            revealLaterThread();
            await page.RebuildAsync().WaitAsync(Deadline);
            await page.PresentTask.WaitAsync(Deadline);
            if (page.Tiles.Count != count + 7) failures.Add("(d) rebuild-inserted: the fixture must add 7 tiles: " + count + " -> " + page.Tiles.Count);
        });
    }
}
