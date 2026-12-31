using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

internal static partial class MediaPageChecks
{
    // Runs from the real media-page scenario. MEOWCHAN_MEDIA_SIZE_OVERVIEW_ONLY runs just this journey.
    private static async Task SizeOverviewAsync(MainWindow owner)
    {
        string language = Texts.Language;
        string profile = TemporaryWorkspacePaths.CreateDirectory("media-size-overview-");
        string folder = TemporaryWorkspacePaths.CreateDirectory("media-size-folder-");
        string? nativeCaptures = Environment.GetEnvironmentVariable("MEOWCHAN_MEDIA_SIZE_QA_DIR");
        new Config { FolderSourceBackgroundHashing = false }.SaveConfig(profile);
        await SeedReturnAsync(profile, sizeOverview: true);
        byte[] bmp = Convert.FromHexString("424D3A00000000000000360000002800000001000000010000000100180000000000040000000000000000000000000000000000000000000000");
        await File.WriteAllBytesAsync(Path.Combine(folder, "external.bmp"), bmp);
        File.Copy(FixturePath("tests/MeowChan.PluginFilters.Tests/Fixtures/portrait.jpg"), Path.Combine(folder, "external.jpg"));
        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(Deadline);
        try
        {
            await host.AddFolderSourceAsync(folder, "Size fixture", includeSubfolders: false).WaitAsync(Deadline);
            await UntilAsync(() => host.ListFolderSources() is [{ Scanning: false, Counts.Files: 2 }]);
            MediaPage page = new(host.OpenArchiveReaderAsync)
            {
                ReadFolderSources = host.ReadFolderSources,
                ReadUserData = () => UserData(host)
            };
            Window window = new() { Width = 760, Height = 560, Content = page, ShowInTaskbar = false };
            try
            {
                window.Show(owner);
                page.IsAvailable = true;
                page.RestoreSort(MediaLibrarySort.Name, MediaLibrarySortDirection.Reversed);
                await page.ActivateAsync().WaitAsync(Deadline);
                await page.PresentTask.WaitAsync(Deadline);
                page.ApplyLayout(page.PageLayout with { TileSize = MediaTileSize.Large }, save: false);
                using MediaNativeInput? input = string.IsNullOrEmpty(nativeCaptures) ? null : new MediaNativeInput(window);
                await CheckSizeOverviewAsync(window, page, input, nativeCaptures);
            }
            finally
            {
                page.EndLifetime();
                window.Close();
            }
        }
        finally { Texts.SetLanguage(language); }
    }

