using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

internal static partial class MediaPageChecks
{
    private static async Task GalleryMenuWindowAsync(MainWindow owner)
    {
        const int fileCount = 241;
        const int chosenIndex = 120;
        const int expectedCount = 200;
        const int expectedStart = 100;
        string profile = TemporaryWorkspacePaths.CreateDirectory("media-gallery-menu-window-");
        new Config { DownloadsPaused = true, SaveUrlsOnExit = false, CloseToTray = false, MinimizeToTray = false,
            WorkspaceMode = "Simple" }.SaveConfig(profile);
        await SeedGalleryMenuWindowAsync(profile, fileCount);
        await InIsolatedMediaShellAsync(owner, profile, async (shell, page) =>
        {
            await page.PresentTask.WaitAsync(Deadline);
            await UntilAsync(() => page.ShownEntries.Count == fileCount);
            string?[] shown = page.ShownEntries.Select(entry => entry.AssetId).ToArray();
            Require(shown.All(id => !string.IsNullOrEmpty(id)) && shown.Distinct().Count() == fileCount,
                "C09 requires 241 distinct and saved media IDs.");
            string?[] expected = shown.Skip(chosenIndex - expectedStart).Take(expectedCount).ToArray();
            ContentControl galleryHost = shell.FindControl<ContentControl>("GalleryHost")!;
            shell.Activate();
            await UntilAsync(() => shell.IsActive);

            SelectTile();
            page.Grid.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            ContextMenu menu = page.MediaMenu ?? throw new InvalidOperationException("C09 did not reach the media context menu.");
            Require(menu.IsOpen, "C09 did not open the media context menu.");
            MenuItem open = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "gallery.open"));
            Require(open.IsEnabled && open.Command?.CanExecute(open.CommandParameter) == true, "C09 singular Open in gallery is disabled.");
            SmokeActionClick.Execute(open);
            menu.Close();
            string?[] fromMenu = await AssertGalleryAsync("context menu");

            SelectTile();
            page.Grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            string?[] fromEnter = await AssertGalleryAsync("Enter");
            Require(fromMenu.SequenceEqual(fromEnter), "C09 context menu and Enter must expose the same ordered media IDs.");
            Console.WriteLine($"SMOKE C09: singular context menu and Enter each admitted {fromMenu.Length} of {shown.Length} distinct IDs; start={expectedStart}, target={shown[chosenIndex]}.");

            void SelectTile()
            {
                page.Grid.Selection.Clear();
                page.Grid.Selection.Select(chosenIndex);
                page.Grid.ScrollIntoView(chosenIndex);
                page.Grid.Focus();
                Require(page.SelectedTiles.Count == 1, "C09 must use a singular media selection.");
            }

            async Task<string?[]> AssertGalleryAsync(string origin)
            {
                await UntilAsync(() => galleryHost.IsVisible && galleryHost.Content is GalleryViewer { ClosesToMedia: true });
                GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
                await UntilAsync(() => viewer.Filmstrip.CurrentIndex >= 0);
                int count = viewer.Filmstrip.Count;
                int start = viewer.Filmstrip.CurrentIndex;
                string?[] ids = Enumerable.Range(0, count)
                    .Select(index => viewer.Filmstrip.EntryAt(index)?.Asset.AssetId).ToArray();
                Require(count == expectedCount && start == expectedStart && ids.SequenceEqual(expected),
                    $"C09 {origin} admitted {count} of {shown.Length} items with start {start}, expected {expectedCount} with start {expectedStart}.");
                Require(ids[start] == shown[chosenIndex], $"C09 {origin} opened a different media ID.");
                await UntilAsync(() => viewer.GetGalleryVisualDescendants().OfType<Button>().Any(button => button.Name == "GalleryClose"));
                GalleryViewerChecksAccess.Click(viewer, "GalleryClose");
                await UntilAsync(() => !galleryHost.IsVisible);
                await shell.GalleryCleanupTask.WaitAsync(Deadline);
                await shell.MediaReturnTask.WaitAsync(Deadline);
                return ids;
            }
        }, expectedEntries: fileCount);
    }

    private static async Task SeedGalleryMenuWindowAsync(string profile, int fileCount)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        const int filesPerThread = 81;
        for (int first = 0; first < fileCount; first += filesPerThread)
        {
            string id = (909 + first).ToString(System.Globalization.CultureInfo.InvariantCulture);
            ResourceId thread = new("media-fixture", "g", id);
            string directory = Path.Combine(profile, "media", id);
            int count = Math.Min(filesPerThread, fileCount - first);
            CapturedAttachment bound = await WriteAsync(directory, thread, Enumerable.Range(first, count)
                .Select(index => ($"c09-{index:D3}.png", $"c09-{index:D3}", index == first ? id : null)).ToArray());
            await catalog.CaptureAsync(new CapturedThreadSnapshot(thread, "https://offline.invalid/" + id, "C09 Gallery Window " + id,
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory,
                [new CapturedPost(id, 0, PostFieldPresence.All, Html: "Gallery window originals", Attachments: [bound])]));
        }
    }
}
