using System;
using Avalonia.Media.Imaging;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private GalleryAssetKey? _lastAccentAssetKey;

    /// <summary>
    /// Raised on the UI thread when the viewer displays an image (with its live decoded bitmap) or a video
    /// (with <c>null</c> bitmap, so FX-06 reads only an already-cached video poster without touching LibVLC).
    /// Zero work is performed when no subscriber is attached (e.g. when AccentColorMode is System or Custom).
    /// </summary>
    internal event Action<GalleryEntry, Bitmap?>? AccentMediaChanged;

    /// <summary>
    /// Raised when the viewer no longer shows an accent-capable medium (unavailable, file-only plate, suspended, or stopped).
    /// </summary>
    internal event Action? AccentMediaCleared;

    private void NotifyAccentImageReady(GalleryEntry entry, Bitmap? bitmap)
    {
        Action<GalleryEntry, Bitmap?>? handler = AccentMediaChanged;
        if (handler == null || bitmap == null || _terminalRetirement) return;
        // Skip redundant re-sampling when zooming upgrades Fit -> Original for the same asset.
        if (_lastAccentAssetKey == entry.Key) return;
        _lastAccentAssetKey = entry.Key;
        handler.Invoke(entry, bitmap);
    }

    private void NotifyAccentVideoShown(GalleryEntry entry)
    {
        Action<GalleryEntry, Bitmap?>? handler = AccentMediaChanged;
        if (handler == null || _terminalRetirement) return;
        if (_lastAccentAssetKey == entry.Key) return;
        _lastAccentAssetKey = entry.Key;
        handler.Invoke(entry, null);
    }

    private void NotifyAccentCleared()
    {
        _lastAccentAssetKey = null;
        AccentMediaCleared?.Invoke();
    }

    /// <summary>
    /// Replays the currently visible medium to <see cref="AccentMediaChanged"/> (e.g. when returning from a suspended
    /// reader or enabling “Accent color: From medium” while the gallery is already open).
    /// </summary>
    internal void ReplayAccentMedia()
    {
        Action<GalleryEntry, Bitmap?>? handler = AccentMediaChanged;
        if (handler == null || _terminalRetirement || _mediaFailed || _entry == null) return;
        if (_entry.Kind == SavedMediaKind.Video)
        {
            _lastAccentAssetKey = _entry.Key;
            handler.Invoke(_entry, null);
            return;
        }
        if (_entry.Kind == SavedMediaKind.Other) return;
        if (_image.Source is Bitmap bitmap)
        {
            _lastAccentAssetKey = _entry.Key;
            handler.Invoke(_entry, bitmap);
        }
    }
}
