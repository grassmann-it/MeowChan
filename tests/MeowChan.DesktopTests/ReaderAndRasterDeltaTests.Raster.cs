using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Ratings;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// P-058: only the newest filter revision is published, the grid realizes viewport plus overscan, rows stay stable, and one tag delta is
// patched while selection, keyboard focus and order are bound again.
public partial class ReaderAndRasterDeltaTests
{
    private const int RasterLarge = 100_000;
    private static readonly DateTimeOffset RasterDay = new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid RasterCat = Guid.Parse("00000000-0000-0000-0000-0000000058a1");

    [Fact]
    public void MediaGridArrowsCrossTheRowBoundaryInBothDirections() => RasterRun(32, (page, window, _) =>
    {
        GridRowNavigationAssertions.CrossFirstRow(page.Grid, window);
        return Task.CompletedTask;
    });

    [Fact]
    public void ThePublishedTagResolverDoesNotKeepEarlierCountIndexesAlive() => RasterRun(32, async (page, window, library) =>
    {
        MediaLibraryEntry tagged = library.Entries[10];
        library.Tag(tagged);
        page.RefreshUserData();
        await page.PresentTask;
        page.RestoreBooruMode(true, MediaTagListSort.Count);
        await page.TagCountTask;

        var old = new List<WeakReference<MediaTagCountIndex>>();
        MediaLibraryEntry[] entries = library.Entries;
        for (int generation = 0; generation < 10; generation++)
        {
            old.Add(WeakCountIndex(page));
            MediaLibraryEntry fresh = MediaTagCountsTests.Entry(100 + generation) with { Sha256 = (100 + generation).ToString("x64") };
            entries = [.. entries.Skip(1), fresh];
            page.ShowSnapshotForTests(new MediaLibrarySnapshot(entries, [], [], complete: true));
            await page.PresentTask;
            await page.TagCountTask;
            Assert.Equal(31, CountIndex(page).Reused);
            Assert.Equal(32, page.TagCounts!.Media);
            MediaTagCount tag = Assert.Single(page.TagCounts.Own);
            Assert.Equal(("cat", 1), (tag.Name, tag.Count));
        }

        old.Add(await PublishLastTagChangeAsync(page, library));

        Assert.Equal(11, old.Count);
        // Let the completed count's dispatcher continuation unwind before testing reachability.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(old, reference => Assert.False(reference.TryGetTarget(out _)));
        GC.KeepAlive(page);
    });

