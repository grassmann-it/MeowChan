using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;

namespace MeowChan.Tests;

/// <summary>
/// P-067: an unchanged catalog snapshot is reported to the registry once per admission revision and sink; a rule,
/// registry or sink change, a failed report or a new snapshot reports every listed thread again.
/// </summary>
public sealed class BoardAdmissionReplayTests
{
    private sealed class ReplayBoard(IImageBoard imageBoard) : ProbeBoard(imageBoard)
    {
        internal Task RunCheckAsync(CancellationToken token = default) => CheckForNewThreadsAsync(token);
    }

    private static (StubImageBoard Provider, ReplayBoard Board, IReadOnlyList<IThread> Catalog) Create(int threads)
    {
        StubImageBoard provider = new();
        ReplayBoard board = new(provider);
        List<IThread> catalog = new();
        for (int id = 1; id <= threads; id++)
            catalog.Add(new ProbeThread(board, new Uri($"https://stub.test/g/thread/{id}")));
        IReadOnlyList<IThread> snapshot = catalog.AsReadOnly();
        board.OnCheck = () => Task.FromResult<IEnumerable<IThread>>(snapshot);
        return (provider, board, snapshot);
    }

    [Fact]
    public async Task AStableNotModifiedCatalogIsNotReportedAgainUntilTheRevisionChanges()
    {
        var (provider, board, _) = Create(148);
        using StubImageBoard owner = provider;
        long revision = 1;
        board.DiscoveryRevision = () => Interlocked.Read(ref revision);
        int reported = 0;
        using IDisposable sink = board.RegisterDiscoverySink((_, _) => { Interlocked.Increment(ref reported); return ValueTask.CompletedTask; });

        await board.RunCheckAsync();
        Assert.Equal(148, reported);

        // The same snapshot instance (a 304) at the same revision: no individual registry reports.
        await board.RunCheckAsync();
        await board.RunCheckAsync();
        Assert.Equal(148, reported);
        Assert.Equal(2, board.SkippedDiscoveryRounds);

        // A rule or registry change re-evaluates every known thread once.
        Interlocked.Increment(ref revision);
        await board.RunCheckAsync();
        Assert.Equal(296, reported);
        await board.RunCheckAsync();
        Assert.Equal(296, reported);
    }

    [Fact]
    public async Task ANewSnapshotIsAlwaysReported()
    {
        var (provider, board, catalog) = Create(3);
        using StubImageBoard owner = provider;
        board.DiscoveryRevision = () => 7;
        int reported = 0;
        using IDisposable sink = board.RegisterDiscoverySink((_, _) => { reported++; return ValueTask.CompletedTask; });
        await board.RunCheckAsync();
        List<IThread> changed = new(catalog);
        board.OnCheck = () => Task.FromResult<IEnumerable<IThread>>(changed.AsReadOnly());
        await board.RunCheckAsync();
        Assert.Equal(6, reported);
    }

    [Fact]
    public async Task AFailedReportRoundIsRepeatedOnTheNextUnchangedCatalog()
    {
        var (provider, board, _) = Create(4);
        using StubImageBoard owner = provider;
        board.DiscoveryRevision = () => 1;
        int calls = 0;
        bool fail = true;
        using IDisposable sink = board.RegisterDiscoverySink((_, _) =>
        {
            calls++;
            if (fail && calls == 2) throw new InvalidOperationException("session save failed");
            return ValueTask.CompletedTask;
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => board.RunCheckAsync());
        fail = false;
        await board.RunCheckAsync();
        Assert.Equal(2 + 4, calls);
        await board.RunCheckAsync();
        Assert.Equal(6, calls);
    }

    [Fact]
    public async Task ANewDiscoveryOwnerReceivesTheWholeUnchangedCatalog()
    {
        var (provider, board, _) = Create(5);
        using StubImageBoard owner = provider;
        board.DiscoveryRevision = () => 1;
        int first = 0, second = 0;
        IDisposable firstSink = board.RegisterDiscoverySink((_, _) => { first++; return ValueTask.CompletedTask; });
        await board.RunCheckAsync();
        firstSink.Dispose();
        using IDisposable secondSink = board.RegisterDiscoverySink((_, _) => { second++; return ValueTask.CompletedTask; });
        await board.RunCheckAsync();
        Assert.Equal((5, 5), (first, second));
    }

    [Fact]
    public async Task WithoutAnAdmissionRevisionEveryCheckReportsEveryThread()
    {
        var (provider, board, _) = Create(3);
        using StubImageBoard owner = provider;
        int reported = 0;
        using IDisposable sink = board.RegisterDiscoverySink((_, _) => { reported++; return ValueTask.CompletedTask; });
        await board.RunCheckAsync();
        await board.RunCheckAsync();
        Assert.Equal(6, reported);
        Assert.Equal(0, board.SkippedDiscoveryRounds);
    }
}
