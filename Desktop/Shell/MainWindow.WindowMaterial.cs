using MeowChan.Desktop;
using static MeowChan.Desktop.WindowMaterialZones;

namespace MeowChan;

public partial class MainWindow
{
    private WindowMaterialPresentation? _windowMaterial;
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
            _windowMaterial.Update(settings, visible);
        }
        else ReleaseWindowMaterial();
        RefreshWindowMaterialStatus();
    }

    private void ReleaseWindowMaterial()
    {
        _windowMaterial?.Dispose();
        _windowMaterial = null;
    }

    private void RefreshWindowMaterialStatus()
    {
        if (SettingsPageHost.IsVisible)
            _settingsEditor?.ShowWindowMaterialState(_windowMaterial?.State ?? WindowMaterialState.Opaque);
        RefreshWindowMaterialPerformance();
    }
}
