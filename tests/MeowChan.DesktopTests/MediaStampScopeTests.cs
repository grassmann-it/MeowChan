using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaStampScopeTests
{
    [Fact]
    public void MediaPageUsesTheFilteredAndAdmittedTilesAndUndoesOneFrozenRun() => WithProfile(async (window, session, fixture) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        Assert.Null(page.AddFilterTerm(MediaFilterTerm.Flag(MediaFilterField.Favorite)));
        await page.PresentTask;
        ListBox grid = ById<ListBox>(page, "MediaGrid");
        Assert.Equal(2, grid.ItemCount);
        grid.SelectedIndex = 0;

        AssertTagAll(page, "MediaStamp");
        Assert.Equal(0, grid.SelectedIndex);
        await AssertStampAndUndoAsync(page, session, fixture, "MediaStamp");

        PrivateTagStoreSnapshot before = Snapshot(session);
        MediaLibraryTileRow selected = Assert.IsType<MediaLibraryTileRow>(grid.SelectedItem);
        MediaTagSubject target = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(selected.Entry));
        Assert.True(grid.Focus());
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control | RawInputModifiers.Shift);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.Control | RawInputModifiers.Shift);
        Button undo = ById<Button>(page, "MediaStampUndo");
        await BooruTestSupport.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "Undo after the selection stamp");
        Assert.Equal(2, Snapshot(session).TagsOf(target).Count);
        Assert.All(fixture.Subjects.Where(subject => subject != target),
            subject => Assert.Equal(before.TagsOf(subject).Select(tag => tag.Id), Snapshot(session).TagsOf(subject).Select(tag => tag.Id)));
        Click(undo);
        await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "the selection stamp to be undone");
        Assert.Equal(before.TagsOf(target).Select(tag => tag.Id), Snapshot(session).TagsOf(target).Select(tag => tag.Id));
    });

    [Fact]
    public void GalleryUsesOnlyAdmittedEntriesAndKeepsUndoAcrossPanelClose() => WithProfile(async (window, session, fixture) =>
    {
        GalleryEntry[] favorites = fixture.Entries[..3];
        await window.ArchivePage.OpenFavoritesGallery!(favorites, favorites[0].EntryKey, () => { });
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(ById<ContentControl>(window, "GalleryHost").Content);
        window.UpdateLayout();
        OpenGalleryTags(window, viewer);
        AssertTagAll(viewer, "GalleryStamp");
        await AssertStampAndUndoAsync(viewer, session, fixture, "GalleryStamp");

        Click(ById<Button>(viewer, "GalleryMarkAll"));
        Assert.Equal(2, viewer.Marks?.Count);
        Click(ById<Button>(viewer, "GalleryStampApply"));
        Button undo = ById<Button>(viewer, "GalleryStampUndo");
        await BooruTestSupport.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "Undo after stamping the marked media");
        viewer.CloseTagPanel();
        OpenGalleryTags(window, viewer);
        undo = ById<Button>(viewer, "GalleryStampUndo");
        Assert.True(undo.IsEffectivelyVisible && undo.IsEnabled);
        Click(undo);
        await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "the stamp to be undone after reopening Tags");
        AssertInitialTags(session, fixture);
    });

    [Fact]
    public void MacStampGestureWorksInMediaAndGallery()
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: ShortcutPlatform.MacOS);
        KeyEventArgs stamp = new() { Key = Key.Enter, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift };
        Assert.True(bindings.Matches(stamp, QuickTagCommands.StampApply, "media"));
        Assert.True(bindings.Matches(stamp, QuickTagCommands.StampApply, "gallery"));
        Assert.Empty(bindings.For(MediaStampBar.TagAll));
        Assert.Empty(bindings.For(MediaStampBar.StampAll));
    }

    private static void AssertTagAll(Visual view, string prefix)
    {
        Button tagAll = ById<Button>(view, prefix + "TagAll");
        Assert.True(tagAll.IsEnabled);
        Assert.Contains("2 of 3", tagAll.Content?.ToString());
        Click(tagAll);
        QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(popover.Surface);
        Assert.Equal(2, surface.Session.Target.Coverage().Total);
        Assert.Contains("2 of 3", surface.TargetLabel);
        popover.Close();
    }

    private static async Task AssertStampAndUndoAsync(Visual view, DesktopSessionHost session, Fixture fixture, string prefix)
    {
        Button stamp = ById<Button>(view, prefix + "StampAll");
        Assert.True(stamp.IsEnabled);
        Click(stamp);
        Button undo = ById<Button>(view, prefix + "Undo");
        await BooruTestSupport.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "the joined Undo action");
        Assert.Contains("2 of 3", ById<TextBlock>(view, prefix + "Status").Text);
        PrivateTagStoreSnapshot stamped = Snapshot(session);
        Assert.All(fixture.Subjects[..2], subject => Assert.Equal(2, stamped.TagsOf(subject).Count));
        Assert.All(fixture.Subjects[2..], subject => Assert.Empty(stamped.TagsOf(subject)));
        Click(undo);
        await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "the entire stamp to be undone");
        AssertInitialTags(session, fixture);
    }

    private static void AssertInitialTags(DesktopSessionHost session, Fixture fixture)
    {
        PrivateTagStoreSnapshot restored = Snapshot(session);
        Assert.Equal("cat", Assert.Single(restored.TagsOf(fixture.Subjects[0])).Name.Display);
        Assert.All(fixture.Subjects[1..], subject => Assert.Empty(restored.TagsOf(subject)));
    }

    private static void OpenGalleryTags(Window window, GalleryViewer viewer)
    {
        string shortcut = "media.tags.edit";
        Assert.True(viewer.Focus());
        viewer.RouteKeyForTests(new KeyEventArgs { Key = Key.T, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift, Source = viewer });
        Assert.True(viewer.IsTagPanelOpen, shortcut);
        window.UpdateLayout();
    }

    private static PrivateTagStoreSnapshot Snapshot(DesktopSessionHost session) =>
        Assert.IsType<PrivateTagStoreSnapshot>(session.GetPublishedPrivateTagSnapshot().Snapshot);

    private static T ById<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed record Fixture(GalleryEntry[] Entries, MediaTagSubject[] Subjects);

    private static void WithProfile(Func<MainWindow, DesktopSessionHost, Fixture, Task> exercise) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temporary = new();
            new Config
            {
                FirstRunSetupVersion = 1,
                DownloadsPaused = true,
                DownloadPath = Path.Combine(temporary.Path, "downloads"),
                Language = "en",
                SaveUrlsOnExit = false,
                TagStamp = ["cat", "dog"]
            }.SaveConfig(temporary.Path);
            Fixture fixture = await SeedProfileAsync(temporary.Path);
            await using DesktopSessionHost session = new(temporary.Path, [],
                updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Width = 1500, Height = 900 };
            try
            {
                window.Show();
                await window.StartupTimingRestoreTask;
                window.PlatformImpl!.Activated?.Invoke();
                await exercise(window, session, fixture);
            }
            finally { QuickTagPopover.Current?.Close(); }
        });

    private static async Task<Fixture> SeedProfileAsync(string path)
    {
        using ProfileLease lease = ProfileLease.Acquire(path);
        lease.Admission.CompleteStartup();
        using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
        {
            BooruContentProfileStore profile = new(lease);
            profile.SaveAdmitted(new BooruContentSettings(BooruPostClaimRating.General, string.Empty, []), profile.Load().Revision, writer);
        }
        BooruCatalogStore catalog = new(path, lease);
        FavoriteStore favorites = new(path, lease);
        GalleryEntry[] entries = new GalleryEntry[4];
        for (int index = 0; index < entries.Length; index++)
        {
            string id = (101 + index).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string directory = Path.Combine(path, "downloads", id);
            Directory.CreateDirectory(directory);
            const string name = "fixture.png";
            string image = Path.Combine(directory, name);
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");
            byte[] bytes = [.. png, (byte)index];
            await File.WriteAllBytesAsync(image, bytes);
            string url = "https://offline.invalid/" + id;
            var record = new
            {
                MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id), Variant = "original", SourceUrl = url,
                FileName = name, OriginalFileName = name, Length = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                Md5 = Convert.ToBase64String(MD5.HashData(bytes))
            };
            await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
                JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [name] = record } }));
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
            MediaAssetReference asset = Assert.Single(manifest.GetPage());
            BooruPostClaimRating rating = index == 2 ? BooruPostClaimRating.Explicit : BooruPostClaimRating.General;
            catalog.UpsertPost(new BooruPostClaim("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: index == 2 ? "e" : "g"),
                DateTimeOffset.UnixEpoch);
            catalog.LinkLocalAsset("danbooru", id, asset.AssetId, image);
            var thread = BooruMediaIdentity.Thread(id);
            if (index != 3) favorites.SetFavorite(new FavoriteEntry(FavoriteAssetKey.From(thread, asset), bytes.Length, name), true);
            entries[index] = new GalleryEntry(new GalleryAssetKey(thread, directory, asset.AssetId), manifest, asset, null, null, false, true);
        }
        MediaTagSubject[] subjects = entries.Select(entry => Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry))).ToArray();
        PrivateTagStore tags = new(path, lease);
        tags.DefineAndSetMediaSubjects("cat", [subjects[0]]);
        tags.Define("dog");
        return new(entries, subjects);
    }
}
