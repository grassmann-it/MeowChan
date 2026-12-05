namespace MeowChan.Downloader;

using System.Collections.Generic;
using MeowChan.Persistence;

// A result belongs to one command. Network completions may arrive after the dialog closes,
// including after resuming a paused queue. Match the exact generation and acquisition.
internal sealed class StorageConfirmationResult
{
    private readonly Dictionary<MediaWorkKey, (string Url, string? Revision)> _pending = new();
    private int _downloaded;
    private int _adopted;
    internal int Adopted { get { lock (_pending) return _adopted; } }
    internal void RecordAdopted() { lock (_pending) _adopted++; }
    internal int Missing { get; private set; }
    internal int Scheduled { get; set; }
    internal int Unresolved { get; set; }
    internal int Downloaded { get { lock (_pending) return _downloaded; } }
    // Threads the command finished before it returned. A user cancel stops between two threads:
    // the finished ones keep their confirmation and the rest stay candidates for a later run.
    internal int CheckedThreads { get; set; }
    internal bool Canceled { get; set; }

    internal void TrackMissing(MediaWork row)
    {
        lock (_pending)
        {
            _pending[MediaWorkKey.Of(row)] = (row.DownloadUrl, row.AcquisitionRevisionKey);
            Missing++;
        }
    }

    internal void RecordSaved(MediaWork row, bool fromNetwork)
    {
        lock (_pending)
        {
            if (!_pending.Remove(MediaWorkKey.Of(row), out var expected)
                || expected != (row.DownloadUrl, row.AcquisitionRevisionKey)) return;
            if (fromNetwork) _downloaded++;
            else _adopted++;
        }
    }
}
