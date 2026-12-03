using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.DesktopSmoke;

internal static class DownloadsInspectorChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        await WorkViewCaptures.ResizeAsync(window, 1440, 920);
        DesktopThreadEntry first = SnapshotFixtures.Thread(980000001, ShowcaseData.Hero.Thread!, "Landscape sketchbook", 8, 8, board: "wg");
        DesktopThreadEntry second = SnapshotFixtures.Thread(980000002, "900000002", "Coastal light", 3, 3, board: "wg");
        first = first with { Snapshot = first.Snapshot with { Id = ShowcaseData.Hero } };
        second = second with { Snapshot = second.Snapshot with { Id = ShowcaseData.Hero with { Thread = "900000002" } } };
        await using (SyntheticShellRows synthetic = await SyntheticShellRows.CreateAsync(window, [first, second],
            [SnapshotFixtures.Board(980000003, "wg")]))
        {
            DataGrid threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
            threads.SelectedItem = synthetic.Threads[0];
            Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
            var tiles = window.FindControl<InspectorMediaGrid>("InspectorMediaGrid")!;
            if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            TabControl previews = window.FindControl<TabControl>("InspectorPreviewTabs")!;
            var openingMedia = window.FindControl<InspectorMediaGrid>("InspectorOpeningMedia")!;
            var recent = window.FindControl<ListBox>("InspectorRecentList")!;
            Require(previews.SelectedIndex == 0, "The Post tab was not the default.");
            await Program.WaitUntilAsync(() => recent.ItemCount == 7 && Loaded(openingMedia), Details);
            var openingPanel = (MediaTilePanel)openingMedia.ItemsPanelRoot!;
            Require(!openingPanel.FitSquareCells && openingPanel.Columns == 1
                && openingPanel.ItemHeight == openingPanel.ColumnWidth, "The opening post stopped using its fixed preview size.");
            var workspace = window.FindControl<Grid>("WorkspaceContentGrid")!;
            var splitter = window.FindControl<GridSplitter>("WorkspaceInspectorSplitter")!;
            Require(splitter.IsEffectivelyVisible && splitter.ResizeBehavior == GridResizeBehavior.PreviousAndNext
                && workspace.ColumnDefinitions[2].MinWidth == 288 && workspace.ColumnDefinitions[2].MaxWidth == 520,
                "The docked inspector splitter did not constrain the details column.");
            Require(window.FindControl<TextBlock>("InspectorPostSubject")!.Text == "Alpine light",
                "The opening post subject was not shown.");
            Require(tiles.ItemCount == 0, "The media tab was populated before being selected.");
            Require(((InspectorRecentPost)recent.Items[0]!).Id == "900000008", "The most recent reply was not first.");

            window.Hide();
            Require(!Loaded(openingMedia), "Hiding the window retained the opening post bitmap.");
            window.Show();
            await Program.WaitUntilAsync(() => Loaded(openingMedia), Details);
            await CaptureThemesAsync(window, "post");

            ReaderBodyTextBlock body = window.FindControl<ReaderBodyTextBlock>("InspectorPostText")!;
            ReaderBodyDocument document = body.Document!;
            body.Expanded = true;
            object? posts = recent.ItemsSource;
            await synthetic.UpdateAsync(first with { Snapshot = first.Snapshot with { CompletedMedia = 7 } });
            Require(body.Expanded && ReferenceEquals(document, body.Document) && ReferenceEquals(posts, recent.ItemsSource),
                "A media completion replaced or folded the post projection.");
            window.ArchivePage.ReaderView.HideMedia = true;
            Require(!openingMedia.IsVisible && openingMedia.ItemCount == 0 && body.Expanded && ReferenceEquals(document, body.Document),
                "Hiding reader media did not retire only the opening thumbnail.");
            window.ArchivePage.ReaderView.HideMedia = false;
            await Program.WaitUntilAsync(() => Loaded(openingMedia), Details);
            body.Expanded = false;

            ContentControl gallery = window.FindControl<ContentControl>("GalleryHost")!;
            openingMedia.SelectedIndex = 0;
            ListBoxItem openingTile = (ListBoxItem)openingMedia.ContainerFromIndex(0)!;
            openingTile.Focus();
            Press(openingTile, Key.Enter);
            await Program.WaitUntilAsync(() => gallery.IsVisible
                && gallery.Content is GalleryViewer { CurrentEntry.Post.PostId: "900000001" }, Details);
            Require(((GalleryViewer)gallery.Content!).Filmstrip.Count == 8, "The opening thumbnail did not open the full thread gallery.");
            CloseGallery((GalleryViewer)gallery.Content!);
            await Program.WaitUntilAsync(() => !gallery.IsVisible && openingTile.IsFocused && Loaded(openingMedia), Details);

            ContentControl reader = window.FindControl<ContentControl>("ReaderHost")!;
            await Program.WaitUntilAsync(() => recent.ContainerFromIndex(1) != null, Details);
            recent.SelectedIndex = 1;
            Control reply = recent.ContainerFromIndex(1)!;
            reply.Focus();
            Press(reply, Key.Enter);
            ListBox readerPosts = window.ArchivePage.FindControl<ListBox>("ArchivePosts")!;
            await Program.WaitUntilAsync(() => reader.IsVisible
                && readerPosts.SelectedItem is ArchivePostRow { Id: "900000007" }, Details);
            Press(window.FocusManager?.GetFocusedElement() as Control ?? readerPosts, Key.Escape);
            await Program.WaitUntilAsync(() => !reader.IsVisible && reply.IsFocused, Details);

            TabItem postTab = window.FindControl<TabItem>("InspectorPostTab")!;
            postTab.Focus();
            Press(postTab, Key.Right);
            Require(previews.SelectedIndex == 1 && window.FindControl<TabItem>("InspectorMediaTab")!.IsFocused,
                "The preview tabs did not support arrow navigation.");
            await Program.WaitUntilAsync(() => tiles.ItemCount == 8 && Loaded(tiles)
                && window.SessionHost.Config.GetLayoutProfile(window.SessionHost.Config.WorkspaceMode).InspectorShowsMedia, Details);
            Require(window.FindControl<Border>("InspectorFooter")!.IsEffectivelyVisible, "The fixed inspector footer was hidden.");
            ColumnDefinition detailsColumn = workspace.ColumnDefinitions[2];
            GridLength originalWidth = detailsColumn.Width;
            double originalIncrement = splitter.KeyboardIncrement;
            splitter.Focus();
            try
            {
                splitter.KeyboardIncrement = 500;
                Press(splitter, Key.Left);
                window.UpdateLayout();
                Require(Math.Abs(detailsColumn.ActualWidth - 520) < 1, "Left arrow did not widen details to the dock maximum.");
                Press(splitter, Key.Right);
                window.UpdateLayout();
                Require(Math.Abs(detailsColumn.ActualWidth - 288) < 1, "Right arrow did not narrow details to the dock minimum.");
            }
            finally
            {
                splitter.KeyboardIncrement = originalIncrement;
                detailsColumn.Width = originalWidth;
                window.UpdateLayout();
            }
            await CaptureThemesAsync(window, "media");

            Image initial = tiles.GetVisualDescendants().OfType<Image>().First(image => image.Source is Bitmap);
            var cachedPreview = initial.Source;
            await synthetic.UpdateAsync(first with { Snapshot = first.Snapshot with { Downloads = new(4, 1) } });
            Require(ReferenceEquals(initial.Source, cachedPreview), "A progress-only projection discarded a visible thumbnail.");

            Button sizing = window.FindControl<Button>("InspectorMediaSettings")!;
            sizing.Flyout!.ShowAt(sizing);
            window.FindControl<SettingsNumberInput>("InspectorPostCount")!.Value = Config.InspectorPostLimitMinimum;
            window.FindControl<SettingsNumberInput>("InspectorTileCount")!.Value = Config.InspectorTileCountMinimum;
            window.FindControl<SettingsNumberInput>("InspectorTileSize")!.Value = 88;
            SmokeActionClick.Execute(window.FindControl<Button>("InspectorMediaApply")!);
            await Program.WaitUntilAsync(() => !sizing.Flyout.IsOpen && tiles.ItemCount == Config.InspectorTileCountMinimum && Loaded(tiles), Details);
            Require(window.SessionHost.Config.InspectorTileSize == 88, "Changing tile size did not save the preference.");
            Require(window.SessionHost.Config.InspectorPostLimit == Config.InspectorPostLimitMinimum,
                "The recent post limit was not saved.");

            // The second tile must open its own occurrence and keep the full gallery sequence.
            tiles.SelectedIndex = 0;
            ListBoxItem firstTile = (ListBoxItem)tiles.ContainerFromIndex(0)!;
            firstTile.Focus();
            Press(firstTile, Key.End);
            await Program.WaitUntilAsync(() => tiles.ContainerFromIndex(tiles.ItemCount - 1)?.IsFocused == true, Details);
            Press((ListBoxItem)tiles.ContainerFromIndex(tiles.ItemCount - 1)!, Key.Home);
            await Program.WaitUntilAsync(() => tiles.ContainerFromIndex(0)?.IsFocused == true, Details);
            Press((ListBoxItem)tiles.ContainerFromIndex(0)!, Key.Right);
            await Program.WaitUntilAsync(() => tiles.SelectedIndex == 1 && tiles.ContainerFromIndex(1)?.IsFocused == true, Details);
            ListBoxItem tile = (ListBoxItem)tiles.ContainerFromIndex(1)!;
            var entry = (GalleryEntry)tiles.SelectedItem!;
            Require(AutomationProperties.GetName(tile)?.Contains(entry.Asset.OriginalFileName!, StringComparison.Ordinal) == true,
                "The tile lacked a file-specific accessible name.");
            Require(Math.Abs(tile.Bounds.Width - tile.Bounds.Height) < 1, "The preview cells were not square.");
            tile.Focus();
            Press(tile, Key.Enter);
            await Program.WaitUntilAsync(() => gallery.IsVisible && gallery.Content is GalleryViewer
                && gallery.GetVisualDescendants().OfType<Image>().Any(image => image.Name == "GalleryImage" && image.Source is Bitmap));
            var viewer = (GalleryViewer)gallery.Content!;
            Require(viewer.CurrentEntry?.EntryKey == entry.EntryKey, "Enter opened the gallery at the wrong occurrence.");
            Require(viewer.Filmstrip.Count == 8, "The preview tile limit truncated the gallery sequence.");
            Require(!Loaded(tiles), "Covered inspector tiles continued holding bitmaps.");
            CloseGallery(viewer);
            await Program.WaitUntilAsync(() => !gallery.IsVisible && tile.IsFocused && Loaded(tiles), Details);

            threads.SelectedItem = synthetic.Threads[1];
            await Program.WaitUntilAsync(() => tiles.ItemCount == 3 && Loaded(tiles), Details);
            Require(tiles.Items.Cast<GalleryEntry>().All(value => value.Key.Thread == second.Snapshot.Id),
                "A thumbnail from the previous selection survived a new selection.");

            TabControl downloadTabs = window.FindControl<TabControl>("DownloadsTabs")!;
            downloadTabs.SelectedIndex = 1;
            window.FindControl<DataGrid>("BoardsDataGrid")!.SelectedItem = synthetic.Boards[0];
            previews.SelectedIndex = 0;
            await Program.WaitUntilAsync(() => window.FindControl<TextBlock>("InspectorPostNotice")!.Text == Texts.T("detail.boardPreview")
                && recent.ItemCount == 0 && tiles.ItemCount == 0, Details);
            downloadTabs.SelectedIndex = 0;
            threads.SelectedItem = synthetic.Threads[0];
            await Program.WaitUntilAsync(() => recent.ItemCount == Config.InspectorPostLimitMinimum, Details);
            previews.SelectedIndex = 1;
            await Program.WaitUntilAsync(() => tiles.ItemCount == Config.InspectorTileCountMinimum && Loaded(tiles), Details);

            await WorkViewCaptures.ResizeAsync(window, 960, 710);
            if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            await Program.WaitUntilAsync(() => inspector.IsVisible && !tiles.IsEffectivelyVisible);
            Require(!splitter.IsEffectivelyVisible && Grid.GetColumn(inspector) == 0
                && workspace.ColumnDefinitions[2].ActualWidth == 0, "Compact inspector did not overlay the list.");
            Program.CaptureWindow(window, "smoke-downloads-inspector-compact.png");
            SmokeActionClick.Execute(window.FindControl<Button>("InspectorCloseButton")!);
            await Program.WaitUntilAsync(() => !inspector.IsVisible && tiles.ItemCount == 0);

            string Details() => $"items={tiles.ItemCount}; visible={tiles.IsEffectivelyVisible}; inspector={inspector.Bounds}; "
                + $"grid={tiles.Bounds}; notice={window.FindControl<TextBlock>("InspectorMediaNotice")!.Text}; "
                + $"posts={recent.ItemCount}; postNotice={window.FindControl<TextBlock>("InspectorPostNotice")!.Text}";
        }

        await MediaRetryChecks.RunAsync(window);
        Console.WriteLine("SMOKE downloads inspector: opening post, recent replies, keyboard tabs, exact reader and gallery targets, board state, cached previews and compact layout.");
    }

    private static async Task CaptureThemesAsync(MainWindow window, string tab)
    {
        string originalTheme = window.SessionHost.Config.Theme;
        foreach (string theme in new[] { "Light", "Dark" })
        {
            await WorkViewCaptures.SetThemeAsync(window, theme);
            ThemeVariant variant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
            await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant);
            await WorkViewCaptures.SettleAsync(window, "downloads");
            Program.CaptureWindow(window, $"smoke-downloads-inspector-{tab}-{theme.ToLowerInvariant()}.png");
        }
        await WorkViewCaptures.SetThemeAsync(window, originalTheme);
    }

    private static void Press(Control control, Key key) =>
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = control });

    private static void CloseGallery(GalleryViewer gallery) =>
        SmokeActionClick.Execute(gallery.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryClose"));

    private static bool Loaded(InspectorMediaGrid grid) =>
        grid.GetVisualDescendants().OfType<Image>().Any(image => image.Source is Bitmap);

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }
}
