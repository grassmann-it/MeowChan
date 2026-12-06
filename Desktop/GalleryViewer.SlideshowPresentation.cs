using System;
using System.Diagnostics;
using System.Linq;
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
    private readonly ComboBox _slideshowOrderInput = new() { Name = "GallerySlideshowOrder", MinWidth = 120 };
    private readonly TextBlock _slideshowOrderCaption = new();
    private Grid _slideshowOrderRow = null!;
    private readonly ToggleButton _pictureOnlyToggle = new() { Name = "GallerySlideshowPictureOnly" };
    private readonly TextBlock _pictureOnlyHelp = new()
    {
        Classes = { "workspace-help" }, Margin = new Thickness(MenuLayout.RowInset, 0, MenuLayout.RowInset, 4), TextWrapping = TextWrapping.Wrap,
        MaxWidth = 300
    };
    private readonly TextBlock _pictureOnlyAnnouncement = new()
    {
        Name = "GallerySlideshowAnnouncement", Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };
    private Cursor? _pictureOnlyCursor;
    private Control? _pictureOnlyReturnFocus;

    internal bool IsPictureOnlySlideshow { get; private set; }
    internal event Action? SlideshowPresentationChanged;

    private void InitializeSlideshowPresentationSettings()
    {
        _slideshowOrderRow = AddPlaybackSetting(_slideshowOrderInput, _slideshowOrderCaption);
        AutomationProperties.SetLabeledBy(_slideshowOrderInput, _slideshowOrderCaption);
        _slideshowOrderInput.SelectionChanged += (_, _) =>
        {
            if (!_updatingPlaybackControls && _slideshowOrderInput.SelectedIndex is >= 0 and <= 2)
                ChangePlaybackPreferences(_playbackPreferences with { Order = (GallerySlideshowOrder)_slideshowOrderInput.SelectedIndex });
        };
        AddOverflowItem(_pictureOnlyToggle, "gallery.slideshow-picture-only", check: true, keepOpen: true,
            label: () => GalleryPlaybackCatalog.Get("viewer.playback.pictureOnly"), host: _slideshowHome, iconKey: "image");
        _slideshowHome.Children.Add(_pictureOnlyHelp);
        _pictureOnlyToggle.Click += (_, _) =>
            ChangePlaybackPreferences(_playbackPreferences with { PictureOnly = !_playbackPreferences.PictureOnly });
    }

    private void RefreshSlideshowPresentationSettings()
    {
        bool slideshow = _playbackPreferences.Mode == GalleryPlaybackMode.Slideshow;
        _slideshowOrderRow.IsVisible = _pictureOnlyToggle.IsVisible = slideshow;
        _pictureOnlyToggle.IsChecked = _playbackPreferences.PictureOnly;
        SetSettingLabel(_slideshowOrderCaption, GalleryPlaybackCatalog.Get("viewer.playback.order"));
        string orderHelp = GalleryPlaybackCatalog.Get("viewer.playback.orderHelp");
        ToolTip.SetTip(_slideshowOrderInput, orderHelp);
        AutomationProperties.SetHelpText(_slideshowOrderInput, orderHelp);
        string[] labels = [
            GalleryPlaybackCatalog.Get("viewer.playback.order.view"),
            GalleryPlaybackCatalog.Get("viewer.playback.order.reverse"),
            GalleryPlaybackCatalog.Get("viewer.playback.order.shuffle")
        ];
        if (_slideshowOrderInput.ItemsSource is not string[] current || !current.SequenceEqual(labels, StringComparer.Ordinal))
            _slideshowOrderInput.ItemsSource = labels;
        if (_slideshowOrderInput.SelectedIndex != (int)_playbackPreferences.Order)
            _slideshowOrderInput.SelectedIndex = (int)_playbackPreferences.Order;

        string help = GalleryPlaybackCatalog.Get("viewer.playback.pictureOnlyHelp");
        ToolTip.SetTip(_pictureOnlyToggle, help);
        AutomationProperties.SetHelpText(_pictureOnlyToggle, help);
        _pictureOnlyHelp.Text = help;
        _pictureOnlyHelp.IsVisible = slideshow && _playbackPreferences.PictureOnly;
    }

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
