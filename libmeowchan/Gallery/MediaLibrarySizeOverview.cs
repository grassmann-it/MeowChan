using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Storage;

namespace MeowChan.Gallery;

internal enum MediaLibrarySizeFormatKind { Unknown, Extension, Mixed }

/// <summary>A filename extension hint, no extension hint, or a hash shared by multiple known extensions.</summary>
internal readonly record struct MediaLibrarySizeFormatKey(MediaLibrarySizeFormatKind Kind, string? Extension = null);

/// <summary>
/// Occurrence counts apply to the supplied index rows. Content counts apply to valid original hashes, and logical bytes
/// sum one agreed original length per hash. The unknown hash and size occurrence counts apply to present originals only.
/// External counts read-only folder source rows. Preview-only counts index rows whose variant is not the original.
/// Missing, external and preview-only counts can overlap.
/// </summary>
internal sealed record MediaLibrarySizeTotals(int Occurrences, int KnownContents, decimal LogicalBytes,
    int UnknownHashOccurrences, int UnknownSizeOccurrences, int UnknownSizeContents, int ConflictingSizeContents,
    int MissingOccurrences, int ExternalOccurrences, int PreviewOnlyOccurrences);

/// <summary>Occurrence counts follow filename hints. Content counts and bytes follow each hash's single assigned format.</summary>
internal sealed record MediaLibrarySizeFormat(MediaLibrarySizeFormatKey Key, MediaLibrarySizeTotals Totals);

/// <summary>
/// One known original hash with a consistent size, or one original occurrence with an indexed size and no valid hash.
/// The representative uses the requested extension when that alias was present in the input.
/// </summary>
internal sealed record MediaLibrarySizeContent(string? Sha256, long LogicalBytes, int Occurrences,
    IReadOnlyList<MediaLibrarySizeFormatKey> Formats, MediaLibrarySizeFormatKey AssignedFormat, MediaLibraryEntry Representative);

/// <summary>
/// Read-side summary of the filtered occurrences. Sizes are logical original sizes from the index. The index supplies
/// original hashes and sizes from asset records, including managed originals, or from the folder source shadow catalog.
/// </summary>
internal sealed class MediaLibrarySizeOverview
{
    private static readonly MediaLibrarySizeFormatKey UnknownFormat = new(MediaLibrarySizeFormatKind.Unknown);
    private static readonly MediaLibrarySizeFormatKey MixedFormat = new(MediaLibrarySizeFormatKind.Mixed);

    private readonly List<SizedOccurrence> _unhashed;
    private readonly List<HashContent> _sizedContents;

    private MediaLibrarySizeOverview(MediaLibrarySizeTotals totals, IReadOnlyList<MediaLibrarySizeFormat> formats,
        List<SizedOccurrence> unhashed, List<HashContent> sizedContents)
    {
        Totals = totals;
        Formats = formats;
        _unhashed = unhashed;
        _sizedContents = sizedContents;
    }

    internal MediaLibrarySizeTotals Totals { get; }
    internal IReadOnlyList<MediaLibrarySizeFormat> Formats { get; }

    internal static MediaLibrarySizeOverview Build(IEnumerable<MediaLibraryEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<MediaLibrarySizeFormatKey, Counts> byFormat = new();
        Dictionary<string, HashContent> byHash = new(StringComparer.Ordinal);
        List<SizedOccurrence> unhashed = new();
        Counts totals = new();
        foreach (MediaLibraryEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MediaLibrarySizeFormatKey format = FormatOf(entry.Name);
            bool original = entry.Variant == "original";
            bool present = entry.Presence == MediaLibraryPresence.Present;
            bool eligible = present && original;
            long? length = eligible && entry.Length is >= 0 ? entry.Length : null;
            bool knownHash = eligible && MediaIntegrityValidation.IsSha256(entry.Sha256);
            Counts formatTotals = GetCounts(byFormat, format);
            totals.AddOccurrence(entry, present, original, knownHash, length);
            formatTotals.AddOccurrence(entry, present, original, knownHash, length);

            if (knownHash)
            {
                string hash = entry.Sha256!.ToLowerInvariant();
                if (!byHash.TryGetValue(hash, out HashContent? content))
                {
                    content = new HashContent(hash);
                    byHash.Add(hash, content);
                }

                content.Add(entry, format, length);
            }
            else if (length is long indexedLength)
            {
                unhashed.Add(new SizedOccurrence(format, indexedLength, entry));
            }
        }

        List<HashContent> sizedContents = new();
        foreach (HashContent content in byHash.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            totals.AddContent(content);
            GetCounts(byFormat, content.AssignedFormat).AddContent(content);
            if (content.Length.HasValue && !content.ConflictingSize) sizedContents.Add(content);
        }

        List<MediaLibrarySizeFormat> formats = new(byFormat.Count);
        foreach (MediaLibrarySizeFormatKey format in OrderedFormats(byFormat.Keys))
        {
            cancellationToken.ThrowIfCancellationRequested();
            formats.Add(new MediaLibrarySizeFormat(format, byFormat[format].Snapshot()));
        }
        return new MediaLibrarySizeOverview(totals.Snapshot(), formats.AsReadOnly(), unhashed, sizedContents);
    }

