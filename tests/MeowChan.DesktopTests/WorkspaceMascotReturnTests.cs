using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class WorkspaceMascotReturnTests
{
    [Theory]
    [InlineData("Tagging")]
    [InlineData("Downloads")]
    [InlineData("Archive")]
    [InlineData("Media")]
    public void TheSameMascotRemainsVisibleAfterFastAndFullyRenderedGalleryReturns(string pageName) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            var capture = RateAndTagWindowFixture.View(media);
            GalleryEntry entry = Assert.Single(GallerySelection.Build(capture, [media.Snapshot]).Entries);
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "downloads"), FirstRunSetupVersion = 1,
                WorkspaceMode = "Advanced", DownloadsPaused = true, AutomaticUpdateChecks = false,
                TaggingPagePanel = false, MascotMode = Config.MascotModeBuiltin
            }.SaveConfig(profile.Path);
            await RateAndTagWindowFixture.SeedAsync(profile.Path, capture);

            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;

            MainWindow.WorkspacePage page = Enum.Parse<MainWindow.WorkspacePage>(pageName);
            TaggingPage? tagging = null;
            if (page == MainWindow.WorkspacePage.Tagging)
            {
                await session.EnqueueTagQueueAsync([Assert.IsType<TagQueueItem>(TagQueueItem.From(entry, DateTimeOffset.UnixEpoch))]);
                Assert.True(window.ShowTaggingPage());
                tagging = Assert.IsType<TaggingPage>(window.TaggingPage);
            }
            else Click(window.FindControl<Button>(pageName + "NavigationButton")!);
            Assert.Equal(page, window.SelectedPage);

            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            Image logo = window.FindControl<Image>("WorkspaceLogo")!;
            Bitmap bitmap = Assert.IsType<Bitmap>(logo.Source);
            AssertMascot(window, logo, bitmap);
            for (int cycle = 0; cycle < 10; ++cycle)
            {
                if (tagging != null)
                    await BooruTestSupport.WaitAsync(() => tagging.StartButton.IsEnabled, "the tagging queue to be ready");
                if (page == MainWindow.WorkspacePage.Archive)
                    await BooruTestSupport.WaitAsync(() => window.ArchivePage.IsEffectivelyVisible && !window.ArchivePage.IsBusy, "the archive to be ready");
                Task opening = page switch
                {
                    MainWindow.WorkspacePage.Tagging => tagging!.StartAsync(null),
                    MainWindow.WorkspacePage.Media => window.OpenMediaGalleryAsync([entry], entry.EntryKey, window.MediaPageForTests!.Grid),
                    _ => window.OpenGalleryAsync(capture.Summary.Id)
                };
                await BooruTestSupport.WaitAsync(() => host.IsVisible && host.Content is GalleryViewer, "the gallery to open");
                GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
                Assert.Equal(Enum.Parse<GalleryReturnTarget>(pageName), viewer.ReturnTarget);
                window.UpdateLayout();

                if (cycle % 2 == 1)
                {
                    await opening;
                    if (tagging != null) Assert.True(viewer.IsTaggingMode);
                    Assert.NotNull(viewer.GetGalleryVisualDescendants().OfType<Image>().Single(image => image.Name == "GalleryImage").Source);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    await Task.Delay(TimeSpan.FromMilliseconds(250), BooruComponentDispatcher.Cancellation);
                }

                CloseGallery(viewer);
                Assert.False(host.IsVisible);
                AssertMascot(window, logo, bitmap);
                await opening;
                await window.GalleryCleanupTask;
                await window.MediaReturnTask;
                Assert.Equal(page, window.SelectedPage);
                AssertMascot(window, logo, bitmap);
            }

            if (page == MainWindow.WorkspacePage.Archive)
            {
                Assert.NotNull(await window.OpenMediaGalleryAsync([entry], entry.EntryKey));
                // Simulate stale presentation while a viewer owns the workspace. The return must
                // reconcile the header even when there is no new theme or mascot notification.
                logo.Source = null;
                logo.IsVisible = false;
                ContextGestures.KeyStroke(Assert.IsType<GalleryViewer>(host.Content), Key.Escape, PhysicalKey.Escape);
                Assert.False(host.IsVisible);
                await window.GalleryCleanupTask;
                AssertMascot(window, logo, bitmap);

                await window.ArchivePage.OpenReaderOnThreadAsync(capture.Summary.Id,
                    () => window.ArchivePage.OpenReaderRequested!.Invoke(null), capture);
                Assert.True(window.FindControl<ContentControl>("ReaderHost")!.IsVisible);
                window.ArchivePage.CloseReaderRequested!.Invoke();
                AssertMascot(window, logo, bitmap);

                Window dialog = DialogPrompt.BuildNotice("Mascot", "Modal test", "Close");
                Task dismissed = dialog.ShowDialog(window);
                try
                {
                    Assert.True(dialog.IsVisible);
                    window.PlatformImpl!.Deactivated?.Invoke();
                    AssertMascot(window, logo, bitmap);
                }
                finally { dialog.Close(); }
                await dismissed;
                window.PlatformImpl!.Activated?.Invoke();
                AssertMascot(window, logo, bitmap);

                await window.OpenMediaGalleryAsync([entry], entry.EntryKey);
                try
                {
                    MascotStore.SetMode(Config.MascotModeHidden);
                    CloseGallery(Assert.IsType<GalleryViewer>(host.Content));
                    await window.GalleryCleanupTask;
                    AssertMascot(window, logo, bitmap);
                }
                finally { MascotStore.SetMode(Config.MascotModeBuiltin); }
                AssertMascot(window, logo, bitmap);
            }
        }, timeout: TimeSpan.FromSeconds(60));

    private static void AssertMascot(Window window, Image logo, Bitmap bitmap)
    {
        window.UpdateLayout();
        Assert.True(logo.IsVisible && logo.IsEffectivelyVisible);
        Assert.Equal(1d, logo.Opacity);
        Assert.Same(bitmap, logo.Source);
        Assert.True(logo.Bounds.Width > 0 && logo.Bounds.Height > 0);
        Assert.Same(logo, Assert.Single(window.GetVisualDescendants().OfType<Image>(), image => image.Name == "WorkspaceLogo"));
    }

    private static void CloseGallery(GalleryViewer viewer) => Click(Assert.Single(
        viewer.GetGalleryVisualDescendants().OfType<Button>(), button => button.Name == "GalleryClose"));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
