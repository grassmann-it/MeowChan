using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

internal static partial class MediaPageChecks
{
    internal static async Task NightMediaToolsAsync(MainWindow owner)
    {
        string profile = Path.Combine(owner.SessionHost.ProfileDirectory, $"night-media-tools-{Guid.NewGuid():N}");
        string exportPath = Path.Combine(profile, "contact-sheet.png");
        string language = Texts.Language;
        using IDisposable scope = AvaloniaLocator.EnterScope();
        using ContactSheetDestination destination = new(exportPath);
        var provider = new SettingsChecks.FixtureStorageProvider { PickedSaveFile = destination };
        AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>().ToConstant(new SettingsChecks.FixtureStorageProviderFactory(provider));
        try
        {
            Texts.SetLanguage("en");
            await ReviewFixtureData.GenerateAsync(profile, 8, 20261117, demoLanguage: "en");
            await SeedNightArchiveLinkAsync(profile);
            await InIsolatedMediaShellAsync(owner, profile, async (shell, page) =>
            {
                await OfflineDemo.PrepareQueueAsync(shell);
                await SmokeNavigation.GoToAsync(shell, MainWindow.WorkspacePage.Tagging);
                await UntilAsync(() => shell.TaggingPage is { IsBusy: false, Rows.Count: 8, IsEffectivelyVisible: true });
                Program.CaptureWindow(shell, "smoke-night-offline-demo-tagging.png");
                await SmokeNavigation.GoToAsync(shell, MainWindow.WorkspacePage.Downloads);
                var tabs = shell.FindControl<TabControl>("DownloadsTabs")!;
                var watchersTab = shell.FindControl<TabItem>("BooruWatchersTab")!;
                tabs.SelectedItem = watchersTab;
                await UntilAsync(() => shell.FindControl<ListBox>("DownloadsWatcherList") is { ItemCount: 2, IsEffectivelyVisible: true });
                Program.CaptureWindow(shell, "smoke-night-offline-demo-watchers.png");

                await OpenIsolatedMediaAsync(shell);
                await page.PresentTask.WaitAsync(Deadline);
                page.ClearSelection();
                page.Grid.Selection.SelectRange(0, 1);
                Require(page.SelectedTiles.Count == 2, "Night Media must select exactly two original images.");
                await CaptureNightCompareAsync(shell, page);
                await CheckNightContactSheetWithoutPickerAsync(shell, page, provider);
                await CaptureNightContactSheetAsync(shell, page, exportPath);
                await CaptureNightSpreadAsync(shell, page);
                if (Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1"
                    || Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_NATIVE_ALLOWED") == "1")
                    await CheckNightSpreadNativeKeysAsync(shell, page);
                await CaptureNightArchiveLinkAsync(shell);
            }, expectedEntries: 8, sessionFactory: () => OfflineDemo.CreateSession(profile, "en"));
        }
        finally { Texts.SetLanguage(language); }
    }

    private static async Task CaptureNightCompareAsync(MainWindow shell, MediaPage page)
    {
        await ClickMediaSelectionActionAsync(page, "MediaSelectionCompare", "media.selection.compare");
        Window dialog = await NightDialogAsync(shell, "MediaComparisonDialog");
        Button zoom = NightControl<Button>(dialog, "MediaCompareZoomIn");
        await UntilAsync(() => zoom.IsEffectivelyEnabled && dialog.GetVisualDescendants().OfType<Image>().Count(image => image.Source is Bitmap) == 2);
        SmokeActionClick.Execute(zoom);
        await UntilAsync(() => NightControl<Button>(dialog, "MediaCompareZoomOut").IsEffectivelyEnabled);
        Program.CaptureWindow(dialog, "smoke-night-image-compare.png");
        SmokeActionClick.Execute(NightControl<Button>(dialog, "MediaCompareClose"));
        await UntilAsync(() => !dialog.IsVisible);
    }

    private static async Task CheckNightContactSheetWithoutPickerAsync(MainWindow shell, MediaPage page,
        SettingsChecks.FixtureStorageProvider provider)
    {
        const string action = "media.selection.contact-sheet";
        string reason = Texts.T("media.selection.contactSheet.noSavePicker");
        Button button = C<Button>(page, "MediaSelectionContactSheet");
        IStorageFile? destination = provider.PickedSaveFile;
        double width = shell.ClientSize.Width, height = shell.ClientSize.Height;
        provider.PickedSaveFile = null;
        try
        {
            RefreshSelection();
            Require(!button.IsEnabled && AutomationProperties.GetHelpText(button) == reason,
                "The contact sheet action must explain when the system has no save picker.");
            await WorkViewCaptures.ResizeAsync(shell, 560, height);
            await UntilAsync(() => page.SelectionMoreIds.Contains(action));
            Button more = C<Button>(page, "MediaSelectionMore");
            var menu = (MenuFlyout)more.Flyout!;
            menu.ShowAt(more);
            await UntilAsync(() => menu.IsOpen);
            MenuItem item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Tag, action));
            Require(!item.IsEnabled && AutomationProperties.GetHelpText(item) == reason,
                "Selection More must mirror contact sheet availability and its explanation.");
            menu.Hide();
        }
        finally
        {
            provider.PickedSaveFile = destination;
            await WorkViewCaptures.ResizeAsync(shell, width, height);
            RefreshSelection();
        }

