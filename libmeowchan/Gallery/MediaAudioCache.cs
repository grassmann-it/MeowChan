using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Gallery;

/// <summary>
/// What the probe learned per video, keyed like the page's tile grouping (SHA-256 ignoring case, plus length;
/// equal bytes are one answer, see <see cref="MediaAudioMap.KeyOf(string, long)"/>). Immutable.
/// An entry records that the file was probed at the current <see cref="MediaAudioProbe.Version"/>; its
/// state may still be Unknown when the headers could not decide. A hash without an entry has not been probed.
/// </summary>
internal sealed class MediaAudioMap
{
    // Structurally shared: a new answer (or a dropped one) touches a path of the tree, never copies all entries. The scanner
    // publishes the growing map every few hundred milliseconds, so a full copy per tick was quadratic over a large library.
    private readonly ImmutableDictionary<string, MediaAudio> _entries;

    private MediaAudioMap(ImmutableDictionary<string, MediaAudio> entries) => _entries = entries;

    internal static MediaAudioMap Empty { get; } = new(ImmutableDictionary.Create<string, MediaAudio>(StringComparer.Ordinal));

    internal int Count => _entries.Count;
    internal IEnumerable<KeyValuePair<string, MediaAudio>> Entries => _entries;

    /// <summary>The bytes identity the page groups by; null for an occurrence without a saved file.</summary>
    internal static string? KeyOf(MediaLibraryEntry entry) => MediaLibraryGrouping.ByteKey(entry);

    internal static string KeyOf(string sha256, long length) => sha256.ToLowerInvariant() + ":" + length;

    /// <summary>The recorded state; Unknown for bytes that have no entry or whose probe was undecided.</summary>
    internal MediaAudio Get(string? key) => key != null && _entries.TryGetValue(key, out MediaAudio state) ? state : MediaAudio.Unknown;

    internal MediaAudio Get(MediaLibraryEntry entry) => Get(KeyOf(entry));

    internal bool WasProbed(string? key) => key != null && _entries.ContainsKey(key);

    /// <summary>
    /// This map with <paramref name="results"/> added or replaced. Shares every untouched entry with this map, so publishing a
    /// small delta of a large map costs the delta, not the map. Returns this instance when nothing changes.
    /// </summary>
    internal MediaAudioMap With(IEnumerable<KeyValuePair<string, MediaAudio>> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        ImmutableDictionary<string, MediaAudio>.Builder next = _entries.ToBuilder();
        foreach ((string sha, MediaAudio state) in results) next[sha] = state;
        ImmutableDictionary<string, MediaAudio> built = next.ToImmutable();
        return ReferenceEquals(built, _entries) ? this : new MediaAudioMap(built);
    }

    /// <summary>
    /// Only the entries whose key is in <paramref name="keep"/>; drops results of media that left the index. Returns this
    /// instance when every entry stays, so a scan over an unchanged library publishes nothing new.
    /// </summary>
    internal MediaAudioMap Retain(IReadOnlySet<string> keep)
    {
        ArgumentNullException.ThrowIfNull(keep);
        ImmutableDictionary<string, MediaAudio>.Builder? next = null;
        foreach (string key in _entries.Keys)
            if (!keep.Contains(key)) (next ??= _entries.ToBuilder()).Remove(key);
        return next == null ? this : new MediaAudioMap(next.ToImmutable());
    }
}

/// <summary>
/// What a cache write may hold: the file size and the number of entries (both settings, Settings, Storage and limits).
/// A write above either limit keeps only the entries that fit; it never makes an existing file unreadable.
/// </summary>
internal readonly record struct MediaAudioCacheLimits(long Bytes, int Entries)
{
    internal static MediaAudioCacheLimits Default { get; } = new(MediaAudioCache.DefaultLimitBytes, MediaAudioCache.DefaultEntryLimit);
}

