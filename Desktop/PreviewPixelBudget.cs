using System;
using System.Collections.Generic;
using Avalonia.Media.Imaging;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

internal enum PreviewOwner
{
    MediaGrid, ArchiveGrid, TaggingGrid, InspectorGrid, InspectorInline, DownloadsSplit, ReaderInline, ReaderSidebar, MediaSidebar,
    TaggingSidebar, GalleryStrip, GalleryMain, BooruGrid, BooruSidebar, BooruGallery
}

/// <summary>Accounts for published bitmaps by identity, independent of which cache still holds them.</summary>
internal sealed class PreviewPixelBudget
{
    private readonly record struct Use(PreviewOwner Owner, bool Primary);
    internal readonly record struct Usage(PreviewOwner Owner, int Bitmaps, long PreviewBytes, long PrimaryBytes, long DirectBytes, int Leases);

    private sealed class Slot(long bytes, bool direct)
    {
        internal long Bytes { get; } = bytes;
        internal bool Direct { get; } = direct;
        internal Dictionary<Use, int> Uses { get; } = new();
        internal int PreviewLeases;
    }

    internal static PreviewPixelBudget Shared { get; } = new();
    private readonly Dictionary<Bitmap, Slot> _slots = new(ReferenceEqualityComparer.Instance);
    private long _previewBytes;
    private long _mediaGridBytes;

    internal bool TryShow(Bitmap bitmap, PreviewOwner owner, bool primary = false, bool direct = false)
    {
        lock (_slots)
        {
            _slots.TryGetValue(bitmap, out Slot? slot);
            long bytes = slot?.Bytes ?? MediaTileThumbnails.BitmapBytes(bitmap);
            Config.MediaDecoderOptions limits = Config.MediaDecoderOptions.Current;
            long budget = limits.ActivePreviewMiB * 1048576L;
            if (!primary && (slot?.PreviewLeases ?? 0) == 0 && bytes > budget - _previewBytes) return false;
            Use use = new(owner, primary);
            int previous = slot?.Uses.GetValueOrDefault(use) ?? 0;
            if (owner == PreviewOwner.MediaGrid && previous == 0)
            {
                if (bytes > limits.ThumbnailCacheMiB * 1048576L - _mediaGridBytes) return false;
                _mediaGridBytes += bytes;
            }
            if (slot == null) _slots.Add(bitmap, slot = new Slot(bytes, direct));
            if (!primary && slot.PreviewLeases++ == 0) _previewBytes += bytes;
            slot.Uses[use] = previous + 1;
            return true;
        }
    }

    internal void Withdraw(Bitmap bitmap, PreviewOwner owner, bool primary = false)
    {
        lock (_slots)
        {
            Use use = new(owner, primary);
            if (!_slots.TryGetValue(bitmap, out Slot? slot) || !slot.Uses.TryGetValue(use, out int leases)) return;
            if (leases == 1)
            {
                slot.Uses.Remove(use);
                if (owner == PreviewOwner.MediaGrid) _mediaGridBytes -= slot.Bytes;
            }
            else slot.Uses[use] = leases - 1;
            if (!primary && --slot.PreviewLeases == 0) _previewBytes -= slot.Bytes;
            if (slot.Uses.Count == 0) _slots.Remove(bitmap);
        }
    }

    internal long PreviewBytes { get { lock (_slots) return _previewBytes; } }

    internal static bool IsDirect(Bitmap bitmap) => MediaTileThumbnails.Cache.LeasesOf(bitmap) == 0
        && InspectorVideoPosters.Cache.LeasesOf(bitmap) == 0 && !GalleryImageCache.Shared.Owns(bitmap);

    internal Usage Snapshot(PreviewOwner owner)
    {
        lock (_slots)
        {
            int bitmaps = 0, leases = 0;
            long preview = 0, primary = 0, direct = 0;
            foreach (Slot slot in _slots.Values)
            {
                int small = slot.Uses.GetValueOrDefault(new(owner, false));
                int large = slot.Uses.GetValueOrDefault(new(owner, true));
                if (small + large == 0) continue;
                bitmaps++;
                leases += small + large;
                if (small > 0) preview += slot.Bytes;
                if (large > 0) primary += slot.Bytes;
                if (slot.Direct) direct += slot.Bytes;
            }
            return new(owner, bitmaps, preview, primary, direct, leases);
        }
    }
}
