using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class SettingsEditor
{
    public const decimal UiTextPercentMin = Config.UiTextPercentMinimum, UiTextPercentMax = Config.UiTextPercentMaximum;
    public const decimal MotionDurationPercentMin = Config.MotionDurationPercentMinimum, MotionDurationPercentMax = Config.MotionDurationPercentMaximum;

    public const decimal ShapePercentMin = PersonalAppearance.ShapePercentMinimum, ShapePercentMax = PersonalAppearance.ShapePercentMaximum;
    public const decimal DensityPercentMin = PersonalAppearance.DensityPercentMinimum, DensityPercentMax = PersonalAppearance.DensityPercentMaximum;

    private decimal? _uiTextPercent, _motionDurationPercent, _shapePercent, _densityPercent;
    private SettingsChoice? _selectedOverlayDepth;

    public decimal? UiTextPercent
    {
        get => _uiTextPercent;
        set => SetField(ref _uiTextPercent, value, nameof(UiTextPercent));
    }

    public decimal? MotionDurationPercent
    {
        get => _motionDurationPercent;
        set => SetField(ref _motionDurationPercent, value, nameof(MotionDurationPercent));
    }

    public decimal? ShapePercent
    {
        get => _shapePercent;
        set => SetField(ref _shapePercent, value, nameof(ShapePercent));
    }

    public decimal? DensityPercent
    {
        get => _densityPercent;
        set => SetField(ref _densityPercent, value, nameof(DensityPercent));
    }

    public string ShapePercentLabel => Texts.T("settings.designTokens.shape");
    public string ShapePercentHint => Texts.T("settings.designTokens.shapeHint", PersonalAppearance.ShapePercentDefault, ShapePercentMin, ShapePercentMax);
    public string ShapePercentHelp => FieldHelp(nameof(ShapePercentInput), ShapePercentHint);
    public string DensityPercentLabel => Texts.T("settings.designTokens.density");
    public string DensityPercentHint => Texts.T("settings.designTokens.densityHint", PersonalAppearance.DensityPercentDefault, DensityPercentMin, DensityPercentMax);
    public string DensityPercentHelp => FieldHelp(nameof(DensityPercentInput), DensityPercentHint);

    public SettingsChoice? SelectedOverlayDepth
    {
        get => _selectedOverlayDepth;
        set => SetField(ref _selectedOverlayDepth, value, nameof(SelectedOverlayDepth));
    }

    public IReadOnlyList<SettingsChoice> OverlayDepthChoices { get; private set; } = [];
    public string UiTextPercentLabel => Texts.T("settings.designTokens.uiText");
    public string MotionDurationPercentLabel => Texts.T("settings.designTokens.motion");
    public string OverlayDepthLabel => Texts.T("settings.designTokens.depth");
    public string OverlayDepthHint => Texts.T("settings.designTokens.depthHint");
    public string UiTextPercentHint => Texts.T("settings.designTokens.uiTextHint", Config.UiTextPercentDefault,
        Config.UiTextPercentMinimum, Config.UiTextPercentMaximum);
    public string MotionDurationPercentHint => Texts.T("settings.designTokens.motionHint", Config.MotionDurationPercentDefault,
        Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum, DesignTokenBounds.MotionMaxDurationMs);
    public string UiTextPercentHelp => FieldHelp(nameof(UiTextPercentInput), UiTextPercentHint);
    public string MotionDurationPercentHelp => FieldHelp(nameof(MotionDurationPercentInput), MotionDurationPercentHint);

    private void LoadDesignTokenDraft(Config config)
    {
        UiTextPercent = config.UiTextPercent;
        MotionDurationPercent = config.MotionDurationPercent;
        ShapePercent = config.PersonalAppearance.ShapePercent ?? PersonalAppearance.ShapePercentDefault;
        DensityPercent = config.PersonalAppearance.DensityPercent ?? PersonalAppearance.DensityPercentDefault;
        ResetNumber(ShapePercentInput, config.PersonalAppearance.ShapePercent ?? PersonalAppearance.ShapePercentDefault);
        ResetNumber(DensityPercentInput, config.PersonalAppearance.DensityPercent ?? PersonalAppearance.DensityPercentDefault);
        ResetNumber(UiTextPercentInput, config.UiTextPercent);
        ResetNumber(MotionDurationPercentInput, config.MotionDurationPercent);
        string depth = config.OverlayDepth.ToString(CultureInfo.InvariantCulture);
        if (OverlayDepthChoices.Count == 0) RefreshDesignTokenLabels(depth);
        else SelectedOverlayDepth = Choice(OverlayDepthChoices, depth);
    }

    private void RefreshDesignTokenLabels(string? depth = null)
    {
        depth ??= SelectedOverlayDepth?.Value;
        OverlayDepthChoices =
        [
            new(Config.OverlayDepthMinimum.ToString(CultureInfo.InvariantCulture), Texts.T("settings.designTokens.depthOff")),
            new(((int)ElevationProfile.Subtle).ToString(CultureInfo.InvariantCulture), Texts.T("settings.designTokens.depthSubtle")),
            new(Config.OverlayDepthDefault.ToString(CultureInfo.InvariantCulture), Texts.T("settings.designTokens.depthStandard"))
        ];
        Raise([nameof(OverlayDepthChoices), nameof(UiTextPercentLabel), nameof(MotionDurationPercentLabel),
            nameof(OverlayDepthLabel), nameof(OverlayDepthHint), nameof(UiTextPercentHint), nameof(MotionDurationPercentHint),
            nameof(UiTextPercentHelp), nameof(MotionDurationPercentHelp),
            nameof(ShapePercentLabel), nameof(ShapePercentHint), nameof(ShapePercentHelp),
            nameof(DensityPercentLabel), nameof(DensityPercentHint), nameof(DensityPercentHelp)]);
        SelectedOverlayDepth = Choice(OverlayDepthChoices, depth ?? Config.OverlayDepthDefault.ToString(CultureInfo.InvariantCulture));
    }

    private void SaveDesignTokenDraft(Config candidate)
    {
        candidate.UiTextPercent = GetInteger(UiTextPercent, UiTextPercentLabel, Config.UiTextPercentMinimum, Config.UiTextPercentMaximum);
        candidate.MotionDurationPercent = GetInteger(MotionDurationPercent, MotionDurationPercentLabel,
            Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum);
        int shape = GetInteger(ShapePercent, ShapePercentLabel, PersonalAppearance.ShapePercentMinimum, PersonalAppearance.ShapePercentMaximum);
        int density = GetInteger(DensityPercent, DensityPercentLabel, PersonalAppearance.DensityPercentMinimum, PersonalAppearance.DensityPercentMaximum);
        candidate.PersonalAppearance = candidate.PersonalAppearance with
        {
            ShapePercent = AppearanceOverride(shape, candidate.PersonalAppearance.ShapePercent, PersonalAppearance.ShapePercentDefault),
            DensityPercent = AppearanceOverride(density, candidate.PersonalAppearance.DensityPercent, PersonalAppearance.DensityPercentDefault)
        };
        if (int.TryParse(SelectedOverlayDepth?.Value, CultureInfo.InvariantCulture, out int depth))
            candidate.OverlayDepth = depth;
    }

    // Keep an explicit default written by another settings surface when this editor did not change it.
    private static int? AppearanceOverride(int draft, int? saved, int defaultValue) =>
        draft == (saved ?? defaultValue) ? saved : draft == defaultValue ? null : draft;

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> DesignTokenNumericFields()
    {
        yield return (ShapePercentInput, ShapePercent, ShapePercentLabel, "%", ShapePercentMin, ShapePercentMax, true);
        yield return (DensityPercentInput, DensityPercent, DensityPercentLabel, "%", DensityPercentMin, DensityPercentMax, true);
        yield return (UiTextPercentInput, UiTextPercent, UiTextPercentLabel, "%", Config.UiTextPercentMinimum, Config.UiTextPercentMaximum, true);
        yield return (MotionDurationPercentInput, MotionDurationPercent, MotionDurationPercentLabel, "%",
            Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum, true);
    }
}