/// <summary>
/// Disposable file copy of the audio results, next to the media index cache. It holds no user data and no
/// index rows. Any problem (missing, damaged, newer, oversized, unknown field) means "no cache": the caller
/// probes again. An entry made by another probe version is ignored, not trusted, so a parser change re-probes.
/// </summary>
internal static class MediaAudioCache
{
    internal const string FileName = "media-audio-v1.json";
    /// <summary>
    /// Fixed technical ceiling of the file: a larger file is never read and nothing larger is ever written. The user's write
    /// limits (settings) are at most the ceilings, so lowering a setting never makes an existing file unreadable; the next
    /// write only makes it smaller.
    /// </summary>
    internal const long MaximumBytes = 128L * 1024 * 1024;
    /// <summary>Entries a file may describe, at most (about 110 bytes each, so this fits <see cref="MaximumBytes"/>).</summary>
    internal const int EntryCeiling = 1_000_000;
    /// <summary>Default write limits: the former fixed limits, so default behavior does not change.</summary>
    internal const long DefaultLimitBytes = 64L * 1024 * 1024;
    internal const long MinimumLimitBytes = 16L * 1024 * 1024;
    internal const int DefaultEntryLimit = 400_000;
    internal const int MinimumEntryLimit = 50_000;
    private const int CurrentVersion = 1;
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };

    private sealed record Document(int Version, List<EntryDto> Entries);
    // Sha and Len identify the bytes; P: probe version that made the answer; R: "sound", "silent" or "unknown".
    private sealed record EntryDto(string Sha, long Len, int P, string R);

    /// <summary>Null when there is no usable cache. Never throws for file content problems.</summary>
    internal static MediaAudioMap? Load(string path) => LoadAsync(path, CancellationToken.None).GetAwaiter().GetResult();

    internal static async Task<MediaAudioMap?> LoadAsync(string path, CancellationToken token)
    {
        try
        {
            using FileStream stream = RegularProfileFile.OpenRead(path);
            if (stream.Length > MaximumBytes) return null;
            using BudgetedMediaReadStream? budgeted = BudgetedMediaReadStream.ForVerification(stream, token);
            using GalleryDiskReadStream? metered = budgeted == null ? new(stream, leaveOpen: true) : null;
            // Read straight from the stream: the serializer buffers and validates UTF-8 itself, so the file is never held as bytes and text.
            Document? document = await JsonSerializer.DeserializeAsync<Document>((Stream?)budgeted ?? metered!, Options, token)
                .ConfigureAwait(false);
            if (document is not { Version: CurrentVersion } || document.Entries == null || document.Entries.Count > EntryCeiling) return null;
            HashSet<string> seen = new(StringComparer.Ordinal);
            List<KeyValuePair<string, MediaAudio>> current = new();
            foreach (EntryDto entry in document.Entries)
            {
                if (entry == null || !Sha256(entry.Sha) || entry.Len < 0 || !seen.Add(MediaAudioMap.KeyOf(entry.Sha, entry.Len)) || entry.P < 1
                    || !TryParse(entry.R, out MediaAudio state)) return null;
                if (entry.P == MediaAudioProbe.Version) current.Add(new(MediaAudioMap.KeyOf(entry.Sha, entry.Len), state));
            }
            return MediaAudioMap.Empty.With(current);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or DecoderFallbackException or ArgumentException or InvalidDataException or NotSupportedException or OverflowException)
        { return null; }
    }

    /// <summary>
    /// Atomic replace. A map above <paramref name="limits"/> (default: the default limits) is written with the first entries in
    /// key order that fit, never above the technical ceilings; the rest is probed again when needed. The optional
    /// <paramref name="publish"/> invokes the replacement synchronously if still authorized, or returns false without
    /// replacing. Returns false when nothing was published; IO failures throw for the caller to ignore.
    /// </summary>
    internal static bool Save(string path, MediaAudioMap map, MediaAudioCacheLimits? limits = null, CancellationToken token = default,
        Func<Action, bool>? publish = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        token.ThrowIfCancellationRequested();
        MediaAudioCacheLimits effective = limits ?? MediaAudioCacheLimits.Default;
        long maximumBytes = Math.Min(Math.Max(0, effective.Bytes), MaximumBytes);
        int keep = Math.Min(Math.Max(0, effective.Entries), EntryCeiling);
        // Only the keys are sorted; the document is never built as one string or byte array (that was two copies of a file of up
        // to the byte limit). Each entry's size is known exactly from its fields, so the longest prefix that fits is chosen first
        // and then streamed as UTF-8 into the temporary file.
        string[] keys = new string[map.Count];
        int count = 0;
        foreach (KeyValuePair<string, MediaAudio> pair in map.Entries)
            if (IsCacheableKey(pair.Key)) keys[count++] = pair.Key;
        Array.Sort(keys, 0, count, StringComparer.Ordinal);
        keep = Math.Min(keep, count);
        long size = EnvelopeBytes;
        int fit = 0;
        for (; fit < keep; fit++)
        {
            long next = size + EntryBytes(keys[fit], map.Get(keys[fit])) + (fit > 0 ? 1 : 0);
            if (next > maximumBytes) break;
            size = next;
        }
        if (size > maximumBytes) return false;
        // A cache needs neither a backup nor a preserved copy of the previous version: plain atomic replace.
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, StreamBufferBytes))
            {
                using (Utf8JsonWriter writer = new(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("Version", CurrentVersion);
                    writer.WriteStartArray("Entries");
                    for (int i = 0; i < fit; i++)
                    {
                        if ((i & 1023) == 1023) token.ThrowIfCancellationRequested();
                        string key = keys[i];
                        writer.WriteStartObject();
                        writer.WriteString("Sha", key.AsSpan(0, 64));
                        writer.WriteNumber("Len", long.Parse(key.AsSpan(65), System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture));
                        writer.WriteNumber("P", MediaAudioProbe.Version);
                        writer.WriteString("R", Name(map.Get(key)));
                        writer.WriteEndObject();
                        if (writer.BytesPending >= StreamBufferBytes) writer.Flush();
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
                // The size was settled before writing; a mismatch would be a format drift, and the file is not published.
                if (stream.Length != size) throw new IOException("The audio cache size does not match its prediction.");
                stream.Flush(flushToDisk: true);
            }
            void Replace()
            {
                token.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
            }
            if (publish != null) return publish(Replace);
            Replace();
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return true;
    }

    /// <summary>Write buffer of the cache file: large enough that writing a big cache takes few system calls.</summary>
    internal const int StreamBufferBytes = 64 * 1024;

    // {"Version":1,"Entries":[ ... ]}
    internal static long EnvelopeBytes => "{\"Version\":,\"Entries\":[]}".Length + Digits(CurrentVersion);

    // {"Sha":"<64 hex>","Len":<n>,"P":<n>,"R":"<name>"}: all ASCII, nothing the writer escapes.
    internal static long EntryBytes(string key, MediaAudio state) =>
        "{\"Sha\":\"\",\"Len\":,\"P\":,\"R\":\"\"}".Length + 64 + (key.Length - 65) + Digits(MediaAudioProbe.Version) + Name(state).Length;

    private static int Digits(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;

    private static string Name(MediaAudio state) => state switch { MediaAudio.HasSound => "sound", MediaAudio.Silent => "silent", _ => "unknown" };

    private static bool TryParse(string? value, out MediaAudio state)
    {
        state = value switch { "sound" => MediaAudio.HasSound, "silent" => MediaAudio.Silent, _ => MediaAudio.Unknown };
        return value is "sound" or "silent" or "unknown";
    }

    private static bool Sha256(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool IsCacheableKey(string key)
    {
        if (key.Length <= 65 || key[64] != ':') return false;
        ReadOnlySpan<char> sha = key.AsSpan(0, 64);
        for (int i = 0; i < sha.Length; i++)
        {
            char c = sha[i];
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f'))) return false;
        }
        ReadOnlySpan<char> lengthText = key.AsSpan(65);
        if (!long.TryParse(lengthText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long length))
            return false;
        // Canonical decimal form (no leading zeros) matches Utf8JsonWriter output and EntryBytes's size prediction.
        return lengthText.Length == Digits(length);
    }
}