        void RefreshSelection()
        {
            page.ClearSelection();
            page.Grid.Selection.SelectRange(0, 1);
        }
    }

    private static async Task CaptureNightContactSheetAsync(MainWindow shell, MediaPage page, string exportPath)
    {
        await ClickMediaSelectionActionAsync(page, "MediaSelectionContactSheet", "media.selection.contact-sheet");
        Window dialog = await NightDialogAsync(shell, "MediaContactSheetOptions");
        CheckBox names = NightControl<CheckBox>(dialog, "MediaContactSheetNames");
        Require(names.IsChecked == false, "Contact sheet file labels must start off.");
        names.IsChecked = true;
        Program.CaptureWindow(dialog, "smoke-night-contact-sheet-options.png");
        Button choose = dialog.GetVisualDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, Texts.T("media.selection.contactSheet.choose")));
        SmokeActionClick.Execute(choose);
        await UntilAsync(() => !dialog.IsVisible && File.Exists(exportPath));
        using Bitmap exported = new(exportPath);
        Require(exported.PixelSize.Width > 0 && exported.PixelSize.Height > 0, "The contact sheet must decode as a PNG.");
        File.Copy(exportPath, Path.Combine(AppContext.BaseDirectory, "smoke-night-contact-sheet.png"), overwrite: true);
    }

    private static async Task CaptureNightSpreadAsync(MainWindow shell, MediaPage page)
    {
        await ClickMediaSelectionActionAsync(page, "MediaSelectionGallery", "media.selection.gallery");
        ContentControl host = shell.FindControl<ContentControl>("GalleryHost")!;
        await UntilAsync(() => host is { IsVisible: true, Content: GalleryViewer });
        var viewer = (GalleryViewer)host.Content!;
        await UntilAsync(() => viewer.GetGalleryVisualDescendants().OfType<Image>()
            .Any(image => image.Name == "GalleryImage" && image.Source is Bitmap));
        viewer.SetOverflowOpen(true);
        await UntilAsync(() => viewer.IsOverflowOpen);
        SmokeActionClick.Execute(NightControl<RadioButton>(viewer.OverflowMenuContent, "gallery.spread.rtl"));
        CheckBox cover = NightControl<CheckBox>(viewer.OverflowMenuContent, "gallery.spread.cover");
        cover.IsChecked = false;
        SmokeActionClick.Execute(cover);
        viewer.SetOverflowOpen(false);
        Grid spread = NightControl<Grid>(viewer, "GallerySpread");
        Image current = NightControl<Image>(spread, "GallerySpreadCurrent");
        Image neighbor = NightControl<Image>(spread, "GallerySpreadNeighbor");
        await UntilAsync(() => spread.IsEffectivelyVisible && current.Source is Bitmap && neighbor.Source is Bitmap);
        int selected = viewer.Filmstrip.CurrentIndex;
        Require(selected is 0 or 1 && Grid.GetColumn(current) == 1 - selected,
            "The first page of the RTL spread must be on the right.");
        Program.CaptureWindow(shell, "smoke-night-gallery-rtl-spread.png");
        GalleryViewerChecksAccess.Click(viewer, "GalleryClose");
        await UntilAsync(() => !host.IsVisible);
        await shell.GalleryCleanupTask.WaitAsync(Deadline);
    }

    private static async Task CheckNightSpreadNativeKeysAsync(MainWindow shell, MediaPage page)
    {
        await shell.MediaReturnTask.WaitAsync(Deadline);
        page.ClearSelection();
        page.Grid.Selection.SelectRange(0, 2);
        var selected = page.SelectedTiles.Select(tile => tile.Entry).ToArray();
        Require(selected.Length == 3 && selected.Select(entry => entry.AssetId).Distinct().Count() == 3
            && selected.All(entry => entry is { AssetId.Length: > 0, Presence: MeowChan.Gallery.MediaLibraryPresence.Present }
                && Path.GetExtension(entry.Name) == ".png"), "The native RTL journey needs three distinct saved PNGs.");
        await ClickMediaSelectionActionAsync(page, "MediaSelectionGallery", "media.selection.gallery");
        ContentControl host = shell.FindControl<ContentControl>("GalleryHost")!;
        await UntilAsync(() => host is { IsVisible: true, Content: GalleryViewer });
        var viewer = (GalleryViewer)host.Content!;
        Image single = NightControl<Image>(viewer, "GalleryImage");
        Grid spread = NightControl<Grid>(viewer, "GallerySpread");
        Image current = NightControl<Image>(spread, "GallerySpreadCurrent");
        Image neighbor = NightControl<Image>(spread, "GallerySpreadNeighbor");
        await UntilAsync(() => viewer.Filmstrip.Count == 3 && viewer.Filmstrip.CurrentIndex == 0
            && viewer.CurrentEntry?.Asset.AssetId == selected[0].AssetId);
        Require(Enumerable.Range(0, selected.Length)
            .All(index => viewer.Filmstrip.EntryAt(index)?.Asset.AssetId == selected[index].AssetId),
            "The gallery must retain the selected media order.");
        var coverKey = viewer.CurrentEntry!.EntryKey;
        viewer.SetOverflowOpen(true);
        await UntilAsync(() => viewer.IsOverflowOpen);
        RadioButton rtl = NightControl<RadioButton>(viewer.OverflowMenuContent, "gallery.spread.rtl");
        SmokeActionClick.Execute(rtl);
        CheckBox cover = NightControl<CheckBox>(viewer.OverflowMenuContent, "gallery.spread.cover");
        cover.IsChecked = true;
        SmokeActionClick.Execute(cover);
        await UntilAsync(() => rtl.IsChecked == true && cover.IsChecked == true && !spread.IsEffectivelyVisible
            && single is { IsEffectivelyVisible: true, Opacity: 1, Source: Bitmap });
        viewer.SetOverflowOpen(false);
        await UntilAsync(() => !viewer.IsOverflowOpen);

        using MediaNativeInput input = new(shell);
        await UntilAsync(() => shell.IsActive);
        viewer.FocusGallerySurface();
        await UntilAsync(() => ReferenceEquals(shell.FocusManager?.GetFocusedElement(), viewer));
        await input.KeyAsync(MediaNativeInput.Left);
        await UntilAsync(() => viewer.Filmstrip.CurrentIndex == 1 && viewer.CurrentEntry?.Asset.AssetId == selected[1].AssetId
            && spread.IsEffectivelyVisible && current.Source is Bitmap && neighbor.Source is Bitmap);
        shell.UpdateLayout();
        var partnerField = typeof(GalleryViewer).GetField("_spreadNeighborEntry",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Require(partnerField?.GetValue(viewer) is MeowChan.Gallery.GalleryEntry partner
            && partner.Asset.AssetId == selected[2].AssetId, "The left leaf must render the third selected page.");
        Require(current.TranslatePoint(new Point(current.Bounds.Width / 2, current.Bounds.Height / 2), spread) is { } right
            && neighbor.TranslatePoint(new Point(neighbor.Bounds.Width / 2, neighbor.Bounds.Height / 2), spread) is { } left
            && left.X < spread.Bounds.Width / 2 && right.X > spread.Bounds.Width / 2,
            "The first RTL pair must display page two on the right and page three on the left.");

        Require(shell.IsActive && ReferenceEquals(shell.FocusManager?.GetFocusedElement(), viewer),
            "The gallery must retain native focus for the return key.");
        await input.KeyAsync(MediaNativeInput.Right);
        await UntilAsync(() => viewer.Filmstrip.CurrentIndex == 0 && viewer.CurrentEntry?.EntryKey == coverKey
            && single.Source is Bitmap && !spread.IsEffectivelyVisible);
        Console.WriteLine($"SMOKE S03 RTL NATIVE KEYS PASS [{input.Backend}]: Left opened {selected[2].AssetId}|{selected[1].AssetId}; Right restored cover {selected[0].AssetId}.");
        GalleryViewerChecksAccess.Click(viewer, "GalleryClose");
        await UntilAsync(() => !host.IsVisible);
        await shell.GalleryCleanupTask.WaitAsync(Deadline);
    }

    private static async Task SeedNightArchiveLinkAsync(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using var catalog = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile, lease);
        string directory = Directory.CreateDirectory(Path.Combine(profile, "archived-link")).FullName;
        await catalog.CaptureAsync(new CapturedThreadSnapshot(new ResourceId("4chan", "g", "4242"),
            "https://boards.4chan.org/g/thread/4242", "Offline link demonstration", ThreadSourceState.Archived,
            DateTimeOffset.UnixEpoch, directory,
            [new CapturedPost("4242", 0, PostFieldPresence.All, Html: "Synthetic opening post."),
             new CapturedPost("4243", 1, PostFieldPresence.All, Html: "This synthetic reply was opened by its archived post link.")]));
    }

    private static async Task CaptureNightArchiveLinkAsync(MainWindow shell)
    {
        await SmokeNavigation.GoToAsync(shell, MainWindow.WorkspacePage.Archive);
        var page = shell.ArchivePage;
        Button open = page.FindControl<Button>("ArchivePostLinkOpen")!;
        await UntilAsync(() => open.IsEffectivelyEnabled && open.IsEffectivelyVisible);
        SmokeActionClick.Execute(open);
        Window? dialog = null;
        await UntilAsync(() => (dialog = shell.OwnedWindows.SingleOrDefault(window => window.IsVisible
            && window.GetVisualDescendants().OfType<TextBox>().Any(input => input.Name == "ArchivePostLinkInput"))) != null);
        TextBox input = NightControl<TextBox>(dialog!, "ArchivePostLinkInput");
        input.Text = "https://boards.4chan.org/g/thread/4242#p4243";
        Program.CaptureWindow(dialog!, "smoke-night-archived-post-link.png");
        SmokeActionClick.Execute(NightControl<Button>(dialog!, "ArchivePostLinkConfirm"));
        var posts = page.FindControl<ListBox>("ArchivePosts")!;
        await UntilAsync(() => page.IsLargeReader && posts.SelectedItem is ArchivePostRow { Id: "4243" });
        Program.CaptureWindow(shell, "smoke-night-archived-post-reader.png");
    }

    internal static async Task ClickMediaSelectionActionAsync(MediaPage page, string name, string action)
    {
        Button button = C<Button>(page, name);
        await UntilAsync(() => button.IsEnabled && (button.IsEffectivelyVisible || page.SelectionMoreIds.Contains(action)));
        if (button.IsEffectivelyVisible)
        {
            SmokeActionClick.Execute(button);
            return;
        }

        Button more = C<Button>(page, "MediaSelectionMore");
        var menu = (MenuFlyout)more.Flyout!;
        menu.ShowAt(more);
        await UntilAsync(() => menu.IsOpen);
        SmokeActionClick.Execute(menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, action)));
        menu.Hide();
    }

    private static async Task<Window> NightDialogAsync(MainWindow shell, string id)
    {
        Window? dialog = null;
        await UntilAsync(() => (dialog = shell.OwnedWindows.SingleOrDefault(window =>
            window.IsVisible && AutomationProperties.GetAutomationId(window) == id)) != null);
        return dialog!;
    }

    private static T NightControl<T>(Control parent, string id) where T : Control => parent.GetVisualDescendants()
        .OfType<T>().Single(control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);

    internal sealed class ContactSheetDestination(string path) : IStorageFile
    {
        public string Name => System.IO.Path.GetFileName(path);
        public Uri Path { get; } = new(path);
        public bool CanBookmark => false;
        public void Dispose() { }
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
    }
}
