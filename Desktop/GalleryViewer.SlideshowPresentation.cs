using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private readonly TextBlock _pictureOnlyAnnouncement = new()
    {
        Name = "GallerySlideshowAnnouncement", Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };
    private Cursor? _pictureOnlyCursor;
    private Control? _pictureOnlyReturnFocus;

    internal bool IsPictureOnlySlideshow { get; private set; }
    internal event Action? SlideshowPresentationChanged;

    private void RefreshSlideshowPictureOnly()
    {
        bool active = _slideshow.IsRunning && _playbackPreferences.PictureOnly;
        if (IsPictureOnlySlideshow == active) return;
        IsPictureOnlySlideshow = active;
        if (active)
        {
            _pictureOnlyReturnFocus = TopLevel.GetTopLevel(_nativeOverlayActive ? _nativeVideoOverlay : this)?
                .FocusManager?.GetFocusedElement() as Control;
            _pictureOnlyCursor = new Cursor(StandardCursorType.None);
            Cursor = _nativeVideoOverlay.Cursor = _pictureOnlyCursor;
        }
        else
        {
            ReleasePictureOnlyCursor();
            _overlayHidden = false;
            _lastOverlayActivity = Stopwatch.GetTimestamp();
        }

        _dockStack.IsVisible = !active;
        _overlayFooter.IsVisible = _overlayFooter.IsHitTestVisible = !active && OverlayControlsEffective && !_overlayHidden;
        if (_video != null) _video.TransportControl.IsVisible = !active;
        RefreshMediaStatusPlate();
        LayoutContextPlacement();
        SlideshowPresentationChanged?.Invoke();
        AnnouncePictureOnlySlideshow(changedPresentation: true);
        if (active) FocusGallerySurface();
        else
        {
            Control? origin = _pictureOnlyReturnFocus;
            _pictureOnlyReturnFocus = null;
            if (!_viewerInteractionStopped && !_terminalRetirement && IsGalleryWindowActive)
            {
                if (origin is not { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } || !origin.Focus(NavigationMethod.Tab))
                    FocusGallerySurface();
            }
        }
    }

    private void ReleasePictureOnlyCursor()
    {
        if (_pictureOnlyCursor == null) return;
        ClearValue(CursorProperty);
        _nativeVideoOverlay.ClearValue(CursorProperty);
        _pictureOnlyCursor.Dispose();
        _pictureOnlyCursor = null;
    }

    private void RefreshMediaStatusPlate() =>
        _statusPlate.IsVisible = !IsPictureOnlySlideshow && _status.IsVisible && !string.IsNullOrWhiteSpace(_status.Text);

    private bool TryExitPictureOnlySlideshow()
    {
        if (!IsPictureOnlySlideshow) return false;
        PauseSlideshow(pauseVideo: true);
        return true;
    }

    private void AnnouncePictureOnlySlideshow(bool changedPresentation = false)
    {
        string message = !changedPresentation ? string.Empty
            : IsPictureOnlySlideshow ? GalleryPlaybackCatalog.Get("viewer.playback.pictureOnlyHelp")
            : SlideshowStatusText(_slideshow.IsTerminal ? SlideshowStatus.Ended : SlideshowStatus.Paused);
        string? position = _compactPosition.Text;
        _pictureOnlyAnnouncement.Text = string.IsNullOrWhiteSpace(position) ? message
            : message.Length == 0 ? position : position + " · " + message;
    }
}
