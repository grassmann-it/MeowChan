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

    private decimal? _uiTextPercent, _motionDurationPercent;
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
            nameof(UiTextPercentHelp), nameof(MotionDurationPercentHelp)]);
        SelectedOverlayDepth = Choice(OverlayDepthChoices, depth ?? Config.OverlayDepthDefault.ToString(CultureInfo.InvariantCulture));
    }

    private void SaveDesignTokenDraft(Config candidate)
    {
        candidate.UiTextPercent = GetInteger(UiTextPercent, UiTextPercentLabel, Config.UiTextPercentMinimum, Config.UiTextPercentMaximum);
        candidate.MotionDurationPercent = GetInteger(MotionDurationPercent, MotionDurationPercentLabel,
            Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum);
        if (int.TryParse(SelectedOverlayDepth?.Value, CultureInfo.InvariantCulture, out int depth))
            candidate.OverlayDepth = depth;
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> DesignTokenNumericFields()
    {
        yield return (UiTextPercentInput, UiTextPercent, UiTextPercentLabel, "%", Config.UiTextPercentMinimum, Config.UiTextPercentMaximum, true);
        yield return (MotionDurationPercentInput, MotionDurationPercent, MotionDurationPercentLabel, "%",
            Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum, true);
    }
}
