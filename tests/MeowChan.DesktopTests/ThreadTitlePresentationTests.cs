using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using MeowChan.Archive;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ThreadTitlePresentationTests
{
    private static readonly ResourceId Thread = new("4chan", "s", "22506707");

    [Fact]
    public void TransferProgressDoesNotChangeTheOpeningTitleRead()
    {
        ThreadSnapshot snapshot = new(Thread, "", "", "", ThreadActivity.Pending, ThreadSourceState.Active,
            null, 2, 0, new Dictionary<string, FailureInfo>(), null, new(0, 0))
            { DisplayTitleSource = new("", "opening", "opening") };
        var first = DownloadThreadTitleBlock.TitleIdentity(snapshot);
        Assert.Equal(first, DownloadThreadTitleBlock.TitleIdentity(snapshot with { CompletedMedia = 1 }));
        Assert.NotEqual(first, DownloadThreadTitleBlock.TitleIdentity(snapshot with { LastCheckAtUtc = DateTimeOffset.UtcNow }));
        Assert.NotEqual(first, DownloadThreadTitleBlock.TitleIdentity(snapshot with { DisplayTitleSource = new("", "other", "other") }));
    }

    [Fact]
    public void TaggingRefreshesSourceFactsWhenTheTitleArrives() => ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
    {
        ReaderMediaSidebar panel = new();
        panel.SetSourceFacts("old", "author", null, 100, null, null);
        TaggingPage.PresentTaggingSource(panel, "new title");
        var facts = Assert.IsType<StackPanel>(panel.FactsFlyout.Body.Content);
        var values = facts.GetVisualDescendants().OfType<SelectableTextBlock>();
        Assert.Contains(values, text => text.Name == "ReaderMediaSidebarFactLocation" && text.Text == "new title");
        Assert.Contains(values, text => text.Name == "ReaderMediaSidebarFactAuthor" && text.Text == "author");
    });

    public static IEnumerable<object?[]> Cases()
    {
        yield return ["Subject", "Different text", false, false, "Subject"];
        yield return ["", "Hello<br>world", false, false, "Hello world"];
        yield return ["", null, false, false, "No. 22506707"];
        yield return ["", "<a href='#p9'>&gt;&gt;9</a> <a href='https://example.test/'>Link</a>", false, false, "No. 22506707"];
        yield return ["", "<s>secret</s>", false, false, "No. 22506707"];
        yield return ["", "Public <s>secret</s>", true, false, "Public secret"];
        yield return ["", "Filtered opening", true, true, "No. 22506707"];
        yield return ["", new string('x', 500), false, false, new string('x', 160) + "…"];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheMediaHeaderAndTileUseTheSameProjectedTitle(
        string subject, string? html, bool showSpoilers, bool filtered, string expected) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.SetLanguage("en");
            using TempDirectory directory = new();
            using ProfileLease lease = ProfileLease.Acquire(directory.Path);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(Thread, "https://boards.4chan.org/s/thread/22506707", subject,
                ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory.Path,
                [new CapturedPost(Thread.Thread!, 0, PostFieldPresence.Html, Html: html)]));
            await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
            ArchivedThreadView view = (await reader.ReadThreadAsync(Thread))!;
            var options = new MediaPostReadingOptions(filtered ? CompiledPostFilters.Compile(new PostFilterSnapshot(1,
                HiddenPostsAction.Stub, [], [new HiddenPost(Thread, Thread.Thread!, false, DateTimeOffset.UnixEpoch)],
                PostFilterStoreState.Ready)) : CompiledPostFilters.Empty, default,
                showSpoilers ? ReaderSpoilerMode.Always : ReaderSpoilerMode.Hide);
            var lookup = new ThreadTitleLookup(token => ArchiveReader.OpenAsync(directory.Path, token));
            MediaLibraryEntry entry = MediaTagCountsTests.Entry(1) with
                { Thread = Thread, ThreadTitle = subject, ThreadRevision = view.Summary.Revision };
            string? loaded = await lookup.ReadAsync(entry, options, BooruComponentDispatcher.Cancellation);
            Assert.Equal(expected, ThreadTitlePresentation.Display(Thread, subject,
                ThreadTitlePresentation.OpeningText(view, options, default)));

            Assert.Equal(expected == "No. 22506707" ? null : LocalReadingPosition.CleanTitle(expected),
                ArchivePage.ReadingHistoryTitle(Thread, expected));

            var sidebar = new ReaderMediaSidebar();
            sidebar.AttachMediaPostDock((stage, _, _, _) => new MediaPostDock(stage, new MediaPostRepliesView(includeOpening: true)));
            sidebar.DescribeMediaHeader(ThreadTitlePresentation.MediaHeader(entry));
            var row = new MediaLibraryTileRow(new MediaLibraryTile(entry, [entry]), 0);
            var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tile = new MediaLibraryTileView(MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.Source), stretchToCell: false)
                { ThreadTitleLoader = (_, token) => release.Task.WaitAsync(token), DataContext = row };
            Grid layout = new() { ColumnDefinitions = new("*,*"), Children = { sidebar, tile } };
            Grid.SetColumn(tile, 1);
            var window = new Window { Width = 900, Height = 480, Content = layout };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var location = Assert.Single(sidebar.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Name == "ReaderMediaSidebarMeta");
                var caption = Assert.IsType<TextBlock>(Assert.Single(tile.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == "MediaTileThread").Content);
                Assert.Equal("/s/ · " + (subject.Length == 0 ? "No. 22506707" : subject), location.Text);
                Assert.Equal(row.ThreadLabel, caption.Text);
                double height = location.Bounds.Height;
                double tileHeight = caption.Bounds.Height;
                sidebar.DescribeMediaHeader(ThreadTitlePresentation.MediaHeader(entry, loaded));
                release.SetResult(loaded);
                string threadLabel = Texts.T("media.tile.thread", expected);
                BooruComponentDispatcher.WaitUntil(() => caption.Text == threadLabel, "the rendered Media tile title");
                ContextGestures.Settle(window);
                Assert.Equal("/s/ · " + expected, location.Text);
                Assert.Contains(threadLabel, AutomationProperties.GetName(tile));
                Assert.Equal(height, location.Bounds.Height);
                Assert.Equal(tileHeight, caption.Bounds.Height);
            }
            finally { window.Close(); }
        });
}
