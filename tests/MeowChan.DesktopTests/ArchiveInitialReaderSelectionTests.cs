using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class ArchiveInitialReaderSelectionTests
{
    [Fact]
    public async Task HiddenMediaBuildsNoNeighbourRowsInEitherDirection()
    {
        using ReaderArchiveTestFixture archive = new();
        const int center = 75;
        ResourceId id = new("synthetic", "board", "100");
        CapturedPost[] captured = Enumerable.Range(0, 151).Select(i => new CapturedPost(
            (100 + i).ToString(), i, PostFieldPresence.All, Html: "post >>101",
            Attachments: i == center ? [] : [new CapturedAttachment(0, "image.png")])).ToArray();
        ArchivedThreadView view = await archive.CaptureAsync(id, "Reader neighbours", captured);
        archive.Run(page =>
        {
            page.RegisterPostClassifier(new NeighbourStubs());
            Assert.True(page.ToggleReaderViewOption("reader.view.hide-media"));
            ReaderArchiveTestFixture.Load(page, view);
            BooruComponentDispatcher.Wait(page.WaitForReaderViewAsync());
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            var find = typeof(ArchivePage).GetMethod("NeighbourMediaPost", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Func<int, ArchivePostRow?>>(page);
            posts.SelectedIndex = center;
            ReaderPostRows hidden = Assert.IsType<ReaderPostRows>(posts.ItemsSource);
            int before = hidden.BuiltCount;
            Assert.Null(find(-1));
            Assert.Null(find(1));
            Assert.Equal(0, hidden.BuiltCount - before);
            Assert.Equal("175", page.CurrentReaderPostId);

            Assert.True(page.ToggleReaderViewOption("reader.view.hide-media"));
            BooruComponentDispatcher.Wait(page.WaitForReaderViewAsync());
            Assert.NotSame(hidden, posts.ItemsSource);
            Assert.Equal("175", page.CurrentReaderPostId);
            Assert.Equal("173", find(-1)?.Id);
            Assert.Equal("177", find(1)?.Id);
            Assert.False(posts.IsKeyboardFocusWithin);
        });
    }

    private sealed class NeighbourStubs : IReaderPostClassifier
    {
        public long Revision => 1;
        public bool UsesQuoteGraph => false;
        public bool IsActive(ResourceId thread) => true;
        public void Classify(ArchivedThreadView thread, ReaderQuoteGraph? quotes, ReaderPostVerdict[] verdicts, CancellationToken token)
        {
            verdicts[74] = new(ReaderPostVisibility.Stub, ReaderPostMarks.None, null);
            verdicts[76] = new(ReaderPostVisibility.Stub, ReaderPostMarks.None, null);
        }
    }

    [Fact]
    public async Task InitialEmbeddedReaderSelectsFirstRowWithoutKeyboardFocusAndEnablesFocusedMedia()
    {
        using ReaderArchiveTestFixture archive = new();
        ArchivedThreadView view = await SeedAsync(archive, "one");
        archive.Run(page =>
        {
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.Default with { Sidebar = false, FocusedEnlarge = true });
            ReaderArchiveTestFixture.Load(page, view);
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            ArchivePostRow first = Rows(posts).First();
            Assert.Same(first, posts.SelectedItem);
            Assert.Equal(first.Id, page.CurrentReaderPostId);
            Assert.False(posts.IsKeyboardFocusWithin);
            Assert.False(posts.AutoScrollToSelectedItem);
            Assert.True(posts.GetValue(ReaderPostLayout.FocusScalePercentProperty) > 100);
            Assert.Equal("first.png", first.Attachments[0].Attachment.MediaId);
        });
    }

    [Fact]
    public async Task RebuildingTheListRetainsSelectionButAnotherThreadWithOverlappingIdsStartsAtFirst()
    {
        using ReaderArchiveTestFixture archive = new();
        ArchivedThreadView first = await SeedAsync(archive, "one"), second = await SeedAsync(archive, "two");
        archive.Run(page =>
        {
            ReaderArchiveTestFixture.Load(page, first);
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            posts.SelectedItem = Rows(posts).Last();
            typeof(ArchivePage).GetMethod("RenderThread", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, null);
            Assert.Same(Rows(posts).Last(), posts.SelectedItem);
            ReaderArchiveTestFixture.Load(page, second);
            Assert.Same(Rows(posts).First(), posts.SelectedItem);
            Assert.False(posts.IsKeyboardFocusWithin);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnterOnAnEmptyOrInvalidFindQueryDoesNotActivateTheNextSearch(bool invalid)
    {
        using ReaderArchiveTestFixture archive = new();
        ArchivedThreadView view = await SeedAsync(archive, "find");
        archive.Run(page =>
        {
            Window window = new() { Content = page, Width = 1400, Height = 840 };
            window.Show();
            try
            {
                ReaderArchiveTestFixture.Load(page, view);
                BooruComponentDispatcher.WaitUntil(() => page.VisibleThreadProjection != null, "thread projection");
                page.FindControl<Button>("ReaderFindOpen")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TextBox query = page.FindControl<TextBox>("ReaderFindQuery")!;
                TextBlock position = page.FindControl<TextBlock>("ReaderFindPosition")!;
                page.ThreadFindDebounce = TimeSpan.Zero;
                query.Text = "stored";
                BooruComponentDispatcher.Wait(page.ThreadFindTask);
                Assert.Equal("0 / 3", position.Text);

                page.ThreadFindDebounce = TimeSpan.FromMinutes(1);
                query.Text = invalid ? new string('x', 513) : string.Empty;
                PressFindEnter();
                BooruComponentDispatcher.Wait(page.ThreadFindTask);
                Assert.Null(position.Text);

                page.ThreadFindDebounce = TimeSpan.Zero;
                query.Text = "text";
                BooruComponentDispatcher.Wait(page.ThreadFindTask);
                Assert.Equal("0 / 3", position.Text);
                PressFindEnter();
                Assert.Equal("1 / 3", position.Text);

                void PressFindEnter()
                {
                    KeyEventArgs enter = new() { Key = Key.Enter, RoutedEvent = InputElement.KeyDownEvent };
                    query.RaiseEvent(enter);
                    Assert.True(enter.Handled);
                }
            }
            finally { window.Close(); }
        }, hosted: true);
    }

    [Fact]
    public async Task ExplicitJumpWinsOverInitialFallbackAndSurvivesAnotherRender()
    {
        using ReaderArchiveTestFixture archive = new();
        ArchivedThreadView view = await SeedAsync(archive, "jump");
        archive.Run(page =>
        {
            typeof(ArchivePage).GetMethod("ShowCapturedView", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(page, [view, "p2"]);
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            Assert.Equal("p2", Assert.IsType<ArchivePostRow>(posts.SelectedItem).Id);
            typeof(ArchivePage).GetMethod("RenderThread", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, null);
            Assert.Equal("p2", Assert.IsType<ArchivePostRow>(posts.SelectedItem).Id);
            Assert.False(posts.IsKeyboardFocusWithin);
        });
    }

    private static IEnumerable<ArchivePostRow> Rows(ListBox posts) => (IEnumerable<ArchivePostRow>)posts.ItemsSource!;

    private static Task<ArchivedThreadView> SeedAsync(ReaderArchiveTestFixture archive, string threadId)
    {
        ResourceId id = new("synthetic-A", "board-A", threadId);
        CapturedPost[] posts = Enumerable.Range(0, 3).Select(i => new CapturedPost(
            "p" + i, i, PostFieldPresence.All, Html: "stored text " + i,
            Attachments: [new CapturedAttachment(0, "first.png", Url: "https://example.invalid/first.png")])).ToArray();
        return archive.CaptureAsync(id, "Initial reader selection", posts);
    }
}
