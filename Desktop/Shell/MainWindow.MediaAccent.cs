using System;
using System.IO;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    private MediaAccentController? _mediaAccent;
    private GalleryViewer? _mediaAccentGallery;
    private IPlatformSettings? _mediaAccentPlatformSettings;
    private bool _mediaAccentEventsBound;

    private string MediaAccentPosterCacheDirectory => Path.Combine(_session.ProfileDirectory, "cache", "video-posters-v1");

    /// <summary>
    /// Synchronizes FX-06 (“Accent color: From medium”) with <see cref="Config"/>.
    /// When disabled (System / Custom), releases the controller and unsubscribes all listeners so overhead is strictly zero.
    /// </summary>
    private void SyncMediaAccentSettings()
    {
        if (_isClosing) return;
        if (!AccentColorMode.IsFromMedia(_config.AccentColorMode))
        {
            if (_mediaAccent == null) return;
            DetachGalleryMediaAccent();
            UnbindMediaAccentEvents();
            MediaAccentController retiring = _mediaAccent;
            _mediaAccent = null;
            retiring.Configure(_config.AccentColorMode, _config.DisableEffectsOnBatteryOrRdp,
                _config.MediaAccentTransitionMs, _config.MediaAccentCacheEntries, ActualThemeVariant);
            retiring.Dispose();
            return;
        }

        bool created = _mediaAccent == null;
        _mediaAccent ??= new MediaAccentController(theme => _config.EffectiveThemeOverrides.ColorsFor(theme));
        BindMediaAccentEvents();
        _mediaAccent.Configure(_config.AccentColorMode, _config.DisableEffectsOnBatteryOrRdp,
            _config.MediaAccentTransitionMs, _config.MediaAccentCacheEntries, ActualThemeVariant);

        if (_gallery != null && !_gallerySuspended)
        {
            bool wasAttached = ReferenceEquals(_mediaAccentGallery, _gallery);
            AttachGalleryMediaAccent(_gallery);
            if (created || !wasAttached) _gallery.ReplayAccentMedia();
        }
    }

    private void AttachGalleryMediaAccent(GalleryViewer viewer)
    {
        if (_isClosing || _mediaAccent == null || !AccentColorMode.IsFromMedia(_config.AccentColorMode)) return;
        if (ReferenceEquals(_mediaAccentGallery, viewer)) return;
        DetachGalleryMediaAccent();
        _mediaAccentGallery = viewer;
        viewer.AccentMediaChanged += OnGalleryAccentMediaChanged;
        viewer.AccentMediaCleared += OnGalleryAccentMediaCleared;
    }

    private void DetachGalleryMediaAccent()
    {
        if (_mediaAccentGallery is not { } viewer) return;
        _mediaAccentGallery = null;
        viewer.AccentMediaChanged -= OnGalleryAccentMediaChanged;
        viewer.AccentMediaCleared -= OnGalleryAccentMediaCleared;
    }

    private void ClearGalleryMediaAccent(bool immediate)
    {
        DetachGalleryMediaAccent();
        _mediaAccent?.OnMediaCleared(immediate);
    }

    private void ResumeGalleryMediaAccent()
    {
        if (_isClosing || _mediaAccent == null || _gallery == null || _gallerySuspended
            || !AccentColorMode.IsFromMedia(_config.AccentColorMode)) return;
        AttachGalleryMediaAccent(_gallery);
        _gallery.ReplayAccentMedia();
    }

    private void OnGalleryAccentMediaChanged(GalleryEntry entry, Bitmap? bitmap)
    {
        if (_isClosing || _gallerySuspended || _mediaAccent == null) return;
        if (bitmap != null) _mediaAccent.OnMediaImageShown(entry.Asset.Sha256, bitmap);
        else _mediaAccent.OnMediaVideoShown(entry, MediaAccentPosterCacheDirectory);
    }

    private void OnGalleryAccentMediaCleared() => _mediaAccent?.OnMediaCleared(immediate: false);

    private void BindMediaAccentEvents()
    {
        if (_mediaAccentEventsBound) return;
        _mediaAccentEventsBound = true;
        Activated += OnMediaAccentActivated;
        ActualThemeVariantChanged += OnMediaAccentThemeOrAccessibilityChanged;
        MeowChan.Desktop.Motion.MotionPolicy.Changed += OnMediaAccentThemeOrAccessibilityChanged;
        _mediaAccentPlatformSettings = Application.Current?.PlatformSettings;
        if (_mediaAccentPlatformSettings != null)
            _mediaAccentPlatformSettings.ColorValuesChanged += OnMediaAccentPlatformColorValuesChanged;
    }

    private void UnbindMediaAccentEvents()
    {
        if (!_mediaAccentEventsBound) return;
        _mediaAccentEventsBound = false;
        Activated -= OnMediaAccentActivated;
        ActualThemeVariantChanged -= OnMediaAccentThemeOrAccessibilityChanged;
        MeowChan.Desktop.Motion.MotionPolicy.Changed -= OnMediaAccentThemeOrAccessibilityChanged;
        if (_mediaAccentPlatformSettings != null)
        {
            _mediaAccentPlatformSettings.ColorValuesChanged -= OnMediaAccentPlatformColorValuesChanged;
            _mediaAccentPlatformSettings = null;
        }
    }

    private void OnMediaAccentActivated(object? sender, EventArgs e) =>
        NotifyMediaAccentEnvironmentChanged(refreshPower: true);

    private void OnMediaAccentThemeOrAccessibilityChanged(object? sender, EventArgs e) =>
        NotifyMediaAccentEnvironmentChanged(refreshPower: false);

    private void NotifyMediaAccentEnvironmentChanged(bool refreshPower)
    {
        if (_isClosing || _mediaAccent == null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_isClosing) _mediaAccent?.OnEnvironmentOrThemeChanged(ActualThemeVariant, refreshPower);
            }, DispatcherPriority.Background);
            return;
        }
        _mediaAccent.OnEnvironmentOrThemeChanged(ActualThemeVariant, refreshPower);
    }

    private void OnMediaAccentPlatformColorValuesChanged(object? sender, PlatformColorValues e) =>
        NotifyMediaAccentEnvironmentChanged(refreshPower: false);

    private void DisposeMediaAccent()
    {
        DetachGalleryMediaAccent();
        UnbindMediaAccentEvents();
        if (_mediaAccent is not { } controller) return;
        _mediaAccent = null;
        controller.OnMediaCleared(immediate: true);
        controller.Dispose();
    }
}
