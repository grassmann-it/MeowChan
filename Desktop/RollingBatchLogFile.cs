using System;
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
    private static readonly string Prefix = Path.GetFileNameWithoutExtension(DesktopLog.FileName);
    private static readonly string Extension = Path.GetExtension(DesktopLog.FileName);
    private readonly string _directory;
    private readonly ITextFormatter _formatter;
    private readonly long _sizeLimit;
    private readonly Func<string, Stream> _openFile;
    private readonly Lazy<Mutex> _mutex;
    private LogFile? _current;

    internal RollingBatchLogFile(string directory, ITextFormatter formatter, long sizeLimit,
        Func<string, Stream>? openFile = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sizeLimit, 1);
        _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        _formatter = formatter;
        _sizeLimit = sizeLimit;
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
        if (events.Count == 0) return;

        using MemoryStream bytes = new();
        int[] ends = new int[events.Count];
        using (StreamWriter writer = new(bytes, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true))
        {
            for (int i = 0; i < events.Count; i++)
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

        try { Append(bytes.GetBuffer(), ends); }
        finally { mutex.ReleaseMutex(); }
    }

    private void Append(byte[] bytes, int[] ends)
    {
        DateTime now = DateTime.Now;
        if (!Directory.Exists(_directory)) Directory.CreateDirectory(_directory);
        LogFile target = _current is { } current && current.Day == now.Date && File.Exists(current.Path)
            ? current : SelectFile(now.Date, minimumSequence: 0);
        int next = 0;
        while (next < ends.Length)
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
                    while (next < ends.Length && ends[next - 1] - start < _sizeLimit - length);

                    file.Write(bytes.AsSpan(start, ends[next - 1] - start));
                    file.Flush();
                    appended = true;
                }
            }
            if (appended && _current != target)
            {
                ApplyRetention(target, now);
                _current = target;
            }
            if (next < ends.Length) target = SelectFile(now.Date, checked(target.Sequence + 1));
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
                     .Where((file, index) => index >= DesktopLog.RetainedFileCount - 1 || file.Day < now - DesktopLog.RetainedFileAge)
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
}