    private static async Task<WeakReference<MediaTagCountIndex>> PublishLastTagChangeAsync(MediaPage page, RasterLibrary library)
    {
        library.Tag(library.Entries[11]);
        WeakReference<MediaTagCountIndex> previous = WeakCountIndex(page);
        page.RefreshUserData();
        await page.PresentTask;
        await page.TagCountTask;
        Assert.Equal(0, CountIndex(page).Reused);
        Assert.Equal(2, Assert.Single(page.TagCounts!.Own).Count);
        return previous;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<MediaTagCountIndex> WeakCountIndex(MediaPage page) => new(CountIndex(page));

    private static MediaTagCountIndex CountIndex(MediaPage page) => Assert.IsType<MediaTagCountIndex>(
        typeof(MediaPage).GetField("_tagCountIndex", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));

    [Fact]
    public void RasterTenFastFilterChangesPublishOnlyTheLastResultAndCancelTheEarlierScans() => RasterRun(RasterLarge, async (page, _, library) =>
    {
        int runs = page.PresentRunCount, presented = page.PresentCount;
        int cancelled = page.CancelledPresentRuns, discarded = page.DiscardedPresentResults;
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Every background run waits after its rows until released; a replaced run is cancelled while it waits (or earlier, in its scan).
        page.PresentGate = (_, token) => release.Task.WaitAsync(token);
        try
        {
            for (int source = 0; source < 10; source++) Assert.Null(page.AddFilterTerm(MediaFilterTerm.Source("s" + source)));
            Assert.Equal(presented, page.PresentCount);
            Assert.True(page.PublishedFilterRevision < page.FilterRevision);
        }
        finally { release.TrySetResult(); }
        await page.PresentTask;
        page.PresentGate = null;
        int started = page.PresentRunCount - runs;
        Assert.True(started >= 10, "every filter change starts a background run over the large index");
        await BooruTestSupport.WaitAsync(() => page.CancelledPresentRuns - cancelled + page.DiscardedPresentResults - discarded == started - 1,
            "the replaced runs to end without publishing", 20_000);

        Assert.Equal(presented + 1, page.PresentCount);
        Assert.Equal(page.FilterRevision, page.PublishedFilterRevision);
        Assert.Equal(RasterLarge / 10, page.ShownEntries.Count);
        Assert.All(page.ShownEntries, entry => Assert.Equal("s9", entry.Thread.Source));
        Assert.Equal(MediaLibraryView.Select(library.Entries.Where(entry => entry.Thread.Source == "s9"),
            MediaLibrarySort.ByThread, includeMissing: false), page.ShownEntries);
    }, TimeSpan.FromMinutes(3));

    [Fact]
    public void RasterRealizesOnlyTheViewportAndPatchesATagDeltaWithSelectionAndFocusBoundAgain() => RasterRun(RasterLarge, async (page, window, library) =>
    {
        MediaTilePanel panel = RasterPanel(page);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        int budget = panel.RealizationBudget;
        Assert.InRange(budget, 1, 1_000);
        Assert.InRange(panel.RealizedContainerCount, 1, budget);
        // Of 100,000 rows only the realized ones (and nothing else, nothing is selected) read their state.
        Assert.InRange(page.RealizedRowStates, 1, budget);

        page.Grid.Selection.SelectRange(1, 3);
        Control focused = page.Grid.ContainerFromIndex(1) ?? throw new InvalidOperationException("Tile 1 is not realized.");
        Assert.True(focused.Focus(NavigationMethod.Tab));
        MediaLibraryTileKey focusedKey = MediaLibraryTileKey.Of(page.Tiles[1]);
        MediaLibraryEntry[] order = page.ShownEntries.ToArray();
        MediaLibraryEntry target = order[2];
        int presented = page.PresentCount, patches = page.TagDeltaPatches, fallbacks = page.TagDeltaFallbacks;
        int reused = page.ReusedRows, created = page.CreatedRows, states = page.RealizedRowStates;

        library.Tag(target);
        page.RefreshUserData();
        await page.PresentTask;
        await BooruTestSupport.WaitAsync(() => page.PresentCount > presented, "the tag delta to be presented", 20_000);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        // The delta was patched: same tiles in the same order, one new row, every other row object kept at its position.
        Assert.Equal(patches + 1, page.TagDeltaPatches);
        Assert.Equal(fallbacks, page.TagDeltaFallbacks);
        Assert.Equal(order, page.ShownEntries);
        Assert.Equal(1, page.CreatedRows - created);
        Assert.Equal(order.Length - 1, page.ReusedRows - reused);
        Assert.InRange(page.RealizedRowStates - states, 0, 1 + page.Grid.Selection.Count);
        Assert.InRange(panel.RealizedContainerCount, 1, panel.RealizationBudget);
        MediaLibraryTileRow tagged = RasterRows(page)[2];
        Assert.Same(target, tagged.Entry);
        Assert.Contains("cat", tagged.State!.MediaTags);
        // Selection and keyboard focus are bound to the same tiles after the containers were recycled.
        Assert.Equal(new[] { 1, 2, 3 }, page.Grid.Selection.SelectedIndexes.Order());
        await BooruTestSupport.WaitAsync(() => RasterFocusedKey(window) == focusedKey, "the focus to return to the same tile");
    }, TimeSpan.FromMinutes(3));

    [Fact]
    public void RasterKeyboardSelectAllAndATagDeltaDuringARunningFilterEndOnTheLastResult() => RasterRun(RasterLarge, async (page, window, library) =>
    {
        int presented = page.PresentCount, patches = page.TagDeltaPatches;
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        page.PresentGate = (_, token) => release.Task.WaitAsync(token);
        MediaLibraryEntry target = library.Entries.First(entry => entry.Thread.Source == "s3");
        try
        {
            Assert.Null(page.AddFilterTerm(MediaFilterTerm.Source("s3")));
            // Primary+A while the filter runs means every tile of the coming list.
            int priorSelection = page.Grid.Selection.Count;
            KeyEventArgs selectAll = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = Key.A, Source = page.Grid,
                KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control
            };
            page.Grid.RaiseEvent(selectAll);
            Assert.True(selectAll.Handled);
            Assert.Equal(priorSelection, page.Grid.Selection.Count);
            // The own tags change while the filter is still running: no patch onto the old filter, the newest revision wins.
            library.Tag(target);
            page.RefreshUserData();
        }
        finally { release.TrySetResult(); }
        await page.PresentTask;
        page.PresentGate = null;
        await BooruTestSupport.WaitAsync(() => page.PublishedFilterRevision == page.FilterRevision, "the newest revision to be published", 20_000);

        Assert.Equal(presented + 1, page.PresentCount);
        Assert.Equal(patches, page.TagDeltaPatches);
        Assert.Equal(RasterLarge / 10, page.Tiles.Count);
        Assert.All(page.ShownEntries, entry => Assert.Equal("s3", entry.Thread.Source));
        Assert.Equal(page.Tiles.Count, page.Grid.Selection.Count);
        MediaLibraryTileRow row = RasterRows(page).Single(candidate => ReferenceEquals(candidate.Entry, target));
        Assert.Contains("cat", row.State!.MediaTags);
        window.UpdateLayout();
        Assert.InRange(RasterPanel(page).RealizedContainerCount, 1, RasterPanel(page).RealizationBudget);
    }, TimeSpan.FromMinutes(3));

