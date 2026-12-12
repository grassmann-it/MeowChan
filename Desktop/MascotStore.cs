using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Serilog;
using SkiaSharp;

namespace MeowChan.Desktop;

/// <summary>The picture roles an own mascot package can fill; a package may fill any subset of them.</summary>
internal enum MascotSlot { Light, Dark, Sepia, TrayLight, TrayDark }

internal enum MascotError { None, Unreadable, Animated, TooLarge, TooManyPixels, Unlicensed, UnsupportedVersion, Corrupt, Unavailable }

internal sealed class MascotException(MascotError reason, Exception? inner = null) : Exception(reason.ToString(), inner)
{
    internal MascotError Reason { get; } = reason;
}

/// <summary>
/// TS-30: the own mascot package, its <c>meowchan-mascot</c> v1 manifest and the one decoded cache behind it.
/// A package is a manifest plus normalized PNGs in the profile's <c>Mascots</c> folder — the same layout a later
/// <c>.meowpack</c> carries unchanged. Every import is normalized before it is stored: the source is refused above the
/// configured size and edge limits, scaled down to the runtime edge (never up), kept upright and re-encoded as a fresh
/// PNG, so the stored file carries no metadata of the original. A slot that is not filled falls back per slot to the
/// built-in cat, so a partial package stays applicable. Nothing is copied from the built-in cats: a package refers to
/// them as <c>builtin:orange</c> / <c>builtin:grey</c> and never stores their pixels.
/// </summary>
internal static class MascotStore
{
    internal const string FormatName = "meowchan-mascot";
    internal const int FormatVersion = 1;
    internal const string ManifestFileName = "mascot.json";
    internal const string DirectoryName = "Mascots";

    /// <summary>Longest edge of a stored window/header picture; the tray picture uses <see cref="TrayEdgePx"/>.</summary>
    internal const int WindowEdgePx = 256;
    internal const int TrayEdgePx = 64;

    /// <summary>Fixed technical ceilings; a setting can lower them, never raise them past these.</summary>
    internal const int FileLimitKiBCeiling = Config.MascotFileLimitKiBMaximum;
    internal const int SourceEdgePxCeiling = Config.MascotSourceEdgePxMaximum;
    internal const int ManifestCeilingBytes = 64 * 1024;
    internal const int MaximumSlots = 5;

    internal const string BuiltInLightReference = "builtin:orange";
    internal const string BuiltInDarkReference = "builtin:grey";

    internal static event Action? Changed;

    private static readonly object s_gate = new();
    private static readonly Dictionary<MascotSlot, Bitmap> s_bitmaps = new();
    private static readonly Dictionary<MascotSlot, WindowIcon> s_icons = new();
    private static readonly StringComparer s_fileNameComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string? s_root;
    private static MascotManifest? s_active;
    private static string s_mode = Config.MascotModeBuiltin;
    private static int s_profileRevision;

    /// <summary>The mascot folder of the bound profile; null until a profile is bound.</summary>
    internal static string? Root { get { lock (s_gate) return s_root; } }

    /// <summary>The manifest of the stored package, or null when the profile has none (or it was unreadable).</summary>
    internal static MascotManifest? Active { get { lock (s_gate) return s_active; } }

    /// <summary>Which mascot to show: the built-in cats, the own package, or the built-in cats with empty-state artwork hidden.</summary>
    internal static string Mode { get { lock (s_gate) return s_mode; } }

    internal static bool IsCustom => Mode == Config.MascotModeCustom;
    internal static bool IsHidden => Mode == Config.MascotModeHidden;
    internal static bool HasOwnMascot => Active is { Slots.IsEmpty: false };

    /// <summary>Binds the profile and reads its manifest. A damaged manifest leaves the built-in cats in place and is logged without a path.</summary>
    internal static void Bind(string profileDirectory, string? mode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        lock (s_gate)
        {
            string root = Path.Combine(Path.GetFullPath(profileDirectory), DirectoryName);
            s_root = root;
            s_active = ReadPublishedPackage(root);
            s_mode = Config.NormalizeMascotMode(mode);
            s_profileRevision++;
            DropCache();
        }
        RaiseChanged();
    }

    /// <summary>Switches the mode without touching the stored package; every follower hears about it.</summary>
    internal static void SetMode(string? mode)
    {
        string normalized = Config.NormalizeMascotMode(mode);
        lock (s_gate)
        {
            if (s_mode == normalized) return;
            s_mode = normalized;
            DropCache();
        }
        RaiseChanged();
    }

