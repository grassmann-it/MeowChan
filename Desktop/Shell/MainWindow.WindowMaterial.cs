using Avalonia.Threading;
using MeowChan.Desktop;
using static MeowChan.Desktop.WindowMaterialZones;

namespace MeowChan;

public partial class MainWindow
{
    private WindowMaterialPresentation? _windowMaterial;
    private int _materialVideoSurfaces;
    private bool _materialVideoRestorePending;

    private void UpdateWindowMaterial()
    {
        if (_isClosing) return;
        var editor = SettingsPageHost.IsVisible ? _settingsEditor : null;
        if (editor == null && _windowMaterial == null && _config.WindowMaterial == nameof(WindowMaterialMode.Off)) return;

        WindowMaterialPreferences settings = editor?.WindowMaterialDraft ?? WindowMaterialPreferences.FromConfig(_config);
        if (settings.WantsBackdrop)
        {
            _windowMaterial ??= new(this, WorkspaceRoot, RefreshWindowMaterialStatus,
                new(TitleBar, WorkspaceTitleBarFrame), new(Navigation, WorkspaceNavigation),
                new(Docks, WorkspaceStatusBar), new(SettingsAndAbout, WorkspacePages));
            WindowMaterialZones visible = None;
            if (WorkspaceTitleBarFrame.IsVisible && !TitleBarFloats) visible |= TitleBar;
            if (!FooterCovered && WorkspaceNavigation.IsVisible) visible |= Navigation;
            if (!FooterCovered && WorkspaceStatusBar.IsVisible) visible |= Docks;
            if (!FooterCovered && editor != null) visible |= SettingsAndAbout;
            _windowMaterial.Update(settings, visible, videoVisible: _materialVideoSurfaces > 0 || _materialVideoRestorePending);
        }
        else ReleaseWindowMaterial();
        RefreshWindowMaterialStatus();
    }

    internal void ChangeWindowMaterialVideoCount(bool added)
    {
        if (added)
        {
            if (++_materialVideoSurfaces == 1) UpdateWindowMaterial();
        }
        else if (--_materialVideoSurfaces == 0 && !_isClosing && _windowMaterial != null && !_materialVideoRestorePending)
        {
            // Let the native child detach and coalesce an immediate video-to-video switch.
            _materialVideoRestorePending = true;
            Dispatcher.UIThread.Post(() =>
            {
                _materialVideoRestorePending = false;
                if (_materialVideoSurfaces == 0) UpdateWindowMaterial();
            }, DispatcherPriority.Background);
        }
    }

    private void ReleaseWindowMaterial()
    {
        _windowMaterial?.Dispose();
        _windowMaterial = null;
    }

    private void RefreshWindowMaterialStatus()
    {
        if (SettingsPageHost.IsVisible)
            _settingsEditor?.ShowWindowMaterialState(_windowMaterial?.State ?? WindowMaterialState.Opaque,
                _windowMaterial?.Tint ?? default);
        RefreshWindowMaterialPerformance();
    }
}
