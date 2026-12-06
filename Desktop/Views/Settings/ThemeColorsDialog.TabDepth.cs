using Avalonia.Controls;
using Avalonia.Automation;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Views.Settings;

// TS-40, tab "Tiefe & Material": the shadow profile (Flat / Subtle / Standard; only surfaces of their own cast shadows, never cards, rows or in-window
// overlays). Material (translucency) is a device setting in Effects, never part of a theme; the tab says so. TS-26 links the material controls here.
internal sealed partial class ThemeColorsDialog
{
    private readonly TextBlock _depthLabel = new(), _depthHint = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" } };
    private readonly TextBlock _materialNote = new() { Name = "ThemeStudioMaterialNote", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" } };
    private readonly ComboBox _depthBox = new() { Name = "ThemeStudioDepth" };
    private bool _refreshingDepth;

    internal ComboBox DepthBox => _depthBox;

    private void AddDepthTab()
    {
        _depthBox.SelectionChanged += (_, _) =>
        {
            if (_refreshingDepth || _depthBox.SelectedIndex < 0) return;
            int depth = _depthBox.SelectedIndex;
            _studioDraft!.Edit(d => d with { OverlayDepth = depth }, ThemeChangeKind.Structural);
        };
        AutomationProperties.SetLabeledBy(_depthBox, _depthLabel);
        AddStudioTab("depth", "theme.studio.tab.depth",
            StudioPageOf("ThemeStudioDepthPage", StudioChoiceRow(_depthLabel, _depthBox, _depthHint), _materialNote), RefreshDepthTab, ApplyDepthTexts);
    }

    private void RefreshDepthTab()
    {
        _refreshingDepth = true;
        try { _depthBox.SelectedIndex = _studioDraft!.Draft.OverlayDepth; }
        finally { _refreshingDepth = false; }
    }

    private void ApplyDepthTexts()
    {
        _depthLabel.Text = Texts.T("theme.studio.depth.label");
        _depthHint.Text = Texts.T("theme.studio.depth.hint");
        _materialNote.Text = Texts.T("theme.studio.depth.material");
        AutomationProperties.SetName(_depthBox, _depthLabel.Text);
        _refreshingDepth = true;
        try
        {
            _depthBox.Items.Clear();
            foreach (string name in new[] { "flat", "subtle", "standard" }) _depthBox.Items.Add(Texts.T("theme.studio.depth." + name));
            _depthBox.SelectedIndex = _studioDraft!.Draft.OverlayDepth;
        }
        finally { _refreshingDepth = false; }
    }
}
