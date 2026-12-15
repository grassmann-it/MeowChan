using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private readonly SplitMenuButton _slideshowMenuButton = new()
    {
        Name = "GallerySlideshowMenu", Classes = { "split-menu" }
    };
    private readonly StackPanel _slideshowSplit = new()
    {
        Name = "GallerySlideshowSplit", Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center
    };

    internal Panel SlideshowSplit => _slideshowSplit;
    internal Button SlideshowMenuButton => _slideshowMenuButton;
    internal Flyout SlideshowFlyout => _galleryView.Flyout;
    internal Panel SlideshowSettingsPanel => _galleryView.Surface;
    internal bool IsSlideshowMenuOpen => IsLayoutMenuOpen && ReferenceEquals(_galleryView.Flyout.Target, _slideshowMenuButton);

    internal bool SetSlideshowMenuOpen(bool open)
    {
        if (!open) { CloseSlideshowMenu(); return true; }
        if (IsSlideshowMenuOpen) return true;
        if (!SlideshowToggleOnBar || !_slideshowMenuButton.IsEffectivelyVisible || _overflowFlyout.IsOpen || _terminalRetirement) return false;
        _galleryView.Hide();
        _galleryView.Show(_slideshowMenuButton);
        return true;
    }

    private void InitializeSlideshowMenu()
    {
        _slideshowSplit.Children.Add(_slideshowMenuButton);
        _slideshowToggle.ContextRequested += (_, e) =>
        {
            if (!e.Handled && SetSlideshowMenuOpen(true)) e.Handled = true;
        };
        PresentSlideshowMenu();
    }

    private void BindSlideshowView()
    {
        _galleryView.BindTrigger(_slideshowMenuButton);
        _galleryView.Flyout.Opened += (_, _) =>
        {
            if (IsSlideshowMenuOpen) _slideshowMenuButton.RaiseExpandedChanged(true);
        };
        _galleryView.Flyout.Closed += (_, _) => _slideshowMenuButton.RaiseExpandedChanged(false);
    }

    private void CloseSlideshowMenu()
    {
        if (IsSlideshowMenuOpen) _galleryView.Hide();
    }

    private void PresentSlideshowMenu()
    {
        string name = Texts.T("view.playback");
        AutomationProperties.SetName(_slideshowMenuButton, name);
        ToolTip.SetTip(_slideshowMenuButton, name);
        AutomationProperties.SetName(_slideshowSplit, GalleryPlaybackCatalog.Slideshow);
    }
}
