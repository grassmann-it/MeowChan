using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// Window fullscreen hides the footer and title bar. Media focus mode also hides
// the footer and can opt into the same floating title bar.
public partial class MainWindow
{
    // What the media page last reported; the shell does not read the page's own state.
    private bool _mediaFocusActive;
    private bool _mediaFocusFooterHidden, _mediaFocusHeaderHidden, _titleBarRevealed;
    private bool _titleBarKeyboardFocus;
    private Point? _titleBarPointer;
    private readonly DispatcherTimer _titleBarDismissTimer = new();
    private Control? _titleBarReturnFocus;
    private MediaFocusChromeTextBinding? _mediaFocusChromeTexts;
    private bool GalleryPictureOnly => _gallery?.IsPictureOnlySlideshow == true && !_gallerySuspended;
    private bool TitleBarFloats => _mediaFocusHeaderHidden || WindowState == WindowState.FullScreen;

    /// <summary>The footer band is hidden by the media focus mode (smokes).</summary>
    internal bool MediaFocusFooterHidden => _mediaFocusFooterHidden;
    /// <summary>The title bar is hidden by the media focus mode and floats over the page when shown (smokes).</summary>
    internal bool MediaFocusHeaderHidden => _mediaFocusHeaderHidden;
    /// <summary>The hover strip has shown the floating title bar (smokes).</summary>
    internal bool MediaFocusHeaderRevealed => _mediaFocusHeaderHidden && _titleBarRevealed;

