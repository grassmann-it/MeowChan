using System.Reflection;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

// P-019: first-intent decisions are written in bounded groups and resume idempotently after cancellation.
public sealed partial class WatchRestoreAndSelectionDeltaTests
{
    [Fact]
    public async Task HundredNewAttachmentsWithGroupSize32CommitFourTimesAndWarmSelectCommitsNothing()
    {
        await using DecisionFixture f = await DecisionFixture.OpenAsync();
        int commits = 0;
        f.Runtime.Catalog.AfterWriteCommitForTests = _ => Interlocked.Increment(ref commits);

        IReadOnlyList<DownloadItem> selected = (await f.Context.SelectAsync(f.Thread, f.Candidates(100), default))!;
        Assert.Equal(4, commits);
        Assert.Equal(Enumerable.Range(0, 100).Select(index => "m" + index), selected.Select(item => item.MediaIdentifier));
        Assert.Equal(100, (await f.Runtime.Catalog.GetDecisionsAsync(BindThread)).Count);

        commits = 0;
        IReadOnlyList<DownloadItem> warm = (await f.Context.SelectAsync(f.Thread, f.Candidates(100), default))!;
        Assert.Equal(0, commits);
        Assert.Equal(selected.Select(item => item.MediaIdentifier), warm.Select(item => item.MediaIdentifier));
    }

    [Fact]
    public async Task CancellationAfterAConfirmedGroupKeepsItAndTheNextSelectResumes()
    {
        await using DecisionFixture f = await DecisionFixture.OpenAsync();
        using CancellationTokenSource cancel = new();
        int commits = 0;
        f.Runtime.Catalog.AfterWriteCommitForTests = _ => { if (Interlocked.Increment(ref commits) == 1) cancel.Cancel(); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Context.SelectAsync(f.Thread, f.Candidates(100), cancel.Token));
        Assert.Equal(32, (await f.Runtime.Catalog.GetDecisionsAsync(BindThread)).Count);

        commits = 0;
        f.Runtime.Catalog.AfterWriteCommitForTests = _ => Interlocked.Increment(ref commits);
        IReadOnlyList<DownloadItem> resumed = (await f.Context.SelectAsync(f.Thread, f.Candidates(100), default))!;
        Assert.Equal(3, commits); // 68 remaining → 32 + 32 + 4
        Assert.Equal(100, resumed.Count);
        Assert.Equal(100, (await f.Runtime.Catalog.GetDecisionsAsync(BindThread)).Count);
    }

    [Fact]
    public async Task ChangedAcquisitionMetadataIsRewrittenInsideTheGroupWithoutReevaluatingIntent()
    {
        await using DecisionFixture f = await DecisionFixture.OpenAsync();
        f.Runtime.DecisionBatchSize = 1;
        await f.Context.SelectAsync(f.Thread, f.Candidates(3), default);
        IReadOnlyList<CandidateDecision> before = await f.Runtime.Catalog.GetDecisionsAsync(BindThread);

        int commits = 0;
        f.Runtime.Catalog.AfterWriteCommitForTests = _ => Interlocked.Increment(ref commits);
        f.Runtime.DecisionBatchSize = ThreadContentRuntime.MaximumDecisionBatchSize;
        DownloadItem[] changed = f.Candidates(3).Select(item => new DownloadItem(new Uri(item.DownloadUri + "?v=2"),
            item.DestinationPath, item.ImageBoard, f.Thread, item.MediaIdentifier, originalFileName: item.OriginalFileName)).ToArray();
        await f.Context.SelectAsync(f.Thread, changed, default);
        Assert.Equal(1, commits);
        IReadOnlyList<CandidateDecision> after = await f.Runtime.Catalog.GetDecisionsAsync(BindThread);
        Assert.Equal(before.Select(decision => decision.DecidedAtUtc), after.Select(decision => decision.DecidedAtUtc));
        Assert.Equal(before.Count, after.Count);
        for (int i = 0; i < before.Count; i++)
            Assert.Equivalent(before[i].Selection, after[i].Selection, strict: true);
        Assert.All(after, decision => Assert.EndsWith("?v=2", decision.Metadata.DownloadUri.AbsoluteUri, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(257)]
    public async Task DecisionBatchSizeRejectsValuesOutsideItsRange(int value)
    {
        await using DecisionFixture f = await DecisionFixture.OpenAsync();
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Runtime.DecisionBatchSize = value);
        Assert.Equal(ThreadContentRuntime.DefaultDecisionBatchSize, f.Runtime.DecisionBatchSize);
    }

    private sealed class DecisionFixture : IAsyncDisposable
    {
        private readonly TempDirectory _directory = new();
        private readonly StubImageBoard _source = new((_, _) =>
            throw new InvalidOperationException("Decision fixture must never send network requests."));
        internal ProfileLease Lease { get; }
        internal ThreadContentRuntime Runtime { get; }
        internal DecisionThread Thread { get; }
        internal ThreadContentContext Context => (ThreadContentContext)typeof(BaseThread)
            .GetField("_content", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Thread)!;

        private DecisionFixture()
        {
            Lease = ProfileLease.Acquire(_directory.Path);
            Runtime = new(_directory.Path, Lease);
            Thread = new(_source.Board);
        }

        internal static async Task<DecisionFixture> OpenAsync()
        {
            DecisionFixture f = new();
            try
            {
                await f.Runtime.InitializeAsync();
                await f.Runtime.BindAsync(f.Thread, f._directory.Path, restored: true);
                return f;
            }
            catch { await f.DisposeAsync(); throw; }
        }

        internal DownloadItem[] Candidates(int count) => Enumerable.Range(0, count).Select(index => new DownloadItem(
            new Uri($"https://stub.test/media/m{index}.png"), Path.Combine(_directory.Path, "media", $"m{index}.png"),
            _source, Thread, "m" + index, originalFileName: $"m{index}.png")).ToArray();

        public async ValueTask DisposeAsync()
        {
            await Runtime.DisposeAsync();
            Lease.Dispose();
            _source.Dispose();
            _directory.Dispose();
        }
    }

    private sealed class DecisionThread(IBoard board) : BaseThread
    {
        public override IBoard Board => board;
        public override string ThreadId => "123";
        public override string NiceName => Title;
        public override Uri ThreadUri => new("https://stub.test/g/thread/123");
        public override bool SupportsContent => true;
        public override Task checkThreadAsync(DownloadQueue queue, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
