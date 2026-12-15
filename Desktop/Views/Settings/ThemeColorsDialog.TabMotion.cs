using Avalonia.Controls;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Views.Settings;

// TS-40, tab "Bewegung": the duration factor (0–150 %; 0 % is "no animation", the absolute ceiling is 300 ms; the system's reduced-motion setting always wins).
// TS-25 adds the easing presets here.
internal sealed partial class ThemeColorsDialog
{
    private ThemeStudioSlider _motionSlider = null!;
    private bool _refreshingMotion;

    internal ThemeStudioSlider MotionSlider => _motionSlider;

    private void AddMotionTab()
    {
        _motionSlider = new ThemeStudioSlider("ThemeStudioMotion", "theme.studio.motion.label", "theme.studio.motion.hint",
            Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum, Config.MotionDurationPercentDefault);
        _motionSlider.ValueChanged += value => { if (!_refreshingMotion) _studioDraft!.Edit(d => d with { MotionPercent = value }, ThemeChangeKind.Structural); };
        AddStudioTab("motion", "theme.studio.tab.motion", StudioPageOf("ThemeStudioMotionPage", _motionSlider), RefreshMotionTab, () => _motionSlider.ApplyTexts());
    }

    private void RefreshMotionTab()
    {
        _refreshingMotion = true;
        try { _motionSlider.Value = _studioDraft!.Draft.MotionPercent; }
        finally { _refreshingMotion = false; }
    }
}
