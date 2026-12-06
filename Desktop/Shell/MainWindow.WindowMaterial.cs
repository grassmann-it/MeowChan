using Avalonia.Threading;
using MeowChan.Desktop;

namespace MeowChan;

public partial class MainWindow
{
    private WindowMaterialPresentation? _windowMaterial;
    private int _materialVideoSurfaces;

    private void UpdateWindowMaterial()
    {
        if (_isClosing) return;
        var editor = SettingsPageHost.IsVisible ? _settingsEditor : null;
        if (editor == null && _windowMaterial == null && _config.WindowMaterial == nameof(WindowMaterialMode.Off)) return;

        WindowMaterialPreferences settings = editor?.WindowMaterialDraft ?? WindowMaterialPreferences.FromConfig(_config);
        bool hasVideo = _materialVideoSurfaces != 0;
        if (settings.Mode != WindowMaterialMode.Off && !hasVideo)
            _windowMaterial ??= new(this, WorkspaceRoot, RefreshWindowMaterialStatus,
                WorkspaceTitleBarFrame, WorkspaceNavigation);
        _windowMaterial?.Update(settings, hasVideo);
        if (settings.Mode == WindowMaterialMode.Off) ReleaseWindowMaterial();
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
            _settingsEditor?.ShowWindowMaterialLevel(ActualTransparencyLevel, _materialVideoSurfaces != 0);
    }

    internal void ChangeWindowMaterialVideoCount(bool added)
    {
        if (added)
        {
            // Before the native video/overlay becomes visible. Count overlapping players so
            // releasing an old one cannot re-enable the backdrop under its replacement.
            if (++_materialVideoSurfaces == 1) UpdateWindowMaterial();
        }
        else if (--_materialVideoSurfaces == 0 && !_isClosing &&
            (SettingsPageHost.IsVisible ? _settingsEditor?.SelectedWindowMaterial?.Value : _config.WindowMaterial)
                is not (null or nameof(WindowMaterialMode.Off)))
        {
            // Detach notifications can run before native child teardown. Also coalesce an
            // immediate video-to-video switch without flashing the backdrop between videos.
            Dispatcher.UIThread.Post(() => { if (_materialVideoSurfaces == 0) UpdateWindowMaterial(); }, DispatcherPriority.Background);
        }
    }
}
