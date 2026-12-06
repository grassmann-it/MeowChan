using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Views.Settings;

internal sealed partial class ThemeColorsDialog
{
    private readonly TextBlock _assetsHint = StudioNote("ThemeStudioAssetsHint");

    internal TextBlock AssetsHint => _assetsHint;

    private void AddAssetsTab() =>
        AddStudioTab("assets", "theme.studio.tab.assets", StudioPageOf("ThemeStudioAssetsPage", _assetsHint),
            () => { }, () => _assetsHint.Text = Texts.T("theme.studio.assets.hint"));
}
