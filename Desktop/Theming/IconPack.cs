using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Avalonia.Platform;
using MeowChan.Persistence;
using SkiaSharp;

namespace MeowChan.Desktop.Theming;

internal sealed record IconPack(string Name, string Author, string License, IReadOnlyDictionary<string, byte[]> Masks)
{
    internal const int MaskSize = 48;
    internal const int PathLimit = 2048;

    internal static IconPack? Read(string? reference, ThemePackageLimits limits,
        Func<string, int, byte[]> readFile, CancellationToken token)
    {
        if (reference == null || !reference.StartsWith("pack:", StringComparison.Ordinal))
            return null;

        string path = reference[5..];
        string manifest = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? path : path + "/icons.json";
        string prefix = manifest[..(manifest.LastIndexOf('/') + 1)];
        try
        {
            int manifestBytes = Math.Clamp(limits.ManifestKiB, DesignTokenBounds.ThemeFileLimitKiBMinimum,
                DesignTokenBounds.ThemeFileLimitKiBMaximum) * 1024;
            int remainingBytes = ThemePackArchive.PackBytes(limits);
            using JsonDocument json = JsonDocument.Parse(RegularProfileFile.Utf8JsonMemory(Read(manifest, manifestBytes)),
                new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            JsonElement root = json.RootElement;
            if (root.GetProperty("format").GetString() != "meowchan-icon-pack" || root.GetProperty("version").GetInt32() != 1
                || (root.TryGetProperty("renderMode", out JsonElement mode) && mode.GetString() != "mask"))
                throw ThemePackArchive.Invalid();

            JsonElement meta = root.GetProperty("meta");
            _ = Metadata(meta, "id");
            string name = Metadata(meta, "name");
            string author = Metadata(meta, "author");
            string license = Metadata(meta, "license");
            if (!UserThemeLibrary.IsPackLicense(license)) throw ThemePackArchive.Invalid();

            var masks = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (JsonProperty icon in root.GetProperty("icons").EnumerateObject())
            {
                token.ThrowIfCancellationRequested();
                string role = IconCatalog.Role(icon.Name);
                if (!IconCatalog.Contains(role) || masks.ContainsKey(role)) throw ThemePackArchive.Invalid();
                JsonElement definition = icon.Value;
                bool hasFile = definition.TryGetProperty("file", out JsonElement file);
                bool hasPath = definition.TryGetProperty("path", out JsonElement data);
                if (hasFile == hasPath || (definition.TryGetProperty("renderMode", out mode) && mode.GetString() != "mask"))
                    throw ThemePackArchive.Invalid();

                byte[] mask;
                if (hasFile)
                {
                    string relative = file.GetString() ?? throw ThemePackArchive.Invalid();
                    new ThemePackArchive.EntryPaths().Add(relative, directory: false);
                    if (!relative.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) throw ThemePackArchive.Invalid();
                    string entry = prefix + relative;
                    if (!files.TryGetValue(entry, out byte[]? cached))
                    {
                        cached = DecodePng(Read(entry, remainingBytes), Math.Clamp(limits.IconMaskMaxDimensionPx,
                            ThemePackageLimits.IconMaskMinimum, ThemePackageLimits.IconMaskMaximum));
                        files.Add(entry, cached);
                    }
                    mask = cached;
                }
                else
                {
                    int viewBox = definition.GetProperty("viewBox").GetInt32();
                    float? strokeWidth = definition.TryGetProperty("strokeWidth", out JsonElement stroke) ? stroke.GetSingle() : null;
                    mask = RasterizePath(data.GetString() ?? throw ThemePackArchive.Invalid(), viewBox, strokeWidth);
                }
                if (mask.Count(alpha => alpha >= 128) < MaskSize / 2 || !mask.Contains((byte)0))
                    throw ThemePackArchive.Invalid();
                masks.Add(role, mask);
            }
            if (masks.Count == 0) throw ThemePackArchive.Invalid();
            EnsureDistinctMarks(masks);
            return new IconPack(name, author, license, masks);

            byte[] Read(string entry, int ceiling)
            {
                token.ThrowIfCancellationRequested();
                byte[] bytes = readFile(entry, Math.Min(remainingBytes, ceiling));
                if (bytes.Length > remainingBytes || bytes.Length > ceiling) throw ThemePackArchive.TooLarge();
                remainingBytes -= bytes.Length;
                return bytes;
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw ThemePackArchive.Invalid();
        }
    }

    private static string Metadata(JsonElement meta, string key)
    {
        string? value = meta.GetProperty(key).GetString()?.Trim();
        if (value is not { Length: > 0 and <= DesignTokenBounds.MaxMetadataLength } || value.Any(char.IsControl))
            throw ThemePackArchive.Invalid();
        return value;
    }

    internal static byte[] DecodePng(byte[] bytes, int limit)
    {
        if (bytes.Length < 33 || bytes[0] != 0x89 || !bytes.AsSpan(1, 7).SequenceEqual("PNG\r\n\x1a\n"u8)) throw ThemePackArchive.Invalid();
        if (BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8)) != 13 || !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw ThemePackArchive.Invalid();
        uint width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20));
        if (width == 0 || height == 0) throw ThemePackArchive.Invalid();
        if (width > limit || height > limit) throw ThemePackArchive.TooLarge();
        byte[] image = StripPngMetadata(bytes);
        using var stream = new SKManagedStream(new MemoryStream(image, writable: false), disposeManagedStream: true);
        using SKCodec codec = SKCodec.Create(stream) ?? throw ThemePackArchive.Invalid();
        // Static PNG decoders may report zero animation frames. The chunk scan has already rejected APNG.
        if (codec.EncodedFormat != SKEncodedImageFormat.Png || codec.FrameCount > 1
            || codec.Info.Width != width || codec.Info.Height != height) throw ThemePackArchive.Invalid();
        using var bitmap = new SKBitmap(new SKImageInfo((int)width, (int)height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw ThemePackArchive.Invalid();
        foreach (SKColor pixel in bitmap.Pixels)
            if (pixel.Alpha != 0 && (pixel.Red != pixel.Green || pixel.Green != pixel.Blue))
                throw ThemePackArchive.Invalid();

        float scale = (float)MaskSize / Math.Max(width, height);
        int targetWidth = Math.Max(1, (int)Math.Round(width * scale));
        int targetHeight = Math.Max(1, (int)Math.Round(height * scale));
        using SKBitmap normalized = bitmap.Resize(new SKImageInfo(targetWidth, targetHeight, bitmap.ColorType, bitmap.AlphaType),
            new SKSamplingOptions(SKFilterMode.Linear)) ?? throw ThemePackArchive.Invalid();
        byte[] pixels = Alpha(normalized);
        byte[] result = new byte[MaskSize * MaskSize];
        for (int y = 0; y < targetHeight; y++)
            Array.Copy(pixels, y * targetWidth, result, (y + (MaskSize - targetHeight) / 2) * MaskSize
                + (MaskSize - targetWidth) / 2, targetWidth);
        return result;
    }

    private static byte[] StripPngMetadata(byte[] bytes)
    {
        using var filtered = new MemoryStream();
        int position = 8;
        while (bytes.Length - position >= 12)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position));
            if (length > bytes.Length - position - 12) break;
            ReadOnlySpan<byte> kind = bytes.AsSpan(position + 4, 4);
            int next = position + (int)length + 12;
            if (kind.SequenceEqual("acTL"u8) || kind.SequenceEqual("fcTL"u8) || kind.SequenceEqual("fdAT"u8))
                break;
            bool end = kind.SequenceEqual("IEND"u8);
            bool retain = end || kind.SequenceEqual("IHDR"u8) || kind.SequenceEqual("PLTE"u8)
                || kind.SequenceEqual("tRNS"u8) || kind.SequenceEqual("IDAT"u8);
            if (!retain && (kind[0] & 32) == 0) break;
            if (!retain && filtered.Length == 0) filtered.Write(bytes.AsSpan(0, position));
            if (retain && filtered.Length != 0) filtered.Write(bytes.AsSpan(position, next - position));
            if (end)
            {
                if (length == 0 && next == bytes.Length) return filtered.Length == 0 ? bytes : filtered.ToArray();
                break;
            }
            position = next;
        }
        throw ThemePackArchive.Invalid();
    }

    internal static byte[] RasterizePath(string data, int viewBox, float? strokeWidth)
    {
        if (data.Length is 0 or > PathLimit || viewBox is < 1 or > 256 ||
            (strokeWidth is { } width && (!float.IsFinite(width) || width <= 0 || width > viewBox / 4f)))
            throw ThemePackArchive.Invalid();

        using var path = new SKPath();
        int position = 0;
        bool inFigure = false;
        Span<float> points = stackalloc float[6];
        while (true)
        {
            SkipWhite();
            if (position == data.Length) break;
            char command = data[position++];
            int arguments = command switch { 'M' or 'L' => 2, 'Q' => 4, 'C' => 6, 'Z' => 0, _ => -1 };
            if (arguments < 0 || (!inFigure && command != 'M')) throw ThemePackArchive.Invalid();
            for (int i = 0; i < arguments; i++)
            {
                SkipWhite();
                if (i > 0 && position < data.Length && data[position] == ',') { position++; SkipWhite(); }
                int start = position;
                while (position < data.Length && (char.IsAsciiDigit(data[position]) || data[position] == '.')) position++;
                if (!float.TryParse(data.AsSpan(start, position - start), NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out points[i]) || points[i] > viewBox || !float.IsFinite(points[i]))
                    throw ThemePackArchive.Invalid();
            }
            switch (command)
            {
                case 'M': path.MoveTo(points[0], points[1]); inFigure = true; break;
                case 'L': path.LineTo(points[0], points[1]); break;
                case 'Q': path.QuadTo(points[0], points[1], points[2], points[3]); break;
                case 'C': path.CubicTo(points[0], points[1], points[2], points[3], points[4], points[5]); break;
                case 'Z': path.Close(); inFigure = false; break;
            }
        }
        if (path.IsEmpty) throw ThemePackArchive.Invalid();
        using var bitmap = new SKBitmap(MaskSize, MaskSize);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint
        {
            IsAntialias = true, Color = SKColors.Black, Style = strokeWidth.HasValue ? SKPaintStyle.Stroke : SKPaintStyle.Fill,
            StrokeWidth = strokeWidth.GetValueOrDefault(), StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round
        };
        canvas.Clear(SKColors.Transparent);
        canvas.Scale((float)MaskSize / viewBox);
        canvas.DrawPath(path, paint);
        return Alpha(bitmap);

        void SkipWhite()
        {
            while (position < data.Length && data[position] is ' ' or '\t' or '\n' or '\r') position++;
        }
    }

    private static byte[] Alpha(SKBitmap bitmap) => Array.ConvertAll(bitmap.Pixels, pixel => pixel.Alpha);

    private static void EnsureDistinctMarks(Dictionary<string, byte[]> masks)
    {
        string[] roles = ["heart", "heart-filled", "star", "star-filled", "star-half", "star-clear"];
        if (!roles.Any(masks.ContainsKey)) return;
        var defaults = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string role in roles)
        {
            if (role == "star-clear")
            {
                defaults.Add(role, RasterizePath(IconCatalog.Glyph(role).Data, 16, 1.5f));
                continue;
            }
            using Stream source = AssetLoader.Open(new Uri(IconCatalog.FeatherUri(role)));
            using SKBitmap glyph = SKBitmap.Decode(source);
            defaults.Add(role, Alpha(glyph));
        }
        foreach (string role in roles)
        {
            if (!masks.TryGetValue(role, out byte[]? replacement)) continue;
            int ownDifference = Difference(replacement, defaults[role]);
            foreach (string other in roles)
            {
                if (other == role) continue;
                // Retain the heart/star silhouettes and their fill states. A package cannot distinguish them by tint alone.
                if (ownDifference >= Difference(replacement, defaults[other])
                    || Difference(replacement, masks.GetValueOrDefault(other, defaults[other])) < MaskSize * MaskSize * 4)
                    throw ThemePackArchive.Invalid();
            }
        }
    }

    private static int Difference(byte[] left, byte[] right)
    {
        int total = 0;
        for (int i = 0; i < left.Length; i++)
            total += Math.Abs(left[i] - right[i]);
        return total;
    }
}
