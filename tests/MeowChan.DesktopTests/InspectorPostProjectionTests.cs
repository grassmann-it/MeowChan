using System.Collections.Concurrent;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

public sealed class InspectorPostProjectionTests
{
    [Fact]
    public void AThreadContainingOnlyItsOpeningPostStillHasAnActionableDockRow()
    {
        ResourceId thread = new("4chan", "g", "100");
        CapturedPost only = new("100", 0, PostFieldPresence.All, Html: "Opening post");
        ArchivedThreadView view = new(new ArchiveThreadSummary(thread, "https://boards.4chan.org/g/thread/100",
            "", "", ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 1, 1), [only], decimalPostOrder: true);
        InspectorPostProjection projection = InspectorPostProjection.Build(view, null, 24, ReaderDateStyle.System,
            ReaderSpoilerMode.Hide, CancellationToken.None);

        Assert.Equal("100", Assert.Single(projection.DockPosts).Id);
        Assert.Contains("Opening post", Assert.Single(projection.DockPosts).Body!.Value.Text);
        ReaderPostVerdict[] hidden = [new(ReaderPostVisibility.Stub, ReaderPostMarks.None, null)];
        Assert.Empty(InspectorPostProjection.Build(view, hidden, 24, ReaderDateStyle.System,
            ReaderSpoilerMode.Hide, CancellationToken.None).DockPosts);
    }

    [Fact]
    public void OpeningPostUsesReaderFormattingAndRecentLimitSkipsConcealedPosts()
    {
        ArchivedThreadView thread = Thread("100",
            Post("100", "Opening<br><span class='quote'>&gt;green</span><br>https://example.org"),
            Post("101", "Old reply"), Post("102", "Visible <span class='spoiler'>secret</span>"),
            Post("103", "Stubbed reply"), Post("104", "Hidden reply"), Post("105", "Latest reply"));
        ReaderPostVerdict[] verdicts = new ReaderPostVerdict[thread.PostCount];
        verdicts[3] = new(ReaderPostVisibility.Stub, ReaderPostMarks.None, null);
        verdicts[4] = new(ReaderPostVisibility.Hidden, ReaderPostMarks.None, null);

        InspectorPostProjection projection = InspectorPostProjection.Build(thread, verdicts, 2,
            ReaderDateStyle.System, ReaderSpoilerMode.Hide, CancellationToken.None);

        InspectorOpeningPost opening = Assert.IsType<InspectorOpeningPost>(projection.Opening);
        Assert.Equal("100", opening.Post.PostId);
        Assert.Contains(opening.Body.Segments, segment => segment.Kind == ReaderBodySegmentKind.Greentext);
        Assert.Contains(opening.Body.Segments, segment => segment.Link?.Host == "example.org");
        Assert.Equal(new[] { "105", "102" }, projection.Recent.Select(post => post.Id));
        Assert.Contains("Visible", projection.Recent[1].Excerpt);
        Assert.DoesNotContain("secret", projection.Recent[1].Excerpt);

        verdicts[0] = new(ReaderPostVisibility.Stub, ReaderPostMarks.None, null);
        Assert.Null(InspectorPostProjection.Build(thread, verdicts, 2, ReaderDateStyle.System,
            ReaderSpoilerMode.Hide, CancellationToken.None).Opening);
    }

    [Theory]
    [InlineData("Hide", false)]
    [InlineData("Hover", false)]
    [InlineData("Always", true)]
    public void ExcerptsKeepTheConfigurableLinesAndBothTextsHonorTheSpoilerSetting(string spoilerSetting, bool showsSpoilers)
    {
        ArchivedThreadView thread = Thread("100", Post("100", "Opening"),
            Post("101", null),
            Post("102", "First line<br><span class='spoiler'>private text</span><br>Third line<br>Fourth line<br>Fifth line<br>Sixth line<br>Seventh line<br>Eighth line<br>Ninth line"));
        InspectorPostProjection projection = InspectorPostProjection.Build(thread, null, 5,
            ReaderDateStyle.System, Enum.Parse<ReaderSpoilerMode>(spoilerSetting), CancellationToken.None);

        InspectorRecentPost recent = projection.Recent[0];
        Assert.Contains("Third line", recent.Excerpt);
        Assert.Contains("Eighth line", recent.Excerpt);
        Assert.DoesNotContain("Ninth line", recent.Excerpt);
        Assert.Contains("Ninth line", recent.ExpandedText);
        Assert.Equal(showsSpoilers, recent.Excerpt.Contains("private text", StringComparison.Ordinal));
        Assert.Equal(showsSpoilers, recent.ExpandedText.Contains("private text", StringComparison.Ordinal));
        Assert.Empty(projection.Recent[1].ExpandedText);
        Assert.Empty(projection.Recent[1].Excerpt);
    }

