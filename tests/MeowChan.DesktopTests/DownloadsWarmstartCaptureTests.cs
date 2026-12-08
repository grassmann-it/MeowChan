using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Http;
using MeowChan.Interfaces;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsWarmstartCaptureTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset CapturedAt = new(2026, 12, 8, 15, 30, 0, TimeSpan.Zero);
    private const int LargeBudget = 512 * 1024;
    private const string BaselineCommit = "c0bffc99df77f469f682f7a310fe4c07ac9f3c38";

    [Fact]
    public void MixedEscapedRowsKeepOrderSelectionAndAnchorOnRestore()
    {
        var oversized = Thread(1, new string('ä', 8_000));
        var ordinary = Thread(2, "short");
        var selected = Thread(3, "Käse \"<&>\"\\\n");
        var anchor = Thread(4, "Überblick\t🧵");
        var changed = Thread(5, "Same key, new generation");
        var board = Board(1, "Bücher\r\n");
        var selectedKey = Selection(selected);
        var anchorKey = Selection(anchor);
        var boardKey = new DownloadsWarmstartSelection(DownloadsWarmstartSection.Key(board), board.WorkGeneration);
        var obsolete = Selection(changed) with { WorkGeneration = changed.WorkGeneration - 1 };
        var view = DownloadsWarmstartView.Default with
        {
            Selected = [boardKey, selectedKey, obsolete], Anchor = anchorKey,
            SortMember = "Title", Descending = true
        };
        var projection = Project([oversized, ordinary, selected, anchor, changed], [board]) with
        {
            HighPriorityWatches = [selected.WatchId]
        };

        var decoded = Decode(AssertSameCapture(projection, view, 4_096));
        Assert.Equal(new[] { selectedKey.Key, anchorKey.Key, obsolete.Key, DownloadsWarmstartSection.Key(ordinary) },
            decoded.Threads.Select(row => row.Key));
        Assert.Equal(boardKey.Key, Assert.Single(decoded.Boards).Key);
        Assert.Equal(new[] { boardKey, selectedKey }, decoded.View.Selected.ToArray());
        Assert.Equal(anchorKey, decoded.View.Anchor);
        Assert.Equal(view.SortMember, decoded.View.SortMember);
        Assert.Equal(view.Descending, decoded.View.Descending);
        Assert.Equal(selected.Snapshot.Title, decoded.Threads[0].Title);
        Assert.True(decoded.Threads[0].HighPriority);

        using ThreadRow restoredSelection = ThreadRow.CreateWarmstart(decoded.Threads[0]);
        using ThreadRow restoredAnchor = ThreadRow.CreateWarmstart(decoded.Threads[1]);
        using ThreadRow liveSelection = new(selected);
        using ThreadRow liveAnchor = new(anchor);
        using ThreadRow replaced = new(selected with { WorkGeneration = selected.WorkGeneration + 1 });
        Assert.False(restoredSelection.PromoteFromWarmstart(replaced));
        Assert.True(restoredSelection.IsHistorical);
        Assert.True(restoredSelection.PromoteFromWarmstart(liveSelection));
        Assert.True(restoredAnchor.PromoteFromWarmstart(liveAnchor));
        Assert.Equal(selectedKey, new DownloadsWarmstartSelection(
            new(restoredSelection.Snapshot.Id, restoredSelection.Url), restoredSelection.WorkGeneration));
        Assert.Equal(anchorKey, new DownloadsWarmstartSelection(
            new(restoredAnchor.Snapshot.Id, restoredAnchor.Url), restoredAnchor.WorkGeneration));
    }

    [Fact]
    public void SingleRowBudgetIncludesTheExistingOneByteCharge()
    {
        var projection = Project([Thread(1, "Käse\t\"ZZ\"")], []);
        var view = DownloadsWarmstartView.Default;
        int fullLength = CaptureBefore(projection, view, LargeBudget, CapturedAt).Length;
        int emptyLength = CaptureBefore(Project([], []), view, LargeBudget, CapturedAt).Length;

        Assert.True(AssertSameCapture(projection, view, emptyLength).IsEmpty);
        Assert.Empty(Decode(AssertSameCapture(projection, view, fullLength)).Threads);
        Assert.Single(Decode(AssertSameCapture(projection, view, fullLength + 1)).Threads);
        Assert.Single(Decode(AssertSameCapture(projection, view, fullLength + 2)).Threads);
    }

    [Fact]
    public void BoardQuarterIsReservedAndUnusedBudgetIsLentToEitherSegment()
    {
        var view = DownloadsWarmstartView.Default;
        var board = Board(1, "Board");
        var shortThread = Thread(2, "short");
        var probe = Decode(CaptureBefore(Project([Thread(1, ""), shortThread], [board]), view, LargeBudget, CapturedAt));
        int emptyLength = CaptureBefore(Project([], []), view, LargeBudget, CapturedAt).Length;
        int boardCost = RowCost(probe.Boards[0]);
        int threadCost = RowCost(probe.Threads[1]);
        var longThread = Thread(1, new string('x', 3 * boardCost + 1 - RowCost(probe.Threads[0])));

        var reserved = Decode(AssertSameCapture(Project([longThread, shortThread], [board]), view, emptyLength + 4 * boardCost));
        Assert.Equal(DownloadsWarmstartSection.Key(board), Assert.Single(reserved.Boards).Key);
        Assert.Equal(DownloadsWarmstartSection.Key(shortThread), Assert.Single(reserved.Threads).Key);

        var lentToThreads = Decode(AssertSameCapture(Project([longThread], []), view, emptyLength + 4 * boardCost));
        Assert.Equal(DownloadsWarmstartSection.Key(longThread), Assert.Single(lentToThreads.Threads).Key);

        int sharedBudget = threadCost + boardCost;
        Assert.True(sharedBudget / 4 < boardCost);
        var lentToBoards = Decode(AssertSameCapture(Project([shortThread], [board]), view, emptyLength + sharedBudget));
        Assert.Equal(DownloadsWarmstartSection.Key(shortThread), Assert.Single(lentToBoards.Threads).Key);
        Assert.Equal(DownloadsWarmstartSection.Key(board), Assert.Single(lentToBoards.Boards).Key);
    }

    [Fact]
    public void FinalLimitFallsBackToSnapshotWithoutSelectionAndKeepsAnchor()
    {
        var thread = Thread(1, "same watch");
        var key = Selection(thread);
        var projection = Project([thread], []);
        var view = DownloadsWarmstartView.Default with { Selected = [key], Anchor = key };
        int fullLength = CaptureBefore(projection, view, LargeBudget, CapturedAt).Length;

        var fallback = Decode(AssertSameCapture(projection, view, fullLength - 1));
        Assert.Empty(fallback.View.Selected);
        Assert.Equal(key, fallback.View.Anchor);
        Assert.Equal(key.Key, Assert.Single(fallback.Threads).Key);
        foreach (int budget in new[] { fullLength, fullLength + 1 })
        {
            var payload = AssertSameCapture(projection, view, budget);
            Assert.Equal(fullLength, payload.Length);
            Assert.Equal(key, Assert.Single(Decode(payload).View.Selected));
        }
    }

    [Fact]
    public void StaleAndStartingProjectionsReturnEmpty()
    {
        var ready = Project([Thread(1, "thread")], [Board(1, "board")]);
        var view = DownloadsWarmstartView.Default;
        Assert.True(AssertSameCapture(ready with { CaptureError = "stale" }, view, LargeBudget).IsEmpty);
        Assert.True(AssertSameCapture(ready with { View = ready.View with { State = DesktopSessionState.Starting } },
            view, LargeBudget).IsEmpty);
        Assert.True(AssertSameCapture(ready, view, 0).IsEmpty);
    }

    [Theory]
    [InlineData(800)]
    [InlineData(120)]
    public void OversizedFilterIsDroppedBeforeBudgetingRows(int length)
    {
        var view = DownloadsWarmstartView.Default with { Filter = new string('ä', length) };
        var decoded = Decode(AssertSameCapture(Project([Thread(1, "thread")], [Board(1, "board")]), view, 1_024));
        Assert.Empty(decoded.View.Filter);
        Assert.Single(decoded.Threads);
        Assert.Single(decoded.Boards);
    }

    [Theory]
    [InlineData(800, 40)]
    [InlineData(12, 4)]
    public void MeasuresCaptureAgainstR33(int threadCount, int boardCount)
    {
        var projection = Project(
            Enumerable.Range(1, threadCount).Select(id => Thread(id, FixtureTitle(id))).ToArray(),
            Enumerable.Range(1, boardCount).Select(id => Board(id, FixtureTitle(id))).ToArray());
        var view = DownloadsWarmstartView.Default;
        Func<ReadOnlyMemory<byte>> before = () => CaptureBefore(projection, view, LargeBudget, CapturedAt);
        Func<ReadOnlyMemory<byte>> after = () => DownloadsWarmstartSection.Capture(projection, view, LargeBudget, CapturedAt);
        var decoded = Decode(AssertSameCapture(projection, view, LargeBudget));
        Assert.Equal(threadCount, decoded.Threads.Length);
        Assert.Equal(boardCount, decoded.Boards.Length);
        for (int i = 0; i < 32; i++)
        {
            before();
            after();
        }

        var beforeSamples = new Measurement[5];
        var afterSamples = new Measurement[5];
        string? revision = typeof(DownloadsWarmstartSection).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        output.WriteLine($"baseline={BaselineCommit} candidate={revision} threads={threadCount} boards={boardCount} budget_bytes={LargeBudget}");
        for (int i = 0; i < beforeSamples.Length; i++)
        {
            // Alternate order so each implementation is measured first as well as second.
            var (first, second) = i % 2 == 0 ? (Measure(before), Measure(after)) : (Measure(after), Measure(before));
            var (oldSample, newSample) = i % 2 == 0 ? (first, second) : (second, first);
            beforeSamples[i] = oldSample;
            afterSamples[i] = newSample;
            bool identical = oldSample.Payload.Span.SequenceEqual(newSample.Payload.Span);
            output.WriteLine(FormattableString.Invariant(
                $"run={i + 1} before_ms={oldSample.Milliseconds:F4} after_ms={newSample.Milliseconds:F4} before_allocated_bytes={oldSample.Allocated} after_allocated_bytes={newSample.Allocated} payload_bytes={newSample.Payload.Length} identical={identical}"));
            Assert.True(identical);
        }

        Report("before", beforeSamples);
        Report("after", afterSamples);
        if (threadCount == 800)
            Assert.All(beforeSamples.Zip(afterSamples), pair => Assert.True(pair.Second.Allocated < pair.First.Allocated,
                $"Expected fewer allocated bytes than R33, measured {pair.Second.Allocated} vs {pair.First.Allocated}."));
    }

    private void Report(string version, Measurement[] samples)
    {
        var time = samples.Select(sample => sample.Milliseconds).Order().ToArray();
        var allocated = samples.Select(sample => sample.Allocated).Order().ToArray();
        output.WriteLine(FormattableString.Invariant(
            $"{version} median_ms={time[time.Length / 2]:F4} max_ms={time[^1]:F4} median_allocated_bytes={allocated[allocated.Length / 2]} max_allocated_bytes={allocated[^1]}"));
    }

    private static Measurement Measure(Func<ReadOnlyMemory<byte>> capture)
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var payload = capture();
        long end = Stopwatch.GetTimestamp();
        long captureBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        return new(payload, Stopwatch.GetElapsedTime(start, end).TotalMilliseconds, captureBytes);
    }

    private readonly record struct Measurement(ReadOnlyMemory<byte> Payload, double Milliseconds, long Allocated);

    private static string FixtureTitle(int id) => "Käse \"<&>\"\\\n " + new string('x', id % 120);

    private static ReadOnlyMemory<byte> AssertSameCapture(DesktopSessionProjection projection, DownloadsWarmstartView view, int budget)
    {
        var before = CaptureBefore(projection, view, budget, CapturedAt);
        var after = DownloadsWarmstartSection.Capture(projection, view, budget, CapturedAt);
        Assert.Equal(before.ToArray(), after.ToArray());
        Assert.InRange(after.Length, 0, budget);
        return after;
    }

    private static DownloadsWarmstartSnapshot Decode(ReadOnlyMemory<byte> payload) =>
        Assert.IsType<DownloadsWarmstartSnapshot>(DownloadsWarmstartSection.Decode(payload, default));

    private static int RowCost(DownloadsWarmstartRow row) =>
        JsonSerializer.SerializeToUtf8Bytes(row, DownloadsWarmstartJson.Default.DownloadsWarmstartRow).Length + 1;

    private static DownloadsWarmstartSelection Selection(DesktopThreadEntry entry) =>
        new(DownloadsWarmstartSection.Key(entry), entry.WorkGeneration);

    private static DesktopSessionProjection Project(DesktopThreadEntry[] threads, DesktopBoardEntry[] boards) =>
        new(1, 1, new(threads, boards, [], DesktopSessionState.Ready, null), false, false, 0, null);

    private static DesktopThreadEntry Thread(int id, string title)
    {
        string thread = FormattableString.Invariant($"{900_000 + id}");
        var snapshot = new ThreadSnapshot(new ResourceId("test", "g", thread), "https://example.test/g/thread/" + thread,
            title, "", ThreadActivity.Pending, ThreadSourceState.Active, null, 12, 4, new Dictionary<string, FailureInfo>(), null, default);
        return new DesktopThreadEntry(id, snapshot, "Test", "Technology") { WorkGeneration = 3 };
    }

    private static DesktopBoardEntry Board(int id, string title)
    {
        string board = FormattableString.Invariant($"b{id}");
        var snapshot = new BoardSnapshot(new ResourceId("test", board), "https://example.test/" + board + "/", title, "", null, null);
        return new DesktopBoardEntry(1_000 + id, snapshot, "Test", board) { WorkGeneration = 3 };
    }

    // Frozen R33 capture for the byte comparison and the paired measurement.
    // The byte limit determines the number of rows. While both segments have more rows,
    // reserve a quarter of the available space for boards. Lend unused space to either segment.
    private static ReadOnlyMemory<byte> CaptureBefore(DesktopSessionProjection projection, DownloadsWarmstartView view,
        int byteLimit, DateTimeOffset capturedAtUtc)
    {
        if (projection.View.State != DesktopSessionState.Ready || projection.IsStale || byteLimit <= 0)
            return ReadOnlyMemory<byte>.Empty;

        byte[] Encode(DownloadsWarmstartView state, ImmutableArray<DownloadsWarmstartRow> threads, ImmutableArray<DownloadsWarmstartRow> boards) =>
            JsonSerializer.SerializeToUtf8Bytes(new DownloadsWarmstartSnapshot(state, threads, boards),
                DownloadsWarmstartJson.Default.DownloadsWarmstartSnapshot);

        // A very large UI draft must never prevent the contents of both segments from being captured.
        if (view.Filter.Length > byteLimit / 8) view = view with { Filter = "" };
        var emptyView = view with { Selected = [], Anchor = null };
        var emptyLength = Encode(emptyView, [], []).Length;
        if (emptyLength > byteLimit / 2)
        {
            view = view with { Filter = "" };
            emptyView = view with { Selected = [], Anchor = null };
            emptyLength = Encode(emptyView, [], []).Length;
        }
        int selectionBudget = Math.Min(byteLimit / 4, Encode(view, [], []).Length - emptyLength);
        int remaining = byteLimit - emptyLength - selectionBudget;
        if (remaining <= 0) return ReadOnlyMemory<byte>.Empty;

        var preferred = view.Selected.Select(selection => selection.Key).ToHashSet();
        if (view.Anchor is { } anchor) preferred.Add(anchor.Key);
        HashSet<long> priority = projection.HighPriorityWatches.ToHashSet();
        IEnumerable<DownloadsWarmstartRow> threadRows = projection.View.Threads.Select(entry => From(entry, priority, capturedAtUtc));
        IEnumerable<DownloadsWarmstartRow> boardRows = projection.View.Boards.Select(entry => From(entry, capturedAtUtc));
        List<DownloadsWarmstartRow> threads = [], boards = [];
        HashSet<DownloadsWarmstartKey> written = [];

        remaining -= Add(boardRows, boards, remaining / 4);
        remaining -= Add(threadRows, threads, remaining);
        Add(boardRows, boards, remaining);

        // Generation comes exclusively from the published capture. An unfamiliar generation never
        // inherits selection or scroll state, even when it uses the same canonical URL.
        Dictionary<DownloadsWarmstartKey, long> generations =
            threads.Concat(boards).ToDictionary(row => row.Key, row => row.WorkGeneration);
        bool Retained(DownloadsWarmstartSelection selection) =>
            selection.WorkGeneration > 0 && generations.GetValueOrDefault(selection.Key) == selection.WorkGeneration;
        var selected = view.Selected.Where(Retained).Distinct().ToImmutableArray();
        var restoredAnchor = view.Anchor is { } key && Retained(key) ? key : null;
        var threadPayload = threads.ToImmutableArray();
        var boardPayload = boards.ToImmutableArray();
        byte[] bytes = Encode(emptyView with { Selected = selected, Anchor = restoredAnchor }, threadPayload, boardPayload);
        if (bytes.Length > byteLimit)
            bytes = Encode(emptyView with { Anchor = restoredAnchor }, threadPayload, boardPayload);
        return bytes.Length <= byteLimit ? bytes : ReadOnlyMemory<byte>.Empty;

        int Add(IEnumerable<DownloadsWarmstartRow> candidates, List<DownloadsWarmstartRow> target, int allowance)
        {
            int spent = 0;
            foreach (DownloadsWarmstartRow row in candidates.OrderByDescending(row => preferred.Contains(row.Key)))
            {
                if (!row.Key.IsValid || written.Contains(row.Key)) continue;
                int cost = JsonSerializer.SerializeToUtf8Bytes(row, DownloadsWarmstartJson.Default.DownloadsWarmstartRow).Length + 1;
                if (cost > allowance - spent) continue;
                target.Add(row);
                written.Add(row.Key);
                spent += cost;
            }
            return spent;
        }
    }

    private static DownloadsWarmstartRow From(DesktopThreadEntry entry, HashSet<long> priority, DateTimeOffset capturedAtUtc)
    {
        ThreadSnapshot snapshot = entry.Snapshot;
        int completed = Math.Max(0, snapshot.Work?.SavedMedia ?? snapshot.CompletedMedia);
        int known = Math.Max(completed, snapshot.Work?.ActiveMediaCount ?? snapshot.SelectedMedia);
        var status = snapshot.LastCheckFailure != null || snapshot.Content?.CaptureFailure != null
            || snapshot.Content?.SelectionFailure != null || snapshot.MediaFailures.Count > 0
            || snapshot.Work?.ErrorMedia > 0 || snapshot.Work?.UnconfirmedTargets > 0
            || snapshot.Activity is ThreadActivity.Error or ThreadActivity.SourceUnavailable
                ? DownloadStatusFilter.Problems
            : snapshot.Downloads.Active > 0 || snapshot.Activity is ThreadActivity.Checking or ThreadActivity.Downloading
                ? DownloadStatusFilter.Active
            : snapshot.Downloads.Queued > 0 || snapshot.Activity == ThreadActivity.Pending
                || snapshot.RequestProgress?.Phase is RequestPolicyPhase.WaitingForAdmission or RequestPolicyPhase.Cooldown
                ? DownloadStatusFilter.Waiting : DownloadStatusFilter.Active;
        return new(DownloadsWarmstartSection.Key(entry), entry.WorkGeneration, snapshot.Title, entry.HostName, entry.BoardName, status,
            capturedAtUtc, known, completed, priority.Contains(entry.WatchId));
    }

    private static DownloadsWarmstartRow From(DesktopBoardEntry entry, DateTimeOffset capturedAtUtc)
    {
        BoardSnapshot snapshot = entry.Snapshot;
        var status = snapshot.LastCheckFailure != null ? DownloadStatusFilter.Problems
            : snapshot.RequestProgress?.Phase is RequestPolicyPhase.WaitingForAdmission or RequestPolicyPhase.Cooldown
                ? DownloadStatusFilter.Waiting : DownloadStatusFilter.Active;
        return new(DownloadsWarmstartSection.Key(entry), entry.WorkGeneration, snapshot.Name, entry.HostName, entry.BoardName, status,
            capturedAtUtc, 0, 0, false);
    }
}