    /// <summary>
    /// Up to 100 largest known original sizes. A shared hash is shown once in the overall list and in each applicable
    /// format drilldown. Unhashed originals with an indexed length appear once per occurrence and do not enter the
    /// deduplicated byte total. The assigned mixed bucket is the sole byte attribution for mixed-extension hashes.
    /// </summary>
    internal IReadOnlyList<MediaLibrarySizeContent> Largest(MediaLibrarySizeFormatKey? format = null, int limit = 10,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        limit = Math.Clamp(limit, 0, 100);
        if (limit == 0) return Array.Empty<MediaLibrarySizeContent>();

        PriorityQueue<SizeCandidate, SizeCandidate> largest = new(limit, SmallestFirst);
        foreach (HashContent content in _sizedContents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (format is { } key && content.AssignedFormat != key && !content.HasAlias(key)) continue;
            AddCandidate(new SizeCandidate(content.Length!.Value, content, default));
        }

        foreach (SizedOccurrence occurrence in _unhashed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (format is { } key && occurrence.Format != key) continue;
            AddCandidate(new SizeCandidate(occurrence.Length, null, occurrence));
        }

        MediaLibrarySizeContent[] rows = new MediaLibrarySizeContent[largest.Count];
        for (int index = rows.Length - 1; index >= 0; index--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SizeCandidate candidate = largest.Dequeue();
            rows[index] = candidate.Content?.ToRow(format) ?? candidate.Occurrence.ToRow();
        }
        return Array.AsReadOnly(rows);

        void AddCandidate(SizeCandidate candidate)
        {
            if (largest.Count < limit) largest.Enqueue(candidate, candidate);
            else largest.EnqueueDequeue(candidate, candidate);
        }
    }

    private static readonly IComparer<SizeCandidate> SmallestFirst =
        Comparer<SizeCandidate>.Create(CompareCandidates);

    // Keep the least-preferred of the retained rows at the head so a better candidate can replace it.
    private static int CompareCandidates(SizeCandidate left, SizeCandidate right)
    {
        int order = left.Length.CompareTo(right.Length);
        if (order != 0) return order;
        if (left.Content != null && right.Content != null)
            return StringComparer.Ordinal.Compare(right.Content.Sha256, left.Content.Sha256);
        if (left.Content != null) return 1;
        if (right.Content != null) return -1;
        return RepresentativeOrder.Compare(right.Occurrence.Entry, left.Occurrence.Entry);
    }

    private static Counts GetCounts(Dictionary<MediaLibrarySizeFormatKey, Counts> byFormat, MediaLibrarySizeFormatKey format)
    {
        if (!byFormat.TryGetValue(format, out Counts? counts))
        {
            counts = new Counts();
            byFormat.Add(format, counts);
        }

        return counts;
    }

    private static IOrderedEnumerable<MediaLibrarySizeFormatKey> OrderedFormats(IEnumerable<MediaLibrarySizeFormatKey> formats) =>
        formats.OrderBy(format => format.Kind == MediaLibrarySizeFormatKind.Extension ? 0 : (int)format.Kind + 1)
            .ThenBy(format => format.Extension, StringComparer.Ordinal);

    private static MediaLibrarySizeFormatKey FormatOf(string? name)
    {
        ReadOnlySpan<char> fileName = name.AsSpan();
        fileName = fileName[(fileName.LastIndexOfAny('/', '\\') + 1)..];
        int dot = fileName.LastIndexOf('.');
        if (dot <= 0 || dot == fileName.Length - 1) return UnknownFormat;
        ReadOnlySpan<char> extension = fileName[(dot + 1)..];
        foreach (char character in extension)
            if (!char.IsAsciiLetterOrDigit(character)) return UnknownFormat;
        return new MediaLibrarySizeFormatKey(MediaLibrarySizeFormatKind.Extension, extension.ToString().ToLowerInvariant());
    }

    private readonly record struct SizeCandidate(long Length, HashContent? Content, SizedOccurrence Occurrence);

    private readonly record struct SizedOccurrence(MediaLibrarySizeFormatKey Format, long Length, MediaLibraryEntry Entry)
    {
        internal MediaLibrarySizeContent ToRow() =>
            new(null, Length, 1, Array.AsReadOnly(new[] { Format }), Format, Entry);
    }

    private sealed class Counts
    {
        private int _occurrences;
        private int _knownContents;
        private decimal _logicalBytes;
        private int _unknownHashOccurrences;
        private int _unknownSizeOccurrences;
        private int _unknownSizeContents;
        private int _conflictingSizeContents;
        private int _missingOccurrences;
        private int _externalOccurrences;
        private int _previewOnlyOccurrences;