    [Fact]
    public void PartialCaptureDoesNotPromoteAReplyToOpeningPost()
    {
        ArchivedThreadView thread = Thread("100", Post("101", "Reply"));
        InspectorPostProjection projection = InspectorPostProjection.Build(thread, null, 5,
            ReaderDateStyle.System, ReaderSpoilerMode.Hide, CancellationToken.None);

        Assert.Null(projection.Opening);
        Assert.Equal("101", Assert.Single(projection.Recent).Id);
    }

    [Fact]
    public void MediaOnlyKeepsTheOpeningPostAndExcludesTextOnlyRepliesFromJumps()
    {
        ArchivedThreadView thread = Thread("100", Post("100", "Opening"),
            Post("101", "Text only"), Post("102", "With media") with { Attachments = [new CapturedAttachment(0, "file")] });
        ReaderPostVerdict[]? verdicts = InspectorPostProjection.Classify(thread, CompiledPostFilters.Empty,
            CancellationToken.None, mediaOnly: true);

        InspectorPostProjection projection = InspectorPostProjection.Build(thread, verdicts, 5,
            ReaderDateStyle.System, ReaderSpoilerMode.Hide, CancellationToken.None);
        Assert.Equal("100", projection.Opening!.Post.PostId);
        Assert.Equal("102", Assert.Single(projection.Recent).Id);
        Assert.False(InspectorPostProjection.IsShown(verdicts, thread.FindPostIndex("101")));
    }

    [Fact]
    public void MediaCompletionChangesThumbnailInputsAndKeepsTheTextCapture()
    {
        MainWindow.InspectorThreadStamp first = new(new(42, new("4chan", "wg", "100"), 7), "/fixture", 0, 0);
        MainWindow.InspectorThreadStamp completed = first with { Saved = 1, Transferred = 1 };
        Assert.NotEqual(first, completed);
        Assert.Equal(first.Content, completed.Content);
        Assert.NotEqual(first.Content, completed.Content with { Revision = 8 });
    }

    [Fact]
    public Task GalleryContentSnapshotReadsOnWorkerAndRetriesOnUiContext() => ProjectionUiContext.RunAsync(async ui =>
    {
        using SemaphoreSlim readMayFinish = new(0);
        long generation = 0;
        int reads = 0;
        List<(int Reads, long Generation)> generationChecks = [];
        List<int> requestChecks = [];
        MainWindow.GalleryContentSnapshot? result = await MainWindow.GalleryContentSnapshot.ReadAsync(
            generation: () =>
            {
                AssertUiContext();
                long observed = Interlocked.Read(ref generation);
                generationChecks.Add((Volatile.Read(ref reads), observed));
                return observed;
            },
            read: () =>
            {
                Assert.Null(SynchronizationContext.Current);
                Assert.True(System.Threading.Thread.CurrentThread.IsThreadPoolThread, "Gallery content reads must run on a worker.");
                // The UI can release each read only after ReadAsync has suspended at its await.
                ui.Post(_ => readMayFinish.Release(), null);
                Assert.True(readMayFinish.Wait(TimeSpan.FromSeconds(10)), "The UI context did not release the gallery content read.");
                if (Interlocked.Increment(ref reads) == 1)
                    Interlocked.Increment(ref generation);
                return null;
            },
            current: () =>
            {
                AssertUiContext();
                requestChecks.Add(Volatile.Read(ref reads));
                return true;
            });
        Assert.Equal(2, reads);
        Assert.Equal([(0, 0L), (1, 1L), (1, 1L), (2, 1L)], generationChecks);
        Assert.Equal([0, 1, 1, 2], requestChecks);
        Assert.NotNull(result);
        Assert.Equal(1, result.Generation);

        void AssertUiContext()
        {
            Assert.Same(ui, SynchronizationContext.Current);
            Assert.False(System.Threading.Thread.CurrentThread.IsThreadPoolThread, "Gallery content decisions must stay on the UI context.");
        }
    });

    private sealed class ProjectionUiContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _posted = new();

        public override void Post(SendOrPostCallback callback, object? state) => _posted.Add((callback, state));

        // Keep captured continuations on the same non-pool owner, including the decision to retry.
        internal static Task RunAsync(Func<ProjectionUiContext, Task> test) => Task.Factory.StartNew(() =>
        {
            using ProjectionUiContext ui = new();
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(ui);
            try
            {
                Task running = test(ui);
                while (!running.IsCompleted)
                {
                    if (!ui._posted.TryTake(out var work, TimeSpan.FromSeconds(30)))
                        throw new TimeoutException("The projection UI context made no progress.");
                    work.Callback(work.State);
                }
                running.GetAwaiter().GetResult();
            }
            finally { SetSynchronizationContext(previous); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        public void Dispose() => _posted.Dispose();
    }

    private static ArchivedThreadView Thread(string id, params CapturedPost[] posts) =>
        new(new ArchiveThreadSummary(new("4chan", "wg", id), "https://boards.4chan.org/wg/thread/" + id, string.Empty,
            string.Empty, ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, posts.Length, 1), posts);

    private static CapturedPost Post(string id, string? html) => new(id, 0, PostFieldPresence.All, Html: html);
}
