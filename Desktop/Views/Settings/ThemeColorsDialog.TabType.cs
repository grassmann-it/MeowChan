using Avalonia.Controls;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Views.Settings;

// TS-40, tab "Schrift": the personal text size (90–150 %, never capped by a theme; theme x personal is clamped to 150 % by the resolver).
// TS-22 / TS-23b add the font families here.
internal sealed partial class ThemeColorsDialog
{
    private ThemeStudioSlider _typeSlider = null!;
    private bool _refreshingType;

    internal ThemeStudioSlider TypeSlider => _typeSlider;

    private void AddTypeTab()
    {
        _typeSlider = new ThemeStudioSlider("ThemeStudioTextSize", "theme.studio.type.label", "theme.studio.type.hint",
            Config.UiTextPercentMinimum, Config.UiTextPercentMaximum, Config.UiTextPercentDefault);
        _typeSlider.ValueChanged += value => { if (!_refreshingType) _studioDraft!.Edit(d => d with { UiTextPercent = value }, ThemeChangeKind.Structural); };
        AddStudioTab("type", "theme.studio.tab.type", StudioPageOf("ThemeStudioTypePage", _typeSlider), RefreshTypeTab, () => _typeSlider.ApplyTexts());
    }

    private void RefreshTypeTab()
    {
        _refreshingType = true;
        try { _typeSlider.Value = _studioDraft!.Draft.UiTextPercent; }
        finally { _refreshingType = false; }
    }
}
