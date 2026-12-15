using MeowChan.Desktop;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MeowChan.DesktopTests;

public sealed class VerifiedVideoCleanupTests
{
    [Fact]
    public async Task CreateNewCollisionLeavesTheExistingFileAlone()
    {
        using TempDirectory folder = new();
        string path = Path.Combine(folder.Path, "existing.webm");
        File.WriteAllText(path, "existing");
        using var source = new MemoryStream();
        var sink = new Capture();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        await Assert.ThrowsAsync<IOException>(() =>
            VerifiedVideoFile.CreateAtPathAsync(source, path, logger, CancellationToken.None));
        Assert.Equal("existing", File.ReadAllText(path));
        Assert.Empty(sink.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CleanupPreservesOriginalErrorAndWarnsOnlyWithDeletionErrorType(bool blockDeletion)
    {
        using TempDirectory folder = new();
        string path = Path.Combine(folder.Path, "private-video.webm");
        var failure = new IOException("private-source.webm");
        using var source = new FailingRewindStream(() =>
        {
            Assert.True(File.Exists(path));
            if (blockDeletion)
            {
                File.Delete(path);
                Directory.CreateDirectory(path);
            }
            throw failure;
        });
        var sink = new Capture();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        var error = await Assert.ThrowsAsync<IOException>(() =>
            VerifiedVideoFile.CreateAtPathAsync(source, path, logger, CancellationToken.None));
        Assert.Same(failure, error);
        Assert.False(File.Exists(path));
        if (!blockDeletion)
        {
            Assert.Empty(sink.Events);
            return;
        }

        LogEvent warning = Assert.Single(sink.Events);
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        var property = Assert.Single(warning.Properties);
        Assert.Equal("ExceptionType", property.Key);
        string type = Assert.IsType<string>(Assert.IsType<ScalarValue>(property.Value).Value);
        Assert.Contains(type, new[] { nameof(UnauthorizedAccessException), nameof(IOException) });
        Assert.DoesNotContain(folder.Path, warning.RenderMessage());
        Assert.DoesNotContain(".webm", warning.RenderMessage());
    }

    private sealed class FailingRewindStream(Action onRewind) : MemoryStream(new byte[] { 1, 2, 3 })
    {
        public override long Position
        {
            get => base.Position;
            set
            {
                if (base.Position > 0 && value == 0) onRewind();
                base.Position = value;
            }
        }
    }

    private sealed class Capture : ILogEventSink
    {
        internal List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