        internal void AddOccurrence(MediaLibraryEntry entry, bool present, bool original, bool knownHash, long? length)
        {
            _occurrences++;
            if (!present) _missingOccurrences++;
            if (entry.FolderItemId != null) _externalOccurrences++;
            if (!original) _previewOnlyOccurrences++;
            if (!present || !original) return;
            if (!knownHash) _unknownHashOccurrences++;
            if (!length.HasValue) _unknownSizeOccurrences++;
        }

        internal void AddContent(HashContent content)
        {
            _knownContents++;
            if (content.ConflictingSize) _conflictingSizeContents++;
            else if (content.Length is long length) _logicalBytes += length;
            else _unknownSizeContents++;
        }

        internal MediaLibrarySizeTotals Snapshot() => new(_occurrences, _knownContents, _logicalBytes, _unknownHashOccurrences,
            _unknownSizeOccurrences, _unknownSizeContents, _conflictingSizeContents, _missingOccurrences, _externalOccurrences,
            _previewOnlyOccurrences);
    }

    private sealed class HashContent(string sha256)
    {
        private Dictionary<MediaLibrarySizeFormatKey, MediaLibraryEntry>? _alternates;
        private MediaLibrarySizeFormatKey _firstFormat;
        private MediaLibraryEntry? _representative;
        private int _occurrences;

        internal string Sha256 { get; } = sha256;
        internal long? Length { get; private set; }
        internal bool ConflictingSize { get; private set; }
        internal MediaLibrarySizeFormatKey AssignedFormat { get; private set; } = UnknownFormat;

        internal void Add(MediaLibraryEntry entry, MediaLibrarySizeFormatKey format, long? length)
        {
            _occurrences++;
            if (_representative == null || format == _firstFormat)
            {
                if (_representative == null || RepresentativeOrder.Compare(entry, _representative) < 0)
                    _representative = entry;
                _firstFormat = format;
            }
            else
            {
                _alternates ??= new();
                if (!_alternates.TryGetValue(format, out MediaLibraryEntry? current) || RepresentativeOrder.Compare(entry, current) < 0)
                    _alternates[format] = entry;
            }

            if (format.Kind == MediaLibrarySizeFormatKind.Extension && AssignedFormat != format)
                AssignedFormat = AssignedFormat == UnknownFormat ? format : MixedFormat;

            if (length.HasValue)
            {
                if (Length.HasValue && Length != length) ConflictingSize = true;
                Length ??= length;
            }
        }

        internal bool HasAlias(MediaLibrarySizeFormatKey format) =>
            _firstFormat == format || _alternates?.ContainsKey(format) == true;

        internal MediaLibrarySizeContent ToRow(MediaLibrarySizeFormatKey? format)
        {
            MediaLibrarySizeFormatKey[] formats = _alternates == null
                ? new[] { _firstFormat }
                : OrderedFormats(_alternates.Keys.Append(_firstFormat)).ToArray();
            MediaLibrarySizeFormatKey alias = format is { } key && HasAlias(key) ? key : formats[0];
            MediaLibraryEntry representative = alias == _firstFormat ? _representative! : _alternates![alias];
            return new MediaLibrarySizeContent(Sha256, Length!.Value, _occurrences, Array.AsReadOnly(formats),
                AssignedFormat, representative);
        }
    }

    private static readonly IComparer<MediaLibraryEntry> RepresentativeOrder =
        Comparer<MediaLibraryEntry>.Create(CompareRepresentatives);

    private static int CompareRepresentatives(MediaLibraryEntry? left, MediaLibraryEntry? right)
    {
        if (ReferenceEquals(left, right)) return 0;
        if (left == null) return -1;
        if (right == null) return 1;
        StringComparer ordinal = StringComparer.Ordinal;
        int order;
        if ((order = ordinal.Compare(left.Name, right.Name)) != 0) return order;
        if ((order = ordinal.Compare(left.ThreadTitle, right.ThreadTitle)) != 0) return order;

        // Follow the index's occurrence identity used by MediaLibraryView.StableKey, with ordinal comparisons.
        if ((order = ordinal.Compare(left.Thread.Source, right.Thread.Source)) != 0) return order;
        if ((order = ordinal.Compare(left.Thread.Board, right.Thread.Board)) != 0) return order;
        if ((order = ordinal.Compare(left.Thread.Thread, right.Thread.Thread)) != 0) return order;
        if ((order = ordinal.Compare(left.PostId, right.PostId)) != 0) return order;
        if ((order = Nullable.Compare(left.Position, right.Position)) != 0) return order;
        if ((order = ordinal.Compare(left.AttachmentRevisionKey, right.AttachmentRevisionKey)) != 0) return order;
        if ((order = ordinal.Compare(left.Directory, right.Directory)) != 0) return order;
        if ((order = ordinal.Compare(left.AssetId, right.AssetId)) != 0) return order;
        return ordinal.Compare(left.MediaId, right.MediaId);
    }
}
