using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderSideStageTests
{
    [Theory]
    [InlineData(false, 1380, 860)]
    [InlineData(false, 1920, 1040)]
    [InlineData(true, 1380, 860)]
    [InlineData(true, 1920, 1040)]
    public void EmbeddedAndLargeReaderFitBothSideStages(bool largeReader, int width, int height) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            page.ArchiveThreadListHiddenPreference = true;
            var sections = new MediaSectionPreferences().RestoreAutomatic();
            page.ArchiveSectionPreferences = sections;
            page.ReaderSectionPreferences = sections;
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
            {
                ReaderMediaSidebar = true, ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                ReaderMediaSidebarWidth = 360, ReaderMediaSidebarPlacement = MediaSidebarPlacement.Right
            }));
            Control content = largeReader ? page.DetachReader() : page;
            var window = new Window { Width = width, Height = height, Content = content };
            using var landscapePicture = new RenderTargetBitmap(new PixelSize(600, 300));
            using var portraitPicture = new RenderTargetBitmap(new PixelSize(300, 600));
            try
            {
                window.Show();
                ResourceId id = new("4chan", "g", "500");
                ArchivedThreadView thread = new(new ArchiveThreadSummary(id, "https://boards.4chan.org/g/thread/500",
                    "Stage", "", ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 1, 1),
                    [new CapturedPost("500", 0, PostFieldPresence.All,
                        Attachments: [new CapturedAttachment(0, "picture", OriginalFileName: "picture.png")])],
                    decimalPostOrder: true);
                await page.LoadThreadAsync(id, true, thread);
                page.FindControl<ListBox>("ArchivePosts")!.SelectedIndex = 0;
                ContextGestures.Settle(window);
                await page.MediaLoadTask;
                await page.MediaSidebarTask;
                var sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                var stage = Assert.Single(sidebar.GetVisualDescendants().OfType<MediaStageLayout>());
                foreach (var side in new[] { MediaSidebarPlacement.Right, MediaSidebarPlacement.Left })
                {
                    page.ApplyReaderMediaPreferences(page.ReaderMedia with
                    {
                        SidebarPlacement = side, SidebarRight = side == MediaSidebarPlacement.Right
                    });
                    ContextGestures.Settle(window);
                    await page.MediaSidebarTask;
                    foreach (var (picture, landscape) in new[] { (landscapePicture, true), (portraitPicture, false) })
                    {
                        PixelSize pixels = picture.PixelSize;
                        string key = landscape ? "fixture-landscape" : "fixture-portrait";
                        sidebar.SetPostWithoutMedia(false);
                        sidebar.Describe("No. 500", "picture.png", $"{pixels.Width}×{pixels.Height}", true, mediumKey: key);
                        sidebar.SetImageVerification(true);
                        sidebar.SetTags(["fixture tag"], null);
                        sidebar.LoadMetadata(_ => Task.FromResult(key), _ => true,
                            () => sidebar.DescribedMediumKey == key, _ => { });
                        sidebar.ShowPicture(picture, _ => { }, playable: false,
                            double.PositiveInfinity, double.PositiveInfinity, key, pixels);
                        await sidebar.MetadataTask;
                        await BooruTestSupport.WaitAsync(() => sidebar.CanExposeStageSections && !stage.Loading,
                            "the current picture and sections");
                        ContextGestures.Settle(window);
                        Assert.False(stage.Horizontal);
                        double free = stage.Bounds.Height - DockStageMetrics.BandHeight;
                        double headers = stage.Sections.Sections.Where(section => section.IsVisible)
                            .Sum(section => section.Header.Bounds.Height);
                        double expected = Math.Min(free - headers, Math.Ceiling(stage.Bounds.Width / (landscape ? 2 : 0.5)));
                        Assert.Equal(expected, sidebar.StageBar!.Bounds.Top, 0);
                        Assert.True(stage.Sections.IsVisible);
                        Assert.True(stage.Sections.UsingAutomatic);
                        Assert.Equal(side == MediaSidebarPlacement.Right, sidebar.TranslatePoint(default, window)!.Value.X > width / 2);
                    }
                }
            }
            finally
            {
                if (largeReader) { window.Content = null; page.AttachReader(content); }
                window.Close();
                page.EndLifetime();
            }
        });
}