    [Fact]
    public void RasterTagDeltaUnderWithoutMediaTagsRemovesOnlyTheTaggedTile() => RasterRun(3_000, async (page, _, library) =>
    {
        Assert.Null(page.AddFilterTerm(MediaFilterTerm.Flag(MediaFilterField.Untagged)));
        await page.PresentTask;
        MediaLibraryEntry[] before = page.ShownEntries.ToArray();
        Assert.Equal(3_000, before.Length);
        MediaLibraryEntry target = before[5];
        int presented = page.PresentCount, patches = page.TagDeltaPatches;

        library.Tag(target);
        page.RefreshUserData();
        await page.PresentTask;
        await BooruTestSupport.WaitAsync(() => page.PresentCount > presented, "the tag delta to be presented");

        Assert.Equal(patches + 1, page.TagDeltaPatches);
        Assert.Equal(before.Where(entry => !ReferenceEquals(entry, target)), page.ShownEntries);
        Assert.Equal(page.FilterRevision, page.PublishedFilterRevision);
        // The rows are indexed by their new positions: the tiles after the removed one moved up one place.
        Assert.All(RasterRows(page).Select((row, index) => (row, index)), pair => Assert.Equal(pair.index, pair.row.Index));
    });

    [Fact]
    public void ThePublishedDeltaKeepsOnlyTheCurrentUntaggedIndexAndCountsLikeAFullPresentation() => RasterRun(32, async (page, _, library) =>
    {
        MediaLibraryEntry first = library.Entries[0];
        MediaLibraryEntry duplicate = library.Entries[^1] with { Sha256 = first.Sha256 };
        MediaLibraryEntry[] entries = [.. library.Entries.SkipLast(1), duplicate];

        async Task FullPresentation()
        {
            page.ShowSnapshotForTests(new MediaLibrarySnapshot(entries.ToArray(), [], [], complete: true));
            await page.PresentTask;
        }

        int? PublishedCount()
        {
            const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
            object basis = typeof(MediaPage).GetField("_lastPresent", members)!.GetValue(page)!;
            object inputs = basis.GetType().GetProperty("Inputs")!.GetValue(basis)!;
            Assert.Same(typeof(MediaPage).GetField("_untagged", members)!.GetValue(page), inputs.GetType().GetProperty("Untagged")!.GetValue(inputs));
            return (int?)typeof(MediaPage).GetField("_untaggedTiles", members)!.GetValue(page);
        }

        async Task CheckDelta(int expected)
        {
            int patches = page.TagDeltaPatches;
            page.RefreshUserData();
            await page.PresentTask;
            Assert.Equal(patches + 1, page.TagDeltaPatches);
            Assert.Equal(expected, PublishedCount());
            await FullPresentation();
            Assert.Equal(expected, PublishedCount());
        }

        await FullPresentation();
        Assert.Single(page.Tiles, tile => tile.IsGroup);
        Assert.Equal(31, PublishedCount());
        library.Tag(first);
        await CheckDelta(31);
        library.Tag(duplicate);
        await CheckDelta(30);
        library.Untag(first);
        await CheckDelta(31);

        page.ReadUserData = () => new MediaLibraryUserData(null, [], []);
        page.RefreshUserData();
        await page.PresentTask;
        Assert.Null(PublishedCount());
    });