    private static async Task CheckSizeOverviewAsync(Window window, MediaPage page, MediaNativeInput? input, string? nativeCaptures)
    {
        const int archivedTiles = ReturnThreads + 3;
        const int allTiles = archivedTiles + 2;
        const int allOccurrences = allTiles + 1; // One tile covers the two dup-* occurrences.
        decimal archivedBytes = Enumerable.Range(600, ReturnThreads)
            .Sum(id => (decimal)BytesOf("r-" + id.ToString(CultureInfo.InvariantCulture) + ".png").Length)
            + BytesOf("loose-r.png").Length + BytesOf("dup-700.png").Length;

        Require(page.Tiles.Count == allTiles, $"Size fixture must have {allTiles} tiles, found {page.Tiles.Count}.");
        await UntilAsync(() => page.Grid.GetRealizedContainers().Any() && page.Grid.GetRealizedContainers().Count() < allTiles);
        Button more = C<Button>(page, "MediaMore");
        page.Grid.SelectedIndex = 0;
        MediaLibraryTileKey selected = MediaLibraryTileKey.Of(page.SelectedTiles.Single());

        async Task<MediaSizeOverviewWindow> OpenAsync()
        {
            MenuFlyout menu = (MenuFlyout)more.Flyout!;
            if (input == null) menu.ShowAt(more);
            else await input.ClickButtonAsync(more);
            MenuItem entry = menu.Items.OfType<MenuItem>().Single(item => item.Name == "MediaFormatsAndSizes");
            await UntilAsync(() => menu.IsOpen && entry.IsEffectivelyVisible && entry.Bounds.Width > 0);
            if (input == null)
            {
                SmokeActionClick.Execute(entry);
                menu.Hide();
            }
            else await input.ClickAsync(entry);
            await UntilAsync(() => page.SizeOverviewWindow is { IsVisible: true, Overview: not null });
            return page.SizeOverviewWindow!;
        }

        Texts.SetLanguage("en");
        MediaSizeOverviewWindow dialog = await OpenAsync();
        MediaLibrarySizeOverview overview = dialog.Overview!;
        Require(overview.Totals.Occurrences == allOccurrences && overview.Totals.KnownContents == archivedTiles - 1
            && overview.Totals.LogicalBytes == archivedBytes
            && overview.Totals.MissingOccurrences == 0 && overview.Totals.PreviewOnlyOccurrences == 1
            && overview.Totals.ExternalOccurrences == 2 && overview.Totals.UnknownHashOccurrences == 2,
            "The overview must count every matching occurrence, despite the single selection and smaller viewport: " + overview.Totals);
        Require(overview.Formats.Any(row => row.Key.Extension == "bmp") && overview.Formats.Any(row => row.Key.Extension == "jpg")
            && overview.Formats.Any(row => row.Key.Extension == "png") && overview.Formats.Any(row => row.Key.Kind == MediaLibrarySizeFormatKind.Mixed),
            "The projection lost a filename format or the cross-format SHA aliases.");
        ListBox largest = C<ListBox>(dialog, "MediaSizeLargest");
        ComboBox format = C<ComboBox>(dialog, "MediaSizeFormat");
        await UntilAsync(() => format.SelectedIndex == 0 && largest.ItemCount == 10);
        Require(overview.Largest().Count == largest.ItemCount, "All formats must show ten ranked rows.");
        Require(page.Sort == MediaLibrarySort.Name && page.SortDirection == MediaLibrarySortDirection.Reversed,
            "The library must start in reverse name order for the format isolation check.");
        Require(!string.IsNullOrWhiteSpace(C<TextBlock>(dialog, "MediaSizeTotals").Text), "The matching totals must be visible.");

        // The size step's allowed minimum is the most constrained rendering of this same window.
        Size normalSize = dialog.ClientSize;
        ScrollViewer body = C<ScrollViewer>(dialog, DialogFrame.BodyName);
        Require(body.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled, "Only the ranked list should scroll at normal size.");
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        await UntilAsync(() => Math.Abs(dialog.ClientSize.Width - dialog.MinWidth) < 1
            && Math.Abs(dialog.ClientSize.Height - dialog.MinHeight) < 1);
        await RevealSizeControlAsync(dialog, format);

        int jpgIndex = Array.FindIndex(overview.Formats.ToArray(), row => row.Key.Extension == "jpg") + 1;
        await ChooseFormatAsync(dialog, format, jpgIndex, input);
        await UntilAsync(() => largest.ItemCount == 2);
        TextBlock details = C<TextBlock>(dialog, "MediaSizeDetails");
        largest.SelectedIndex = 0;
        await UntilAsync(() => details.Text?.Contains("external.jpg", StringComparison.Ordinal) == true);
        largest.SelectedIndex = 1;
        await UntilAsync(() => details.Text?.Contains("dup-701.jpg", StringComparison.Ordinal) == true);
        await RevealSizeControlAsync(dialog, details);
        Require(body.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && body.Offset.Y > 0,
            "The complete details must be reachable by scrolling the minimum-size window.");
        object? selectedRow = largest.SelectedItem;
        string? detailText = details.Text;
        Require(page.Sort == MediaLibrarySort.Name && page.SortDirection == MediaLibrarySortDirection.Reversed,
            "Changing the overview's format changed the library sort or direction.");
        Console.WriteLine("SMOKE media-size drilldown " + JsonSerializer.Serialize(new
        {
            format = "jpg", selectedIndex = format.SelectedIndex, client = dialog.ClientSize.ToString(),
            rankedRows = largest.Items.Select(item => item?.ToString()).ToArray(),
            first = "external.jpg", second = "dup-701.jpg"
        }));
        dialog.Width = normalSize.Width;
        dialog.Height = normalSize.Height;
        await UntilAsync(() => Same(dialog.ClientSize.Width, normalSize.Width) && Same(dialog.ClientSize.Height, normalSize.Height)
            && body.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled && body.Offset.Y == 0);
        Require(format.SelectedIndex == jpgIndex && largest.SelectedIndex == 1
            && Equals(largest.SelectedItem, selectedRow) && details.Text == detailText,
            "Resizing the dialog changed its selected format, ranked row or file details.");
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        await UntilAsync(() => Same(dialog.ClientSize.Width, dialog.MinWidth) && Same(dialog.ClientSize.Height, dialog.MinHeight));
        await RevealSizeControlAsync(dialog, format);
        await ChooseFormatAsync(dialog, format, index: 0, input);
        await UntilAsync(() => largest.ItemCount == 10);
        await CloseSizeOverviewAsync(page, dialog, input);
        Require(MediaLibraryTileKey.Of(page.SelectedTiles.Single()) == selected,
            "Returning from the overview must preserve the prior grid selection.");

        page.Grid.Selection.SelectAll();
        Require(page.SelectedTiles.Count == allTiles, "The fixture must select all tiles for the scope comparison.");
        dialog = await OpenAsync();
        Require(Equals(dialog.Overview!.Totals, overview.Totals), "Selecting all tiles changed the matches-only totals.");
        page.NameFilter.Text = "r-6";
        page.NameFilter.FlushQuery();
        await UntilAsync(() => dialog.Overview?.Totals.Occurrences == ReturnThreads);
        Require(page.Grid.GetRealizedContainers().Count() < ReturnThreads
            && dialog.Overview!.Totals.KnownContents == ReturnThreads,
            "The live name filter must count matches beyond the realized tiles.");
        page.ShowOnlyThread(new ResourceId("media-fixture", "g", "700"), string.Empty);
        await UntilAsync(() => dialog.Overview?.Totals.Occurrences == 1);
        MediaLibrarySizeOverview one = dialog.Overview!;
        MediaLibraryTile tile = page.Tiles.Single();
        Require(tile.Occurrences.Count == 2 && one.Totals.KnownContents == 1
            && one.Formats.Single().Key.Extension == "png" && one.Largest().Single().Representative.Name == "dup-700.png",
            "A filter matching one SHA alias included the hidden occurrence or its extension.");
        page.ResetFilters();
        await UntilAsync(() => dialog.Overview?.Totals.Occurrences == allOccurrences);

        // A held background result leaves stale rows in the grid, but those rows must not reach the overview.
        int pendingRun = page.PresentRunCount + 1;
        HeldPresents held = new();
        page.BackgroundPresentEntries = 0;
        page.PresentGate = held.Gate;
        try
        {
            Require(page.AddFilterTerm(MediaFilterTerm.Type(MediaLibraryKindFilter.Video)) == null, "Video filter setup failed.");
            await held.Reached(pendingRun);
            Require(page.Tiles.Count == allTiles && dialog.Overview == null,
                "The overview exposed prior matches while their replacement was pending.");
        }
        finally
        {
            held.ReleaseEverything();
            page.PresentGate = null;
        }
        await page.PresentTask.WaitAsync(Deadline);
        await UntilAsync(() => dialog.Overview?.Totals.Occurrences == 0);
        Require(C<ListBox>(dialog, "MediaSizeLargest").ItemCount == 0, "An empty filter retained the previous largest rows.");
        page.ResetFilters();
        await UntilAsync(() => dialog.Overview?.Totals.Occurrences == allOccurrences);
        await CloseSizeOverviewAsync(page, dialog, input);

        foreach (string code in new[] { "en", "de" })
        foreach (int width in new[] { 760, 1440 })
        {
            Texts.SetLanguage(code);
            window.Width = width;
            await UntilAsync(() => Math.Abs(window.Bounds.Width - width) < 1);
            dialog = await OpenAsync();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await CaptureSizeOverviewAsync(window, dialog, page, code, width, nativeCaptures);
            await CloseSizeOverviewAsync(page, dialog, input);
        }
        Console.WriteLine($"SMOKE media size overview: tiles={allTiles}; occurrences={allOccurrences}; known={archivedTiles - 1}; bytes={archivedBytes}; previews=1; external=2; aliasScope=1; largest=10; input={input?.Backend ?? "managed"}.");
    }

