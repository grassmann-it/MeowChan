using System;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Views.Settings;

// TS-40, tab "Form & Dichte": corner rounding (0 % = square, window frames never change) and density (presets 28 / 32 / 40 and the factor).
// Density never follows a drag: the live window waits for the release (ThemeStudioTrial.EndDrag). TS-20 / TS-21 switch the controls on
// (ThemeStudioCapabilities.Shape / DensityFactor) and add their persistence to ThemeStudioDimensions; this file is theirs to grow.
internal sealed partial class ThemeColorsDialog
{
    private ThemeStudioSlider _shapeSlider = null!, _densitySlider = null!;
    private readonly TextBlock _densityLabel = new(), _densityHint = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" } };
    private readonly ComboBox _densityPreset = new() { Name = "ThemeStudioDensityPreset" };
    private bool _refreshingShape;

    internal ThemeStudioSlider ShapeSlider => _shapeSlider;
    internal ThemeStudioSlider DensitySlider => _densitySlider;
    internal ComboBox DensityPresetBox => _densityPreset;

    private void AddShapeTab()
    {
        _shapeSlider = new ThemeStudioSlider("ThemeStudioShape", "theme.studio.shape.label", "theme.studio.shape.hint",
            ThemeStudioDimensions.ShapeMinimum, ThemeStudioDimensions.ShapeMaximum, ThemeStudioDimensions.ShapeDefault);
        _densitySlider = new ThemeStudioSlider("ThemeStudioDensityFactor", "theme.studio.densityFactor.label", "theme.studio.densityFactor.hint",
            ThemeStudioDimensions.DensityMinimum, ThemeStudioDimensions.DensityMaximum, ThemeStudioDimensions.DensityDefault);
        _shapeSlider.ValueChanged += value => { if (!_refreshingShape) _studioDraft!.Edit(d => d with { ShapePercent = value }, ThemeChangeKind.Structural); };
        _densitySlider.ValueChanged += value => { if (!_refreshingShape) _studioDraft!.Edit(d => d with { DensityPercent = value }, ThemeChangeKind.Density); };
        _densitySlider.DragStarted += () => _studioTrial?.BeginDrag();
        _densitySlider.DragCompleted += () => _studioTrial?.EndDrag();
        _densityPreset.SelectionChanged += (_, _) =>
        {
            if (_refreshingShape || _densityPreset.SelectedIndex < 0) return;
            DensityPreset preset = DensityChoices()[_densityPreset.SelectedIndex];
            _studioDraft!.Edit(d => d with { Density = preset }, ThemeChangeKind.Density);
        };
        AutomationProperties.SetLabeledBy(_densityPreset, _densityLabel);
        AddStudioTab("shape", "theme.studio.tab.shape",
            StudioPageOf("ThemeStudioShapePage", _shapeSlider, StudioChoiceRow(_densityLabel, _densityPreset, _densityHint), _densitySlider),
            RefreshShapeTab, ApplyShapeTexts);
    }

    /// <summary>The presets the profile can store today (Comfortable arrives with the density factor).</summary>
    private DensityPreset[] DensityChoices() => _studio!.Capabilities.DensityFactor
        ? [DensityPreset.Compact, DensityPreset.Normal, DensityPreset.Comfortable]
        : [DensityPreset.Compact, DensityPreset.Normal];

    private void RefreshShapeTab()
    {
        _refreshingShape = true;
        try
        {
            ThemeStudioDimensions draft = _studioDraft!.Draft;
            _shapeSlider.Value = draft.ShapePercent;
            _densitySlider.Value = draft.DensityPercent;
            _shapeSlider.Enabled = _studio!.Capabilities.Shape;
            _densitySlider.Enabled = _studio.Capabilities.DensityFactor;
            int index = Array.IndexOf(DensityChoices(), draft.Density);
            _densityPreset.SelectedIndex = index;
        }
        finally { _refreshingShape = false; }
    }

    private void ApplyShapeTexts()
    {
        string note = Texts.T("theme.studio.unavailable");
        _shapeSlider.ApplyTexts(_studio!.Capabilities.Shape ? null : note);
        _densitySlider.ApplyTexts(_studio.Capabilities.DensityFactor ? null : note);
        _densityLabel.Text = Texts.T("theme.studio.density.label");
        _densityHint.Text = Texts.T("theme.studio.density.hint");
        AutomationProperties.SetName(_densityPreset, _densityLabel.Text);
        _refreshingShape = true;
        try
        {
            _densityPreset.Items.Clear();
            foreach (DensityPreset preset in DensityChoices())
                _densityPreset.Items.Add(Texts.T("theme.studio.density." + preset.ToString().ToLowerInvariant()));
            _densityPreset.SelectedIndex = Array.IndexOf(DensityChoices(), _studioDraft!.Draft.Density);
        }
        finally { _refreshingShape = false; }
    }
}
