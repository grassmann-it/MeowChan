using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InspectorPostThumbnailRecoveryTests
{
    [Fact]
    public void ReplyThumbnailReturnsAfterItsMediaDirectoryReappears() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1,
            DownloadsPaused = true, WorkspaceMode = "Advanced", Language = "en", SaveUrlsOnExit = false,
            WindowWidth = 1440, WindowHeight = 920
        }.SaveConfig(profile.Path);

        const string url = "https://boards.4chan.org/g/thread/43";
        const string title = "Saved thread";
        ResourceId thread = new("4chan", "g", "43");
        using var opening = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false, resource: thread);
        using var reply = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "reply.png", mediaId: "778");
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile.Path, lease);
            // The opening post has an explicit binding. The legacy reply matches its manifest by URL.
            CapturedPost first = new("43", 0, PostFieldPresence.All, Html: "Opening post", Attachments: [opening.Attachment]);
            CapturedPost second = new("44", 1, PostFieldPresence.All, Html: "Reply",
                Attachments: [reply.Attachment with { ExpectedSize = null, ExpectedMd5 = null }]);
            await archive.CapturePreservingRevisionsAsync(new(thread, url, title, ThreadSourceState.Archived,
                DateTimeOffset.UnixEpoch, opening.Directory, [first, second]));
            await archive.RegisterThreadAsync(new(thread, url, title, reply.Directory, true, ThreadSourceState.Archived));
        }

        string offline = reply.Directory + "-offline";
        Directory.Move(reply.Directory, offline);
        try
        {
            using OfflineTransport transport = new();
            using HttpClient client = new(transport, disposeHandler: false);
            await using DesktopSessionHost host = new(profile.Path, [new FourChanImageBoard(client)],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            // Hold the single retry until the first bitmap is actually on screen.
            // A slow first layout can otherwise outlast the entire retry interval.
            IoManualClock retryClock = new(DateTimeOffset.UnixEpoch);
            await using MainWindow window = new(host) { Classes = { MotionPolicy.OffClass }, InspectorPostMediaClock = retryClock };
            DownloadWindowFixture downloads = new(window, host);
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            Assert.True(host.IsPaused);
            long watch = Assert.IsType<long>((await host.AddAsync(url)).WatchId);
            await BooruTestSupport.WaitAsync(() => window.VisibleThreads.Any(row => row.WatchId == watch), "the watched thread");
            downloads.Select(watch);
            if (!downloads.Find<Border>("WorkspaceInspector").IsVisible)
            {
                Button details = downloads.Find<Button>("DetailsToggleButton");
                Point point = details.TranslatePoint(new Rect(details.Bounds.Size).Center, window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }

            downloads.Layout();
            downloads.SelectInspectorTab("InspectorPostTab");
            ListBox recent = downloads.Find<ListBox>("InspectorRecentList");
            await BooruTestSupport.WaitAsync(() =>
            {
                downloads.Layout();
                return recent.ContainerFromIndex(0) is Control openingRow && HasBitmap(openingRow)
                    && recent.ContainerFromIndex(1) != null;
            }, "the inspector to apply the available opening thumbnail and show the reply");
            Assert.False(HasBitmap((Control)recent.ContainerFromIndex(1)!));
            object? posts = recent.ItemsSource;
            ThreadRow before = Assert.IsType<ThreadRow>(downloads.Threads.SelectedItem);
            var media = (before.Snapshot.DownloadDirectory, before.CompletedMedia, before.Snapshot.CompletedMedia);
            Assert.Equal(1, retryClock.ActiveTimers);
            long readsBeforeRecovery = window.InspectorReads.ManifestReads;
            retryClock.Advance(TimeSpan.FromMilliseconds(999));
            Assert.Equal(1, retryClock.ActiveTimers);

            Directory.Move(offline, reply.Directory);
            Assert.True(File.Exists(reply.Asset.Path));
            retryClock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal(0, retryClock.ActiveTimers);
            try
            {
                await BooruTestSupport.WaitAsync(() =>
                {
                    downloads.Layout();
                    return recent.ContainerFromIndex(1) is Control replyRow && HasReplyThumbnail(replyRow)
                        && recent.ContainerFromIndex(0) is Control openingRow && HasBitmap(openingRow);
                }, "the inspector to display the recovered reply bitmap on the same selection");
            }
            catch (TimeoutException error)
            {
                throw new InvalidOperationException(
                    $"Reply {reply.Asset.AssetId} was restored. Manifest reads: {readsBeforeRecovery} before restore, " +
                    $"{window.InspectorReads.ManifestReads} after restore. Same posts: {ReferenceEquals(posts, recent.ItemsSource)}.", error);
            }
            Assert.True(window.InspectorReads.ManifestReads > readsBeforeRecovery);
            Assert.Same(posts, recent.ItemsSource);
            ThreadRow after = Assert.IsType<ThreadRow>(downloads.Threads.SelectedItem);
            Assert.Equal(watch, after.WatchId);
            Assert.Equal(media, (after.Snapshot.DownloadDirectory, after.CompletedMedia, after.Snapshot.CompletedMedia));
        }
        finally
        {
            if (Directory.Exists(offline)) Directory.Move(offline, reply.Directory);
        }

        bool HasReplyThumbnail(Control row) => row.DataContext is InspectorRecentPost { Id: "44" }
            && row.GetVisualDescendants().OfType<Border>().Any(picture => picture is
                { Name: "RecentPostThumbnail", IsEffectivelyVisible: true, Background: ImageBrush { Source: Bitmap } }
                && picture.GetVisualAncestors().OfType<Border>().Any(frame =>
                    AutomationProperties.GetName(frame)?.EndsWith(reply.Asset.OriginalFileName!, StringComparison.Ordinal) == true));
    });

    private static bool HasBitmap(Control control) =>
        control.GetVisualDescendants().OfType<Border>().Any(picture => picture is
            { Name: "RecentPostThumbnail", IsEffectivelyVisible: true, Background: ImageBrush { Source: Bitmap } });

    private sealed class OfflineTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The paused inspector fixture requested network access.");
    }
}