    private static Task RevealSizeControlAsync(MediaSizeOverviewWindow dialog, Control target)
    {
        ScrollViewer viewport = C<ScrollViewer>(dialog, DialogFrame.BodyName);
        return UntilAsync(() =>
        {
            target.BringIntoView();
            dialog.UpdateLayout();
            return target.IsEffectivelyVisible && target.Bounds.Width > 0 && target.Bounds.Height > 0
                && target.TranslatePoint(default, viewport) is { } origin
                && origin.X >= -1 && origin.Y >= -1
                && origin.X + target.Bounds.Width <= viewport.Viewport.Width + 1
                && origin.Y + target.Bounds.Height <= viewport.Viewport.Height + 1;
        });
    }

    private static async Task ChooseFormatAsync(MediaSizeOverviewWindow dialog, ComboBox format, int index, MediaNativeInput? input)
    {
        if (input == null) format.SelectedIndex = index;
        else
        {
            // Use the popup and the native selection keys in the isolated QA run.
            using MediaNativeInput dialogInput = new(dialog);
            int move = index - format.SelectedIndex;
            await dialogInput.ClickAsync(format);
            await UntilAsync(() => format.IsDropDownOpen);
            for (int step = 0; step < Math.Abs(move); step++)
                await dialogInput.KeyAsync(move < 0 ? MediaNativeInput.Up : MediaNativeInput.Down);
            await dialogInput.KeyAsync(MediaNativeInput.Enter);
        }
        await UntilAsync(() => !format.IsDropDownOpen && format.SelectedIndex == index);
    }

