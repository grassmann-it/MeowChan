using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class MainWindow
{
    /// <summary>
    /// UIX-16: applies the two opt-in system appearance options. Both are no-ops with no subscription while off. The accent is
    /// configured before the first palette apply at startup so the first frame already has it where the OS answers synchronously.
    /// </summary>
    private void ApplySystemAppearance()
    {
        SystemAccentService.Configure(_config.UseSystemAccent);
        SystemFontService.Configure(_config.UseSystemFont);
    }
}