    /// <summary>Unbinds and forgets everything; the next <see cref="Bind"/> reads a fresh state.</summary>
    internal static void Unbind()
    {
        lock (s_gate)
        {
            s_root = null;
            s_active = null;
            s_mode = Config.MascotModeBuiltin;
            s_profileRevision++;
            DropCache();
        }
        RaiseChanged();
    }

    private static MascotManifest? ReadPublishedPackage(string root)
    {
        try
        {
            string path = Path.Combine(root, ManifestFileName);
            if (!File.Exists(path)) return null;
            using FileStream file = File.OpenRead(path);
            if (file.Length > ManifestCeilingBytes) throw new MascotException(MascotError.TooLarge);
            return ReadManifest(file);
        }
        catch (Exception error) when (error is MascotException or IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged package must never cost the built-in cats, and a log line must not carry the person's path.
            Log.Warning("The own mascot manifest could not be read ({Reason}); the built-in cats stay active.", error is MascotException mascot ? mascot.Reason.ToString() : error.GetType().Name);
            return null;
        }
    }

    /// <summary>Removes the stored package. A failed reset keeps the published package and its cache.</summary>
    internal static void Reset() => Reset(File.Delete);

    internal static void Reset(Action<string> deleteFile)
    {
        lock (s_gate)
        {
            if (s_root is not { } root || s_active is not { } package) return;
            string staging = Path.Combine(root, ".mascot-reset-" + Guid.NewGuid().ToString("N"));
            var backedUp = new List<string>(MaximumSlots + 1);
            int deleted = 0;
            try
            {
                if ((File.GetAttributes(root) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("The mascot package folder is not a regular directory.");
                foreach (string name in PackageFiles(package).Append(ManifestFileName))
                {
                    string path = Path.Combine(root, name);
                    FileAttributes attributes;
                    try { attributes = File.GetAttributes(path); }
                    catch (FileNotFoundException) { continue; }
                    if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                        throw new IOException("A mascot package file is not a regular file.");
                    Directory.CreateDirectory(staging);
                    backedUp.Add(name);
                    File.Copy(path, Path.Combine(staging, name));
                }

                // Remove the manifest last. Keep the backups until every deletion has succeeded.
                foreach (string name in backedUp)
                {
                    deleteFile(Path.Combine(root, name));
                    deleted++;
                }
            }
            catch
            {
                for (int index = deleted - 1; index >= 0; index--)
                {
                    string name = backedUp[index];
                    try { File.Move(Path.Combine(staging, name), Path.Combine(root, name)); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Log.Warning("An own mascot file could not be restored after reset failed ({Reason}).", error.GetType().Name);
                    }
                }
                for (int index = deleted; index < backedUp.Count; index++)
                    DeleteRetiredFile(Path.Combine(staging, backedUp[index]));
                RemoveResetDirectory(staging);
                throw;
            }

            s_active = null;
            s_profileRevision++;
            DropCache();
            foreach (string name in backedUp) DeleteRetiredFile(Path.Combine(staging, name));
            RemoveResetDirectory(staging);
        }
        RaiseChanged();
    }

    private static IEnumerable<string> PackageFiles(MascotManifest manifest) => manifest.Slots.Values
        .Where(reference => IsSafeReference(reference) && !IsBuiltIn(reference))
        .Distinct(s_fileNameComparer);

    private static void DeleteRetiredFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("A retired own mascot file could not be removed ({Reason}).", error.GetType().Name);
        }
    }

