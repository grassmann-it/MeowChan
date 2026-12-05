using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using MeowChan.PluginProtocol;

namespace MeowChan.PluginFilters.Tests;

// The frame lifetime counter is shared by all codecs in the test process.
[CollectionDefinition(nameof(BufferedFrameLifetimeTests), DisableParallelization = true)]
public sealed class BufferedFrameLifetimeCollection { }

[Collection(nameof(BufferedFrameLifetimeTests))]
public sealed class BufferedFrameLifetimeTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task WorkerFlushesLegacyHelloResponseBeforeStandardInputCloses()
    {
        using Process worker = new()
        {
            StartInfo = new(WorkerTestBinaries.WorkerExecutable())
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        Assert.True(worker.Start());
        try
        {
            using CancellationTokenSource deadline = new(Deadline);
            CancellationToken token = deadline.Token;
            Task<string> diagnostics = worker.StandardError.ReadToEndAsync(token);
            WireEnvelope request = Envelope("hello", new HelloRequest(ProtocolVersion.Operations)) with
            {
                Direction = "request",
                Operation = "hello"
            };
            byte[] frame = LegacyFrame(request);
            Stream toWorker = worker.StandardInput.BaseStream;
            await toWorker.WriteAsync(frame.AsMemory(0, 1), token);
            await toWorker.WriteAsync(frame.AsMemory(1, sizeof(int) - 1), token);
            await toWorker.WriteAsync(frame.AsMemory(sizeof(int)), token);
            await toWorker.FlushAsync(token);

            Stream fromWorker = worker.StandardOutput.BaseStream;
            byte[] prefix = new byte[sizeof(int)];
            await fromWorker.ReadExactlyAsync(prefix, token).AsTask().WaitAsync(token);
            int length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
            Assert.InRange(length, 1, 4096);
            byte[] body = new byte[length];
            await fromWorker.ReadExactlyAsync(body, token).AsTask().WaitAsync(token);
            WireEnvelope reply = Assert.IsType<WireEnvelope>(JsonSerializer.Deserialize<WireEnvelope>(body, WireJson.Options));
            Assert.Equal(ProtocolVersion.Major, reply.Version);
            Assert.Equal(request.RequestId, reply.RequestId);
            Assert.Equal(request.Operation, reply.Operation);
            Assert.Equal("response", reply.Direction);
            Assert.Equal(ProtocolVersion.SupportedOperations, WireJson.Read<HelloResponse>(reply.Payload).Operations);

            worker.StandardInput.Close();
            await worker.WaitForExitAsync(token);
            Assert.True(worker.ExitCode == 0, $"Worker exited with code {worker.ExitCode}. {await diagnostics}");
        }
        finally
        {
            if (!worker.HasExited)
            {
                try { worker.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (worker.HasExited) { }
                await worker.WaitForExitAsync().WaitAsync(Deadline);
            }
        }
    }

    [Fact]
    public async Task FragmentedFramesLeaveEarlierPayloadReadableAfterTheNextRead()
    {
        string firstPayload = new('a', 128);
        string secondPayload = new('b', 128);
        byte[] frames = [.. LegacyFrame(Envelope("1", firstPayload)), .. LegacyFrame(Envelope("2", secondPayload))];
        using FragmentedInput input = new(frames);
        using FrameCodec reader = new(input, Stream.Null);

        WireEnvelope first = Assert.IsType<WireEnvelope>(await reader.ReadAsync(CancellationToken.None));
        WireEnvelope second = Assert.IsType<WireEnvelope>(await reader.ReadAsync(CancellationToken.None));
        Assert.Equal("1", first.RequestId);
        Assert.Equal("2", second.RequestId);
        Assert.Equal(firstPayload, first.Payload.GetString());
        Assert.Equal(secondPayload, second.Payload.GetString());
        Assert.Null(await reader.ReadAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task EndOfStreamInsideTheHeaderIsRejected(int headerBytes)
    {
        using FragmentedInput input = new(new byte[headerBytes]);
        using FrameCodec reader = new(input, Stream.Null);
        await Assert.ThrowsAsync<EndOfStreamException>(() => reader.ReadAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task FrameLimitAppliesToTheJsonBody(int offset)
    {
        WireEnvelope empty = Envelope("boundary", string.Empty);
        int bodyBytes = ProtocolVersion.MaximumFrameBytes + offset;
        int payloadLength = bodyBytes - JsonSerializer.SerializeToUtf8Bytes(empty, WireJson.Options).Length;
        WireEnvelope envelope = empty with { Payload = WireJson.Element(new string('a', payloadLength)) };
        using MemoryStream wire = new();
        using FrameCodec codec = new(wire, wire);

        if (offset > 0)
        {
            await Assert.ThrowsAsync<FrameLimitException>(() => codec.WriteAsync(envelope, CancellationToken.None));
            Assert.Equal(0L, wire.Length);
            byte[] prefix = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(prefix, bodyBytes);
            wire.Write(prefix);
            wire.Position = 0;
            await Assert.ThrowsAsync<FrameLimitException>(() => codec.ReadAsync(CancellationToken.None));
            return;
        }

        await codec.WriteAsync(envelope, CancellationToken.None);
        Assert.Equal((long)bodyBytes + sizeof(int), wire.Length);
        Assert.Equal(bodyBytes, BinaryPrimitives.ReadInt32LittleEndian(wire.GetBuffer()));
        wire.Position = 0;
        WireEnvelope received = Assert.IsType<WireEnvelope>(await codec.ReadAsync(CancellationToken.None));
        Assert.Equal(payloadLength, received.Payload.GetString()!.Length);
        Assert.Null(await codec.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public void OversizedJsonWriterHintIsRejectedBeforeGrowingTheFrame()
    {
        using FrameBuffer frame = FrameBuffer.Serialize(Envelope("hint", string.Empty));
        // The hint alone fits the escaping allowance. The already written bytes put it over.
        const int sizeHint = (ProtocolVersion.MaximumFrameBytes + sizeof(int)) * 6;
        Assert.Throws<FrameLimitException>(() => { _ = frame.GetMemory(sizeHint); });
        Assert.Throws<FrameLimitException>(() => { _ = frame.GetSpan(sizeHint); });
    }

    [Fact]
    public async Task CancelledCallerLeavesTheFrameOwnedThroughWriteAndFlush()
    {
        int outstanding = FrameBuffer.Outstanding;
        using StalledOutput wire = new();
        using FrameCodec codec = new(wire, wire);
        using CancellationTokenSource cancel = new();
        string firstPayload = new('a', 2048);
        Task first = codec.WriteAsync(Envelope("first", firstPayload), cancel.Token);
        WireEnvelope[] following = Enumerable.Range(1, 6)
            .Select(i => Envelope($"next-{i}", new string((char)('a' + i), 2048))).ToArray();
        Task parallelWrites = Task.WhenAll(following.Select(envelope => codec.WriteAsync(envelope, CancellationToken.None)));

        try
        {
            await wire.WriteStarted.Task.WaitAsync(Deadline);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Deadline));
            Assert.Equal(outstanding + 1, FrameBuffer.Outstanding);
            Assert.Equal(1, wire.WriteCount);

            wire.ResumeWrite.TrySetResult();
            await wire.FlushStarted.Task.WaitAsync(Deadline);
            Assert.Equal(outstanding + 1, FrameBuffer.Outstanding);
            Assert.Equal(1, wire.WriteCount);
        }
        finally
        {
            wire.ResumeWrite.TrySetResult();
            wire.ResumeFlush.TrySetResult();
            await parallelWrites.WaitAsync(Deadline);
        }

        Assert.Equal(outstanding, FrameBuffer.Outstanding);
        wire.Position = 0;
        WireEnvelope received = Assert.IsType<WireEnvelope>(await codec.ReadAsync(CancellationToken.None));
        Assert.Equal("first", received.RequestId);
        Assert.Equal(firstPayload, received.Payload.GetString());
        Dictionary<string, string?> remaining = following.ToDictionary(envelope => envelope.RequestId, envelope => envelope.Payload.GetString());
        while (await codec.ReadAsync(CancellationToken.None) is { } next)
        {
            Assert.True(remaining.Remove(next.RequestId, out string? payload), next.RequestId);
            Assert.Equal(payload, next.Payload.GetString());
        }
        Assert.Empty(remaining);
    }

    [Fact]
    public async Task FramesAreReturnedWhenCancellationOrAdmissionPreventsTheWrite()
    {
        int outstanding = FrameBuffer.Outstanding;
        using StalledOutput wire = new();
        using FrameCodec codec = new(Stream.Null, wire);
        using CancellationTokenSource cancel = new();
        Task active = codec.WriteAsync(Envelope("active", "a"), CancellationToken.None);
        try
        {
            await wire.WriteStarted.Task.WaitAsync(Deadline);
            Task waiting = codec.WriteAsync(Envelope("waiting", "b"), cancel.Token);
            Assert.Equal(outstanding + 1, FrameBuffer.Outstanding);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Deadline));
            Assert.Equal(outstanding + 1, FrameBuffer.Outstanding);
            Assert.Equal(1, wire.WriteCount);
        }
        finally
        {
            wire.ResumeWrite.TrySetResult();
            wire.ResumeFlush.TrySetResult();
            await active.WaitAsync(Deadline);
        }

        WireEnvelope rejected = Envelope("rejected", "c");
        Assert.False(await codec.TryWriteAsync(rejected, static _ => false, CancellationToken.None).WaitAsync(Deadline));
        Assert.Equal(outstanding, FrameBuffer.Outstanding);
        await Assert.ThrowsAsync<InvalidOperationException>(() => codec.TryWriteAsync(rejected,
            static _ => throw new InvalidOperationException("Admission failed."), CancellationToken.None).WaitAsync(Deadline));
        Assert.Equal(outstanding, FrameBuffer.Outstanding);
        Assert.Equal(1, wire.WriteCount);

        await codec.WriteAsync(Envelope("next", "d"), CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(2, wire.WriteCount);
        Assert.Equal(outstanding, FrameBuffer.Outstanding);
    }

    [Fact]
    public async Task MultiChunkFrameReleasesAllBuffersAfterWriteAndDispose()
    {
        int outstanding = FrameBuffer.Outstanding;
        string[] posts = Enumerable.Range(0, 64)
            .Select(i => $"chunk-{i:D3}-" + new string((char)('a' + (i % 26)), 5 * 1024))
            .ToArray();
        WireEnvelope<string[]> envelope = Envelope("multi-chunk", string.Empty).WithPayload("response", posts);

        using MemoryStream wire = new();
        using FrameCodec codec = new(wire, wire);
        await codec.WriteAsync(envelope, CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(outstanding, FrameBuffer.Outstanding);

        wire.Position = 0;
        WireEnvelope received = Assert.IsType<WireEnvelope>(await codec.ReadAsync(CancellationToken.None));
        Assert.Equal("multi-chunk", received.RequestId);
        Assert.Equal(posts, WireJson.Read<string[]>(received.Payload));
        Assert.Null(await codec.ReadAsync(CancellationToken.None));
    }

    private static WireEnvelope Envelope<T>(string requestId, T payload) => new(ProtocolVersion.Major, "response", "thread", requestId,
        "worker", "build", "config", null, null, null, null, null, WireJson.Element(payload));

    private static byte[] LegacyFrame(WireEnvelope envelope)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(envelope, WireJson.Options);
        byte[] frame = new byte[sizeof(int) + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, sizeof(int));
        return frame;
    }

    private sealed class FragmentedInput(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
    }

    private sealed class StalledOutput : MemoryStream
    {
        private int _writeCount;
        public int WriteCount => Volatile.Read(ref _writeCount);
        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ResumeWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FlushStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ResumeFlush { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _writeCount) == 1)
            {
                WriteStarted.TrySetResult();
                await ResumeWrite.Task.WaitAsync(cancellationToken);
            }
            await base.WriteAsync(buffer, cancellationToken);
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            if (FlushStarted.TrySetResult()) await ResumeFlush.Task.WaitAsync(cancellationToken);
            await base.FlushAsync(cancellationToken);
        }
    }
}
