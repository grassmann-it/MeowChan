using MeowChan.PluginHost.Runtime;

namespace MeowChan.PluginRuntime.Tests;

public sealed class WorkerMemoryLimitTests
{
    private const string Marker = "MEOWCHAN_WORKER_MEMORY_LIMIT";

    [Fact]
    public async Task EverySplitInStderrIdentifiesTheLimitWithoutDuplicatingLogText()
    {
        for (int split = 1; split < Marker.Length; split++)
        {
            string[] chunks = ["before\n" + Marker[..split], Marker[split..] + "\n", "after"];
            using ChunkReader stderr = new(chunks);
            BoundedLog log = new(1024);
            bool reported = await WorkerConnection.ReadLogsAsync(stderr, log, CancellationToken.None);
            Assert.Equal("memory-limit", WorkerConnection.ExitFailureCode(72, reported));
            Assert.Equal("worker-exit", WorkerConnection.ExitFailureCode(1, reported));
            Assert.Equal(chunks, log.Snapshot());
        }
    }

    [Fact]
    public async Task SingleCharacterReadsSurviveLogEviction()
    {
        using ChunkReader stderr = new(Marker.Select(c => c.ToString()).Append("done").ToArray());
        BoundedLog log = new(4);
        bool reported = await WorkerConnection.ReadLogsAsync(stderr, log, CancellationToken.None);
        Assert.Equal("memory-limit", WorkerConnection.ExitFailureCode(72, reported));
        Assert.Equal("e", log.Snapshot()[^1]);
        Assert.Equal(4, log.Snapshot().Length);
    }

    [Fact]
    public async Task ExitCodeAloneAndHostLogEntriesAreInsufficient()
    {
        using ChunkReader stderr = new([Marker[..10], "\n", Marker[10..]]);
        BoundedLog log = new(1024);
        log.Add(Marker);
        bool reported = await WorkerConnection.ReadLogsAsync(stderr, log, CancellationToken.None);
        Assert.Equal("worker-exit", WorkerConnection.ExitFailureCode(72, reported));
    }

    private sealed class ChunkReader(string[] chunks) : TextReader
    {
        private int _index;
        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            if (_index == chunks.Length) return ValueTask.FromResult(0);
            string chunk = chunks[_index++];
            chunk.AsMemory().CopyTo(buffer);
            return ValueTask.FromResult(chunk.Length);
        }
    }
}
