using MeowChan.Desktop;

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
                WorkspaceTitleBarFrame, WorkspaceNavigation) { Workspace = WorkspacePages };
            _windowMaterial.Update(settings, tintWorkspace: editor != null);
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
