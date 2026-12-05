using MeowChan.Desktop;
using MeowChan.Testing;
using Serilog;
using Serilog.Core;

namespace MeowChan.DesktopTests;

public sealed class RollingBatchLogFileMemoryTests
{
    [Fact]
    public void LargeErrorBatchAbove64KiBWritesOneContiguousBlockPerFileAndRedactsSafely()
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-log-pool-");
        List<int> writeSizes = new();
        int flushes = 0;
        try
        {
            const int sizeLimit = 96 * 1024;
            string padding = new('x', 1024);
            using (Logger log = DesktopLog.Configure(new LoggerConfiguration(), root, fileSizeLimitBytes: sizeLimit,
                openFile: path => new CountingFile(path, writeSizes, () => flushes++),
                flushDelay: Timeout.InfiniteTimeSpan).CreateLogger())
            {
                // 120 lines x ~1 KiB > 120 KiB: forces PooledBatchBuffer growth beyond 64 KiB and a file roll.
                for (int index = 0; index < 119; index++)
                    log.Information("Batch {Index} {Pad} https://danbooru.donmai.us/posts/{Index}", index, padding, index);
                Assert.Empty(writeSizes);

                log.Warning("Trigger flush {Pad}", padding);
            }

            string[] files = Directory.GetFiles(root, "meowchan-*.log").OrderBy(path => path, StringComparer.Ordinal).ToArray();
            Assert.Equal(2, files.Length);
            Assert.Equal(2, writeSizes.Count);
            Assert.Equal(2, flushes);

            string combined = string.Concat(files.Select(File.ReadAllText));
            Assert.Contains("Batch 0 " + padding + " [Danbooru address]", combined, StringComparison.Ordinal);
            Assert.Contains("Batch 118 " + padding + " [Danbooru address]", combined, StringComparison.Ordinal);
            Assert.Contains("Trigger flush", combined, StringComparison.Ordinal);
            Assert.DoesNotContain("danbooru.donmai.us", combined, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class CountingFile(string path, List<int> writeSizes, Action onFlush) : Stream
    {
        private readonly Stream _inner = RollingBatchLogFile.OpenFile(path);

        public override bool CanRead => false;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _inner.Write(buffer);
            writeSizes.Add(buffer.Length);
        }

        public override void Flush()
        {
            _inner.Flush();
            onFlush();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