    private void InitializeMediaFocusChrome()
    {
        Border strip = MediaFocusHeaderStrip;
        _mediaFocusChromeTexts?.Dispose();
        _mediaFocusChromeTexts = new MediaFocusChromeTextBinding(strip);
        AddHandler(PointerMovedEvent, TrackTitleBarPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerExited += OnTitleBarPointerExited;
        Deactivated += OnTitleBarDeactivated;
        WorkspaceTitleBarFrame.PointerEntered += TrackTitleBarPointer;
        WorkspaceTitleBarFrame.AddHandler(GotFocusEvent, OnTitleBarGotFocus, handledEventsToo: true);
        WorkspaceTitleBarFrame.AddHandler(PointerPressedEvent, OnTitleBarPointerFocus, RoutingStrategies.Tunnel, handledEventsToo: true);
        WorkspaceTitleBarFrame.AddHandler(KeyDownEvent, OnTitleBarKeyboardInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        WorkspaceTitleBarFrame.PropertyChanged += OnTitleBarFocusWithinChanged;
        WorkspaceMenuItem.PropertyChanged += OnTitleBarMenuChanged;
        _titleBarDismissTimer.Tick += OnTitleBarDismissTimer;
    }

    private void TrackTitleBarPointer(object? sender, PointerEventArgs e)
    {
        if (!TitleBarFloats || GalleryPictureOnly || !IsActive) return;
        // The strip and header share a fixed band. Swapping them can produce
        // a child exit even while the pointer stays in the band.
        _titleBarPointer = e.GetPosition(WorkspaceTitleBarHost);
        if (!_titleBarRevealed && PointerInTitleBarBand(MediaFocusHeaderStrip.Height)
            && ReferenceEquals(e.Source, MediaFocusHeaderStrip) && TransientHover.WindowUsable(MediaFocusHeaderStrip))
            RevealTitleBar();
        UpdateTitleBarDismissal();
    }

    private bool PointerInTitleBarBand(double height) => _titleBarPointer is { } point
        && point.X >= 0 && point.X < WorkspaceTitleBarHost.Bounds.Width && point.Y >= 0 && point.Y < height;

    private void OnTitleBarPointerExited(object? sender, PointerEventArgs e) => ClearTitleBarPointer();

    private void OnTitleBarDeactivated(object? sender, EventArgs e) => ClearTitleBarPointer();

    private void ClearTitleBarPointer()
    {
        _titleBarPointer = null;
        UpdateTitleBarDismissal();
    }

    private void OnTitleBarGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (!WorkspaceTitleBarFrame.IsKeyboardFocusWithin || !ReferenceEquals(e.Source, FocusManager?.GetFocusedElement())) return;
        _titleBarKeyboardFocus = WorkspaceFocusInput.IsKeyboard(e.NavigationMethod);
        if (_titleBarKeyboardFocus) RevealTitleBar();
        UpdateTitleBarDismissal();
    }

    private void OnTitleBarPointerFocus(object? sender, PointerPressedEventArgs e)
    {
        // A click on the already focused control can leave focus unchanged.
        _titleBarKeyboardFocus = false;
        UpdateTitleBarDismissal();
    }

    private void OnTitleBarKeyboardInput(object? sender, KeyEventArgs e)
    {
        // Keyboard use can resume on the same control after a click.
        if (!WorkspaceTitleBarFrame.IsKeyboardFocusWithin || !ReferenceEquals(e.Source, FocusManager?.GetFocusedElement())) return;
        _titleBarKeyboardFocus = true;
        UpdateTitleBarDismissal();
    }

    private void OnTitleBarFocusWithinChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsKeyboardFocusWithinProperty || WorkspaceTitleBarFrame.IsKeyboardFocusWithin) return;
        _titleBarKeyboardFocus = false;
        UpdateTitleBarDismissal();
    }

    private void OnTitleBarMenuChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != MenuItem.IsSubMenuOpenProperty) return;
        if (WorkspaceMenuItem.IsSubMenuOpen) UpdateTitleBarDismissal();
        else QueueTitleBarDismissalUpdate();
    }

    private void DisposeMediaFocusChrome()
    {
        RemoveHandler(PointerMovedEvent, TrackTitleBarPointer);
        PointerExited -= OnTitleBarPointerExited;
        Deactivated -= OnTitleBarDeactivated;
        WorkspaceTitleBarFrame.PointerEntered -= TrackTitleBarPointer;
        WorkspaceTitleBarFrame.RemoveHandler(GotFocusEvent, OnTitleBarGotFocus);
        WorkspaceTitleBarFrame.RemoveHandler(PointerPressedEvent, OnTitleBarPointerFocus);
        WorkspaceTitleBarFrame.RemoveHandler(KeyDownEvent, OnTitleBarKeyboardInput);
        WorkspaceTitleBarFrame.PropertyChanged -= OnTitleBarFocusWithinChanged;
        WorkspaceMenuItem.PropertyChanged -= OnTitleBarMenuChanged;
        _titleBarDismissTimer.Stop();
        _titleBarDismissTimer.Tick -= OnTitleBarDismissTimer;
        _mediaFocusChromeTexts?.Dispose();
        _mediaFocusChromeTexts = null;
    }

    // Texts is process-wide. Its handler must end with the shell, not with GC: retaining the strip also retains
    // its pointer handler's MainWindow, including the closed window's native menu and shortcut presentations.
    internal sealed class MediaFocusChromeTextBinding : IDisposable
    {
        private Border? _strip;

        internal MediaFocusChromeTextBinding(Border strip)
        {
            ArgumentNullException.ThrowIfNull(strip);
            _strip = strip;
            RefreshTexts(null, EventArgs.Empty);
            Texts.Changed += RefreshTexts;
        }

        private void RefreshTexts(object? sender, EventArgs e)
        {
            if (_strip is not { } strip) return;
            AutomationProperties.SetName(strip, Texts.T("media.focus.headerStrip"));
            ToolTip.SetTip(strip, Texts.T("media.focus.headerStrip"));
        }

        public void Dispose()
        {
            if (_strip == null) return;
            Texts.Changed -= RefreshTexts;
            _strip = null;
        }
    }

    /// <summary>Applies the media focus rules for the selected page.</summary>
    private void UpdateMediaFocusChrome()
    {
        if (!IsInitialized) return;
        bool hide = _mediaFocusActive && !_isClosing && _selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null;
        _mediaFocusFooterHidden = hide || GalleryPictureOnly;
        _mediaFocusHeaderHidden = hide && _config.MediaFocusHidesHeader || GalleryPictureOnly;
        ApplyShellChromePresentation();
    }

    private void ApplyShellChromePresentation(bool enteringFullscreen = false)
    {
        bool hideFooter = _mediaFocusFooterHidden || WindowState == WindowState.FullScreen;
        bool moveFooterFocus = hideFooter && WorkspaceNavigation.IsKeyboardFocusWithin;
        if (hideFooter && WorkspaceNavigation.IsVisible)
        {
            bool popupOpen = CloseFooterDisplayMenus() || WorkspaceModeComboBox.IsDropDownOpen || ToolsNavigationButton.Flyout?.IsOpen == true;
            WorkspaceModeComboBox.IsDropDownOpen = false;
            ToolsNavigationButton.Flyout?.Hide();
            // Closing the footer popup can return focus to its anchor or clear it.
            moveFooterFocus |= WorkspaceNavigation.IsKeyboardFocusWithin || popupOpen && FocusManager?.GetFocusedElement() == null;
        }
        WorkspaceNavigation.IsVisible = !hideFooter;
        WorkspaceRoot.RowDefinitions[2].Height = hideFooter ? new GridLength(0) : WorkspaceMetrics.FooterBandRow;
        ApplyTitleBarPresentation(enteringFullscreen);
        UpdateWindowMaterial();
        if (moveFooterFocus) FocusWorkspaceContent();
    }

    private void ApplyTitleBarPresentation(bool enteringFullscreen)
    {
        bool floating = TitleBarFloats;
        bool wasRevealed = _titleBarRevealed;
        if (enteringFullscreen && HeaderPopupOpen)
        {
            WorkspaceMenuItem.Close();
            DismissReadingHistory();
            _headerIoMenu?.Close();
            _headerThemeMenu?.Close();
        }
        if (enteringFullscreen || !floating || GalleryPictureOnly)
        {
            _titleBarPointer = null;
            _titleBarRevealed = false;
        }
        else if (_titleBarKeyboardFocus) _titleBarRevealed = true;
        WorkspaceRoot.RowDefinitions[0].Height = floating ? new GridLength(0) : WorkspaceMetrics.TitleBarRow;
        Grid.SetRowSpan(WorkspaceTitleBarHost, floating ? 2 : 1);
        WorkspaceTitleBarHost.ZIndex = floating ? 120 : 0;
        bool returnFocus = WorkspaceTitleBarFrame.IsKeyboardFocusWithin
            && (GalleryPictureOnly || (floating ? !_titleBarRevealed : wasRevealed));
        if (returnFocus) RestoreTitleBarReturnFocus();
        if (!_titleBarRevealed) _titleBarReturnFocus = null;
        UpdateTitleBarVisibility();
        UpdateTitleBarDismissal();
    }

    private void UpdateTitleBarVisibility()
    {
        UpdateMacFullscreenInset();
        Border frame = WorkspaceTitleBarFrame;
        bool visible = !GalleryPictureOnly && (!TitleBarFloats || _titleBarRevealed);
        bool visibilityChanged = frame.IsVisible != visible;
        frame.IsVisible = frame.IsHitTestVisible = visible;
        MediaFocusHeaderStrip.IsVisible = !visible && !GalleryPictureOnly;
        // Gallery and reader transitions can redisplay the same header without a mascot or theme change.
        if (visible && !_isClosing) ThemeLogo.RefreshHeader(WorkspaceLogo);
        if (visibilityChanged) ApplyHeaderMonitorVisibility();
    }

    // At the top edge Cocoa can reveal both the menu and the native caption.
    // Keep the activation strip at the edge and move only the floating controls.
    private void UpdateMacFullscreenInset()
    {
        if (!OperatingSystem.IsMacOS()) return;
        double inset = WindowState == WindowState.FullScreen && Screens.ScreenFromWindow(this) is { } screen
            ? FullscreenMenuInset(screen.Bounds, screen.WorkingArea, screen.Scaling) : 0;
        Thickness padding = WorkspaceTitleBarFrame.Padding;
        WorkspaceTitleBarFrame.Padding = new Thickness(padding.Left, inset, padding.Right, padding.Bottom);
        WorkspaceTitleBarHost.Height = WorkspaceMetrics.TitleBarHeight + inset;
    }

    internal static double FullscreenMenuInset(PixelRect bounds, PixelRect work, double scaling) =>
        work.Y > bounds.Y ? (work.Y - bounds.Y) / scaling + WindowChrome.TitleBarHeight : 0;

    private void RevealTitleBar()
    {
        if (_isClosing || !TitleBarFloats || _titleBarRevealed || GalleryPictureOnly) return;
        if (!WorkspaceTitleBarFrame.IsKeyboardFocusWithin)
            _titleBarReturnFocus = FocusManager?.GetFocusedElement() as Control;
        _titleBarRevealed = true;
        UpdateTitleBarVisibility();
    }

    private bool CanDismissTitleBar => !_isClosing && _titleBarRevealed
        && !_titleBarKeyboardFocus && !HeaderPopupOpen
        && !(IsActive && IsVisible && PointerInTitleBarBand(WorkspaceTitleBarHost.Height));

    private void UpdateTitleBarDismissal()
    {
        if (!CanDismissTitleBar)
        {
            _titleBarDismissTimer.Stop();
            return;
        }
        if (_titleBarDismissTimer.IsEnabled) return;
        _titleBarDismissTimer.Interval = TimeSpan.FromMilliseconds(_config.FullscreenHeaderHideDelayMs);
        _titleBarDismissTimer.Start();
    }

    private void OnTitleBarDismissTimer(object? sender, EventArgs e)
    {
        _titleBarDismissTimer.Stop();
        if (!CanDismissTitleBar) return;
        _titleBarRevealed = false;
        if (WorkspaceTitleBarFrame.IsKeyboardFocusWithin) RestoreTitleBarReturnFocus(NavigationMethod.Pointer);
        _titleBarReturnFocus = null;
        UpdateTitleBarVisibility();
    }

    private bool ToggleTitleBarFocus()
    {
        if (!TitleBarFloats || GalleryPictureOnly) return false;
        if (WorkspaceTitleBarFrame.IsKeyboardFocusWithin)
        {
            RestoreTitleBarReturnFocus();
        }
        else
        {
            RevealTitleBar();
            _titleBarReturnFocus = FocusManager?.GetFocusedElement() as Control;
            BrandAboutButton.Focus(NavigationMethod.Tab);
        }
        UpdateTitleBarDismissal();
        return true;
    }

    private void RestoreTitleBarReturnFocus(NavigationMethod method = NavigationMethod.Tab)
    {
        if (_titleBarReturnFocus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } origin
            && TopLevel.GetTopLevel(origin) == this && origin.Focus(method)) return;
        FocusWorkspaceContent(method);
    }

    private void FocusWorkspaceContent(NavigationMethod method = NavigationMethod.Tab)
    {
        bool galleryActive = _gallery != null && !_gallerySuspended;
        Control? content = galleryActive ? _gallery
            : _largeReaderOpen || _selectedPage == WorkspacePage.Archive
                ? _archivePage?.FindControl<ListBox>("ArchivePosts") : null;
        if (content?.Focus(method) == true) return;
        Control scope = galleryActive ? GalleryHost : _largeReaderOpen ? ReaderHost : WorkspacePages;
        // A fallback outside text input keeps the shell's page shortcuts available.
        Control? first = scope.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
            control is { Focusable: true, IsTabStop: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
            && !PointerFocusReclaim.IsTextInput(control));
        first?.Focus(method);
    }
}
