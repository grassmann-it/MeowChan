using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Formatting;

namespace MeowChan.Desktop;

/// <summary>Appends one UTF-8 block per destination file in a batch, without splitting log events.</summary>
internal sealed class RollingBatchLogFile : ILogBatchSink
{
    private const string DateFormat = "yyyyMMdd";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string Prefix = Path.GetFileNameWithoutExtension(DesktopLog.FileName);
    private static readonly string Extension = Path.GetExtension(DesktopLog.FileName);
    private readonly string _directory;
    private readonly ITextFormatter _formatter;
    private readonly long _sizeLimit;
    private readonly int _retainedFileCount;
    private readonly TimeSpan _retainedFileAge;
    private readonly Func<string, Stream> _openFile;
    private readonly Lazy<Mutex> _mutex;
    private LogFile? _current;

    internal RollingBatchLogFile(string directory, ITextFormatter formatter, long sizeLimit,
        Func<string, Stream>? openFile = null, int retainedFileCount = DesktopLog.RetainedFileCount, TimeSpan? retainedFileAge = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sizeLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(retainedFileCount, 1);
        _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        _formatter = formatter;
        _sizeLimit = sizeLimit;
        _retainedFileCount = retainedFileCount;
        _retainedFileAge = retainedFileAge ?? DesktopLog.RetainedFileAge;
        _openFile = openFile ?? OpenFile;
        // Serialize selection, append and retention across desktop instances during handover.
        string key = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? _directory.ToUpperInvariant() : _directory;
        string mutexName = "meowchan-log-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        // Open lazily so a failure is handled like any other file write failure, not a startup error.
        _mutex = new Lazy<Mutex>(() => new Mutex(false, mutexName));
    }

    // The batch is already buffered in memory; do not buffer its append again in FileStream.
    internal static FileStream OpenFile(string path) => new(path, FileMode.Append, FileAccess.Write,
        FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);

    public void WriteBatch(IReadOnlyList<LogEvent> events)
    {
        int count = events.Count;
        if (count == 0) return;

        int[] ends = ArrayPool<int>.Shared.Rent(count);
        using PooledBatchBuffer bytes = new();
        try
        {
            using (StreamWriter writer = new(bytes, Utf8NoBom, bufferSize: 1024, leaveOpen: true))
            {
                for (int i = 0; i < count; i++)
                {
                    _formatter.Format(events[i], writer);
                    writer.Flush(); // Only the in-memory UTF-8 encoder; no file is open yet.
                    ends[i] = (int)bytes.Length;
                }
            }

            Mutex mutex = _mutex.Value;
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(10)))
                    throw new IOException("Timed out waiting for the shared log directory.");
            }
            catch (AbandonedMutexException) { _current = null; }

            try { Append(bytes.WrittenSpan, ends, count); }
            finally { mutex.ReleaseMutex(); }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(ends);
        }
    }

    private void Append(ReadOnlySpan<byte> bytes, int[] ends, int count)
    {
        DateTime now = DateTime.Now;
        if (!Directory.Exists(_directory)) Directory.CreateDirectory(_directory);
        LogFile target = _current is { } current && current.Day == now.Date && File.Exists(current.Path)
            ? current : SelectFile(now.Date, minimumSequence: 0);
        int next = 0;
        while (next < count)
        {
            bool appended = false;
            using (Stream file = _openFile(target.Path))
            {
                long length = file.Length;
                if (length < _sizeLimit)
                {
                    int start = next == 0 ? 0 : ends[next - 1];
                    // Roll once the limit is reached, allowing the last event to cross it in full.
                    do { next++; }
                    while (next < count && ends[next - 1] - start < _sizeLimit - length);

                    file.Write(bytes.Slice(start, ends[next - 1] - start));
                    file.Flush();
                    appended = true;
                }
            }
            if (appended && _current != target)
            {
                ApplyRetention(target, now);
                _current = target;
            }
            if (next < count) target = SelectFile(now.Date, checked(target.Sequence + 1));
        }
    }

    private LogFile SelectFile(DateTime day, int minimumSequence)
    {
        int sequence = LogFiles().Where(file => file.Day == day).Select(file => file.Sequence)
            .DefaultIfEmpty(0).Max();
        sequence = Math.Max(sequence, minimumSequence);
        string suffix = sequence == 0 ? "" : "_" + sequence.ToString("000", CultureInfo.InvariantCulture);
        return new LogFile(day, sequence, Path.Combine(_directory,
            Prefix + day.ToString(DateFormat, CultureInfo.InvariantCulture) + suffix + Extension));
    }

    private void ApplyRetention(LogFile current, DateTime now)
    {
        foreach (LogFile obsolete in LogFiles().Where(file => file != current)
                     .OrderByDescending(file => file.Day).ThenByDescending(file => file.Sequence)
                     .Where((file, index) => index >= _retainedFileCount - 1 || file.Day < now - _retainedFileAge)
                     .ToArray())
        {
            try { File.Delete(obsolete.Path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { SelfLog.WriteLine("Could not remove obsolete log file {0}: {1}", obsolete.Path, error); }
        }
    }

    private IEnumerable<LogFile> LogFiles()
    {
        foreach (string path in Directory.EnumerateFiles(_directory, Prefix + "*" + Extension))
        {
            ReadOnlySpan<char> name = Path.GetFileName(path).AsSpan();
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(Extension, StringComparison.Ordinal)) continue;
            ReadOnlySpan<char> stamp = name[Prefix.Length..^Extension.Length];
            if (stamp.Length < 8 || !DateTime.TryParseExact(stamp[..8], DateFormat,
                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day)) continue;
            int sequence = 0;
            if (stamp.Length != 8 && (stamp.Length < 12 || stamp[8] != '_' || !int.TryParse(stamp[9..],
                NumberStyles.None, CultureInfo.InvariantCulture, out sequence) || sequence == 0)) continue;
            yield return new LogFile(day, sequence, path);
        }
    }

    public void Dispose()
    {
        if (_mutex.IsValueCreated) _mutex.Value.Dispose();
    }

    private readonly record struct LogFile(DateTime Day, int Sequence, string Path);

    // Pooled contiguous buffer for one batch flush: keeps the single-Write-per-file contract
    // while avoiding per-flush MemoryStream/byte[] allocations and returning large buffers on dispose.
    private sealed class PooledBatchBuffer : Stream
    {
        private const int InitialCapacity = 4096;
        private byte[] _buffer = ArrayPool<byte>.Shared.Rent(InitialCapacity);
        private int _length;

        internal ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _length);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.IsEmpty) return;
            EnsureCapacity(checked(_length + buffer.Length));
            buffer.CopyTo(_buffer.AsSpan(_length));
            _length += buffer.Length;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void WriteByte(byte value)
        {
            EnsureCapacity(checked(_length + 1));
            _buffer[_length++] = value;
        }

        private void EnsureCapacity(int required)
        {
            if (required <= _buffer.Length) return;
            int doubled = _buffer.Length <= int.MaxValue / 2 ? _buffer.Length * 2 : int.MaxValue;
            int nextSize = Math.Max(required, doubled);
            byte[] next = ArrayPool<byte>.Shared.Rent(nextSize);
            _buffer.AsSpan(0, _length).CopyTo(next);
            ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
            _buffer = next;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _buffer.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
                _buffer = Array.Empty<byte>();
                _length = 0;
            }
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
