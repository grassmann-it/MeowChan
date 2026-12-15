using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MeowChan.Persistence;

namespace MeowChan.Downloader;

/// <summary>
/// Saved originals whose bytes this session measured in full and for which the storage offered no durable
/// file-version proof (every Unix filesystem, and Windows volumes without a change journal). Such a file never
/// receives a verification receipt, so every check of its watch proposes it for another full read, without end.
/// Where the user turned the setting on, this record lets the background recheck wait for the configured hours
/// while the file still shows the identity it had when it was measured (device, inode, size, modification and
/// change time).
/// <para>
/// It is deliberately weaker than a receipt and never written to the journal: a restart forgets it and measures
/// every file again. A changed, replaced or missing file fails the comparison and is rechecked as before.
/// </para>
/// </summary>
internal sealed class SessionVerifiedOriginals
{
    // Technical memory guard, not a product limit: an entry is a digest key and a file identity (about 0.15 KiB).
    internal const int DefaultCapacity = 262_144;

    private readonly record struct Entry(RegularProfileFileIdentity File, DateTimeOffset VerifiedAt);

    private readonly Dictionary<UInt128, Entry> _entries = new();
    private readonly object _sync = new();
    private readonly int _capacity;

    internal SessionVerifiedOriginals(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    internal int Count { get { lock (_sync) return _entries.Count; } }

    /// <summary>
    /// One key for everything that names the measured bytes: the job, its committed asset and its volume. Any other
    /// value of any part is another key, so a new revision, target or asset never finds an older measurement.
    /// </summary>
    internal static UInt128 Key(ReadOnlySpan<string> parts)
    {
        int size = 0;
        foreach (string part in parts) size = checked(size + sizeof(int) + part.Length * sizeof(char));
        byte[]? rented = null;
        Span<byte> buffer = size <= 1024 ? stackalloc byte[1024] : (rented = ArrayPool<byte>.Shared.Rent(size));
        try
        {
            int at = 0;
            foreach (string part in parts)
            {
                // The length prefix keeps ("ab", "c") and ("a", "bc") apart.
                BinaryPrimitives.WriteInt32LittleEndian(buffer[at..], part.Length);
                at += sizeof(int);
                MemoryMarshal.AsBytes(part.AsSpan()).CopyTo(buffer[at..]);
                at += part.Length * sizeof(char);
            }
            Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(buffer[..at], digest);
            return BinaryPrimitives.ReadUInt128LittleEndian(digest);
        }
        finally
        {
            if (rented != null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    internal void Remember(UInt128 key, RegularProfileFileIdentity file, DateTimeOffset verifiedAt, TimeSpan period)
    {
        lock (_sync)
        {
            if (_entries.Count >= _capacity && !_entries.ContainsKey(key))
            {
                List<UInt128>? expired = null;
                foreach (KeyValuePair<UInt128, Entry> entry in _entries)
                    if (!IsWithin(entry.Value.VerifiedAt, verifiedAt, period)) (expired ??= new()).Add(entry.Key);
                if (expired != null)
                    foreach (UInt128 old in expired) _entries.Remove(old);
                // Forgetting is always safe: a forgotten file is measured again at its next proposal.
                if (_entries.Count >= _capacity) _entries.Clear();
            }
            _entries[key] = new Entry(file, verifiedAt);
        }
    }

    /// <summary>
    /// True while the measurement is younger than the period and the file still has the measured identity.
    /// An entry that fails either test is dropped, so the next successful measurement has to add it again.
    /// </summary>
    internal bool IsUnchanged(UInt128 key, DateTimeOffset now, TimeSpan period, Func<RegularProfileFileIdentity?> readCurrent)
    {
        Entry entry;
        lock (_sync)
            if (!_entries.TryGetValue(key, out entry)) return false;
        // The stat runs outside the lock; only a known file pays for it.
        if (IsWithin(entry.VerifiedAt, now, period) && readCurrent() == entry.File) return true;
        lock (_sync)
            if (_entries.TryGetValue(key, out Entry current) && current == entry) _entries.Remove(key);
        return false;
    }

    internal void Clear()
    {
        lock (_sync) _entries.Clear();
    }

    private static bool IsWithin(DateTimeOffset verifiedAt, DateTimeOffset now, TimeSpan period)
    {
        TimeSpan age = now - verifiedAt;
        return age >= TimeSpan.Zero && age < period;
    }
}
