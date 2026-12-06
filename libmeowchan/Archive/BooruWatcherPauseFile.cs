using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Archive;

/// <summary>Companion to a legacy-compatible catalog. The published catalog selects the committed set of deadlines.</summary>
internal static class BooruWatcherPauseFile
{
    internal const string FileName = "booru-watcher-pauses.json";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true
    };

    private const int FormatVersion = 1;
    internal sealed record Generation(string CatalogHash, FileStamp? Stamp, Dictionary<string, DateTimeOffset> Deadlines);
    private sealed record Journal(int Version, Generation[] Generations);

    // Unlike the change time, the object ID and modification time survive a same-directory rename.
    // The Windows fallback with no object ID cannot prove a generation and is deliberately excluded.
    internal sealed record FileStamp(long Device, long Inode, long InodeHigh, long Size,
        long ModifiedSeconds, long ModifiedNanoseconds)
    {
        internal static FileStamp? From(RegularProfileFileIdentity? identity) =>
            identity is { } file && (file.Inode != 0 || file.InodeHigh != 0)
                ? new(file.Device, file.Inode, file.InodeHigh, file.Size, file.ModifiedSeconds, file.ModifiedNanoseconds) : null;
    }

    internal static Generation? Read(string catalogPath, ReadOnlySpan<byte> catalog, RegularProfileFileIdentity? identity)
    {
        if (FileStamp.From(identity) is not { } stamp || ReadJournal(catalogPath) is not { } saved) return null;
        Generation? generation = Match(saved.Journal, stamp);
        return generation is not null && generation.CatalogHash == Digest(catalog) ? generation : null;
    }

    internal static (byte[] Source, byte[] Portable)? PrepareSnapshotFile(string catalogPath)
    {
        if (ReadJournal(catalogPath) is not { } saved) return null;
        try
        {
            using FileStream catalog = RegularProfileFile.OpenRead(catalogPath);
            if (FileStamp.From(RegularProfileFile.TryGetIdentity(catalog)) is not { } stamp
                || Match(saved.Journal, stamp) is not { } generation
                || generation.CatalogHash != Digest(catalog)) return null;
            return (saved.Bytes, Serialize([generation with { Stamp = null }]));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    internal static byte[] EmptySnapshotFile() => Serialize([]);

    // A portable generation is honored only by the verified restore stage, not by normal catalog loads.
    internal static Generation? ReadPortable(string catalogPath)
    {
        if (ReadJournal(catalogPath) is not { } saved || Match(saved.Journal, null) is not { } portable) return null;
        try
        {
            using FileStream catalog = RegularProfileFile.OpenRead(catalogPath);
            return portable.CatalogHash == Digest(catalog) ? portable : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    internal static void BindRestored(string catalogPath, Generation portable, CancellationToken token)
    {
        Generation restored;
        using (FileStream catalog = RegularProfileFile.OpenRead(catalogPath))
        {
            FileStamp? stamp = FileStamp.From(RegularProfileFile.TryGetIdentity(catalog));
            if (stamp is null) return;
            restored = portable with { CatalogHash = Digest(catalog), Stamp = stamp };
        }
        AtomicJsonFile.ReplaceUnderLease(PathFor(catalogPath), Serialize([restored]), checkAuthority: null, token);
    }

    private static (byte[] Bytes, Journal Journal)? ReadJournal(string catalogPath)
    {
        try
        {
            using FileStream file = RegularProfileFile.OpenRead(PathFor(catalogPath));
            if (file.Length > BooruCatalogStore.MaximumDocumentBytes) return null;
            byte[] bytes = new byte[checked((int)file.Length)];
            file.ReadExactly(bytes);
            if (bytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
            return file.ReadByte() == -1 && JsonSerializer.Deserialize<Journal>(bytes, Json) is
                { Version: FormatVersion, Generations.Length: 1 or 2 } journal ? (bytes, journal) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            // A missing or unreadable deadline never turns a persisted user pause into an automatic check.
            return null;
        }
    }

    private static Generation? Match(Journal journal, FileStamp? stamp)
    {
        Generation[] matches = journal.Generations.Where(generation =>
            generation is { Deadlines.Count: > 0 } && generation.Stamp == stamp).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>
    /// Called under the catalog writer lease, before replacing the catalog.
    /// A failed catalog publish leaves its previous generation available. The next reader uses only the
    /// generation belonging to the catalog it actually opened.
    /// </summary>
    internal static Generation Prepare(string catalogPath, string stagedPath, Generation? previous, string catalogHash,
        Dictionary<string, DateTimeOffset> deadlines, CancellationToken token)
    {
        FileStamp stamp;
        using (FileStream stage = RegularProfileFile.OpenRead(stagedPath))
            stamp = FileStamp.From(RegularProfileFile.TryGetIdentity(stage))
                ?? throw new IOException("The new catalog revision could not be identified.");
        Generation next = new(catalogHash, stamp, deadlines);
        Generation[] generations = previous is null ? [next] : [previous, next];
        AtomicJsonFile.ReplaceUnderLease(PathFor(catalogPath), Serialize(generations), checkAuthority: null, token);
        return next;
    }

    private static byte[] Serialize(Generation[] generations)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Journal(FormatVersion, generations), Json);
        if (bytes.Length > BooruCatalogStore.MaximumDocumentBytes)
            throw new InvalidDataException("The Booru watcher pause file exceeds its size limit.");
        return bytes;
    }

    private static string Digest(ReadOnlySpan<byte> catalog) => Convert.ToHexString(SHA256.HashData(catalog));

    private static string Digest(FileStream catalog)
    {
        using var bounded = new ProfileBooruCatalogReadStream(catalog);
        return Convert.ToHexString(SHA256.HashData(bounded));
    }

    internal static void Remove(string catalogPath)
    {
        try { File.Delete(PathFor(catalogPath)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string PathFor(string catalogPath) => Path.Combine(Path.GetDirectoryName(catalogPath)!, FileName);
}
