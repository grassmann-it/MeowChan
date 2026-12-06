using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class MainWindow
{
    /// <summary>
    /// UIX-16: applies the opt-in system UI font before applying the palette.
    /// </summary>
    private void ApplySystemAppearance()
    {
        SystemFontService.Configure(_config.UseSystemFont);
    }
}
