using MeowChan.Desktop;
using MeowChan.Testing;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace MeowChan.DesktopTests;

public sealed class BufferedLogSinkTests
{
    [Fact]
    public void RoutineLinesWaitForABatchWhileAWarningWritesEverythingInOrderAtOnce()
    {
        using RecordingSink inner = new();
        using BufferedLogSink sink = new(inner, Timeout.InfiniteTimeSpan);
        sink.Emit(Event(LogEventLevel.Information, "first"));
        sink.Emit(Event(LogEventLevel.Debug, "second"));
        Assert.Empty(inner.Messages);
        Assert.Equal(2, sink.Pending);

        sink.Emit(Event(LogEventLevel.Warning, "problem"));

        Assert.Equal(new[] { "first", "second", "problem" }, inner.Messages);
        Assert.Equal(0, sink.Pending);
    }

    [Fact]
    public void ThePendingThresholdAndDisposalWriteTheRemainingLines()
    {
        using RecordingSink inner = new();
        using BufferedLogSink sink = new(inner, Timeout.InfiniteTimeSpan);
        for (int index = 0; index < BufferedLogSink.FlushThreshold; index++) sink.Emit(Event(LogEventLevel.Information, $"line {index}"));
        Assert.Equal(BufferedLogSink.FlushThreshold, inner.Messages.Count);
        sink.Emit(Event(LogEventLevel.Information, "tail"));
        Assert.Equal(BufferedLogSink.FlushThreshold, inner.Messages.Count);

        sink.Dispose();

        Assert.Equal("tail", inner.Messages[^1]);
        Assert.True(inner.Disposed);
        sink.Emit(Event(LogEventLevel.Error, "after dispose"));
        Assert.Equal(BufferedLogSink.FlushThreshold + 1, inner.Messages.Count);
    }

    [Fact]
    public async Task ARoutineLineReachesTheFileAfterTheFlushDelayWithoutAnotherEvent()
    {
        using RecordingSink inner = new();
        using BufferedLogSink sink = new(inner);
        sink.Emit(Event(LogEventLevel.Information, "quiet"));
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (inner.Messages.Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.Equal(new[] { "quiet" }, inner.Messages);
    }

    [Fact]
    public void TheDesktopLogFileStillReceivesEveryLineAfterTheLoggerCloses()
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-buffered-log-");
        try
        {
            using (Logger log = DesktopLog.Configure(new LoggerConfiguration().MinimumLevel.Debug(), root).CreateLogger())
            {
                for (int index = 0; index < 40; index++) log.Information("Routine {Index}", index);
                log.Error("Failure after routine lines");
                log.Debug("Trailing detail");
            }
            string text = File.ReadAllText(Assert.Single(Directory.GetFiles(root, "meowchan-*.log")));
            int lastRoutine = text.IndexOf("Routine 39", StringComparison.Ordinal);
            int failure = text.IndexOf("Failure after routine lines", StringComparison.Ordinal);
            Assert.InRange(lastRoutine, 0, failure);
            Assert.True(text.IndexOf("Trailing detail", StringComparison.Ordinal) > failure);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ThresholdWarningAndDisposalEachAppendAndFlushOneBlockAtTheFileBoundary()
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-log-io-batch-");
        List<string> operations = new();
        try
        {
            using (Logger log = DesktopLog.Configure(new LoggerConfiguration(), root,
                openFile: path => new RecordingFile(path, operations),
                flushDelay: Timeout.InfiniteTimeSpan).CreateLogger())
            {
                for (int index = 0; index < BufferedLogSink.FlushThreshold - 1; index++)
                    log.Information("Routine {Index}", index);
                Assert.Empty(operations);

                log.Information("Routine {Index}", BufferedLogSink.FlushThreshold - 1);
                Assert.Equal(new[] { "write", "flush" }, operations);

                log.Information("Before warning");
                log.Information("Also before warning");
                Assert.Equal(new[] { "write", "flush" }, operations);
                log.Warning("Warning now");
                Assert.Equal(new[] { "write", "flush", "write", "flush" }, operations);

                string[] expected = Enumerable.Range(0, BufferedLogSink.FlushThreshold).Select(index => $"Routine {index}")
                    .Concat(new[] { "Before warning", "Also before warning", "Warning now" }).ToArray();
                Assert.Equal(expected, LogFiles(root).SelectMany(ReadMessages).ToArray());

                log.Information("On close");
                Assert.Equal(new[] { "write", "flush", "write", "flush" }, operations);
            }
            Assert.Equal(new[] { "write", "flush", "write", "flush", "write", "flush" }, operations);
            Assert.Equal("On close", LogFiles(root).SelectMany(ReadMessages).Last());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ASizeRollSplitsTheBatchAtEventBoundariesWithOneWriteAndFlushPerFile()
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-log-io-roll-");
        List<string> operations = new();
        try
        {
            const int sizeLimit = 512;
            string payload = new('ä', 120); // Two events exceed the limit in UTF-8, but not in characters.
            string[] expected = Enumerable.Range(0, 8).Select(index => $"Routine {index}: {payload}").ToArray();
            using (Logger log = DesktopLog.Configure(new LoggerConfiguration(), root, fileSizeLimitBytes: sizeLimit,
                openFile: path => new RecordingFile(path, operations),
                flushDelay: Timeout.InfiniteTimeSpan).CreateLogger())
            {
                foreach (string message in expected) log.Information("{Message}", message);
                Assert.Empty(operations);
            }

            string[] files = LogFiles(root);
            Assert.Equal(4, files.Length);
            Assert.All(files[..^1], path => Assert.True(new FileInfo(path).Length >= sizeLimit));
            Assert.Equal(files.SelectMany(_ => new[] { "write", "flush" }).ToArray(), operations);
            Assert.Equal(expected, files.SelectMany(ReadMessages).ToArray());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string[] LogFiles(string directory) => Directory.GetFiles(directory, "meowchan-*.log")
        .OrderBy(path => path, StringComparer.Ordinal).ToArray();

    private static string[] ReadMessages(string path) => File.ReadAllLines(path)
        .Select(line => line[(line.IndexOf("] ", StringComparison.Ordinal) + 2)..]).ToArray();

    // Count actual calls forwarded to the unbuffered FileStream, not BufferedLogSink drains.
    private sealed class RecordingFile(string path, List<string> operations) : Stream
    {
        private readonly Stream _file = RollingBatchLogFile.OpenFile(path);

        public override bool CanRead => false;
        public override bool CanSeek => _file.CanSeek;
        public override bool CanWrite => _file.CanWrite;
        public override long Length => _file.Length;
        public override long Position { get => _file.Position; set => _file.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => _file.Seek(offset, origin);
        public override void SetLength(long value) => _file.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _file.Write(buffer);
            operations.Add("write");
        }
        public override void Flush()
        {
            _file.Flush();
            operations.Add("flush");
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) _file.Dispose();
            base.Dispose(disposing);
        }
    }

    private static LogEvent Event(LogEventLevel level, string text) =>
        new(DateTimeOffset.Now, level, null, new MessageTemplate([new TextToken(text)]), []);

    private sealed class RecordingSink : ILogBatchSink
    {
        private readonly object _gate = new();
        private readonly List<string> _messages = new();
        internal bool Disposed { get; private set; }

        internal List<string> Messages { get { lock (_gate) return _messages.ToList(); } }

        public void WriteBatch(IReadOnlyList<LogEvent> events)
        {
            lock (_gate) _messages.AddRange(events.Select(logEvent => logEvent.RenderMessage()));
        }

        public void Dispose() => Disposed = true;
    }
}
