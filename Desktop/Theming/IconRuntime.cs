using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using MeowChan.Desktop.Controls;
using Serilog;
using SkiaSharp;

namespace MeowChan.Desktop.Theming;

/// <summary>Resolves all presentations of an icon role against one live package.</summary>
internal static class IconRuntime
{
    internal const string UseTheme = "theme";
    internal const string Feather = "builtin:feather";
    private const int NativeSize = 24;
    internal const string NativeInkResource = "Workspace.Icon.NativeInk";
    private static readonly object CacheLock = new();
    private static readonly Dictionary<(string Role, uint Tint, int Size), Bitmap> Bitmaps = new();
    private static readonly ConditionalWeakTable<AvaloniaObject, Action> Presentations = new();
    private static readonly HashSet<string> BadgeRoles = new(MediaBadgeIcons.Masks, StringComparer.Ordinal);
    private static readonly Dictionary<string, (Color Tint, Bitmap Image)> BadgeBitmaps = new(StringComparer.Ordinal);
    private static Selection? s_selection;
    private static IconPack? s_pack;
    private static Bitmap? s_empty;

    private sealed record Selection(string Profile, Guid Id, string Reference, ThemePackageLimits Limits);

    internal static IconPack? ActivePack => s_pack;

    internal static bool NeedsApply(Config config) => Select(config) != s_selection;

    private static Selection? Select(Config config)
    {
        if (config.IconPreference == Feather) return null;
        UserTheme? theme = config.ActiveUserTheme;
        if (Guid.TryParseExact(config.IconPreference, "N", out Guid preferred))
            theme = config.UserThemes.Themes.FirstOrDefault(entry => entry.PackageId == preferred && HasPack(entry)) ?? theme;
        if (theme?.PackageId is not { } id || !HasPack(theme)) return null;
        return new Selection(config.ProfileDirectory ?? Config.GetConfigDirectory(), id, theme.Document!.Assets!.Icons!, config.ThemeLimits);
    }

    internal static bool HasPack(UserTheme theme) => theme.PackageId.HasValue
        && theme.Document?.Assets?.Icons?.StartsWith("pack:", StringComparison.Ordinal) == true;

    internal static void Apply(Config config)
    {
        Selection? selection = Select(config);
        if (selection == s_selection) return;
        IconPack? pack = null;
        if (selection is { } selected)
        {
            try
            {
                pack = IconPack.Read(selected.Reference, selected.Limits,
                    (name, ceiling) => ThemePackStore.ReadAsset(selected.Profile, selected.Id, name, ceiling), CancellationToken.None);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ThemeFileException)
            {
                Log.Warning("Could not load the active icon pack. The built-in icons are in use.");
            }
        }
        s_selection = selection;
        Publish(pack, config.ThemeLimits.IconCacheBudgetMiB);
    }

    // One conservative reservation for the live snapshot. Each role can own a 48px UI bitmap, two 24px native tones,
    // a normalized alpha mask, and (for badge roles) one 48px tint. Allow expander geometry and the empty mask.
    internal static long CacheReservationBytes(int roles, int badgeRoles) =>
        (long)roles * (5 * IconPack.MaskSize * IconPack.MaskSize + 8 * NativeSize * NativeSize)
        + (long)badgeRoles * 4 * IconPack.MaskSize * IconPack.MaskSize + 128 * 1024;

    internal static void Publish(IconPack? pack, int budgetMiB)
    {
        if (pack != null && CacheReservationBytes(IconCatalog.Roles.Count(), BadgeRoles.Count) > budgetMiB * 1024L * 1024)
            pack = null;
        if (ReferenceEquals(s_pack, pack)) return;

        var retired = new List<Bitmap>();
        lock (CacheLock)
        {
            var replaced = new HashSet<string>(StringComparer.Ordinal);
            if (s_pack != null) replaced.UnionWith(s_pack.Masks.Keys);
            if (pack != null) replaced.UnionWith(pack.Masks.Keys);
            foreach (var key in Bitmaps.Keys.Where(key => replaced.Contains(key.Role)).ToArray())
            {
                retired.Add(Bitmaps[key]);
                Bitmaps.Remove(key);
            }
            foreach (string role in replaced)
                if (BadgeBitmaps.Remove(role, out var badge) && !ReferenceEquals(badge.Image, s_empty)) retired.Add(badge.Image);
            s_pack = pack;
        }

        // Every live borrower changes its reference before the previous bitmap ownership is released.
        // Snapshot enumeration permits a native exporter or template to create more presenters during notification.
        try
        {
            ApplyExpanderResource();
            foreach (var presenter in Presentations.ToArray())
                presenter.Value();
        }
        finally
        {
            foreach (Bitmap bitmap in retired) bitmap.Dispose();
        }
    }

    internal static void Follow(AvaloniaObject owner, Action refresh)
    {
        Presentations.Remove(owner);
        Presentations.Add(owner, refresh);
    }

