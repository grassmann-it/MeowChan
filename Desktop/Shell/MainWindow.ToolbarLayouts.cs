using System;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class MainWindow
{
    // R15 (Tom 06.12.): the person's toolbar layouts are a direct view preference of the profile (Config.ToolbarLayouts, like MediaLayout). The window
    // loads them once, hands the saving to the session, and every page applies them again when they change (a saved choice, "Restore defaults").
    private void InitializeToolbarLayouts()
    {
        ToolbarCustomization.Load(_session.Config.ToolbarLayouts);
        ToolbarCustomization.Save = text => _session.SaveViewPreferencesAsync(config => config.ToolbarLayouts = text);
        ToolbarCustomization.Changed += OnToolbarLayoutsChanged;
        Closed += (_, _) =>
        {
            ToolbarCustomization.Changed -= OnToolbarLayoutsChanged;
            ToolbarCustomization.Save = null;
        };
    }

    private void OnToolbarLayoutsChanged()
    {
        if (_isClosing) return;
        void Apply()
        {
            if (_isClosing) return;
            _downloadsHeaderLayoutKey = null;
            UpdateDownloadsHeaderLayout(geometryChanged: true);
            _archivePage?.ApplyToolbarLayouts();
            _mediaPage?.ApplyToolbarLayouts();
            _gallery?.ApplyWorkView(ConfiguredWorkView);
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
    }
}
