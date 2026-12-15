using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using MeowChan.Desktop.Theming;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal static class MediaContactSheet
{
    internal const int MaximumTiles = Config.ContactSheetMaxTilesDefault;
    private const int Columns = 8, PreviewWidth = 160, PreviewHeight = 120, Gap = 8, CaptionHeight = 20;
    private static readonly IReadOnlyDictionary<string, string> Palette = ThemePresetColors.FixedColors("Workspace.ContactSheetColors");
    private static readonly IBrush Background = Brush("Background");
    private static readonly IBrush TileBackground = Brush("TileBackground");
    private static readonly IPen MissingMark = new ImmutablePen(Brush("MissingMark"), 2);
    private static readonly IBrush Caption = Brush("Caption");

    private static ImmutableSolidColorBrush Brush(string key) => new ImmutableSolidColorBrush(ThemeCustomization.ParseHex(Palette[key]));

    internal static RenderTargetBitmap Render(IReadOnlyList<Bitmap?> previews, IReadOnlyList<string?>? names, CultureInfo culture, int maxTiles = MaximumTiles)
    {
        int limit = Math.Clamp(maxTiles, Config.ContactSheetMaxTilesMinimum, Config.ContactSheetMaxTilesMaximum);
        if (previews.Count < 1 || previews.Count > limit) throw new ArgumentOutOfRangeException(nameof(previews));
        if (names != null && names.Count != previews.Count) throw new ArgumentException("Expected one name per tile.", nameof(names));
        int columns = Math.Min(Columns, (int)Math.Ceiling(Math.Sqrt(previews.Count)));
        int rows = (previews.Count + columns - 1) / columns;
        int tileHeight = PreviewHeight + (names == null ? 0 : CaptionHeight);
        PixelSize size = new(Gap + columns * (PreviewWidth + Gap), Gap + rows * (tileHeight + Gap));
        RenderTargetBitmap surface = new(size, new Vector(96, 96));
        try
        {
            using DrawingContext drawing = surface.CreateDrawingContext();
            drawing.FillRectangle(Background, new Rect(0, 0, size.Width, size.Height));
            for (int i = 0; i < previews.Count; i++)
            {
                double x = Gap + i % columns * (PreviewWidth + Gap);
                double y = Gap + i / columns * (tileHeight + Gap);
                drawing.FillRectangle(TileBackground, new Rect(x, y, PreviewWidth, tileHeight));
                if (previews[i] is { } preview)
                {
                    PixelSize source = preview.PixelSize;
                    double scale = Math.Min((double)PreviewWidth / source.Width, (double)PreviewHeight / source.Height);
                    double width = source.Width * scale, height = source.Height * scale;
                    drawing.DrawImage(preview, new Rect(x + (PreviewWidth - width) / 2, y + (PreviewHeight - height) / 2, width, height));
                }
                else
                {
                    Point center = new(x + PreviewWidth / 2, y + PreviewHeight / 2);
                    drawing.DrawLine(MissingMark, center - new Vector(7, 0), center + new Vector(7, 0));
                }

                if (names?[i] is { Length: > 0 } name)
                {
                    Rect caption = new(x + 4, y + PreviewHeight, PreviewWidth - 8, CaptionHeight);
                    using (drawing.PushClip(caption))
                    {
                        FormattedText text = new(name, culture, FlowDirection.LeftToRight, Typeface.Default, 12, Caption)
                        {
                            MaxTextWidth = caption.Width,
                            MaxLineCount = 1,
                            Trimming = TextTrimming.CharacterEllipsis
                        };
                        drawing.DrawText(text, caption.Position);
                    }
                }
            }
            return surface;
        }
        catch
        {
            surface.Dispose();
            throw;
        }
    }

    internal static string? FileName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        string leaf = name[(Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1)..];
        // Keep natural RTL letters while removing control and directional override characters from display labels.
        var text = new System.Text.StringBuilder();
        var elements = StringInfo.GetTextElementEnumerator(leaf);
        while (elements.MoveNext() && text.Length < 256)
        {
            string element = elements.GetTextElement();
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(element, 0);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) continue;
            if (text.Length + element.Length > 256) break;
            text.Append(element);
        }
        return text.Length == 0 ? null : text.ToString();
    }

    internal static string SuggestedFileName(DateTimeOffset now) =>
        "contact-sheet-" + now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".png";

    internal static string? TrySaveUnique(Bitmap bitmap, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(destination);
        if (TrySave(bitmap, path, token)) return path;
        string parent = Path.GetDirectoryName(path) ?? throw new IOException("Missing destination directory.");
        string stem = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(stem)) return null;
        for (int suffix = 2; suffix <= 999; suffix++)
        {
            token.ThrowIfCancellationRequested();
            string candidate = Path.Combine(parent, $"{stem}-{suffix.ToString(CultureInfo.InvariantCulture)}{extension}");
            if (TrySave(bitmap, candidate, token)) return candidate;
        }
        return null;
    }

    internal static bool TrySave(Bitmap bitmap, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(destination);
        string parent = Path.GetDirectoryName(path) ?? throw new IOException("Missing destination directory.");
        if (Path.Exists(path)) return false;
        ProfileDirectoryIdentity directory = ProfileDirectoryIdentity.Capture(parent);
        string stage = Path.Combine(parent, ".meowchan-contact-sheet-" + Guid.NewGuid().ToString("N") + ".pending");
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read | FileShare.Delete
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using FileStream output = new(stage, options);
        try
        {
            bitmap.Save(output, PngBitmapEncoderOptions.Default);
            output.Flush(flushToDisk: true);
            directory.EnsureMatches(parent);
            if (RegularProfileFile.TryGetIdentity(output) is not { } identity || identity.Size == 0
                || RegularProfileFile.TryGetIdentity(stage) != identity)
                throw new IOException("The contact sheet staging file changed.");
            token.ThrowIfCancellationRequested();
            try
            {
                if (OperatingSystem.IsWindows()) File.Move(stage, path, overwrite: false);
                else
                {
                    using var pinned = directory.OpenMatchingDirectory(parent);
                    token.ThrowIfCancellationRequested();
                    DesktopSessionHost.PublishManagedImageNoOverwrite(pinned, Path.GetFileName(stage), Path.GetFileName(path));
                }
            }
            catch (IOException) when (Path.Exists(path)) { return false; }
            directory.EnsureMatches(parent);
            // Renaming can change ctime. Compare the destination with the fresh identity of our open file.
            if (RegularProfileFile.TryGetIdentity(output) is not { } published
                || (published with { ChangedSeconds = identity.ChangedSeconds, ChangedNanoseconds = identity.ChangedNanoseconds }) != identity
                || RegularProfileFile.TryGetIdentity(path) != published)
                throw new IOException("The published contact sheet changed.");
            return true;
        }
        finally
        {
            if (directory.Matches(parent) && RegularProfileFile.TryGetIdentity(output) is { } owned
                && RegularProfileFile.TryGetIdentity(stage) == owned)
            {
                try { File.Delete(stage); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