    internal static void FollowNative(NativeMenuItem item, string role, Func<bool> dark)
    {
        void Refresh()
        {
            Bitmap bitmap = Native(role, dark());
            if (!ReferenceEquals(item.Icon, bitmap)) item.Icon = bitmap;
        }
        Follow(item, Refresh);
        Refresh();
    }

    internal static Bitmap Mask(string key) => GetBitmap(key, default, IconPack.MaskSize);

    internal static Bitmap? Replacement(string key)
    {
        if (s_pack is not { } pack) return null;
        string role = IconCatalog.Role(key);
        return pack.Masks.ContainsKey(role) ? Mask(role) : null;
    }

    internal static Bitmap Native(string role, bool dark)
    {
        ThemeVariant variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        string inkKey = dark ? NativeInkResource + ".Dark" : NativeInkResource + ".Light";
        Color ink = Application.Current is { } app && app.TryGetResource(inkKey, variant, out object? value)
            && value is Color color ? color : default;
        return GetBitmap(role, ink, NativeSize);
    }

    internal static Bitmap Badge(string key, Color color)
    {
        string role = IconCatalog.Role(key);
        if (!BadgeRoles.Contains(role)) return Mask(role);
        lock (CacheLock)
        {
            if (BadgeBitmaps.TryGetValue(role, out var previous) && previous.Tint == color) return previous.Image;
            Bitmap bitmap = LoadBitmap(role, color, IconPack.MaskSize);
            BadgeBitmaps[role] = (color, bitmap);
            if (previous.Image != null && !ReferenceEquals(previous.Image, s_empty)) previous.Image.Dispose();
            return bitmap;
        }
    }

    private static Bitmap GetBitmap(string key, Color tint, int size)
    {
        string role = IconCatalog.Role(key);
        lock (CacheLock)
        {
            var cacheKey = (role, tint.ToUInt32(), size);
            if (Bitmaps.TryGetValue(cacheKey, out Bitmap? cached)) return cached;
            Bitmap bitmap = LoadBitmap(role, tint, size);
            if (!ReferenceEquals(bitmap, s_empty)) Bitmaps.Add(cacheKey, bitmap);
            return bitmap;
        }
    }

    private static Bitmap LoadBitmap(string role, Color tint, int size)
    {
        if (s_pack?.Masks.TryGetValue(role, out byte[]? alpha) == true) return MakeBitmap(alpha, tint, size);
        if (!IconCatalog.HasFeatherMask(role)) return Empty();
        try
        {
            using Stream source = AssetLoader.Open(new Uri(IconCatalog.FeatherUri(role)));
            if (tint == default) return new Bitmap(source);
            using SKBitmap mask = SKBitmap.Decode(source);
            return MakeBitmap(Array.ConvertAll(mask.Pixels, pixel => pixel.Alpha), tint, size);
        }
        catch (IOException error)
        {
            Log.Warning(error, "The Feather mask for {Role} could not be opened.", role);
            return Empty();
        }
    }

    private static Bitmap Empty() => s_empty ??= new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96),
        PixelFormat.Bgra8888, AlphaFormat.Premul);

    private static Bitmap MakeBitmap(byte[] alpha, Color tint, int size)
    {
        using var bitmap = new SKBitmap(size, size);
        int ratio = IconPack.MaskSize / size;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int offset = ratio * (x + y * IconPack.MaskSize);
                int coverage = alpha[offset];
                if (ratio == 2)
                    coverage = (coverage + alpha[offset + 1] + alpha[offset + IconPack.MaskSize]
                        + alpha[offset + IconPack.MaskSize + 1] + 2) / 4;
                bitmap.SetPixel(x, y, new SKColor(tint.R, tint.G, tint.B, (byte)coverage));
            }
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        using Stream stream = encoded.AsStream();
        return new Bitmap(stream);
    }

    private static void ApplyExpanderResource()
    {
        if (Application.Current is not { } app) return;
        const string key = "ExpanderIcon";
        if (s_pack?.Masks.TryGetValue(WorkspaceIcons.ChevronDown, out byte[]? pixels) != true)
        {
            app.Resources.Remove(key);
            return;
        }

        // Semi's expander consumes a filled Geometry resource. Convert the normalized mask into horizontal runs once per switch.
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            const int size = IconPack.MaskSize;
            const double scale = 16d / size;
            for (int y = 0; y < size; y++)
            {
                int x = 0;
                while (x < size)
                {
                    if (pixels[y * size + x] < 128) { x++; continue; }
                    int start = x++;
                    while (x < size && pixels[y * size + x] >= 128) x++;
                    context.BeginFigure(new Point(start * scale, y * scale), true);
                    context.LineTo(new Point(x * scale, y * scale));
                    context.LineTo(new Point(x * scale, (y + 1) * scale));
                    context.LineTo(new Point(start * scale, (y + 1) * scale));
                    context.EndFigure(true);
                }
            }
        }
        app.Resources[key] = geometry;
    }
}
