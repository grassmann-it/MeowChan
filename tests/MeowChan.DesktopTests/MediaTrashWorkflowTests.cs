using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaTrashWorkflowTests
{
    [Theory]
    [InlineData("selection")]
    [InlineData("keyboard")]
    [InlineData("rebound keyboard")]
    [InlineData("toolbar keyboard")]
    [InlineData("context")]
    public void LibraryMovesTheFrozenSelectionAndUndoRestoresIt(string surface) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Click(window.FindControl<Button>("MediaNavigationButton")!);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        Assert.Equal(2, page.Tiles.Count);
        page.Grid.Selection.SelectRange(0, 1);
        ContextGestures.Settle(window);

        Button direct = Find<Button>(page, "MediaSelectionTrash");
        await BooruTestSupport.WaitAsync(() => direct.IsEffectivelyVisible && direct.IsEffectivelyEnabled,
            "the selected files and their direct trash action");
        Assert.True(direct.IsEffectivelyVisible && direct.IsEffectivelyEnabled);
        Assert.Equal(Texts.T("existingMediaTrash.action"), direct.Content);
        Assert.All(page.SelectedTiles, tile => Assert.True(LegacyTrashSelection.CanOffer(tile.Entry)));
        if (surface == "selection") ContextGestures.Click(direct);
        else
        {
            Control tile = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));
            if (surface is "keyboard" or "rebound keyboard" or "toolbar keyboard")
            {
                ShortcutBindingsSection previous = ShortcutService.CurrentSection;
                try
                {
                    if (surface is "rebound keyboard" or "toolbar keyboard")
                        ShortcutService.Publish(previous.Set(CommandCatalog.MoveMediaToTrash, [ShortcutGesture.Parse("Primary+Shift+F12")]));
                    KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture(CommandCatalog.MoveMediaToTrash));
                    var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers };
                    (surface == "toolbar keyboard" ? direct : tile).RaiseEvent(key);
                    Assert.True(key.Handled);
                }
                finally { ShortcutService.Publish(previous); }
            }
            else
            {
                ContextGestures.MenuKey(tile);
                await BooruTestSupport.WaitAsync(() => page.MediaMenu is { IsOpen: true }, "library context menu");
                MenuItem item = Assert.Single(page.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, CommandCatalog.MoveMediaToTrash));
                Assert.True(item.IsEnabled);
                Assert.Equal(Texts.T("existingMediaTrash.action"), item.Header);
                item.Command!.Execute(null);
                page.MediaMenu.Close();
            }
        }

        Window prompt = await DialogAsync(window, "ExistingMediaTrashConfirm");
        Assert.All(files, file => Assert.True(File.Exists(file)));
        Assert.Equal(Texts.T("mediaTrash.moveReview", 2, SizeText.Format(files.Sum(file => new FileInfo(file).Length))),
            Find<TextBlock>(prompt, "ExistingMediaTrashConfirm.message").Text);
        Click(Find<Button>(prompt, "ExistingMediaTrashConfirm.accept"));
        await BooruTestSupport.WaitAsync(() => files.All(file => !File.Exists(file)) && page.ShownEntries.Count == 0,
            "both selected files move and the library is rebuilt");
        Assert.Equal(2, (await host.ReadLegacyTrashAsync()).Count);
        await BooruTestSupport.WaitAsync(() => UndoToast() != null, "undo notification after moving files");
        FeedbackToastContent toast = UndoToast()!;
        Assert.Equal(Texts.T("mediaTrash.moved", files.Length), toast.Message);
        await toast.RunActionAsync();
        await BooruTestSupport.WaitAsync(() => page.ShownEntries.Count == 2, "undo restores the files in the library");
        Assert.All(files, file => Assert.True(File.Exists(file)));
        Assert.Empty(await host.ReadLegacyTrashAsync());

        Button pageMenu = Find<Button>(page, "MediaMore");
        MenuFlyout menu = Assert.IsAssignableFrom<MenuFlyout>(pageMenu.Flyout);
        menu.ShowAt(pageMenu);
        MenuItem openTrash = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "OpenMediaTrash");
        Assert.Equal(Texts.T("legacyTrash.title"), openTrash.Header);
        Assert.True(openTrash.Command!.CanExecute(null));
        menu.Hide();
        openTrash.Command.Execute(null);
        var bin = await DialogAsync(window, "LegacyTrashWindow");
        await BooruTestSupport.WaitAsync(() => Find<Button>(bin, "LegacyTrashClose").IsEffectivelyEnabled, "trash ready");
        Assert.True(Find<TextBlock>(bin, "LegacyTrashEmpty").IsVisible);
        Click(Find<Button>(bin, "LegacyTrashClose"));

        FeedbackToastContent? UndoToast() => window.GetVisualDescendants().OfType<FeedbackToastContent>()
            .FirstOrDefault(candidate => candidate.ActionButton is { } button && AutomationProperties.GetName(button) == Texts.T("mediaTrash.undo"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryMovesTheDisplayedFileAndLeavesTheOtherOneAlone(bool keyboard) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, _) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        GalleryEntry[] entries = await ReadGalleryAsync(host);
        var target = entries[0];
        await window.OpenMediaGalleryAsync(entries, target.EntryKey, stillRequested: () => true);
        ContentControl galleryHost = window.FindControl<ContentControl>("GalleryHost")!;
        var viewer = Assert.IsType<GalleryViewer>(galleryHost.Content);
        Assert.Equal(target.EntryKey, viewer.CurrentEntry?.EntryKey);
        viewer.ApplyWorkView(WorkView.Barebones);
        viewer.OverflowFlyout.ShowAt(viewer.OverflowButton);
        Button trash = Assert.Single(viewer.OverflowItems, button => button.Name == "GalleryMoveToTrash" && button.IsEffectivelyVisible);
        Assert.Equal(CommandCatalog.MoveMediaToTrash, AutomationProperties.GetAutomationId(trash));
        Assert.Same(trash, Assert.IsAssignableFrom<Panel>(viewer.OverflowMenuContent).Children.Last(control => control.IsVisible));
        var shortcut = Assert.IsType<GalleryViewer.OverflowItem>(trash.Tag);
        Assert.Equal(Texts.T("gallery.toolbar.trash"), shortcut.Label.Text);
        Assert.False(string.IsNullOrWhiteSpace(shortcut.Gesture.Text));
        viewer.OverflowFlyout.Hide();

        if (keyboard)
        {
            ShortcutBindingsSection previous = ShortcutService.CurrentSection;
            try
            {
                ShortcutService.Publish(previous.Set(CommandCatalog.MoveMediaToTrash, [ShortcutGesture.Parse("Primary+Shift+F12")]));
                KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture(CommandCatalog.MoveMediaToTrash));
                var key = new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Source = viewer, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers
                };
                viewer.RaiseEvent(key);
                Assert.True(key.Handled);
            }
            finally { ShortcutService.Publish(previous); }
        }
        else
        {
            viewer.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            await BooruTestSupport.WaitAsync(() => viewer.MediaMenu is { IsOpen: true }, "gallery context menu");
            var item = Assert.Single(viewer.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, CommandCatalog.MoveMediaToTrash));
            item.Command!.Execute(null);
            viewer.MediaMenu.Close();
        }
        var prompt = await DialogAsync(window, "ExistingMediaTrashConfirm");
        Assert.Contains(target.Asset.Path, Find<TextBlock>(prompt, "ExistingMediaTrashConfirm.message").Text);
        Click(Find<Button>(prompt, "ExistingMediaTrashConfirm.accept"));
        await BooruTestSupport.WaitAsync(() => !galleryHost.IsVisible && !File.Exists(target.Asset.Path), "parked file leaves the gallery");
        Assert.True(File.Exists(entries[1].Asset.Path));
        Assert.Equal(target.Asset.Path, Assert.Single(await host.ReadLegacyTrashAsync()).OriginalPath);
    });

    [Fact]
    public async Task EarlierEntriesPersistUntilExplicitlyMovedOrKeptAndTheManifestFollowsTheJournal()
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        FavoriteAssetKeyPair keys;
        await using (var host = CreateHost(profile))
        {
            await host.StartAsync();
            GalleryEntry[] entries = await ReadGalleryAsync(host);
            keys = new(MediaRejectStore.KeyOf(entries[0])!, MediaRejectStore.KeyOf(entries[1])!);
            var store = new MediaRejectStore(host.ProfileLeaseForTests);
            Assert.True(store.Set(keys.Move, true).Changed);
            Assert.True(store.Set(keys.Keep, true).Changed);
        }

        await using var reopened = CreateHost(profile);
        await reopened.StartAsync();
        Assert.All(files, file => Assert.True(File.Exists(file)));
        Assert.Empty(await reopened.ReadLegacyTrashAsync());
        Assert.Equal(2, (await reopened.ReadPendingMediaTrashAsync(default)).Count);

        var preview = await reopened.PreparePendingMediaTrashAsync(keys.Move, default);
        var parked = await reopened.ParkLegacyTrashAsync(preview, pending: keys.Move);
        Assert.Equal(keys.Keep, Assert.Single(await reopened.ReadPendingMediaTrashAsync(default)));
        Assert.False(new MediaRejectStore(reopened.ProfileLeaseForTests).Read().Contains(keys.Move));
        Assert.False(File.Exists(parked.OriginalPath));

        MediaAssetSnapshot raw = await MediaAssetReader.OpenAsync(preview.Occurrence.Directory!);
        MediaAssetSnapshot display = await reopened.OpenMediaManifestAsync(preview.Occurrence.Directory!, default);
        Assert.NotNull(raw.FindById(preview.Occurrence.AssetId!));
        Assert.Null(display.FindById(preview.Occurrence.AssetId!));
        Assert.True(display.HasReservedAssets);
        await using (ArchiveReader reader = await reopened.OpenArchiveReaderAsync())
        {
            var thread = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(keys.Move.Thread));
            var post = Assert.Single(thread.GetPosts(0, 500));
            var attachment = Assert.Single(post.Attachments!);
            var status = Assert.Single(await reopened.ReadThreadParkedMediaAsync(thread.Summary.Id, default));
            Assert.True(LegacyTrashSelection.MatchesAttachment(status, post.PostId, attachment));
            Assert.False(LegacyTrashSelection.MatchesAttachment(status, post.PostId, attachment with { Position = 3 }));
            Assert.False(LegacyTrashSelection.MatchesAttachment(status, post.PostId, attachment with { AttachmentRevisionKey = "other" }));
        }

        await reopened.RestoreLegacyTrashAsync(parked);
        Assert.Empty(await reopened.ReadThreadParkedMediaAsync(keys.Move.Thread, default));
        Assert.NotNull((await reopened.OpenMediaManifestAsync(preview.Occurrence.Directory!, default)).FindById(preview.Occurrence.AssetId!));
        Assert.Equal(raw.Generation, (await MediaAssetReader.OpenAsync(preview.Occurrence.Directory!)).Generation);

        var stale = await reopened.PreparePendingMediaTrashAsync(keys.Keep, default);
        await reopened.RemovePendingMediaTrashAsync(keys.Keep, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.ParkLegacyTrashAsync(stale, pending: keys.Keep));
        Assert.Empty(await reopened.ReadPendingMediaTrashAsync(default));
        Assert.Empty(await reopened.ReadLegacyTrashAsync());
        Assert.All(files, file => Assert.True(File.Exists(file)));
    }

    [Fact]
    public void UnreadableEarlierEntriesLeaveTheJournalVisibleAndTheOldFileUntouched() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        string previous = Path.Combine(profile, MediaRejectStore.FileName);
        await File.WriteAllTextAsync(previous, "invalid previous data");
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        var gallery = (await ReadGalleryAsync(host))[0];
        var occurrence = await host.ResolveGalleryTrashOccurrenceAsync(gallery, default);
        var parked = await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(occurrence));
        Task shown = window.OpenLegacyTrashAsync();
        var bin = await DialogAsync(window, "LegacyTrashWindow");
        TextBlock? Error() => bin.GetVisualDescendants().OfType<TextBlock>()
            .SingleOrDefault(text => text.Name == "LegacyTrashError");
        await BooruTestSupport.WaitAsync(() => Find<Button>(bin, "LegacyTrashRestore").IsEffectivelyEnabled
            && Error() is { IsEffectivelyVisible: true } error
            && error.Text == Texts.T("mediaTrash.migrationReadFailed"), "validation of earlier entries");
        Assert.Equal(parked.Id, Assert.IsType<LegacyTrashEntry>(Find<ListBox>(bin, "LegacyTrashEntries").SelectedItem).Id);
        Assert.Equal("invalid previous data", await File.ReadAllTextAsync(previous));
        Assert.True(File.Exists(files.Single(file => file != parked.OriginalPath)));
        Click(Find<Button>(bin, "LegacyTrashClose"));
        await shown;
    });

    private sealed record FavoriteAssetKeyPair(MeowChan.Favorites.FavoriteAssetKey Move, MeowChan.Favorites.FavoriteAssetKey Keep);

    private static DesktopSessionHost CreateHost(string profile) =>
        new(profile, [], updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));

    private static async Task<MainWindow> ShowWindowAsync(DesktopSessionHost host)
    {
        var window = new MainWindow(host)
        {
            Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(Path.GetDirectoryName(host.ProfileDirectory)!, "profiles.json")
        };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));
        return window;
    }

    private static async Task<(string Profile, string[] Files)> SeedAsync(TempDirectory temp)
    {
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile"), downloads = Path.Combine(root, "downloads");
        new Config
        {
            DownloadPath = downloads, DownloadsPaused = true, FirstRunSetupVersion = 1, Language = "en",
            SaveUrlsOnExit = false, WorkspaceMode = "Advanced", AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        List<string> files = new();
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        foreach (int number in new[] { 1, 2 })
        {
            ResourceId id = ArchiveCleanupFixtures.Id(number.ToString());
            string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, id);
            string name = "image-" + number + ".bmp";
            string path = Path.Combine(directory, name);
            byte[] bmp = Convert.FromHexString("424D3A00000000000000360000002800000001000000010000000100180000000000040000000000000000000000000000000000000000000000");
            bmp[54] = (byte)number;
            await ArchiveCleanupFixtures.AssetsAsync(directory, new ArchiveCleanupFixtures.Asset("17", "original", name, name, bmp));
            CapturedPost post = new(id.Thread!, 1, PostFieldPresence.Attachments, Attachments:
                [new(0, "17", Url: "https://offline.invalid/" + name, OriginalFileName: name, PlannedPath: path, ExpectedSize: bmp.Length)]);
            await catalog.CapturePreservingRevisionsAsync(new(id, "https://offline.invalid/" + id.Thread, "Saved thread",
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, [post]));
            files.Add(path);
        }
        return (profile, files.ToArray());
    }

    private static async Task<GalleryEntry[]> ReadGalleryAsync(DesktopSessionHost host)
    {
        List<GalleryEntry> entries = new();
        await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
        foreach (string id in new[] { "1", "2" })
        {
            var thread = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(ArchiveCleanupFixtures.Id(id)));
            MediaAssetSnapshot manifest = await host.OpenMediaManifestAsync(Assert.Single(thread.MediaDirectories), default);
            entries.Add(Assert.Single(GallerySelection.Build(thread, [manifest]).Entries));
        }
        return entries.ToArray();
    }

    private static async Task<Window> DialogAsync(Window owner, string id)
    {
        await BooruTestSupport.WaitAsync(() => owner.OwnedWindows.Any(Matches), id);
        return Assert.Single(owner.OwnedWindows, Matches);
        bool Matches(Window window) => window.IsVisible && AutomationProperties.GetAutomationId(window) == id;
    }

    private static T Find<T>(Control parent, string id) where T : Control => Assert.Single(parent.GetVisualDescendants().OfType<T>(),
        control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
