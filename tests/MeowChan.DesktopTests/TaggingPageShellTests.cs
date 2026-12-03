using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class TaggingPageShellTests
{
    [Fact]
    public void AQueuedArchiveOccurrenceCanBeRatedAndFavoritedAfterRecapture() => WithTaggingPage(true, async (window, session, key) =>
    {
        ToggleButton favorite = Find<ToggleButton>(window, "ReaderMediaSidebarFavorite");
        ToggleButton thirdStar = Find<ToggleButton>(window, "ReaderMediaSidebarDecisionRating3");
        await WaitAsync(window, () => favorite.IsEffectivelyEnabled && thirdStar.IsEffectivelyEnabled
            && thirdStar.IsEffectivelyVisible, "sidebar decisions after verifying the saved picture");
        AssertFavoriteHelp(favorite, "viewer.favorite.add");

        Point starCenter = thirdStar.TranslatePoint(new Rect(thirdStar.Bounds.Size).Center, window)!.Value;
        window.MouseMove(starCenter);
        window.UpdateLayout();
        starCenter = thirdStar.TranslatePoint(new Rect(thirdStar.Bounds.Size).Center, window)!.Value;
        window.MouseDown(starCenter, MouseButton.Left);
        window.MouseUp(starCenter, MouseButton.Left);
        await WaitAsync(window, () => session.GetMediaRating(key) == 3 && thirdStar.IsChecked == true, "rating from the sidebar star");

        Assert.True(Find<ListBoxItem>(window, "TaggingListEntry1").Focus());
        Press(window, PhysicalKey.Digit4);
        await WaitAsync(window, () => session.GetMediaRating(key) == 4
            && Find<ToggleButton>(window, "ReaderMediaSidebarDecisionRating4").IsChecked == true, "rating from digit 4");

        Assert.True(Find<ListBoxItem>(window, "TaggingListEntry1").Focus());
        Press(window, PhysicalKey.F);
        await WaitAsync(window, () => session.GetFavorites().Any(entry => entry.Key == key) && favorite.IsChecked == true,
            "favorite from F");
        AssertFavoriteHelp(favorite, "viewer.favorite.remove");

        static void AssertFavoriteHelp(ToggleButton favorite, string labelKey)
        {
            string tip = Texts.T(labelKey) + " · F";
            Assert.Equal(tip, ToolTip.GetTip(favorite));
            Assert.Equal(tip, AutomationProperties.GetHelpText(favorite));
        }
    });

    [Theory]
    [InlineData(1440)]
    [InlineData(760)]
    public void StartingTheFocusWalkFromTheQueueReturnsToTheStartButtonAndKeepsSelection(int width) =>
        WithTaggingPage(false, async (window, _, _) =>
        {
            BooruReviewTestPlatform.Resize(window, width);
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            ListBox list = page.ShownList;
            list.SelectedIndex = 0;
            TaggingQueueRow selected = Assert.IsType<TaggingQueueRow>(list.SelectedItem);
            Button start = Find<Button>(window, "TaggingStart");
            Assert.True(start.Focus());
            Press(window, PhysicalKey.Space);

            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            await WaitAsync(window, () => host.IsVisible && host.Content is GalleryViewer { IsTaggingMode: true }, "the focus queue walk");
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
            Assert.True(viewer.ShownChromePlan.DecisionRow);
            Assert.False(viewer.ShownChromePlan.Info);

            Button close = Find<Button>(viewer, "GalleryClose");
            Assert.True(close.Focus());
            Press(window, PhysicalKey.Enter);
            await WaitAsync(window, () => !host.IsVisible && start.IsFocused, "keyboard focus on the original start button");
            Assert.Equal(selected.Key, Assert.IsType<TaggingQueueRow>(list.SelectedItem).Key);
        });

    [Theory]
    [InlineData(Config.MediaPanelMinimumPageWidthMinimum, 886)] // 640 DIP for the list, 6 for the splitter, 240 for the sidebar.
    [InlineData(Config.MediaPanelMinimumPageWidthDefault, Config.MediaPanelMinimumPageWidthDefault)]
    public void SidebarShortcutsWorkWhileTheTaggingSidebarIsClosed(int minimumPageWidth, int effectiveMinimumWidth) => WithTaggingPage(false, async (window, session, _) =>
    {
        ToggleButton toggle = Find<ToggleButton>(window, "TaggingPanelToggle");
        Assert.False(toggle.IsChecked);

        bool autoHide = session.Config.MediaSidebarAutoHide;
        Press(window, PhysicalKey.A, RawInputModifiers.Shift);
        await WaitAsync(window, () => session.Config.MediaSidebarAutoHide != autoHide, "autohide choice from Shift+A");
        Assert.False(toggle.IsChecked);

        BooruReviewTestPlatform.Resize(window, 850);
        Press(window, PhysicalKey.I, RawInputModifiers.Shift);
        await WaitAsync(window, () => session.Config.TaggingPagePanel && session.Config.SidebarFactsVisible, "sidebar and facts choice from Shift+I");
        Assert.Equal(Texts.T("media.layout.panel.collapsed", effectiveMinimumWidth), Find<TextBlock>(window, "TaggingStatus").Text);
        Assert.False(Find<Control>(window, "TaggingPanel").IsEffectivelyVisible);

        BooruReviewTestPlatform.Resize(window, 1440);
        await WaitAsync(window, () => Find<Control>(window, "ReaderMediaSidebarFacts").IsEffectivelyVisible, "sidebar facts after widening");
    }, minimumPageWidth: minimumPageWidth);

    [Fact]
    public void ShutdownKeepsTheProfileUntilTheTaggingPlayerReleasesIt() => WithTaggingPage(true, async (window, session, _) =>
    {
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(page.PanelVideo);
        HeldPlayer player = new();
        Assert.True(await page.PanelVideoController.PlayAsync(slot, () => player));

        Task shutdown = window.DisposeAsync().AsTask();
        try
        {
            await WaitAsync(window, () => player.Releasing.Task.IsCompleted || shutdown.IsCompleted, "tagging player release during shutdown");
            Assert.False(session.IsProfileReleased);
            Assert.True(player.Releasing.Task.IsCompleted);
            Assert.False(shutdown.IsCompleted);
        }
        finally
        {
            player.FinishRelease.TrySetResult();
            await shutdown;
        }
        Assert.True(session.IsProfileReleased);
    });

    [Fact]
    public void SavingReaderQuickSettingsUpdatesBothExistingSidebarControllers()
    {
        string waitingFor = "the Tagging queue in the shell";
        WithTaggingPage(true, async (window, session, key) =>
        {
            TaggingPage tagging = Assert.IsType<TaggingPage>(window.TaggingPage);
            waitingFor = "the Media page to open";
            ShowPage("MediaNavigationButton");
            MediaPage media = Assert.IsType<MediaPage>(window.MediaPageForTests);
            foreach (ReaderInlineVideoController controller in new[] { tagging.PanelVideoController, media.PanelVideoController })
                Assert.Equal((true, true, false), SidebarOptions(controller));

            waitingFor = "the archive reader to load the thread";
            ShowPage("ArchiveNavigationButton");
            ArchivePage reader = window.ArchivePage;
            await reader.LoadThreadAsync(key.Thread);
            window.UpdateLayout();
            waitingFor = "the Reader quick settings popover";
            reader.OpenReaderQuickSettings();
            Assert.True(reader.IsQuickSettingsOpen);
            QuickSettingsSurface surface = reader.ReaderQuickSettings!.Surface;
            Find<CheckBox>(surface, "ReaderQuickSettings" + SettingsFieldId.ReaderSidebarVideoAutoplay).IsChecked = false;
            Find<CheckBox>(surface, "ReaderQuickSettings" + SettingsFieldId.ReaderSidebarVideoLoop).IsChecked = false;
            Find<CheckBox>(surface, "ReaderQuickSettings" + SettingsFieldId.ReaderSidebarVideoStartMuted).IsChecked = true;
            Find<Button>(surface, "ReaderQuickSettingsClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            waitingFor = "the Reader quick settings save";
            await reader.FlushQuickSettingsAsync();

            Assert.Equal((false, false, true), (session.Config.ReaderSidebarVideoAutoplay, session.Config.ReaderSidebarVideoLoop,
                session.Config.ReaderSidebarVideoStartMuted));
            Assert.Equal((false, false, true), SidebarOptions(tagging.PanelVideoController));
            Assert.Equal((false, false, true), SidebarOptions(media.PanelVideoController));

            waitingFor = "the shell to shut down after the quick settings save";

            void ShowPage(string id) => Find<Button>(window, id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            static (bool Autoplay, bool Loop, bool Muted) SidebarOptions(ReaderInlineVideoController controller) =>
                (controller.Options.SidebarAutoplay, controller.Options.SidebarLoop, controller.Options.SidebarStartMuted);
        }, () => waitingFor);
    }

    private sealed class HeldPlayer : IReaderInlineVideoPlayer
    {
        internal TaskCompletionSource Releasing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource FinishRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsPlaying => true;
        public Task StartAsync() => Task.CompletedTask;
        public Task PlayAsync() => Task.CompletedTask;
        public Task PauseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            Releasing.TrySetResult();
            return new ValueTask(FinishRelease.Task);
        }
    }

    private static void WithTaggingPage(bool panelEnabled, Func<MainWindow, DesktopSessionHost, FavoriteAssetKey, Task> test,
        Func<string>? waitingFor = null, int minimumPageWidth = Config.MediaPanelMinimumPageWidthDefault) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruComponentDispatcher.Wait(RunAsync());

            async Task RunAsync()
            {
                using TempDirectory profile = new();
                using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
                ArchivedThreadView capture = RateAndTagWindowFixture.View(media);
                new Config
                {
                    DownloadPath = Path.Combine(profile.Path, "downloads"), FirstRunSetupVersion = 1, DownloadsPaused = true,
                    WorkspaceMode = "Advanced", Language = "en", TaggingPageView = "List", TaggingPagePanel = panelEnabled,
                    MediaSidebarFacts = false, MediaSidebarAutoHide = false, MediaPanelMinimumPageWidth = minimumPageWidth
                }.SaveConfig(profile.Path);
                await RateAndTagWindowFixture.SeedAsync(profile.Path, capture);
                TagQueueItem item = Assert.IsType<TagQueueItem>(
                    TagQueueItem.From(Assert.Single(GallerySelection.Build(capture, [media.Snapshot]).Entries), DateTimeOffset.UnixEpoch));
                await RateAndTagWindowFixture.SeedAsync(profile.Path, capture);

                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                await session.StartAsync();
                await using (ArchiveReader reader = await session.OpenArchiveReaderAsync())
                {
                    ArchivedThreadView archived = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(item.Thread));
                    Assert.True(archived.Summary.Revision > 0);
                }
                await session.EnqueueTagQueueAsync([item]);
                await using MainWindow window = new(session) { Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass } };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask;
                Assert.True(window.ShowTaggingPage());
                await WaitAsync(window, () => window.TaggingPage is { IsBusy: false, Queue.Count: 1 }, "Tagging queue in the shell");
                FavoriteAssetKey key = FavoriteAssetKey.From(item.Thread, media.Asset);
                await test(window, session, key);
            }
        }, waitingFor);

    private static T Find<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control =>
            (AutomationProperties.GetAutomationId(control) is { Length: > 0 } automationId
                ? automationId : ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId()) == id);

    private static Task WaitAsync(Window window, Func<bool> condition, string expected) => BooruTestSupport.WaitAsync(() =>
    {
        window.UpdateLayout();
        return condition();
    }, expected);

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
    }
}
