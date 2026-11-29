using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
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
        await using (SyntheticShellRows synthetic = await SyntheticShellRows.CreateAsync(window, [first, second]))
        {
            DataGrid threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
            threads.SelectedItem = synthetic.Threads[0];
            Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
            var tiles = window.FindControl<InspectorMediaGrid>("InspectorMediaGrid")!;
            if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            await Program.WaitUntilAsync(() => tiles.ItemCount == 8 && Loaded(tiles), Details);
            Require(window.FindControl<Border>("InspectorFooter")!.IsEffectivelyVisible, "The fixed inspector footer was hidden.");
            Program.CaptureWindow(window, "smoke-downloads-inspector-grid.png");

            Image initial = tiles.GetVisualDescendants().OfType<Image>().First(image => image.Source is Bitmap);
            var cachedPreview = initial.Source;
            await synthetic.UpdateAsync(first with { Snapshot = first.Snapshot with { Downloads = new(4, 1) } });
            Require(ReferenceEquals(initial.Source, cachedPreview), "A progress-only projection discarded a visible thumbnail.");

            Button sizing = window.FindControl<Button>("InspectorMediaSettings")!;
            sizing.Flyout!.ShowAt(sizing);
            window.FindControl<SettingsNumberInput>("InspectorTileCount")!.Value = Config.InspectorTileCountMinimum;
            window.FindControl<SettingsNumberInput>("InspectorTileSize")!.Value = 88;
            SmokeActionClick.Execute(window.FindControl<Button>("InspectorMediaApply")!);
            await Program.WaitUntilAsync(() => !sizing.Flyout.IsOpen && tiles.ItemCount == Config.InspectorTileCountMinimum && Loaded(tiles), Details);
            Require(window.SessionHost.Config.InspectorTileSize == 88, "Changing tile size did not save the preference.");

            // The second tile must open its own occurrence and keep the full gallery sequence.
            tiles.SelectedIndex = 1;
            ListBoxItem tile = (ListBoxItem)tiles.ContainerFromIndex(1)!;
            var entry = (GalleryEntry)tiles.SelectedItem!;
            Require(AutomationProperties.GetName(tile)?.Contains(entry.Asset.OriginalFileName!, StringComparison.Ordinal) == true,
                "The tile lacked a file-specific accessible name.");
            Require(Math.Abs(tile.Bounds.Width - tile.Bounds.Height) < 1, "The preview cells were not square.");
            tile.Focus();
            tile.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = tile });
            ContentControl gallery = window.FindControl<ContentControl>("GalleryHost")!;
            await Program.WaitUntilAsync(() => gallery.IsVisible && gallery.Content is GalleryViewer
                && gallery.GetVisualDescendants().OfType<Image>().Any(image => image.Name == "GalleryImage" && image.Source is Bitmap));
            var viewer = (GalleryViewer)gallery.Content!;
            Require(viewer.CurrentEntry?.EntryKey == entry.EntryKey, "Enter opened the gallery at the wrong occurrence.");
            Require(viewer.Filmstrip.Count == 8, "The preview tile limit truncated the gallery sequence.");
            Require(!Loaded(tiles), "Covered inspector tiles continued holding bitmaps.");
            SmokeActionClick.Execute(viewer.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryClose"));
            await Program.WaitUntilAsync(() => !gallery.IsVisible && tile.IsFocused && Loaded(tiles), Details);

            threads.SelectedItem = synthetic.Threads[1];
            await Program.WaitUntilAsync(() => tiles.ItemCount == 3 && Loaded(tiles), Details);
            Require(tiles.Items.Cast<GalleryEntry>().All(value => value.Key.Thread == second.Snapshot.Id),
                "A thumbnail from the previous selection survived a new selection.");

            await WorkViewCaptures.ResizeAsync(window, 960, 710);
            if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            await Program.WaitUntilAsync(() => inspector.IsVisible && !tiles.IsEffectivelyVisible);
            Program.CaptureWindow(window, "smoke-downloads-inspector-compact.png");
            SmokeActionClick.Execute(window.FindControl<Button>("InspectorCloseButton")!);
            await Program.WaitUntilAsync(() => !inspector.IsVisible && tiles.ItemCount == 0);

            string Details() => $"items={tiles.ItemCount}; visible={tiles.IsEffectivelyVisible}; inspector={inspector.Bounds}; "
                + $"grid={tiles.Bounds}; notice={window.FindControl<TextBlock>("InspectorMediaNotice")!.Text}";
        }

        await MediaRetryChecks.RunAsync(window);
        Console.WriteLine("SMOKE downloads inspector: cached square previews, keyboard gallery entry and focus return, coverage, selection and compact layout.");
    }

    private static bool Loaded(InspectorMediaGrid grid) =>
        grid.GetVisualDescendants().OfType<Image>().Any(image => image.Source is Bitmap);

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }
}
