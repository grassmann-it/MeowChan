using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SidebarPreviewVerificationTests
{
    [Theory]
    [InlineData("favorite")]
    [InlineData("rating")]
    [InlineData("menu")]
    public void FocusedStripItemUsesItsOwnOriginal(string command) => SidebarContextGestureTests.Run(async (window, media) =>
    {
        await ShowSidebarAsync(window, "Reader", new ResourceId("fixture", "g", "42"));
        ArchivePage page = window.ArchivePage;
        await WaitAsync(window, () => page.MediaSidebar?.Shown != null, "the first picture");
        ReaderMediaSidebar sidebar = page.MediaSidebar!;
        Assert.Equal(0, page.MediaSidebarIndex);
        Assert.False(sidebar.StripVisible);
        await SidebarContextGestureTests.AdvanceReaderStageAsync(window, page, sidebar, "b.png");
        Control second = sidebar.Frame;
        second.Focusable = true;
        Assert.True(second.Focus());
        if (command == "favorite")
        {
            await ChangeBytesAsync(media[1].Path);
            ContextGestures.KeyStroke(second, Key.M, PhysicalKey.M);
            await page.FavoriteKeyTask;
            Assert.Empty(window.SessionHost.GetFavorites());
            return;
        }

        await ChangeBytesAsync(media[0].Path);
        if (command == "rating")
        {
            ContextGestures.KeyStroke(second, Key.D3, PhysicalKey.Digit3, RawInputModifiers.Shift);
            await BooruTestSupport.WaitAsync(() => window.SessionHost.GetMediaRatings().Count > 0, "the focused original's rating");
            Assert.Equal("778", Assert.Single(window.SessionHost.GetMediaRatings()).Key.MediaIdentifier);
        }
        else
        {
            ContextGestures.MenuKey(second);
            ContextMenu menu = Assert.IsType<ContextMenu>(page.ArchiveMediaMenu);
            Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == "favorites.toggle").Activate();
            await BooruTestSupport.WaitAsync(() => window.SessionHost.GetFavorites().Count > 0, "the focused original's favorite");
            Assert.Equal("778", Assert.Single(window.SessionHost.GetFavorites()).Key.MediaIdentifier);
        }
    });

    [Fact]
    public void UnnamedAttachmentRemainsBlockedUntilItsOriginalIsVerified() => SidebarContextGestureTests.Run(async (window, media) =>
    {
        await ShowSidebarAsync(window, "Reader", new ResourceId("fixture", "g", "42"));
        ArchivePage page = window.ArchivePage;
        await WaitAsync(window, () => page.MediaSidebar?.Shown != null, "the first picture");
        ReaderMediaSidebar sidebar = page.MediaSidebar!;
        TaskCompletionSource started = new(), resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        sidebar.BeforePreviewDecodeForTests = (path, token) =>
        {
            if (path != media[1].Path) return Task.CompletedTask;
            started.TrySetResult();
            return resume.Task.WaitAsync(token);
        };
        try
        {
            await ChangeBytesAsync(media[1].Path);
            page.SelectMediaSidebarIndex(1);
            await BooruTestSupport.WaitAsync(() => started.Task.IsCompleted, "verification of 778 to start");
            Assert.Contains("778", sidebar.HeaderLine);
            Assert.False(await sidebar.VerifyImageActionAsync());
            Assert.False(sidebar.FavoriteButton.IsEffectivelyEnabled);
            Assert.Empty(window.SessionHost.GetFavorites());
        }
        finally { resume.TrySetResult(); await page.MediaSidebarTask; }
        Assert.False(sidebar.CanUseMediaActions);
    }, unnamedSecond: true);

    [Fact]
    public void FilteringADuplicateTileVerifiesTheVisibleOccurrence() => SidebarContextGestureTests.Run(async (window, media) =>
    {
        Navigate(window, MainWindow.WorkspacePage.Media);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await BooruTestSupport.WaitAsync(() => page.Grid.ItemCount == 1 && page.Tiles is [{ Occurrences.Count: 2 }],
            "both occurrences of the grouped tile");
        MediaLibraryTileRow grouped = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>());
        Assert.Equal(2, grouped.Tile.Occurrences.Count);
        Assert.Single(grouped.Tile.Occurrences.Select(entry => entry.Sha256).Distinct());
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        page.Grid.SelectedIndex = 0;
        await BooruTestSupport.WaitAsync(() => page.Panel?.Shown != null, "the first occurrence's picture");
        string first = page.PanelRow!.Entry.Name!;
        SidebarContextGestureTests.SavedFile other = Assert.Single(media, file => Path.GetFileName(file.Path) != first);
        page.NameFilter.Text = Path.GetFileName(other.Path);
        page.NameFilter.FlushQuery();
        await WaitAsync(window, () => page.PanelRow?.Entry.Name == Path.GetFileName(other.Path), "the filtered file in the panel");
        await page.PanelTask;
        File.Delete(Assert.Single(media, file => Path.GetFileName(file.Path) == first).Path);
        Assert.True(await page.Panel!.VerifyImageActionAsync());
        await ChangeBytesAsync(other.Path);
        Assert.False(await page.Panel.VerifyImageActionAsync());
    }, identicalOccurrences: true);

    private static async Task ChangeBytesAsync(string path)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path);
        bytes[^1] ^= 1;
        await File.WriteAllBytesAsync(path, bytes);
    }

    [Fact]
    public async Task OversizedPreviewReusesOnlyTheUnchangedVerifiedOccurrence()
    {
        byte[] bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAJxAAAB9BCAIAAABpcsUXAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII=");
        using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false, image: bytes);
        GalleryEntry entry = Assert.Single(GallerySelection.Build(RateAndTagWindowFixture.View(media), [media.Snapshot]).Entries);
        Task Decode() => GalleryImageDecoder.DecodePreviewAsync(entry, new GalleryDecodeRequest.Fit(40, 40),
            Config.SidebarPreviewMaximumPixelsDefault, () => { }, CancellationToken.None);
        using var run = MeowChan.Diagnostics.PerformanceDiagnostics.BeginRun("oversized-sidebar", "fixture", "png");
        await Assert.ThrowsAsync<GalleryPreviewTooLargeException>(Decode);
        await Assert.ThrowsAsync<GalleryPreviewTooLargeException>(Decode);
        await Assert.ThrowsAsync<GalleryPreviewTooLargeException>(() => GalleryImageDecoder.DecodeBackgroundPreviewAsync(entry,
            new GalleryDecodeRequest.Fit(40, 40), Config.SidebarPreviewMaximumPixelsDefault, CancellationToken.None));
        Assert.Single(run.Snapshot().Events, e => e.Phase == "media.original.verify" && e.Outcome == "verified" && e.Asset == entry.Asset.AssetId);
        bytes[^1] ^= 1;
        await File.WriteAllBytesAsync(media.Asset.Path, bytes);
        File.SetLastWriteTimeUtc(media.Asset.Path, DateTime.UtcNow.AddMinutes(-1));
        await Assert.ThrowsAsync<InvalidDataException>(Decode);
    }

    [Theory]
    [InlineData("Reader", false)]
    [InlineData("Reader", true)]
    [InlineData("Media", false)]
    [InlineData("Media", true)]
    [InlineData("Tagging", false)]
    [InlineData("Tagging", true)]
    public void LargeImageActionsDependOnTheSavedChecksum(string host, bool wrongSha) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruComponentDispatcher.Wait(ExerciseAsync());

            async Task ExerciseAsync()
            {
                using TempDirectory profile = new();
                // A PNG header declares 10,000 × 8,001 pixels. The existing tiny IDAT keeps the fixture under 100 bytes.
                byte[] image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAJxAAAB9BCAIAAABpcsUXAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII=");
                using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false, image: image);
                ArchivedThreadView thread = RateAndTagWindowFixture.View(media);
                GalleryEntry entry = Assert.Single(GallerySelection.Build(thread, [media.Snapshot]).Entries);
                FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
                MediaTagSubject subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry));
                new Config
                {
                    DownloadPath = Path.Combine(profile.Path, "downloads"), FirstRunSetupVersion = 1, DownloadsPaused = true,
                    WorkspaceMode = "Advanced", Language = "en", WindowWidth = 1600, WindowHeight = 900,
                    ReaderMediaSidebar = true, ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                    ReaderMediaSidebarMinimumWidth = Config.ReaderMediaSidebarMinimumWidthMinimum,
                    MediaSidebarAutoHide = false, MediaSidebarFacts = true,
                    MediaLayout = (new MediaPageLayout { Panel = true }).Format(),
                    TaggingPagePanel = true, TaggingPageView = "List", TaggingPanelPlacement = MediaSidebarPlacement.Bottom
                }.SaveConfig(profile.Path);
                await RateAndTagWindowFixture.SeedAsync(profile.Path, thread);
                if (wrongSha)
                {
                    image[^1] ^= 1;
                    await File.WriteAllBytesAsync(media.Asset.Path, image);
                }

                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                await session.StartAsync();
                if (host == "Tagging")
                    await session.EnqueueTagQueueAsync([Assert.IsType<TagQueueItem>(TagQueueItem.From(entry, DateTimeOffset.UnixEpoch))]);
                await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask;
                try
                {
                    await ShowSidebarAsync(window, host, thread.Summary.Id);
                    string placeholder = Texts.T(wrongSha ? "reader.sidebar.unavailable" : "archive.tooLarge");
                    await WaitAsync(window, () => host switch
                    {
                        "Reader" => window.ArchivePage.MediaSidebar is { IsEffectivelyVisible: true },
                        "Media" => window.MediaPageForTests?.Panel is { IsEffectivelyVisible: true },
                        _ => Find<ReaderMediaSidebar>(window, "TaggingPanel") != null
                    }, $"the mounted {host} sidebar");
                    ReaderMediaSidebar sidebar = host switch
                    {
                        "Reader" => Assert.IsType<ReaderMediaSidebar>(window.ArchivePage.MediaSidebar),
                        "Media" => Assert.IsType<ReaderMediaSidebar>(window.MediaPageForTests?.Panel),
                        _ => Visible<ReaderMediaSidebar>(window, "TaggingPanel")
                    };
                    await WaitAsync(window, () => sidebar.GetVisualDescendants().OfType<WorkspaceEmptyState>()
                        .Any(state => state.Name == "ReaderMediaSidebarEmptyState" && state.IsEffectivelyVisible && state.Sentence?.Text == placeholder)
                        && Find<Image>(window, "ReaderMediaSidebarPicture", visibleOnly: false) is { Source: null },
                        $"the {host} preview to report {placeholder}");
                    if (host == "Media" && !wrongSha)
                        await WaitAsync(window, () => Find<TextBlock>(window, "MediaTilePreviewStatus")?.Text == placeholder,
                            "the Media tile to report the same pixel-limit reason as the sidebar");

                    ToggleButton favorite = sidebar.FavoriteButton;
                    const string tag = "sidebarpreviewfixture";
                    if (host == "Tagging")
                    {
                        Assert.True(sidebar.UsesHorizontalContentLayout);
                        ToggleButton star = sidebar.StageBar?[MediaStageSlot.Rating]?.GetVisualDescendants().OfType<ToggleButton>()
                            .ElementAtOrDefault(2) ?? sidebar.DecisionRow.StarButtons[2];
                        Assert.True(favorite.IsEffectivelyVisible && star.IsEffectivelyVisible);
                        if (wrongSha)
                        {
                            Assert.False(favorite.IsEffectivelyEnabled);
                            Assert.False(star.IsEffectivelyEnabled);
                            Click(window, favorite);
                            Click(window, star);
                            Assert.Null(QuickTagPopover.Current);
                            Assert.Null(InlineEditor());
                            Assert.Empty(session.GetFavorites());
                            Assert.Empty(session.GetMediaRatings());
                            Assert.Empty(session.GetPublishedPrivateTagSnapshot().Snapshot!.Tags);
                            return;
                        }

                        await WaitAsync(window, () => favorite.IsEffectivelyEnabled && star.IsEffectivelyEnabled, "the Tagging decisions to enable");
                        ContextGestures.Click(favorite);
                        await WaitAsync(window, () => session.GetFavorites().Any(), "the Tagging favorite write");
                        Assert.Equal(key, Assert.Single(session.GetFavorites()).Key);
                        await WaitAsync(window, () => star.IsEffectivelyEnabled && favorite.IsChecked == true, "the saved Tagging favorite to appear");
                        ContextGestures.Click(star);
                        await WaitAsync(window, () => session.GetMediaRating(key) == 3 && star.IsChecked == true, "the Tagging third star to persist");
                        Assert.Equal(key, Assert.Single(session.GetMediaRatings()).Key);
                        await WaitAsync(window, () => InlineEditor() is { AwaitingFirstTarget: false, Input.IsEffectivelyEnabled: true },
                            "the verified Tagging editor");
                        QuickTagSurface editor = Assert.IsType<QuickTagSurface>(InlineEditor());
                        editor.Input.Text = tag;
                        editor.Input.Dismiss();
                        editor.FocusField();
                        Assert.True(editor.Input.IsKeyboardFocusWithin);
                        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                        await CheckSavedTagAsync();
                        return;

                        QuickTagSurface? InlineEditor() => sidebar.GetVisualDescendants().OfType<QuickTagSurface>()
                            .SingleOrDefault(surface => surface.IsEffectivelyVisible);
                    }

                    Button edit = Assert.IsType<Button>(sidebar.StageBar?.RateAndTag);
                    ToggleButton rating = Assert.IsType<ToggleButton>(sidebar.StageBar?[MediaStageSlot.Rating]?
                        .GetVisualDescendants().OfType<ToggleButton>().ElementAtOrDefault(2));
                    Assert.True(favorite.IsEffectivelyVisible && edit.IsEffectivelyVisible && rating.IsEffectivelyVisible);
                    if (wrongSha)
                    {
                        Assert.False(favorite.IsEffectivelyEnabled);
                        Assert.False(rating.IsEffectivelyEnabled);
                        Assert.False(edit.IsEffectivelyEnabled);
                        Click(window, favorite);
                        Click(window, rating);
                        Click(window, edit);
                        Assert.Null(QuickTagPopover.Current);
                        Assert.Empty(session.GetFavorites());
                        Assert.Empty(session.GetMediaRatings());
                        Assert.Empty(session.GetPublishedPrivateTagSnapshot().Snapshot!.Tags);
                        return;
                    }

                    await WaitAsync(window, () => favorite.IsEffectivelyEnabled && rating.IsEffectivelyEnabled && edit.IsEffectivelyEnabled,
                        $"the {host} actions to enable");
                    Click(window, favorite);
                    await WaitAsync(window, () => session.GetFavorites().Any(), "the favorite write");
                    Assert.Equal(key, Assert.Single(session.GetFavorites()).Key);
                    await WaitAsync(window, () => rating.IsEffectivelyEnabled && edit.IsEffectivelyEnabled && favorite.IsChecked == true,
                        "the saved favorite to appear");
                    ContextGestures.Click(rating);
                    await WaitAsync(window, () => session.GetMediaRating(key) == 3 && rating.IsChecked == true, "the third star to persist");
                    Assert.Equal(key, Assert.Single(session.GetMediaRatings()).Key);
                    await WaitAsync(window, () => edit.IsEffectivelyEnabled && QuickTagPopover.Current == null, "the tag editor to enable");
                    Click(window, edit);
                    string inputId = (host == "Reader" ? "Archive" : host) + "TagPopoverInput";
                    IdentitySuggestionBox? FindTagInput() => Find<IdentitySuggestionBox>(window, inputId)
                        ?? (host == "Media" ? Find<IdentitySuggestionBox>(window, "ReaderMediaSidebarInlineTagsInput") : null);
                    await WaitAsync(window, () => FindTagInput() is { IsKeyboardFocusWithin: true }, "the sidebar tag field");
                    IdentitySuggestionBox input = Assert.IsType<IdentitySuggestionBox>(FindTagInput());
                    input.Text = tag;
                    input.Dismiss();
                    input.Focus();
                    TopLevel popup = TopLevel.GetTopLevel(input)!;
                    popup.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                    popup.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                    await CheckSavedTagAsync();

                    async Task CheckSavedTagAsync()
                    {
                        await WaitAsync(window, () => session.GetPublishedPrivateTagSnapshot().Snapshot!.TagsOf(subject).Count > 0, "the tag write");
                        var saved = session.GetPublishedPrivateTagSnapshot().Snapshot!;
                        Assert.Equal(tag, Assert.Single(saved.TagsOf(subject)).Name.Display);
                        Assert.Single(saved.Tags);
                    }
                }
                finally { QuickTagPopover.Current?.Close(); }
            }
        });

    internal static async Task ShowSidebarAsync(MainWindow window, string host, ResourceId thread)
    {
        if (host == "Reader")
        {
            Navigate(window, MainWindow.WorkspacePage.Archive);
            Assert.Equal(MainWindow.WorkspacePage.Archive, window.SelectedPage);
            ArchivePage page = window.ArchivePage;
            await page.OpenReaderOnThreadAsync(thread, () => page.OpenReaderRequested!.Invoke(null));
            await WaitAsync(window, () => Find<ListBox>(window, "ArchivePosts") is { ItemCount: > 0 }, "the Reader posts");
            Visible<ListBox>(window, "ArchivePosts").SelectedIndex = 0;
            await page.MediaLoadTask;
        }
        else if (host == "Media")
        {
            Navigate(window, MainWindow.WorkspacePage.Media);
            Assert.Equal(MainWindow.WorkspacePage.Media, window.SelectedPage);
            MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
            await page.BuildTask;
            await WaitAsync(window, () => page.Grid.ItemCount == 1, "the Media tile");
            page.Grid.SelectedIndex = 0;
        }
        else
        {
            Assert.True(window.ShowTaggingPage());
            Assert.Equal(MainWindow.WorkspacePage.Tagging, window.SelectedPage);
            await WaitAsync(window, () => window.TaggingPage is { IsBusy: false, Queue.Count: 1 }, "the Tagging queue");
            Assert.IsType<TaggingPage>(window.TaggingPage).ShownList.SelectedIndex = 0;
        }
    }

    private static void Navigate(MainWindow window, MainWindow.WorkspacePage page)
    {
        ContextGestures.Settle(window);
        Button button = Visible<Button>(window, page + "NavigationButton");
        Assert.True(button.IsEffectivelyEnabled);
        CommandBindings.InvokeAction(button);
        ContextGestures.Settle(window);
        Assert.Equal(page, window.SelectedPage);
    }

    private static Task WaitAsync(Window window, Func<bool> condition, string expected) => BooruTestSupport.WaitAsync(() =>
    {
        window.UpdateLayout();
        return condition();
    }, expected);

    private static T Visible<T>(Window window, string id) where T : Control => Assert.IsAssignableFrom<T>(Find<T>(window, id));

    private static T? Find<T>(Window window, string id, bool visibleOnly = true) where T : Control =>
        window.GetVisualDescendants().Concat(window.OpenedPopups.SelectMany(popup =>
            popup.Child?.GetSelfAndVisualDescendants() ?? []))
            .OfType<T>().FirstOrDefault(control => (!visibleOnly || control.IsEffectivelyVisible)
                && (AutomationProperties.GetAutomationId(control) is { Length: > 0 } explicitId
                    ? explicitId : ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId()) == id);

    private static void Click(Window window, Control control)
    {
        Point center = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
        window.MouseMove(center);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }
}