    private static async Task CloseSizeOverviewAsync(MediaPage page, MediaSizeOverviewWindow dialog, MediaNativeInput? input)
    {
        if (input == null)
        {
            KeyEventArgs escape = new() { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent };
            dialog.RaiseEvent(escape);
            Require(escape.Handled, "The size overview must handle Escape.");
        }
        else
        {
            using MediaNativeInput dialogInput = new(dialog);
            await dialogInput.KeyAsync(MediaNativeInput.Escape);
        }
        await UntilAsync(() => page.SizeOverviewWindow == null && !dialog.IsVisible);
    }

    private static async Task CaptureSizeOverviewAsync(Window owner, MediaSizeOverviewWindow dialog, MediaPage page,
        string language, int width, string? nativeCaptures)
    {
        string label = $"media-size-{language}-{width}";
        if (string.IsNullOrEmpty(nativeCaptures))
        {
            Program.CaptureWindow(dialog, "smoke-" + label + ".png");
            return;
        }
        MediaLibrarySizeOverview overview = dialog.Overview!;
        Console.WriteLine("SMOKE media-size evidence " + JsonSerializer.Serialize(new
        {
            label, actualLanguage = Texts.Language, dialogTitle = dialog.Title,
            ownerClientWidth = owner.ClientSize.Width, dialogClientWidth = dialog.ClientSize.Width,
            renderScaling = dialog.RenderScaling, selectedTiles = page.SelectedTiles.Count,
            formatIndex = C<ComboBox>(dialog, "MediaSizeFormat").SelectedIndex,
            formatDropDownOpen = C<ComboBox>(dialog, "MediaSizeFormat").IsDropDownOpen,
            overview.Totals, overview.Formats, Largest = overview.Largest().Select(row => new
            {
                row.Sha256, row.LogicalBytes, row.Occurrences, row.Formats, Name = row.Representative.Name,
                Thread = row.Representative.Thread.Thread
            })
        }));
        long windowId = dialog.TryGetPlatformHandle()?.Handle.ToInt64() ?? 0;
        Require(windowId != 0, "Native size capture needs a mapped window.");
        Console.WriteLine($"SMOKE media-size checkpoint {label} {windowId.ToString(CultureInfo.InvariantCulture)}");
        Console.Out.Flush();
        string ack = Path.Combine(nativeCaptures, label + ".ack");
        await UntilAsync(() => File.Exists(ack));
    }
}
