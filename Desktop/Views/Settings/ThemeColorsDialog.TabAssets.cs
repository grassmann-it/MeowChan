using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Views.Settings;

// TS-40, tab "Icons & Maskottchen": the built-in cats and the built-in icon set stay the default. The controls are present and disabled until
// TS-30 (mascots) and TS-31 (icon packs) switch them on (ThemeStudioCapabilities.Mascot / Icons) and replace this file's content; rollback of both
// choices already runs through ThemeStudioDimensions.Mascot / Icons.
internal sealed partial class ThemeColorsDialog
{
    private readonly TextBlock _mascotLabel = new(), _iconsLabel = new();
    private readonly TextBlock _assetsHint = new() { Name = "ThemeStudioAssetsHint", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" } };
    private readonly ComboBox _mascotBox = new() { Name = "ThemeStudioMascot" }, _iconsBox = new() { Name = "ThemeStudioIcons" };

    internal ComboBox MascotBox => _mascotBox;
    internal ComboBox IconsBox => _iconsBox;

    private void AddAssetsTab()
    {
        AutomationProperties.SetLabeledBy(_mascotBox, _mascotLabel);
        AutomationProperties.SetLabeledBy(_iconsBox, _iconsLabel);
        AddStudioTab("assets", "theme.studio.tab.assets",
            StudioPageOf("ThemeStudioAssetsPage", StudioChoiceRow(_mascotLabel, _mascotBox, new TextBlock()), StudioChoiceRow(_iconsLabel, _iconsBox, new TextBlock()), _assetsHint),
            RefreshAssetsTab, ApplyAssetsTexts);
    }

    private void RefreshAssetsTab()
    {
        _mascotBox.IsEnabled = _studio!.Capabilities.Mascot && !_busy;
        _iconsBox.IsEnabled = _studio.Capabilities.Icons && !_busy;
    }

    private void ApplyAssetsTexts()
    {
        _mascotLabel.Text = Texts.T("theme.studio.assets.mascot");
        _iconsLabel.Text = Texts.T("theme.studio.assets.icons");
        _assetsHint.Text = Texts.T("theme.studio.assets.hint");
        AutomationProperties.SetName(_mascotBox, _mascotLabel.Text);
        AutomationProperties.SetName(_iconsBox, _iconsLabel.Text);
        foreach (ComboBox box in new[] { _mascotBox, _iconsBox })
        {
            box.Items.Clear();
            box.Items.Add(Texts.T("theme.studio.assets.builtin"));
            box.SelectedIndex = 0;
        }
    }
}