    private static void RemoveResetDirectory(string path)
    {
        try { Directory.Delete(path); }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning("The own mascot reset folder could not be removed ({Reason}).", error.GetType().Name);
        }
    }

    /// <summary>The stored file for a custom slot, for callers that need a file path instead of a bitmap.</summary>
    internal static string? TryCustomFile(MascotSlot slot)
    {
        lock (s_gate)
        {
            return s_mode == Config.MascotModeCustom && s_active is { } manifest
                && manifest.Slots.TryGetValue(slot, out string? reference)
                ? ResolveStoredPath(reference) : null;
        }
    }

    /// <summary>The decoded picture of a slot, or null when the package does not fill it.</summary>
    internal static Bitmap? TryBitmap(MascotSlot slot)
    {
        lock (s_gate)
        {
            if (s_bitmaps.TryGetValue(slot, out Bitmap? cached)) return cached;
            if (s_active is not { } manifest || !manifest.Slots.TryGetValue(slot, out string? reference) || IsBuiltIn(reference))
                return null;
            string? path = ResolveStoredPath(reference);
            if (path == null) return null;
            try
            {
                using FileStream file = File.OpenRead(path);
                Bitmap bitmap = new(file);
                s_bitmaps[slot] = bitmap;
                return bitmap;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Log.Warning("An own mascot picture could not be decoded ({Reason}); the built-in cat is used for that slot.", error.GetType().Name);
                return null;
            }
        }
    }

    /// <summary>The window icon of a slot, or null when the package does not fill it.</summary>
    internal static WindowIcon? TryIcon(MascotSlot slot)
    {
        lock (s_gate)
        {
            if (s_icons.TryGetValue(slot, out WindowIcon? cached)) return cached;
            Bitmap? bitmap = TryBitmap(slot);
            if (bitmap == null) return null;
            WindowIcon icon = new(bitmap);
            s_icons[slot] = icon;
            return icon;
        }
    }

    /// <summary>The edge a slot is normalized to: the window edge, or the smaller tray edge for the two tray slots.</summary>
    internal static int EdgeFor(MascotSlot slot) => slot is MascotSlot.TrayLight or MascotSlot.TrayDark ? TrayEdgePx : WindowEdgePx;

    internal static bool IsBuiltIn(string reference) =>
        string.Equals(reference, BuiltInLightReference, StringComparison.Ordinal) || string.Equals(reference, BuiltInDarkReference, StringComparison.Ordinal);

    /// <summary>
    /// Opens the picture picker and returns the chosen file, or null when nothing was chosen. The returned item authorizes
    /// stream access; a portal item may have no local path, so nothing is read by path. Dispose it after the import.
    /// </summary>
    internal static async Task<MascotPick?> PickAsync(IStorageProvider provider, string title, string filterName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!provider.CanOpen) throw new NotSupportedException();
        IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(filterName) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif"] }]
        }).ConfigureAwait(false);
        if (files.Count == 0) return null;
        if (files.Count != 1)
        {
            foreach (IStorageFile extra in files) extra.Dispose();
            throw new MascotException(MascotError.Unreadable);
        }
        IStorageFile file = files[0];
        try
        {
            long length = 0;
            try { length = (long)((await file.GetBasicPropertiesAsync().ConfigureAwait(false)).Size ?? 0); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { }
            return new MascotPick(file, file.Name, length);
        }
        catch
        {
            try { file.Dispose(); }
            catch (Exception cleanup) { Log.Warning("Could not release the selected mascot file ({Reason}).", cleanup.GetType().Name); }
            throw;
        }
    }

    /// <summary>The picked source picture: its name, its declared length and the stream it authorizes.</summary>
    internal sealed class MascotPick(IStorageFile file, string name, long length) : IDisposable
    {
        internal string Name { get; } = name;
        internal long Length { get; } = length;

        internal Task<Stream> OpenAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return file.OpenReadAsync();
        }

        public void Dispose()
        {
            try { file.Dispose(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
    }

    /// <summary>
    /// Normalizes <paramref name="open"/> into the slot and stores it with the license of <paramref name="license"/>.
    /// The whole read, decode, re-encode and write runs off the UI thread; the change is announced on the UI thread.
    /// </summary>
    internal static Task<MascotManifest> ImportAsync(MascotSlot slot, Func<CancellationToken, Task<Stream>> open, long declaredLength,
        int fileLimitKiB, int sourceEdgePx, string license, CancellationToken token) =>
        ImportAsync([slot], open, declaredLength, fileLimitKiB, sourceEdgePx, license, token);

    /// <summary>Publishes the light and dark slots together, using the same normalized PNG.</summary>
    internal static Task<MascotManifest> ImportForBothVariantsAsync(Func<CancellationToken, Task<Stream>> open, long declaredLength,
        int fileLimitKiB, int sourceEdgePx, string license, CancellationToken token) =>
        ImportAsync([MascotSlot.Light, MascotSlot.Dark], open, declaredLength, fileLimitKiB, sourceEdgePx, license, token);

    private static async Task<MascotManifest> ImportAsync(MascotSlot[] slots, Func<CancellationToken, Task<Stream>> open, long declaredLength,
        int fileLimitKiB, int sourceEdgePx, string license, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(open);
        if (string.IsNullOrWhiteSpace(license)) throw new MascotException(MascotError.Unlicensed);
        license = license.Trim();
        if (license.Length > Config.MascotLicenseMaximumLength || license.Any(char.IsControl))
            throw new MascotException(MascotError.Unlicensed);
        string root;
        int profileRevision;
        lock (s_gate)
        {
            root = s_root ?? throw new MascotException(MascotError.Unavailable);
            profileRevision = s_profileRevision;
        }
        int fileCeiling = Math.Min(Math.Clamp(fileLimitKiB, Config.MascotFileLimitKiBMinimum, Config.MascotFileLimitKiBMaximum), FileLimitKiBCeiling) * 1024;
        int edgeCeiling = Math.Min(Math.Clamp(sourceEdgePx, Config.MascotSourceEdgePxMinimum, Config.MascotSourceEdgePxMaximum), SourceEdgePxCeiling);

        MascotManifest manifest = await Task.Run(async () =>
        {
            byte[] normalized;
            await using (Stream source = await open(token).ConfigureAwait(false))
                normalized = Normalize(source, declaredLength, fileCeiling, edgeCeiling, EdgeFor(slots[0]), token);

            lock (s_gate)
            {
                token.ThrowIfCancellationRequested();
                if (profileRevision != s_profileRevision) throw new MascotException(MascotError.Unavailable);
                MascotManifest previous = s_active ?? MascotManifest.Empty;
                MascotManifest next = previous;
                string fileName = Path.GetFileNameWithoutExtension(SlotFileName(slots[0])) + "-" + Guid.NewGuid().ToString("N") + ".png";
                foreach (MascotSlot slot in slots) next = next.With(slot, fileName, license);

                byte[] manifestBytes = SerializeManifest(next);
                string picturePath = Path.Combine(root, fileName);
                Directory.CreateDirectory(root);
                // The old manifest and its pictures stay readable until the new manifest is published.
                WriteAtomically(picturePath, normalized, overwrite: false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    WriteAtomically(Path.Combine(root, ManifestFileName), manifestBytes, overwrite: true);
                }
                catch
                {
                    DeleteRetiredFile(picturePath);
                    throw;
                }

                s_active = next;
                DropCache();
                foreach (string retired in PackageFiles(previous).Except(PackageFiles(next),
                    OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : s_fileNameComparer))
                    DeleteRetiredFile(Path.Combine(root, retired));
                return next;
            }
        }, token).ConfigureAwait(false);

        RaiseChanged();
        return manifest;
    }

    /// <summary>
    /// The normalized PNG bytes of <paramref name="source"/>: refused above the size and edge ceilings, scaled down to
    /// <paramref name="edge"/> on its longest side (never up), upright, alpha kept, encoded fresh so nothing of the
    /// original's metadata survives.
    /// </summary>
    internal static byte[] Normalize(Stream source, long declaredLength, long fileCeilingBytes, int sourceEdgePx, int edge, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (declaredLength > fileCeilingBytes) throw new MascotException(MascotError.TooLarge);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int read = source.Read(chunk, 0, chunk.Length);
            if (read == 0) break;
            if (buffer.Length + read > fileCeilingBytes) throw new MascotException(MascotError.TooLarge);
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0) throw new MascotException(MascotError.Unreadable);

        buffer.Position = 0;
        ImageHeaderShape shape = ImageOrientation.ReadShape(buffer, token, out _);
        if (!shape.Readable) throw new MascotException(MascotError.Unreadable);
        if (shape.Animated) throw new MascotException(MascotError.Animated);
        PixelSize shown = shape.DisplaySize;
        if (shown.Width <= 0 || shown.Height <= 0) throw new MascotException(MascotError.Unreadable);
        if (shown.Width > sourceEdgePx || shown.Height > sourceEdgePx) throw new MascotException(MascotError.TooManyPixels);

        buffer.Position = 0;
        using SKCodec codec = ImageOrientation.OpenCodec(buffer, token);
        if (codec.FrameCount > 1) throw new MascotException(MascotError.Animated);
        PixelSize target = TargetFor(shown, edge);
        SKEncodedOrigin origin = codec.EncodedOrigin;
        PixelSize encodedTarget = ImageOrientation.DisplaySize(target.Width, target.Height, origin);
        long maximumPixels = (long)sourceEdgePx * sourceEdgePx;
        SKSizeI supported = codec.GetScaledDimensions(Math.Min((float)encodedTarget.Width / codec.Info.Width, (float)encodedTarget.Height / codec.Info.Height));
        if (supported.Width <= 0 || supported.Height <= 0 || (long)supported.Width * supported.Height > maximumPixels)
            throw new MascotException(MascotError.TooManyPixels);
        using SKBitmap decoded = SKBitmap.Decode(codec, new SKImageInfo(supported.Width, supported.Height, SKColorType.Bgra8888, SKAlphaType.Premul))
            ?? throw new MascotException(MascotError.Unreadable);
        using SKBitmap? resized = decoded.Width == encodedTarget.Width && decoded.Height == encodedTarget.Height
            ? null
            : decoded.Resize(new SKImageInfo(encodedTarget.Width, encodedTarget.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                new SKSamplingOptions(SKCubicResampler.Mitchell)) ?? throw new MascotException(MascotError.Unreadable);
        SKBitmap unrotated = resized ?? decoded;
        using SKBitmap? upright = ImageOrientation.NeedsTransform(origin)
            ? new SKBitmap(new SKImageInfo(target.Width, target.Height, unrotated.ColorType, unrotated.AlphaType))
            : null;
        if (upright != null) ImageOrientation.Apply(unrotated, upright, origin, maximumPixels);
        using SKImage image = SKImage.FromBitmap(upright ?? unrotated);
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw new MascotException(MascotError.Unreadable);
        return png.ToArray();
    }

    /// <summary>The shown size scaled so its longest side is at most <paramref name="edge"/>; a smaller source is never enlarged.</summary>
    internal static PixelSize TargetFor(PixelSize shown, int edge)
    {
        int longest = Math.Max(shown.Width, shown.Height);
        if (longest <= edge) return shown;
        double factor = (double)edge / longest;
        int width = Math.Max(1, (int)Math.Round(shown.Width * factor));
        int height = Math.Max(1, (int)Math.Round(shown.Height * factor));
        return new PixelSize(width, height);
    }

    internal static string SlotFileName(MascotSlot slot) => slot switch
    {
        MascotSlot.Light => "light.png",
        MascotSlot.Dark => "dark.png",
        MascotSlot.Sepia => "sepia.png",
        MascotSlot.TrayLight => "tray-light.png",
        MascotSlot.TrayDark => "tray-dark.png",
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    internal static string SlotKey(MascotSlot slot) => slot switch
    {
        MascotSlot.Light => "light",
        MascotSlot.Dark => "dark",
        MascotSlot.Sepia => "sepia",
        MascotSlot.TrayLight => "trayLight",
        MascotSlot.TrayDark => "trayDark",
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    internal static bool TryParseSlotKey(string? key, out MascotSlot slot)
    {
        switch (key)
        {
            case "light": slot = MascotSlot.Light; return true;
            case "dark": slot = MascotSlot.Dark; return true;
            case "sepia": slot = MascotSlot.Sepia; return true;
            case "trayLight": slot = MascotSlot.TrayLight; return true;
            case "trayDark": slot = MascotSlot.TrayDark; return true;
            default: slot = MascotSlot.Light; return false;
        }
    }

    /// <summary>Writes the manifest bytes; the same document a later <c>.meowpack</c> carries unchanged.</summary>
    internal static byte[] SerializeManifest(MascotManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", FormatName);
            writer.WriteNumber("version", FormatVersion);
            writer.WriteStartObject("meta");
            writer.WriteString("id", manifest.Id);
            writer.WriteString("name", manifest.Name);
            writer.WriteString("version", manifest.PackageVersion);
            writer.WriteString("author", manifest.Author);
            writer.WriteString("license", manifest.License);
            if (manifest.Credit.Length > 0) writer.WriteString("credit", manifest.Credit);
            writer.WriteEndObject();
            writer.WriteStartObject("slots");
            foreach (MascotSlot slot in Enum.GetValues<MascotSlot>())
                if (manifest.Slots.TryGetValue(slot, out string? reference))
                    writer.WriteString(SlotKey(slot), reference);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        byte[] bytes = buffer.ToArray();
        if (bytes.Length > ManifestCeilingBytes) throw new MascotException(MascotError.TooLarge);
        return bytes;
    }

    /// <summary>
    /// Reads a <c>meowchan-mascot</c> manifest. Unknown fields inside a known section are ignored with a warning, a wrong
    /// type, a path-like or non-PNG slot reference and a missing license refuse the whole manifest, and a version above
    /// <see cref="FormatVersion"/> is refused so a newer package never half-applies.
    /// </summary>
    internal static MascotManifest ReadManifest(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8, AllowTrailingCommas = true });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new MascotException(MascotError.Corrupt);
        if (!root.TryGetProperty("format", out JsonElement format) || format.ValueKind != JsonValueKind.String
            || !string.Equals(format.GetString(), FormatName, StringComparison.Ordinal)) throw new MascotException(MascotError.Corrupt);
        if (!root.TryGetProperty("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out int versionNumber)) throw new MascotException(MascotError.Corrupt);
        if (versionNumber != FormatVersion) throw new MascotException(MascotError.UnsupportedVersion);

        if (!root.TryGetProperty("meta", out JsonElement meta) || meta.ValueKind != JsonValueKind.Object) throw new MascotException(MascotError.Corrupt);
        string license = Text(meta, "license");
        if (license.Length == 0) throw new MascotException(MascotError.Unlicensed);
        string name = Text(meta, "name");
        string id = Text(meta, "id");
        if (id.Length == 0) id = name;
        string packageVersion = Text(meta, "version");
        if (packageVersion.Length == 0) packageVersion = "1.0.0";

        var slots = ImmutableDictionary.CreateBuilder<MascotSlot, string>();
        if (root.TryGetProperty("slots", out JsonElement slotElement))
        {
            if (slotElement.ValueKind != JsonValueKind.Object) throw new MascotException(MascotError.Corrupt);
            foreach (JsonProperty entry in slotElement.EnumerateObject())
            {
                if (!TryParseSlotKey(entry.Name, out MascotSlot slot)) { Warn(entry.Name); continue; }
                if (entry.Value.ValueKind != JsonValueKind.String || entry.Value.GetString() is not { } reference || !IsSafeReference(reference))
                    throw new MascotException(MascotError.Corrupt);
                if (slots.ContainsKey(slot) || slots.Count >= MaximumSlots) throw new MascotException(MascotError.Corrupt);
                slots.Add(slot, reference);
            }
        }
        return new MascotManifest(id, name.Length == 0 ? "Mascot" : name, packageVersion,
            Text(meta, "author"), license, Text(meta, "credit"), slots.ToImmutable());
    }

    /// <summary>A slot reference is a plain <c>.png</c> file name in the mascot folder, or one of the two built-in references.</summary>
    internal static bool IsSafeReference(string reference)
    {
        if (IsBuiltIn(reference)) return true;
        if (reference.Length is 0 or > 64) return false;
        if (reference.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0 || reference.StartsWith('.')) return false;
        if (!reference.EndsWith(".png", StringComparison.Ordinal)) return false;
        return string.Equals(reference, Path.GetFileName(reference), StringComparison.Ordinal);
    }

    private static string? ResolveStoredPath(string reference)
    {
        string? root = Root;
        if (root == null || !IsSafeReference(reference) || IsBuiltIn(reference)) return null;
        string path = Path.Combine(root, reference);
        if (!string.Equals(Path.GetFullPath(path), Path.Combine(Path.GetFullPath(root), reference), StringComparison.Ordinal)) return null;
        return File.Exists(path) ? path : null;
    }

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? string.Empty : string.Empty;

    private static void Warn(string name) => Log.Warning("An unknown own mascot slot was ignored ({Slot}).", name);

    /// <summary>Same-directory stage and move, so a reader never sees a half-written file.</summary>
    private static void WriteAtomically(string path, byte[] bytes, bool overwrite)
    {
        string directory = Path.GetDirectoryName(path) ?? throw new MascotException(MascotError.Unavailable);
        string staging = Path.Combine(directory, ".mascot-" + Guid.NewGuid().ToString("N") + ".pending");
        try
        {
            using (FileStream file = new(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes, 0, bytes.Length);
                file.Flush(flushToDisk: true);
            }
            File.Move(staging, path, overwrite);
        }
        finally
        {
            if (File.Exists(staging))
            {
                try { File.Delete(staging); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static void DropCache()
    {
        lock (s_gate)
        {
            s_bitmaps.Clear();
            s_icons.Clear();
        }
    }

    private static void RaiseChanged()
    {
        if (Dispatcher.UIThread.CheckAccess()) Changed?.Invoke();
        else Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }
}

/// <summary>The <c>meowchan-mascot</c> v1 manifest: identity and rights of the package plus the picture roles it fills.</summary>
internal sealed record MascotManifest(string Id, string Name, string PackageVersion, string Author, string License, string Credit,
    ImmutableDictionary<MascotSlot, string> Slots)
{
    internal static MascotManifest Empty { get; } = new("mascot", "Mascot", "1.0.0", string.Empty, string.Empty, string.Empty,
        ImmutableDictionary<MascotSlot, string>.Empty);

    internal MascotManifest With(MascotSlot slot, string reference, string license) =>
        this with { License = license, Slots = Slots.SetItem(slot, reference) };
}
