using System;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Views.Settings;

// Density changes during a drag reach the live window once the control is released.
internal sealed partial class ThemeColorsDialog
{
    private static readonly DensityPreset[] DensityChoices = [DensityPreset.Compact, DensityPreset.Normal];
    private ThemeStudioSlider _shapeSlider = null!, _densitySlider = null!;
    private readonly CheckBox _shapeInherit = new() { Name = "ThemeStudioShapeInherit" };
    private readonly CheckBox _densityInherit = new() { Name = "ThemeStudioDensityFactorInherit" };
    private readonly TextBlock _densityLabel = new(), _densityHint = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" } };
    private readonly ComboBox _densityPreset = new() { Name = "ThemeStudioDensityPreset" };
    private bool _refreshingShape;

    internal ThemeStudioSlider ShapeSlider => _shapeSlider;
    internal ThemeStudioSlider DensitySlider => _densitySlider;
    internal ComboBox DensityPresetBox => _densityPreset;
    internal CheckBox ShapeInheritBox => _shapeInherit;
    internal CheckBox DensityInheritBox => _densityInherit;

    private void AddShapeTab()
    {
        _shapeSlider = new ThemeStudioSlider("ThemeStudioShape", "theme.studio.shape.label", "theme.studio.shape.hint",
            ThemeStudioDimensions.ShapeMinimum, ThemeStudioDimensions.ShapeMaximum, ThemeStudioDimensions.ShapeDefault);
        _densitySlider = new ThemeStudioSlider("ThemeStudioDensityFactor", "theme.studio.densityFactor.label", "theme.studio.densityFactor.hint",
            ThemeStudioDimensions.DensityMinimum, ThemeStudioDimensions.DensityMaximum, ThemeStudioDimensions.DensityDefault);
        _shapeSlider.ValueChanged += value => { if (!_refreshingShape) _studioDraft!.Edit(d => d with { ShapePercent = value }, ThemeChangeKind.Structural); };
        _densitySlider.ValueChanged += value => { if (!_refreshingShape) _studioDraft!.Edit(d => d with { DensityPercent = value }, ThemeChangeKind.Density); };
        _shapeInherit.IsCheckedChanged += (_, _) =>
        {
            if (!_refreshingShape)
                _studioDraft!.Edit(d => d with { ShapePercent = _shapeInherit.IsChecked == true ? null : _shapeSlider.Value }, ThemeChangeKind.Structural);
        };
        _densityInherit.IsCheckedChanged += (_, _) =>
        {
            if (!_refreshingShape)
                _studioDraft!.Edit(d => d with { DensityPercent = _densityInherit.IsChecked == true ? null : _densitySlider.Value }, ThemeChangeKind.Density);
        };
        _densitySlider.DragStarted += () => _studioTrial?.BeginDrag();
        _densitySlider.DragCompleted += () => _studioTrial?.EndDrag();
        _densityPreset.SelectionChanged += (_, _) =>
        {
            if (_refreshingShape || _densityPreset.SelectedIndex < 0) return;
            DensityPreset preset = DensityChoices[_densityPreset.SelectedIndex];
            // The preset selects the base row height. An explicit factor still scales it and takes precedence for spacing.
            _studioDraft!.Edit(d => d with { Density = preset }, ThemeChangeKind.Density);
        };
        AutomationProperties.SetLabeledBy(_densityPreset, _densityLabel);
        AddStudioTab("shape", "theme.studio.tab.shape",
            StudioPageOf("ThemeStudioShapePage", WithInheritance(_shapeSlider, _shapeInherit),
                StudioChoiceRow(_densityLabel, _densityPreset, _densityHint), WithInheritance(_densitySlider, _densityInherit)),
            RefreshShapeTab, ApplyShapeTexts);
    }

    private static StackPanel WithInheritance(ThemeStudioSlider slider, CheckBox inherit) =>
        new() { Spacing = WorkspaceMetrics.Space4, Children = { slider, inherit } };

    private void RefreshShapeTab()
    {
        _refreshingShape = true;
        try
        {
            ThemeStudioDimensions draft = _studioDraft!.Draft;
            _shapeInherit.IsEnabled = _studio!.Capabilities.Shape;
            _densityInherit.IsEnabled = _studio.Capabilities.DensityFactor;
            _shapeInherit.IsChecked = draft.ShapePercent == null;
            _densityInherit.IsChecked = draft.DensityPercent == null;
            _shapeSlider.Value = draft.ShapePercent ?? ThemeStudioDimensions.ShapeDefault;
            _densitySlider.Value = draft.DensityPercent ?? ThemeStudioDimensions.DensityDefault;
            _shapeSlider.Enabled = _shapeInherit.IsEnabled && draft.ShapePercent != null;
            _densitySlider.Enabled = _densityInherit.IsEnabled && draft.DensityPercent != null;
            _densityPreset.SelectedIndex = Array.IndexOf(DensityChoices, draft.Density);
        }
        finally { _refreshingShape = false; }
    }

    private void ApplyShapeTexts()
    {
        string note = Texts.T("theme.studio.unavailable");
        string inherit = Texts.T("theme.studio.inherit");
        _shapeSlider.ApplyTexts(_studio!.Capabilities.Shape ? null : note);
        _densitySlider.ApplyTexts(_studio.Capabilities.DensityFactor ? null : note);
        _shapeInherit.Content = inherit;
        _densityInherit.Content = inherit;
        AutomationProperties.SetName(_shapeInherit, Texts.T("theme.studio.shape.label") + " (" + inherit + ")");
        AutomationProperties.SetName(_densityInherit, Texts.T("theme.studio.densityFactor.label") + " (" + inherit + ")");
        _densityLabel.Text = Texts.T("theme.studio.density.label");
        _densityHint.Text = Texts.T("theme.studio.density.hint");
        AutomationProperties.SetName(_densityPreset, _densityLabel.Text);
        _refreshingShape = true;
        try
        {
            _densityPreset.Items.Clear();
            _densityPreset.Items.Add(Texts.T("theme.studio.density.compact"));
            _densityPreset.Items.Add(inherit);
            _densityPreset.SelectedIndex = Array.IndexOf(DensityChoices, _studioDraft!.Draft.Density);
        }
        finally { _refreshingShape = false; }
    }
}
