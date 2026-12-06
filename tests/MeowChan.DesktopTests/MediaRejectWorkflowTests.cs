using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.Favorites;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaRejectMenuAndLocalizationTests
{
    [Fact]
    public void MenuEvaluatesOnlyStableSingleTargetsAndNamesTheFile()
    {
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using TempDirectory temp = new();
            GalleryEntry stableGallery = Original(temp.Path, "42", "media-a", 'a', "sample-cat.png");
            MediaAssetReference asset = stableGallery.Asset;
            MediaLibraryEntry stableLibrary = LibraryEntry(stableGallery);

            MediaRejectMenuChoice markGallery = MediaRejectMenu.Evaluate(stableGallery, marked: false, wired: true);
            Assert.True(markGallery.Offer);
            Assert.True(markGallery.Available);
            Assert.False(markGallery.Marked);
            Assert.Equal(Texts.T("gallery.deleteMark.action.mark"), markGallery.Label);
            Assert.Equal("sample-cat.png", markGallery.TargetName);
            Assert.Contains("sample-cat.png", markGallery.HelpText, StringComparison.Ordinal);
            Assert.Null(markGallery.Reason);

            MediaRejectMenuChoice unmarkGallery = MediaRejectMenu.Evaluate(stableGallery, marked: true, wired: true);
            Assert.True(unmarkGallery.Offer);
            Assert.True(unmarkGallery.Available);
            Assert.True(unmarkGallery.Marked);
            Assert.Equal(Texts.T("gallery.deleteMark.action.unmark"), unmarkGallery.Label);
            Assert.Contains("sample-cat.png", unmarkGallery.HelpText, StringComparison.Ordinal);

            MediaRejectMenuChoice unavailable = MediaRejectMenu.Evaluate(stableGallery, marked: null, wired: true);
            Assert.True(unavailable.Offer);
            Assert.False(unavailable.Available);
            Assert.Equal(Texts.T("gallery.deleteMark.error.unavailable"), unavailable.Reason);

            MediaRejectMenuChoice unwired = MediaRejectMenu.Evaluate(stableGallery, marked: false, wired: false);
            Assert.False(unwired.Offer);

            // Multi-selection disables with the standard single-target reason rather than acting silently.
            MediaRejectMenuChoice several = MediaRejectMenu.Evaluate(stableLibrary, marked: false, several: true, wired: true);
            Assert.True(several.Offer);
            Assert.False(several.Available);
            Assert.Equal(MediaMenuReasons.SeveralSelected, several.Reason);

            // Unstable identities (missing file, preview-only, missing digest, folder source, virtual manifest) are never offered.
            Assert.False(MediaRejectMenu.Evaluate(stableLibrary with { Presence = MediaLibraryPresence.Missing }, false, false, true).Offer);
            Assert.False(MediaRejectMenu.Evaluate(stableLibrary with { Sha256 = null }, false, false, true).Offer);
            Assert.False(MediaRejectMenu.Evaluate(stableLibrary with { Variant = ArchivePreviewMedia.Variant }, false, false, true).Offer);
            Assert.False(MediaRejectMenu.Evaluate(stableGallery with { Asset = asset with { PreviewOnly = true } }, false, true).Offer);
            ResourceId folder = FolderSourceIdentity.Thread(Guid.NewGuid());
            Assert.False(MediaRejectMenu.Evaluate(stableGallery with { Key = stableGallery.Key with { Thread = folder } }, false, true).Offer);
            Assert.False(MediaRejectMenu.Evaluate(stableLibrary with { Thread = folder }, false, false, true).Offer);
            using IDisposable virtualManifest = VirtualMediaManifests.Register(temp.Path, (_, _, _) =>
                throw new InvalidOperationException("No manifest read expected."));
            Assert.False(MediaRejectMenu.Evaluate(stableGallery, false, true).Offer);
            Assert.False(MediaRejectMenu.Evaluate(stableLibrary, false, false, true).Offer);
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void EveryQ3BKeyIsTranslatedInAllBundledPacksAndPreservesPlaceholders()
    {
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            string[] newKeys =
            [
                "gallery.deleteMark.filter.hint",
                "gallery.deleteMark.action.markTarget",
                "gallery.deleteMark.action.unmarkTarget",
                "gallery.deleteMark.error.unavailable",
                "gallery.deleteMark.error.save",
                "gallery.deleteMark.error.reason.invalid",
                "gallery.deleteMark.error.reason.io",
                "gallery.deleteMark.error.reason.other",
                "limit.deletionMarkEntries",
                "limit.deletionMarkFile"
            ];
            var byKey = GalleryDeleteMarkCatalog.Entries.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
            foreach (string key in newKeys)
            {
                Assert.True(byKey.TryGetValue(key, out var entry), key);
                Assert.NotEqual(entry.English, entry.German);
                Assert.Equal(Placeholders(entry.English), Placeholders(entry.German));
            }
            foreach (string code in Texts.BundledPackCodes())
            {
                using Stream stream = Texts.OpenBundledPack(code);
                using JsonDocument document = JsonDocument.Parse(stream);
                JsonElement strings = document.RootElement.GetProperty("strings");
                foreach (string key in newKeys)
                {
                    Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code}: {key}");
                    string translated = Assert.IsType<string>(value.GetString());
                    Assert.False(string.IsNullOrWhiteSpace(translated), $"{code}: {key}");
                    Assert.NotEqual(byKey[key].English, translated);
                    Assert.Equal(Placeholders(byKey[key].English), Placeholders(translated));
                }
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void SaveFailureReasonsAreLocalizedAndNeverExposeExceptionText()
    {
        Texts.Initialize();
        InvalidDataException invalid = new("English store text");
        Assert.Equal(Texts.T("gallery.deleteMark.error.reason.invalid"), MainWindow.SaveFailureReason(invalid));
        Assert.Equal(Texts.T("gallery.deleteMark.error.reason.io"), MainWindow.SaveFailureReason(new IOException("English io text")));
        Assert.Equal(Texts.T("gallery.deleteMark.error.reason.other"), MainWindow.SaveFailureReason(new ArgumentException("English arg text")));
        string entries = MainWindow.SaveFailureReason(PrivateStoreLimit.Refusal(PrivateStoreLimitKind.DeletionMarkEntries, 256, "English limit text"));
        Assert.Equal(Texts.T("limit.deletionMarkEntries", 256, Texts.T("budgets.deletionMarkLimit"), Texts.T("settings.storageLimits")), entries);
        string file = MainWindow.SaveFailureReason(PrivateStoreLimit.Refusal(PrivateStoreLimitKind.DeletionMarkFile, 1024 * 1024, "English limit text"));
        Assert.DoesNotContain("English", file, StringComparison.Ordinal);
        Assert.Contains(Texts.T("budgets.deletionMarkFileLimitMiB"), file, StringComparison.Ordinal);
    }

    [Fact]
    public void Q3BFilesHaveNoCleanupTriggersOrForcedShortcutsAndUseWorkspaceMetrics()
    {
        string[] files =
        [
            ReadSource("Desktop/GalleryViewer.Reject.cs"),
            ReadSource("Desktop/Shell/MainWindow.MediaRejects.cs"),
            ReadSource("Desktop/Views/Media/MediaPage.Rejects.cs")
        ];
        foreach (string content in files)
        {
            Assert.DoesNotContain("TrashExisting", content, StringComparison.Ordinal);
            Assert.DoesNotContain("LegacyTrash", content, StringComparison.Ordinal);
            Assert.DoesNotContain("ArchiveCleanup", content, StringComparison.Ordinal);
            Assert.DoesNotContain("MoveGalleryAsync", content, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\b(MinHeight|Height)\s*=\s*(2\d|3\d|4[0-8])\b", content);
        }
        Assert.Contains("WorkspaceMetrics.InputHeight", files[2], StringComparison.Ordinal);
        Assert.DoesNotContain(CommandCatalog.All, command => command.Id.StartsWith("gallery.delete-mark.", StringComparison.Ordinal));
    }

    private static string[] Placeholders(string template) =>
        Regex.Matches(template, @"\{\d+\}").Select(match => match.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static string ReadSource(string relative, [CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

    private static GalleryEntry Original(string root, string thread, string id, char hash, string name)
    {
        string directory = Path.Combine(root, thread, id + hash);
        MediaAssetReference asset = new(id + hash, id, "original", name, Path.Combine(directory, name), 3, new(hash, 64), "", name, true);
        return new(new(new("source", "board", thread), directory, asset.AssetId),
            new(directory, MediaManifestStatus.Available, 1, null, [asset]), asset, null, null, Historical: false, Unassigned: true);
    }

    private static MediaLibraryEntry LibraryEntry(GalleryEntry entry) => new(
        entry.Key.Thread, "Thread", 0, DateTimeOffset.UnixEpoch, null,
        null, null, null, null, null, entry.Manifest.Directory, entry.Asset.AssetId, entry.Asset.Sha256, entry.Asset.Length,
        entry.Asset.MediaIdentifier, entry.Asset.Variant, entry.Asset.OriginalFileName, SavedMediaKind.Image, MediaLibraryPresence.Present,
        Unassigned: true, Historical: false);
}

[Collection("Avalonia global state")]
public sealed class MediaRejectWorkflowTests
{
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");

    [Fact]
    public void GalleryMarkDoesNotAutoAdvanceAndPersistsAcrossRestartIntoReviewList() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        ConfigureWindow(profile.Path);

        byte[] firstBytes = [.. OnePixelPng, 1, 2, 3, 4];
        byte[] secondBytes = [.. OnePixelPng, 5, 6, 7, 8];
        ResourceId baseThread = new("fixture", "g", "42");
        using var firstFixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(
            mismatch: false, image: firstBytes, fileName: "first-target.png", resource: baseThread);
        using var secondFixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(
            mismatch: false, image: secondBytes, fileName: "second-keep.png", resource: baseThread with { Thread = "41" });
        await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(firstFixture));
        await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(secondFixture));

        GalleryEntry firstEntry = new(
            new GalleryAssetKey(baseThread, firstFixture.Directory, firstFixture.Asset.AssetId),
            firstFixture.Snapshot, firstFixture.Asset, null, firstFixture.Attachment, Historical: false, Unassigned: false);
        GalleryEntry secondEntry = new(
            new GalleryAssetKey(baseThread with { Thread = "41" }, secondFixture.Directory, secondFixture.Asset.AssetId),
            secondFixture.Snapshot, secondFixture.Asset, null, secondFixture.Attachment, Historical: false, Unassigned: false);

        // Session 1: mark in the gallery media menu; verify no auto-advance and label switches to Unmark.
        await using (DesktopSessionHost session1 = CreateSession(profile.Path))
        await using (MainWindow window1 = await ShowWindowAsync(session1))
        {
            await window1.OpenMediaGalleryAsync([firstEntry, secondEntry], firstEntry.EntryKey, stillRequested: () => true);
            await window1.MediaRejectsLoadTaskForTests;
            ContentControl host = Assert.IsType<ContentControl>(window1.FindControl<ContentControl>("GalleryHost"));
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
            await BooruTestSupport.WaitAsync(() => viewer.CurrentEntry?.EntryKey == firstEntry.EntryKey, "gallery to show first entry");

            viewer.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            await BooruTestSupport.WaitAsync(() => viewer.MediaMenu is { IsOpen: true }, "gallery media menu to open");
            ContextMenu menu = viewer.MediaMenu!;
            MenuItem markItem = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaRejectMenu.ActionId));
            Assert.True(markItem.IsEnabled);
            Assert.Equal(Texts.T("gallery.deleteMark.action.mark"), markItem.Header);
            Assert.Contains("first-target.png", AutomationProperties.GetHelpText(markItem) ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("first-target.png", ToolTip.GetTip(markItem) as string ?? string.Empty, StringComparison.Ordinal);

            markItem.Command!.Execute(null);
            menu.Close();
            await BooruTestSupport.WaitAsync(() => session1.IsMediaRejected(firstEntry, new MediaContentBoundary(null, null)),
                "gallery deletion mark commit");

            // Marking must NOT auto-advance to the second image.
            Assert.Equal(firstEntry.EntryKey, viewer.CurrentEntry?.EntryKey);

            // Reopening the menu reflects the persisted mark and offers unmarking the same named target.
            viewer.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            await BooruTestSupport.WaitAsync(() => viewer.MediaMenu is { IsOpen: true }, "reopened gallery menu");
            MenuItem unmarkPreview = Assert.Single(viewer.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaRejectMenu.ActionId));
            Assert.Equal(Texts.T("gallery.deleteMark.action.unmark"), unmarkPreview.Header);
            Assert.Contains("first-target.png", AutomationProperties.GetHelpText(unmarkPreview) ?? string.Empty, StringComparison.Ordinal);
            viewer.MediaMenu.Close();
        }

        // Session 2 (restart): find in the MediaPage "Marked only" review list and unmark without rebuilding the archive index.
        await using (DesktopSessionHost session2 = CreateSession(profile.Path))
        await using (MainWindow window2 = await ShowWindowAsync(session2))
        {
            MediaPage page = await OpenMediaPageAsync(window2);
            await window2.MediaRejectsLoadTaskForTests;
            Assert.Equal(2, page.Tiles.Count);
            Assert.True(page.RejectsOnlyCheck.IsVisible);
            Assert.DoesNotContain(page.ToolbarRow.GetVisualDescendants(), control => (control as Control)?.Name == "MediaRejectsFilter");

            page.RejectsOnlyCheck.IsChecked = true;
            await page.PresentTask;
            window2.UpdateLayout();

            MediaLibraryTile shown = Assert.Single(page.Tiles);
            Assert.Equal(baseThread, shown.Entry.Thread);
            Assert.Equal("first-target.png", MediaRejectMenu.TargetName(shown.Entry));
            Assert.Equal(1, page.ActiveFilterCount);

            MediaLibrarySnapshot snapshotBefore = Assert.IsType<MediaLibrarySnapshot>(page.Snapshot);
            page.Grid.SelectedIndex = 0;
            window2.UpdateLayout();
            Control tileContainer = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));
            ContextGestures.MenuKey(tileContainer);
            await BooruTestSupport.WaitAsync(() => page.MediaMenu is { IsOpen: true }, "media tile context menu");
            MenuItem unmarkItem = Assert.Single(page.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaRejectMenu.ActionId));
            Assert.True(unmarkItem.IsEnabled);
            Assert.Equal(Texts.T("gallery.deleteMark.action.unmark"), unmarkItem.Header);
            Assert.Contains("first-target.png", AutomationProperties.GetHelpText(unmarkItem) ?? string.Empty, StringComparison.Ordinal);

            unmarkItem.Command!.Execute(null);
            page.MediaMenu.Close();
            await BooruTestSupport.WaitAsync(() => page.Tiles.Count == 0, "unmarked item to leave review list");
            await page.PresentTask;

            Assert.Same(snapshotBefore, page.Snapshot);
            Assert.Equal(Texts.T("gallery.deleteMark.noneMarked"), ById<TextBlock>(page, "MediaEmpty").Text);
            Assert.False(session2.IsMediaRejected(firstEntry, new MediaContentBoundary(null, null)));
        }
    });

    [Fact]
    public void ReviewFilterAppliesBeforeDuplicateByteGroupingSoMarkedOccurrenceIsUnmarkable() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, session) =>
        {
            await window.MediaRejectsLoadTaskForTests;
            MediaLibraryTile grouped = Assert.Single(page.Tiles);
            Assert.Equal(2, grouped.Occurrences.Count);
            MediaLibraryEntry nonLeading = Assert.Single(grouped.Occurrences, entry => !ReferenceEquals(entry, grouped.Entry));

            await session.SetMediaRejectedAsync(nonLeading, true);
            page.RefreshMediaRejects();
            page.SetRejectsOnly(true);
            await page.PresentTask;
            window.UpdateLayout();

            // The marked non-leading duplicate must surface as tile.Entry so unmarking targets the marked occurrence.
            MediaLibraryTile reviewTile = Assert.Single(page.Tiles);
            Assert.Equal(nonLeading.Thread, reviewTile.Entry.Thread);

            page.Grid.SelectedIndex = 0;
            window.UpdateLayout();
            Control tileContainer = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));
            ContextGestures.MenuKey(tileContainer);
            await BooruTestSupport.WaitAsync(() => page.MediaMenu is { IsOpen: true }, "grouped duplicate context menu");
            MenuItem unmark = Assert.Single(page.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaRejectMenu.ActionId));
            Assert.True(unmark.IsEnabled);
            Assert.Equal(Texts.T("gallery.deleteMark.action.unmark"), unmark.Header);
            unmark.Command!.Execute(null);
            page.MediaMenu.Close();

            await BooruTestSupport.WaitAsync(() => page.Tiles.Count == 0, "marked duplicate to clear from review list");
            Assert.False(session.IsMediaRejected(nonLeading, new MediaContentBoundary(null, null)));
        }, duplicateBytes: true);

    [Fact]
    public void AnUnchangedTileBadgeRefreshAllocatesNothingThroughTheSessionsRejectLookup() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, session) =>
        {
            // Astra review UIX-13: the real path, end to end. The tile asks the page (IsEntryRejected), the page asks the session's lookup.
            // Each refresh of a realized tile used to project the entry's identity twice (the page's pre-check and the lookup).
            await window.MediaRejectsLoadTaskForTests;
            MediaLibraryTileView tile = Assert.Single(page.Grid.GetRealizedContainers()
                .SelectMany(container => container.GetVisualDescendants().OfType<MediaLibraryTileView>()));
            MediaLibraryEntry entry = Assert.Single(page.ShownEntries);
            Assert.False(tile.Badges.State.Rejected);

            // The shell's path after a commit (MainWindow.NotifyMediaRejectsChanged → MediaPage.RefreshMediaRejects): the realized tile asks again.
            await session.SetMediaRejectedAsync(entry, true);
            page.RefreshMediaRejects();
            Assert.True(tile.Badges.State.Rejected);
            Assert.Contains("Marked for deletion", tile.BadgeDescription, StringComparison.Ordinal);

            string sentence = tile.BadgeDescription;
            for (int warm = 0; warm < 8; warm++) tile.RefreshQueueBadge();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < 2000; index++) tile.RefreshQueueBadge();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Same(sentence, tile.BadgeDescription);
            Assert.True(allocated < 16 * 1024, "2000 unchanged badge refreshes through the session's reject lookup allocated " + allocated + " bytes.");
            Assert.True(tile.Badges.State.Rejected);
        });

    [Fact]
    public void HiddenBooruPostNeverAppearsOrLeaksCountsInReviewFilter() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        ConfigureWindow(profile.Path);
        GalleryEntry[] seeded = await SeedBooruPostsAsync(profile.Path, BooruPostClaimRating.Explicit);

        await using DesktopSessionHost session = CreateSession(profile.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        await session.LoadMediaRejectsAsync();
        await session.SetMediaRejectedAsync(seeded[1], true); // Explicit post 102 only

        MediaPage page = await OpenMediaPageAsync(window);
        page.SetRejectsOnly(true);
        await page.PresentTask;
        window.UpdateLayout();
        Assert.Equal("102", Assert.Single(page.Tiles).Entry.BooruPostId);

        // Tighten rating ceiling so post 102 is hidden by the content boundary.
        SetCeiling(new BooruContentProfileStore(session.ProfileLeaseForTests), session.ProfileLeaseForTests, BooruPostClaimRating.General);
        page.RefreshContentBoundary();
        await page.PresentTask;
        window.UpdateLayout();

        Assert.Empty(page.Tiles);
        Assert.Equal(0, page.StampScopeTotal);
        Assert.Equal(Texts.T("gallery.deleteMark.noneMarked"), ById<TextBlock>(page, "MediaEmpty").Text);

        // Widen ceiling back to Explicit: the persisted mark reappears for review.
        SetCeiling(new BooruContentProfileStore(session.ProfileLeaseForTests), session.ProfileLeaseForTests, BooruPostClaimRating.Explicit);
        page.RefreshContentBoundary();
        await page.PresentTask;
        window.UpdateLayout();
        Assert.Equal("102", Assert.Single(page.Tiles).Entry.BooruPostId);
    });

    [Fact]
    public void CorruptRejectStoreRefusesReviewFilterWithRetryAndNeverShowsUnmarkedMedia() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        ConfigureWindow(profile.Path);
        using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
        await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(media));
        string rejectsPath = Path.Combine(profile.Path, MediaRejectStore.FileName);
        await File.WriteAllTextAsync(rejectsPath, "{not valid json");

        await using DesktopSessionHost session = CreateSession(profile.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        MediaPage page = await OpenMediaPageAsync(window);
        Assert.Single(page.Tiles);

        page.SetRejectsOnly(true);
        await page.PresentTask;
        window.UpdateLayout();

        Assert.Empty(page.Tiles);
        Assert.Equal(Texts.T("gallery.deleteMark.error.unavailable"), page.FilterError);
        Assert.True(page.FilterRetryButton.IsVisible);

        // Removing the corrupt store and clicking Retry recovers cleanly off the UI thread.
        File.Delete(rejectsPath);
        page.FilterRetryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => page.FilterError == null && !page.FilterRetryButton.IsVisible, "retry to clear reject filter error");
        await page.PresentTask;
        Assert.Empty(page.Tiles);
        Assert.Equal(Texts.T("gallery.deleteMark.noneMarked"), ById<TextBlock>(page, "MediaEmpty").Text);
    });

    [Fact]
    public void TheRejectFilterLivesInTheFilterSurfaceAndChipAtEveryWidth() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, _) =>
        {
            await window.MediaRejectsLoadTaskForTests;
            Assert.DoesNotContain(page.ToolbarRow.GetVisualDescendants(), control => (control as Control)?.Name == "MediaRejectsFilter");
            Assert.True(page.RejectsOnlyCheck.IsVisible);

            page.SetRejectsOnly(true);
            await page.PresentTask;
            Assert.Equal(1, page.ActiveFilterCount);

            page.ApplyToolbarWidth(760);
            window.UpdateLayout();

            Assert.DoesNotContain(page.ToolbarRow.GetVisualDescendants(), control => (control as Control)?.Name == "MediaRejectsFilter");
            Assert.True(page.RejectsOnlyCheck.IsVisible);
            Assert.True(page.RejectsOnlyCheck.IsChecked);
            Assert.Equal(1, page.ActiveFilterCount);
            Assert.Single(page.FilterChips.Children);
        }, duplicateBytes: false);

    private static T ById<T>(Visual view, string id) where T : Control =>
        Assert.Single(view.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void ConfigureWindow(string path) => new Config
    {
        FirstRunSetupVersion = 1, DownloadsPaused = true, DownloadPath = Path.Combine(path, "downloads"),
        Language = "en", SaveUrlsOnExit = false, GalleryFilmstripHeight = 96, Animations = "Off",
        WorkspaceMode = WorkView.Advanced.ToSetting()
    }.SaveConfig(path);

    private static DesktopSessionHost CreateSession(string path) => new(path, Array.Empty<IImageBoard>(),
        updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));

    private static async Task<MainWindow> ShowWindowAsync(DesktopSessionHost session)
    {
        MainWindow window = new(session) { Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        return window;
    }

    private static async Task<MediaPage> OpenMediaPageAsync(MainWindow window)
    {
        window.FindControl<Button>("MediaNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        window.UpdateLayout();
        return page;
    }

    private static async Task<GalleryEntry[]> SeedBooruPostsAsync(string path, BooruPostClaimRating ceiling)
    {
        using ProfileLease lease = ProfileLease.Acquire(path);
        lease.Admission.CompleteStartup();
        SetCeiling(new BooruContentProfileStore(lease), lease, ceiling);
        BooruCatalogStore catalog = new(path, lease);
        GalleryEntry first = await SeedBooruPostAsync(path, catalog, "101", BooruPostClaimRating.General, "g");
        GalleryEntry second = await SeedBooruPostAsync(path, catalog, "102", BooruPostClaimRating.Explicit, "e");
        return [first, second];
    }

    private static async Task<GalleryEntry> SeedBooruPostAsync(string profile, BooruCatalogStore catalog,
        string id, BooruPostClaimRating rating, string raw)
    {
        string directory = Path.Combine(profile, "downloads", id);
        Directory.CreateDirectory(directory);
        const string name = "booru-fixture.png";
        string path = Path.Combine(directory, name);
        byte[] bytes = [.. OnePixelPng, .. Guid.NewGuid().ToByteArray()];
        await File.WriteAllBytesAsync(path, bytes);
        var item = new
        {
            MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id), Variant = "original", SourceUrl = "https://offline.invalid/" + id,
            FileName = name, OriginalFileName = name, Length = bytes.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Md5 = Convert.ToBase64String(MD5.HashData(bytes))
        };
        string manifestPath = Path.Combine(directory, ".meowchan-manifest.json");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [name] = item } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        catalog.UpsertPost(new BooruPostClaim("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: raw), DateTimeOffset.UnixEpoch);
        catalog.LinkLocalAsset("danbooru", id, asset.AssetId, path);
        ResourceId thread = BooruMediaIdentity.Thread(id);
        return new GalleryEntry(new GalleryAssetKey(thread, directory, asset.AssetId), manifest, asset, null, null, false, true);
    }

    private static BooruContentProfileSnapshot SetCeiling(BooruContentProfileStore store, ProfileLease lease, BooruPostClaimRating ceiling)
    {
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        return store.SaveAdmitted(new BooruContentSettings(ceiling, string.Empty, []), store.Load().Revision, writer);
    }
}
