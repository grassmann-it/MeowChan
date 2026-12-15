using Avalonia.Controls;

namespace MeowChan.Desktop.Views.Settings;

// TS-40, tab "Farben": the colour roles with their contrast rows (the original dialog). The accent presets, the Light | Dark choice, Try in window,
// the contrast sentence under Apply and the "Fix contrast" button belong to the frame; this tab only hosts the role list.
internal sealed partial class ThemeColorsDialog
{
    private void AddColorsTab(Control rows) => AddStudioTab("colors", "theme.studio.tab.colors", rows, static () => { }, static () => { });
}
