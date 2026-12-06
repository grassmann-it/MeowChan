using System;
using System.Threading.Tasks;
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
        Func<string, Task> save = text => _session.SaveViewPreferencesAsync(config => config.ToolbarLayouts = text);
        ToolbarCustomization.Save = save;
        int revision = ToolbarCustomization.Revision;
        ToolbarCustomization.Load(_session.Config.ToolbarLayouts);
        if (ToolbarCustomization.Revision != revision) OnToolbarLayoutsChanged();
        ToolbarCustomization.Changed += ApplyIfCurrent;
        Closed += (_, _) =>
        {
            ToolbarCustomization.Changed -= ApplyIfCurrent;
            if (ReferenceEquals(ToolbarCustomization.Save, save)) ToolbarCustomization.Save = null;
        };

        void ApplyIfCurrent()
        {
            if (ReferenceEquals(ToolbarCustomization.Save, save)) OnToolbarLayoutsChanged();
        }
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
