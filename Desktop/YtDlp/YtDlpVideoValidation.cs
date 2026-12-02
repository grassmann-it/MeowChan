using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text;

namespace MeowChan.Desktop;

/// <summary>
/// Structural validation for completed video containers produced by yt-dlp.
/// Managed and seek-bounded: skips media payloads instead of decoding or reading gigabytes,
/// while rejecting truncated headers, missing movie/track metadata, non-video files and truncated media boxes.
/// </summary>
internal static class YtDlpVideoValidation
{
    private const int MaximumReadBytes = 4 * 1024 * 1024;
    private const int MaximumElements = 100_000;

    internal static bool IsCompleteVideo(Stream stream, string extension)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek || stream.Length < 16) return false;
        Reader reader = new(stream);
        try
        {
            return extension.ToLowerInvariant() switch
            {
                ".mp4" => IsoBmff.IsCompleteVideo(reader, requireFtypFirst: true),
                ".mov" => IsoBmff.IsCompleteVideo(reader, requireFtypFirst: false),
                ".webm" => Matroska.IsCompleteVideo(reader, webmOnly: true),
                ".mkv" => Matroska.IsCompleteVideo(reader, webmOnly: false),
                ".avi" => Avi.IsCompleteVideo(reader),
                _ => false
            };
        }
        catch (InvalidContainer) { return false; }
    }

    private sealed class InvalidContainer : Exception { }

    private sealed class Reader(Stream stream)
    {
        private int _remaining = MaximumReadBytes;
        private int _elements;

        internal long Length { get; } = stream.Length;
        internal long Position => stream.Position;

        internal void Seek(long position)
        {
            if (position < 0 || position > Length) throw new InvalidContainer();
            stream.Position = position;
        }

        internal void ReadExactly(Span<byte> buffer)
        {
            if (buffer.Length > _remaining) throw new InvalidContainer();
            _remaining -= buffer.Length;
            try { stream.ReadExactly(buffer); }
            catch (EndOfStreamException) { throw new InvalidContainer(); }
        }

        internal void CountElement()
        {
            if (++_elements > MaximumElements) throw new InvalidContainer();
        }

        internal uint ReadUInt32BigEndian()
        {
            Span<byte> buffer = stackalloc byte[4];
            ReadExactly(buffer);
            return BinaryPrimitives.ReadUInt32BigEndian(buffer);
        }

        internal long ReadUnsignedBigEndian(int length)
        {
            if (length is < 1 or > 8) throw new InvalidContainer();
            Span<byte> buffer = stackalloc byte[8];
            ReadExactly(buffer[..length]);
            long value = 0;
            foreach (byte item in buffer[..length]) value = (value << 8) | item;
            return value;
        }

        internal static bool IsAsciiTag(ReadOnlySpan<byte> bytes)
        {
            foreach (byte item in bytes)
                if (item is < 0x20 or > 0x7E) return false;
            return true;
        }
    }

    private static class IsoBmff
    {
        private readonly record struct Box(string Type, long Start, long PayloadStart, long End)
        {
            internal long PayloadLength => End - PayloadStart;
        }

        internal static bool IsCompleteVideo(Reader reader, bool requireFtypFirst)
        {
            long position = 0;
            bool first = true;
            bool hasFtyp = false, hasMoov = false, hasMvex = false, hasVideoTrack = false;
            bool hasVideoSamples = false, hasMoof = false, hasMdat = false;

            while (position + 8 <= reader.Length)
            {
                reader.Seek(position);
                Box box = ReadBox(reader, reader.Length);
                if (first)
                {
                    if (requireFtypFirst && box.Type != "ftyp") return false;
                    if (!requireFtypFirst && box.Type is not ("ftyp" or "moov" or "mdat" or "wide" or "free" or "skip"))
                        return false;
                    first = false;
                }

                switch (box.Type)
                {
                    case "ftyp":
                        if (box.PayloadLength < 8) return false;
                        hasFtyp = true;
                        break;
                    case "moov":
                        ParseMoov(reader, box, ref hasMoov, ref hasMvex, ref hasVideoTrack, ref hasVideoSamples);
                        break;
                    case "moof":
                        if (ParseMoof(reader, box)) hasMoof = true;
                        break;
                    case "mdat":
                        if (box.PayloadLength > 0) hasMdat = true;
                        break;
                }

                position = box.End;
            }

            if (position != reader.Length) return false;
            if (requireFtypFirst && !hasFtyp) return false;
            return hasMoov && hasVideoTrack && hasMdat && (hasVideoSamples || (hasMvex && hasMoof));
        }

        private static Box ReadBox(Reader reader, long parentEnd)
        {
            reader.CountElement();
            long start = reader.Position;
            Span<byte> header = stackalloc byte[8];
            reader.ReadExactly(header);
            if (!Reader.IsAsciiTag(header.Slice(4, 4))) throw new InvalidContainer();
            uint rawSize = BinaryPrimitives.ReadUInt32BigEndian(header);
            long payload = start + 8;
            long size;
            if (rawSize == 1)
            {
                Span<byte> large = stackalloc byte[8];
                reader.ReadExactly(large);
                ulong value = BinaryPrimitives.ReadUInt64BigEndian(large);
                if (value > long.MaxValue) throw new InvalidContainer();
                size = (long)value;
                payload += 8;
            }
            else if (rawSize == 0)
            {
                // Implicit EOF-sized boxes cannot distinguish a complete file from mid-stream truncation.
                throw new InvalidContainer();
            }
            else size = rawSize;

            long headerSize = payload - start;
            if (size < headerSize || size > parentEnd - start) throw new InvalidContainer();
            return new Box(Encoding.Latin1.GetString(header.Slice(4, 4)), start, payload, start + size);
        }

        private static void ParseMoov(Reader reader, Box moov, ref bool hasMoov, ref bool hasMvex,
            ref bool hasVideoTrack, ref bool hasVideoSamples)
        {
            bool hasMvhd = false;
            long position = moov.PayloadStart;
            while (position + 8 <= moov.End)
            {
                reader.Seek(position);
                Box child = ReadBox(reader, moov.End);
                switch (child.Type)
                {
                    case "mvhd":
                        ValidateMvhd(reader, child);
                        hasMvhd = true;
                        break;
                    case "mvex":
                        ValidateContainerChildren(reader, child);
                        hasMvex = true;
                        break;
                    case "trak":
                        ParseTrack(reader, child, ref hasVideoTrack, ref hasVideoSamples);
                        break;
                }
                position = child.End;
            }
            if (position != moov.End) throw new InvalidContainer();
            if (hasMvhd) hasMoov = true;
        }

        private static void ValidateMvhd(Reader reader, Box mvhd)
        {
            if (mvhd.PayloadLength < 96) throw new InvalidContainer();
            reader.Seek(mvhd.PayloadStart);
            Span<byte> version = stackalloc byte[1];
            reader.ReadExactly(version);
            if (version[0] == 0)
            {
                if (mvhd.PayloadLength < 96) throw new InvalidContainer();
            }
            else if (version[0] == 1)
            {
                if (mvhd.PayloadLength < 108) throw new InvalidContainer();
            }
            else throw new InvalidContainer();
        }

        private static bool ParseMoof(Reader reader, Box moof)
        {
            bool hasTraf = false;
            long position = moof.PayloadStart;
            while (position + 8 <= moof.End)
            {
                reader.Seek(position);
                Box child = ReadBox(reader, moof.End);
                if (child.Type == "traf")
                {
                    ValidateContainerChildren(reader, child);
                    hasTraf = true;
                }
                position = child.End;
            }
            if (position != moof.End) throw new InvalidContainer();
            return hasTraf;
        }

        private static void ValidateContainerChildren(Reader reader, Box parent)
        {
            long position = parent.PayloadStart;
            while (position + 8 <= parent.End)
            {
                reader.Seek(position);
                Box child = ReadBox(reader, parent.End);
                position = child.End;
            }
            if (position != parent.End) throw new InvalidContainer();
        }

        private static void ParseTrack(Reader reader, Box trak, ref bool hasVideoTrack, ref bool hasVideoSamples)
        {
            bool isVideo = false, hasStsd = false, hasSamples = false, hasChunks = false;
            long position = trak.PayloadStart;
            while (position + 8 <= trak.End)
            {
                reader.Seek(position);
                Box child = ReadBox(reader, trak.End);
                if (child.Type == "mdia")
                    ParseMedia(reader, child, ref isVideo, ref hasStsd, ref hasSamples, ref hasChunks);
                position = child.End;
            }
            if (position != trak.End) throw new InvalidContainer();
            if (isVideo && hasStsd)
            {
                hasVideoTrack = true;
                if (hasSamples && hasChunks) hasVideoSamples = true;
            }
        }

        private static void ParseMedia(Reader reader, Box mdia, ref bool isVideo, ref bool hasStsd,
            ref bool hasSamples, ref bool hasChunks)
        {
            long position = mdia.PayloadStart;
            while (position + 8 <= mdia.End)
            {
                reader.Seek(position);
                Box child = ReadBox(reader, mdia.End);
                if (child.Type == "hdlr")
                {
                    if (child.PayloadLength < 12) throw new InvalidContainer();
                    reader.Seek(child.PayloadStart + 8);
                    Span<byte> handler = stackalloc byte[4];
                    reader.ReadExactly(handler);
                    if (handler.SequenceEqual("vide"u8)) isVideo = true;
                }
                else if (child.Type == "minf")
                {
                    ParseMediaInfo(reader, child, ref hasStsd, ref hasSamples, ref hasChunks);
                }
                position = child.End;
            }
            if (position != mdia.End) throw new InvalidContainer();
        }

        private static void ParseMediaInfo(Reader reader, Box minf, ref bool hasStsd, ref bool hasSamples, ref bool hasChunks)
        {
            long position = minf.PayloadStart;
            while (position + 8 <= minf.End)
            {
                reader.Seek(position);
                Box child = ReadBox(reader, minf.End);
                if (child.Type == "stbl")
                    ParseSampleTable(reader, child, ref hasStsd, ref hasSamples, ref hasChunks);
                position = child.End;
            }
            if (position != minf.End) throw new InvalidContainer();
        }

        private static void ParseSampleTable(Reader reader, Box stbl, ref bool hasStsd, ref bool hasSamples, ref bool hasChunks)
        {
            long position = stbl.PayloadStart;
            while (position + 8 <= stbl.End)
            {
                reader.Seek(position);
                Box child = ReadBox(reader, stbl.End);
                switch (child.Type)
                {
                    case "stsd":
                        if (child.PayloadLength < 16) throw new InvalidContainer();
                        reader.Seek(child.PayloadStart + 4);
                        if (reader.ReadUInt32BigEndian() > 0) hasStsd = true;
                        break;
                    case "stsz":
                    {
                        if (child.PayloadLength < 12) throw new InvalidContainer();
                        reader.Seek(child.PayloadStart + 4);
                        uint sampleSize = reader.ReadUInt32BigEndian();
                        uint sampleCount = reader.ReadUInt32BigEndian();
                        if (sampleSize == 0 && (long)sampleCount * 4 > child.PayloadLength - 12) throw new InvalidContainer();
                        if (sampleCount > 0) hasSamples = true;
                        break;
                    }
                    case "stz2":
                    {
                        if (child.PayloadLength < 12) throw new InvalidContainer();
                        reader.Seek(child.PayloadStart + 7);
                        Span<byte> field = stackalloc byte[1];
                        reader.ReadExactly(field);
                        if (field[0] is not (4 or 8 or 16)) throw new InvalidContainer();
                        uint sampleCount = reader.ReadUInt32BigEndian();
                        long tableBytes = field[0] == 4 ? ((long)sampleCount + 1) / 2 : (long)sampleCount * (field[0] / 8);
                        if (tableBytes > child.PayloadLength - 12) throw new InvalidContainer();
                        if (sampleCount > 0) hasSamples = true;
                        break;
                    }
                    case "stco":
                    {
                        if (child.PayloadLength < 8) throw new InvalidContainer();
                        reader.Seek(child.PayloadStart + 4);
                        uint entries = reader.ReadUInt32BigEndian();
                        if ((long)entries * 4 > child.PayloadLength - 8) throw new InvalidContainer();
                        if (entries > 0) hasChunks = true;
                        break;
                    }
                    case "co64":
                    {
                        if (child.PayloadLength < 8) throw new InvalidContainer();
                        reader.Seek(child.PayloadStart + 4);
                        uint entries = reader.ReadUInt32BigEndian();
                        if ((long)entries * 8 > child.PayloadLength - 8) throw new InvalidContainer();
                        if (entries > 0) hasChunks = true;
                        break;
                    }
                }
                position = child.End;
            }
            if (position != stbl.End) throw new InvalidContainer();
        }
    }

    private static class Matroska
    {
        private const uint HeaderId = 0x1A45DFA3;
        private const uint DocTypeId = 0x4282;
        private const uint SegmentId = 0x18538067;
        private const uint TracksId = 0x1654AE6B;
        private const uint TrackEntryId = 0xAE;
        private const uint TrackTypeId = 0x83;
        private const uint CodecId = 0x86;
        private const uint ClusterId = 0x1F43B675;
        private const uint SimpleBlockId = 0xA3;
        private const uint BlockGroupId = 0xA0;
        private const long UnknownSize = -1;

        private readonly record struct Element(uint Id, long DataStart, long Size)
        {
            internal bool HasUnknownSize => Size == UnknownSize;
            internal long End => DataStart + Size;
        }

        internal static bool IsCompleteVideo(Reader reader, bool webmOnly)
        {
            reader.Seek(0);
            Element header = ReadElement(reader);
            if (header.Id != HeaderId || header.HasUnknownSize || header.Size > reader.Length - header.DataStart)
                return false;
            string? docType = ParseHeader(reader, header);
            if (webmOnly)
            {
                if (!string.Equals(docType, "webm", StringComparison.Ordinal)) return false;
            }
            else if (docType != null && docType is not ("matroska" or "webm")) return false;

            if (header.End >= reader.Length) return false;
            reader.Seek(header.End);
            Element segment = ReadElement(reader);
            if (segment.Id != SegmentId) return false;
            long segmentEnd;
            if (segment.HasUnknownSize) segmentEnd = reader.Length;
            else
            {
                if (segment.Size > reader.Length - segment.DataStart) return false;
                segmentEnd = segment.End;
                if (segmentEnd != reader.Length) return false;
            }

            bool hasVideoTrack = false, hasMediaBlock = false;
            long position = segment.DataStart;
            while (position < segmentEnd)
            {
                reader.Seek(position);
                Element element = ReadElement(reader);
                if (element.HasUnknownSize || element.Size > segmentEnd - element.DataStart) return false;
                if (element.Id == TracksId)
                {
                    if (ParseTracks(reader, element)) hasVideoTrack = true;
                }
                else if (element.Id == ClusterId && !hasMediaBlock)
                {
                    if (ClusterHasMediaBlock(reader, element)) hasMediaBlock = true;
                }
                position = element.End;
            }

            return position == segmentEnd && hasVideoTrack && hasMediaBlock;
        }

        private static Element ReadElement(Reader reader)
        {
            reader.CountElement();
            Span<byte> first = stackalloc byte[1];
            reader.ReadExactly(first);
            int idLength = BitOperations.LeadingZeroCount((uint)first[0]) - 24 + 1;
            if (first[0] == 0 || idLength > 4) throw new InvalidContainer();
            uint id = first[0];
            if (idLength > 1) id = (id << (8 * (idLength - 1))) | (uint)reader.ReadUnsignedBigEndian(idLength - 1);

            reader.ReadExactly(first);
            int sizeLength = BitOperations.LeadingZeroCount((uint)first[0]) - 24 + 1;
            if (first[0] == 0 || sizeLength > 8) throw new InvalidContainer();
            long value = first[0] & ((1 << (8 - sizeLength)) - 1);
            long all = (1L << (7 * sizeLength)) - 1;
            if (sizeLength > 1) value = (value << (8 * (sizeLength - 1))) | reader.ReadUnsignedBigEndian(sizeLength - 1);
            return new Element(id, reader.Position, value == all ? UnknownSize : value);
        }

        private static string? ParseHeader(Reader reader, Element header)
        {
            string? docType = null;
            long position = header.DataStart;
            while (position < header.End)
            {
                reader.Seek(position);
                Element child = ReadElement(reader);
                if (child.HasUnknownSize || child.Size > header.End - child.DataStart) throw new InvalidContainer();
                if (child.Id == DocTypeId)
                {
                    if (child.Size is < 1 or > 64) throw new InvalidContainer();
                    Span<byte> buffer = stackalloc byte[(int)child.Size];
                    reader.ReadExactly(buffer);
                    docType = Encoding.ASCII.GetString(buffer).TrimEnd('\0');
                }
                position = child.End;
            }
            if (position != header.End) throw new InvalidContainer();
            return docType;
        }

        private static bool ParseTracks(Reader reader, Element tracks)
        {
            bool hasVideo = false;
            long position = tracks.DataStart;
            while (position < tracks.End)
            {
                reader.Seek(position);
                Element entry = ReadElement(reader);
                if (entry.HasUnknownSize || entry.Size > tracks.End - entry.DataStart) throw new InvalidContainer();
                if (entry.Id == TrackEntryId && IsVideoTrackEntry(reader, entry)) hasVideo = true;
                position = entry.End;
            }
            if (position != tracks.End) throw new InvalidContainer();
            return hasVideo;
        }

        private static bool IsVideoTrackEntry(Reader reader, Element entry)
        {
            bool isVideo = false, hasCodec = false;
            long position = entry.DataStart;
            while (position < entry.End)
            {
                reader.Seek(position);
                Element field = ReadElement(reader);
                if (field.HasUnknownSize || field.Size > entry.End - field.DataStart) throw new InvalidContainer();
                if (field.Id == TrackTypeId)
                {
                    if (field.Size is < 1 or > 8) throw new InvalidContainer();
                    if (reader.ReadUnsignedBigEndian((int)field.Size) == 1) isVideo = true;
                }
                else if (field.Id == CodecId && field.Size > 0) hasCodec = true;
                position = field.End;
            }
            if (position != entry.End) throw new InvalidContainer();
            return isVideo && hasCodec;
        }

        private static bool ClusterHasMediaBlock(Reader reader, Element cluster)
        {
            bool hasBlock = false;
            long position = cluster.DataStart;
            while (position < cluster.End)
            {
                reader.Seek(position);
                Element child = ReadElement(reader);
                if (child.HasUnknownSize || child.Size > cluster.End - child.DataStart) throw new InvalidContainer();
                if (child.Id is SimpleBlockId or BlockGroupId && child.Size > 0) hasBlock = true;
                position = child.End;
            }
            if (position != cluster.End) throw new InvalidContainer();
            return hasBlock;
        }
    }

    private static class Avi
    {
        internal static bool IsCompleteVideo(Reader reader)
        {
            long position = 0;
            bool first = true;
            bool hasAvih = false, hasVideoStream = false, hasMovieData = false;
            Span<byte> header = stackalloc byte[12];

            while (position < reader.Length)
            {
                if (position + 12 > reader.Length) return false;
                reader.CountElement();
                reader.Seek(position);
                reader.ReadExactly(header);
                if (!header[..4].SequenceEqual("RIFF"u8)) return false;
                long riffSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
                if (riffSize < 4 || riffSize > reader.Length - (position + 8)) return false;
                if (first)
                {
                    if (!header.Slice(8, 4).SequenceEqual("AVI "u8)) return false;
                    first = false;
                }
                else if (!header.Slice(8, 4).SequenceEqual("AVIX"u8)) return false;

                long riffEnd = position + 8 + riffSize;
                ParseRiffBody(reader, position + 12, riffEnd, ref hasAvih, ref hasVideoStream, ref hasMovieData);
                long padded = riffSize + (riffSize & 1L);
                position = position + 8 + padded > reader.Length && riffEnd == reader.Length ? riffEnd : position + 8 + padded;
            }

            return !first && position == reader.Length && hasAvih && hasVideoStream && hasMovieData;
        }

        private static void ParseRiffBody(Reader reader, long start, long end, ref bool hasAvih,
            ref bool hasVideoStream, ref bool hasMovieData)
        {
            Span<byte> chunkHeader = stackalloc byte[8];
            Span<byte> listType = stackalloc byte[4];
            long position = start;
            while (position < end)
            {
                if (position + 8 > end) throw new InvalidContainer();
                reader.CountElement();
                reader.Seek(position);
                reader.ReadExactly(chunkHeader);
                if (!Reader.IsAsciiTag(chunkHeader[..4])) throw new InvalidContainer();
                long size = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(4, 4));
                long dataStart = position + 8;
                if (size > end - dataStart) throw new InvalidContainer();
                long chunkEnd = dataStart + size;

                if (chunkHeader[..4].SequenceEqual("LIST"u8))
                {
                    if (size < 4) throw new InvalidContainer();
                    reader.ReadExactly(listType);
                    if (listType.SequenceEqual("hdrl"u8))
                        ParseHeaderList(reader, dataStart + 4, chunkEnd, ref hasAvih, ref hasVideoStream);
                    else if (listType.SequenceEqual("movi"u8) && !hasMovieData)
                        hasMovieData = HasMoviPayload(reader, dataStart + 4, chunkEnd);
                }

                long padded = size + (size & 1L);
                position = dataStart + padded > end && chunkEnd == end ? chunkEnd : dataStart + padded;
            }
            if (position != end) throw new InvalidContainer();
        }

        private static void ParseHeaderList(Reader reader, long start, long end, ref bool hasAvih, ref bool hasVideoStream)
        {
            Span<byte> chunkHeader = stackalloc byte[8];
            Span<byte> fourCC = stackalloc byte[4];
            long position = start;
            while (position < end)
            {
                if (position + 8 > end) throw new InvalidContainer();
                reader.CountElement();
                reader.Seek(position);
                reader.ReadExactly(chunkHeader);
                if (!Reader.IsAsciiTag(chunkHeader[..4])) throw new InvalidContainer();
                long size = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(4, 4));
                long dataStart = position + 8;
                if (size > end - dataStart) throw new InvalidContainer();
                long chunkEnd = dataStart + size;

                if (chunkHeader[..4].SequenceEqual("avih"u8) && size >= 56) hasAvih = true;
                else if (chunkHeader[..4].SequenceEqual("LIST"u8) && size >= 4)
                {
                    reader.ReadExactly(fourCC);
                    if (fourCC.SequenceEqual("strl"u8) && StreamListIsVideo(reader, dataStart + 4, chunkEnd))
                        hasVideoStream = true;
                }

                long padded = size + (size & 1L);
                position = dataStart + padded > end && chunkEnd == end ? chunkEnd : dataStart + padded;
            }
            if (position != end) throw new InvalidContainer();
        }

        private static bool StreamListIsVideo(Reader reader, long start, long end)
        {
            bool isVideo = false;
            Span<byte> chunkHeader = stackalloc byte[8];
            Span<byte> streamType = stackalloc byte[4];
            long position = start;
            while (position < end)
            {
                if (position + 8 > end) throw new InvalidContainer();
                reader.CountElement();
                reader.Seek(position);
                reader.ReadExactly(chunkHeader);
                if (!Reader.IsAsciiTag(chunkHeader[..4])) throw new InvalidContainer();
                long size = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(4, 4));
                long dataStart = position + 8;
                if (size > end - dataStart) throw new InvalidContainer();
                long chunkEnd = dataStart + size;

                if (chunkHeader[..4].SequenceEqual("strh"u8) && size >= 4)
                {
                    reader.ReadExactly(streamType);
                    if (streamType.SequenceEqual("vids"u8)) isVideo = true;
                }

                long padded = size + (size & 1L);
                position = dataStart + padded > end && chunkEnd == end ? chunkEnd : dataStart + padded;
            }
            if (position != end) throw new InvalidContainer();
            return isVideo;
        }

        private static bool HasMoviPayload(Reader reader, long start, long end)
        {
            bool found = false;
            Span<byte> chunkHeader = stackalloc byte[8];
            Span<byte> listType = stackalloc byte[4];
            long position = start;
            while (position < end)
            {
                if (position + 8 > end) throw new InvalidContainer();
                reader.CountElement();
                reader.Seek(position);
                reader.ReadExactly(chunkHeader);
                if (!Reader.IsAsciiTag(chunkHeader[..4])) throw new InvalidContainer();
                long size = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(4, 4));
                long dataStart = position + 8;
                if (size > end - dataStart) throw new InvalidContainer();
                long chunkEnd = dataStart + size;

                if (chunkHeader[..4].SequenceEqual("LIST"u8))
                {
                    if (size < 4) throw new InvalidContainer();
                    reader.ReadExactly(listType);
                    if (listType.SequenceEqual("rec "u8) && HasMoviPayload(reader, dataStart + 4, chunkEnd))
                        found = true;
                }
                else if (size > 0 && !chunkHeader[..4].SequenceEqual("JUNK"u8))
                {
                    found = true;
                }

                long padded = size + (size & 1L);
                position = dataStart + padded > end && chunkEnd == end ? chunkEnd : dataStart + padded;
            }
            if (position != end) throw new InvalidContainer();
            return found;
        }
    }
}