    // ---- fixture ----

    private sealed class RasterLibrary
    {
        private static readonly IReadOnlyList<FavoriteEntry> Favorites = [];
        private static readonly IReadOnlyList<MediaRatingEntry> Ratings = [];
        private readonly List<PrivateMediaTagAssignment> _assignments = [];
        private readonly PrivateTagDefinition _cat;
        private long _revision = 1;

        internal RasterLibrary(int count)
        {
            Entries = Enumerable.Range(0, count).Select(index =>
            {
                string hash = index.ToString("x64");
                string thread = "t" + (index / 50);
                return new MediaLibraryEntry(new ResourceId("s" + (index % 10), "b", thread), "T" + thread, 1, RasterDay, RasterDay,
                    index.ToString(), index, null, 0, "att-v1:" + hash, "/dir/" + thread, "asset-" + index, hash, 1,
                    "m" + index, "original", "file" + index + ".png", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
            }).ToArray();
            Snapshot = new MediaLibrarySnapshot(Entries, Array.Empty<MediaLibraryThreadState>(), Array.Empty<string>(), complete: true);
            Assert.True(PrivateTagName.TryCreate("cat", out PrivateTagName? name, out _));
            _cat = new PrivateTagDefinition(new TagId(RasterCat), name!);
            Data = Build();
        }

        internal MediaLibraryEntry[] Entries { get; }
        internal MediaLibrarySnapshot Snapshot { get; }
        internal MediaLibraryUserData Data { get; private set; }

        /// <summary>Gives <paramref name="entry"/> the tag "cat": a new tag state with one more media assignment, every other store unchanged.</summary>
        internal void Tag(MediaLibraryEntry entry)
        {
            _assignments.Add(new PrivateMediaTagAssignment(new TagId(RasterCat), MediaLibraryFilterEngine.TagTarget(entry)!));
            _revision++;
            Data = Build();
        }

        internal void Untag(MediaLibraryEntry entry)
        {
            Assert.True(_assignments.Remove(new PrivateMediaTagAssignment(new TagId(RasterCat), MediaLibraryFilterEngine.TagTarget(entry)!)));
            _revision++;
            Data = Build();
        }

        private MediaLibraryUserData Build() =>
            new(new PrivateTagStoreSnapshot(_revision, "fp" + _revision, [_cat], [], _assignments.ToArray()), Favorites, Ratings);
    }

    private static void RasterRun(int count, Func<MediaPage, Window, RasterLibrary, Task> exercise, TimeSpan? timeout = null) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            RasterLibrary library = new(count);
            MediaPage page = new(_ => throw new InvalidOperationException("The raster fixture must not open archive data."))
            {
                ReadUserData = () => library.Data
            };
            Window window = new() { Width = 1280, Height = 900, Content = page, Title = "Raster" };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                page.IsAvailable = true;
                page.RefreshUserData();
                page.ShowSnapshotForTests(library.Snapshot);
                await page.PresentTask;
                await BooruTestSupport.WaitAsync(() => page.PublishedFilterRevision == page.FilterRevision, "the index to be shown", 60_000);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(count, page.Tiles.Count);
                await exercise(page, window, library);
            }
            finally
            {
                page.EndLifetime();
                window.Close();
            }
        }, timeout);

    private static MediaTilePanel RasterPanel(MediaPage page) => page.Grid.GetVisualDescendants().OfType<MediaTilePanel>().Single();

    private static IReadOnlyList<MediaLibraryTileRow> RasterRows(MediaPage page) =>
        Assert.IsAssignableFrom<IReadOnlyList<MediaLibraryTileRow>>(page.Grid.ItemsSource);

    private static MediaLibraryTileKey? RasterFocusedKey(Window window) =>
        window.FocusManager?.GetFocusedElement() is Control { DataContext: MediaLibraryTileRow row } ? MediaLibraryTileKey.Of(row.Tile) : null;
}
