using MeowChan.Desktop;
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
        RecordingSink inner = new();
        using BufferedLogSink sink = new(inner);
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
        RecordingSink inner = new();
        BufferedLogSink sink = new(inner);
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
        RecordingSink inner = new();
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

    private static LogEvent Event(LogEventLevel level, string text) =>
        new(DateTimeOffset.Now, level, null, new MessageTemplate([new TextToken(text)]), []);

    private sealed class RecordingSink : ILogEventSink, IDisposable
    {
        private readonly object _gate = new();
        private readonly List<string> _messages = new();
        internal bool Disposed { get; private set; }

        internal List<string> Messages { get { lock (_gate) return _messages.ToList(); } }

        public void Emit(LogEvent logEvent) { lock (_gate) _messages.Add(logEvent.RenderMessage()); }

        public void Dispose() => Disposed = true;
    }
}
