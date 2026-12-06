using System;
using System.Collections.Generic;
using MeowChan.Persistence;

namespace MeowChan.Storage;

/// <summary>
/// "This file was fully hashed in this session and has not changed since": the file's identity at the time it was verified (device and
/// inode or Windows file id, length, last write time and status-change time, see <see cref="RegularProfileFileIdentity"/>), so a file
/// swapped for another of the same length with its time restored (<c>cp -p</c>, <c>rsync -a</c>, a backup restore) is not mistaken for the
/// verified one. A file whose identity cannot be read is never remembered and never counts as verified. Previews of the media page use it so scrolling over 200,000 files does not read and hash every file again each time its
/// tile is shown. It is a memory-only convenience for derived previews: anything that exports, plays or opens a file for the user still
/// verifies the whole file. A file whose identity changed, or whose recorded checksum differs, is hashed again. The oldest
/// memories are dropped first once <see cref="Capacity"/> is reached.
/// </summary>
internal sealed class VerifiedFileMemo
{
    private readonly object _gate = new();
    private Dictionary<string, Stamp> _files = new(StringComparer.Ordinal);
    private Queue<string> _order = new();
    private int _capacity;

    private readonly record struct Stamp(RegularProfileFileIdentity Identity, string Sha256, long? ChangeSequence);

    internal VerifiedFileMemo(int capacity = 16384) => _capacity = Math.Max(1, capacity);

    internal int Capacity
    {
        get { lock (_gate) return _capacity; }
        set
        {
            lock (_gate)
            {
                int previous = _capacity;
                _capacity = Math.Max(1, value);
                Trim();
                if (_capacity < previous)
                {
                    _files.TrimExcess();
                    _order.TrimExcess();
                }
            }
        }
    }

    internal int Count { get { lock (_gate) return _files.Count; } }
    internal int BackingCapacityForTests { get { lock (_gate) return _files.EnsureCapacity(0) + _order.EnsureCapacity(0); } }

    internal bool IsVerified(string path, RegularProfileFileIdentity? identity, string sha256, long? changeSequence = null)
        => FindSha256(path, identity, changeSequence) is { } verified
            && string.Equals(verified, sha256, StringComparison.OrdinalIgnoreCase);

    internal string? FindSha256(string path, RegularProfileFileIdentity? identity, long? changeSequence = null)
    {
        if (identity is not { } current) return null;
        lock (_gate)
            return _files.TryGetValue(path, out Stamp stamp) && stamp.Identity == current && stamp.ChangeSequence == changeSequence
                ? stamp.Sha256 : null;
    }

    internal void Remember(string path, RegularProfileFileIdentity? identity, string sha256, long? changeSequence = null)
    {
        if (identity is not { } current) return;
        lock (_gate)
        {
            // A Windows handle proof includes the filesystem change sequence. A later path-only observation of the
            // same occurrence must not downgrade it and force the next preload to hash the original again.
            if (changeSequence is null && _files.TryGetValue(path, out Stamp existing)
                && existing.ChangeSequence is not null && existing.Identity == current
                && string.Equals(existing.Sha256, sha256, StringComparison.OrdinalIgnoreCase)) return;
            if (!_files.ContainsKey(path)) _order.Enqueue(path);
            _files[path] = new Stamp(current, sha256, changeSequence);
            Trim();
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _files = new(StringComparer.Ordinal);
            _order = new();
        }
    }

    private void Trim()
    {
        while (_files.Count > _capacity && _order.Count > 0) _files.Remove(_order.Dequeue());
    }
}
