using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    private const string FooterDisplaysKey = "settings.footer.displays";
    private ContextMenuHost? _footerNavigationMenu;
    private bool _footerDisplaySavePending;
    private FooterDisplayPreferences? _appliedFooterDisplays;

    internal bool UseMacFooterContextClick { get; set; } = OperatingSystem.IsMacOS();

    private bool FooterCovered => GalleryHost.IsVisible || ReaderHost.IsVisible;
    private bool CanChangeFooterDisplays => _restoreCompleted && !WorkspaceCommandBusy
        && !_footerDisplaySavePending && !FooterCovered && WorkspaceNavigation.IsVisible;

    private void InitializeFooterDisplays()
    {
        _footerNavigationMenu = new ContextMenuHost(WorkspaceNavigation, ComposeFooterDisplayMenu,
            acceptSource: source => IsFooterMenuSource(source));
        WorkspaceNavigation.AddHandler(PointerReleasedEvent, OnFooterPointerReleased, RoutingStrategies.Bubble);
        GalleryHost.PropertyChanged += OnFooterCoverChanged;
        ReaderHost.PropertyChanged += OnFooterCoverChanged;
    }

    private void DisposeFooterDisplays()
    {
        _footerNavigationMenu?.Dispose();
        WorkspaceNavigation.RemoveHandler(PointerReleasedEvent, OnFooterPointerReleased);
        GalleryHost.PropertyChanged -= OnFooterCoverChanged;
        ReaderHost.PropertyChanged -= OnFooterCoverChanged;
    }

    private bool IsFooterMenuSource(object? source)
    {
        if (source is not Visual visual) return false;
        foreach (Visual ancestor in visual.GetSelfAndVisualAncestors())
        {
            if (ancestor == WorkspaceNavigation) return true;
            if (ancestor is Button or ComboBox or Control { ContextMenu: not null } or Control { ContextFlyout: not null })
                return false;
        }
        return false;
    }

    // The native secondary click uses ContextRequested. Also accept a Ctrl+left
    // click when macOS delivers it as a primary mouse gesture.
    private void OnFooterPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!UseMacFooterContextClick || e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.Control
            || e.InitialPressMouseButton != MouseButton.Left
            || !IsFooterMenuSource(e.Source) || !CanChangeFooterDisplays) return;
        e.Handled = true;
        if (_footerNavigationMenu?.OpenMenu == null) _footerNavigationMenu?.Show(atPointer: true);
    }

    private ContextMenuBuilder? ComposeFooterDisplayMenu()
    {
        if (!CanChangeFooterDisplays) return null;
        bool iconsOnly = _config.FooterIconsOnly;
        return new ContextMenuBuilder().Named(Texts.T(FooterDisplaysKey))
            .Check("footer.iconsOnly", Texts.T("settings.footer.iconsOnly"), iconsOnly,
                () => SaveFooterDisplay(config => config.FooterIconsOnly = !iconsOnly), icon: "grid");
    }

    private async void SaveFooterDisplay(Action<Config> change)
    {
        if (!CanChangeFooterDisplays) return;
        _footerDisplaySavePending = true;
        try
        {
            await _session.SaveViewPreferencesAsync(change);
            if (_isClosing) return;
            ApplyFooterDisplayPreferences();
        }
        catch (Exception error)
        {
            Log.Error(error, "Could not save the footer displays.");
            if (!_isClosing)
                ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", UserFacingError.Describe(error)),
                    NotificationType.Error, operation: "preferences.appearance");
        }
        finally { _footerDisplaySavePending = false; }
    }

    /// <summary>Applies the title bar and footer preferences of the current configuration.</summary>
    internal void ApplyFooterDisplayPreferences()
    {
        FooterDisplayPreferences displays = FooterDisplayPreferences.FromConfig(_config);
        if (_appliedFooterDisplays == displays) return;
        bool navigationChanged = _appliedFooterDisplays?.IconsOnly != displays.IconsOnly;
        _appliedFooterDisplays = displays;
        ApplyHeaderGraphMode(refreshDisplays: false);
        RefreshStatusDisplays();
        if (navigationChanged) UpdatePageNavigation();
        ApplyIoSnapshot(force: true);
        _settingsEditor?.RefreshConfirmedFooterDisplays();
    }

    private void OnFooterCoverChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (FooterCovered) CloseFooterDisplayMenus();
        UpdateWindowMaterial();
        UpdateSpeedSamplingState();
    }

    private bool CloseFooterDisplayMenus()
    {
        bool wasOpen = _footerNavigationMenu?.OpenMenu != null;
        _footerNavigationMenu?.Close();
        return wasOpen;
    }
}
