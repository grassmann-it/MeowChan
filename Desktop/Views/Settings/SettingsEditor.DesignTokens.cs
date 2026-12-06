using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class SettingsEditor
{
    public const decimal UiTextPercentMin = Config.UiTextPercentMinimum, UiTextPercentMax = Config.UiTextPercentMaximum;
    public const decimal MotionDurationPercentMin = Config.MotionDurationPercentMinimum, MotionDurationPercentMax = Config.MotionDurationPercentMaximum;

    private decimal? _uiTextPercent, _motionDurationPercent;
    private SettingsChoice? _selectedOverlayDepth;
    private PersonalAppearance? _personalAppearanceDraft;
    private PersonalAppearance? _personalAppearanceBaseline;
    private bool _syncingPersonalAppearanceDraft;
    private bool _readingFontSizeEdited;

    private PersonalAppearance PersonalAppearanceDraft => _personalAppearanceDraft ?? PersonalAppearance.Default;
    private PersonalAppearance PersonalAppearanceBaseline => _personalAppearanceBaseline ?? PersonalAppearance.Default;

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
    public string PersonalAppearanceResetLabel => Texts.T("settings.personalAppearance.label");
    public string PersonalAppearanceResetHint => Texts.T("settings.personalAppearance.hint");
    public string PersonalAppearanceResetShapeLabel => Texts.T("settings.personalAppearance.resetShape");
    public string PersonalAppearanceResetDensityLabel => Texts.T("settings.personalAppearance.resetDensity");
    public string PersonalAppearanceResetFontLabel => Texts.T("settings.personalAppearance.resetFont");
    public string PersonalAppearanceResetReaderLabel => Texts.T("settings.personalAppearance.resetReader");
    public bool CanResetPersonalShape => IsEditable && HasPersonalDraftChoice(PersonalAppearanceArea.Shape);
    public bool CanResetPersonalDensity => IsEditable && HasPersonalDraftChoice(PersonalAppearanceArea.Density);
    public bool CanResetPersonalFont => IsEditable && HasPersonalDraftChoice(PersonalAppearanceArea.Font);
    public bool CanResetPersonalReader => IsEditable && HasPersonalDraftChoice(PersonalAppearanceArea.Reader);

    private void LoadDesignTokenDraft(Config config, bool captureBaseline = true)
    {
        if (captureBaseline)
        {
            _personalAppearanceBaseline = config.PersonalAppearance;
            _personalAppearanceDraft = config.PersonalAppearance;
            _readingFontSizeEdited = false;
        }
        UiTextPercent = config.UiTextPercent;
        MotionDurationPercent = config.MotionDurationPercent;
        ResetNumber(UiTextPercentInput, config.UiTextPercent);
        ResetNumber(MotionDurationPercentInput, config.MotionDurationPercent);
        string depth = config.OverlayDepth.ToString(CultureInfo.InvariantCulture);
        if (OverlayDepthChoices.Count == 0) RefreshDesignTokenLabels(depth);
        else SelectedOverlayDepth = Choice(OverlayDepthChoices, depth);
        RaisePersonalAppearanceResetAvailability();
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
            nameof(PersonalAppearanceResetLabel), nameof(PersonalAppearanceResetHint),
            nameof(PersonalAppearanceResetShapeLabel), nameof(PersonalAppearanceResetDensityLabel),
            nameof(PersonalAppearanceResetFontLabel), nameof(PersonalAppearanceResetReaderLabel)]);
        SelectedOverlayDepth = Choice(OverlayDepthChoices, depth ?? Config.OverlayDepthDefault.ToString(CultureInfo.InvariantCulture));
    }

    private void SaveDesignTokenDraft(Config candidate)
    {
        candidate.UiTextPercent = GetInteger(UiTextPercent, UiTextPercentLabel, Config.UiTextPercentMinimum, Config.UiTextPercentMaximum);
        candidate.MotionDurationPercent = GetInteger(MotionDurationPercent, MotionDurationPercentLabel,
            Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum);
        if (int.TryParse(SelectedOverlayDepth?.Value, CultureInfo.InvariantCulture, out int depth))
            candidate.OverlayDepth = depth;
        candidate.PersonalAppearance = PersonalAppearanceDraft;
        candidate.SettingsBaselinePersonalAppearance = PersonalAppearanceBaseline;
    }

    internal bool ResetPersonalAppearanceDraft(PersonalAppearanceArea area)
    {
        Config draft = new()
        {
            PersonalAppearance = PersonalAppearanceDraft,
            CompactDensity = CompactDensity,
            ReadingFontSize = SelectedReadingFontSize?.Value ?? _config.ReadingFontSize,
            ReaderColorScheme = SelectedReaderColorScheme?.Value ?? _config.ReaderColorScheme,
        };
        if (!draft.HasPersonalChoice(area)) return false;
        draft.ResetPersonalAppearance(area);
        _personalAppearanceDraft = draft.PersonalAppearance;
        bool wasSyncing = _syncingPersonalAppearanceDraft;
        _syncingPersonalAppearanceDraft = true;
        try
        {
            if (area == PersonalAppearanceArea.Density)
                CompactDensity = draft.CompactDensity;
            else if (area == PersonalAppearanceArea.Reader)
            {
                SelectedReadingFontSize = Choice(ReadingFontSizeChoices, draft.ReadingFontSize);
                SelectedReaderColorScheme = Choice(ReaderColorSchemeChoices, draft.ReaderColorScheme);
                _readingFontSizeEdited = true;
            }
        }
        finally { _syncingPersonalAppearanceDraft = wasSyncing; }
        _draftRevision++;
        RetireSavedStatus();
        RaisePersonalAppearanceResetAvailability();
        QueueGroupSweep();
        return true;
    }

    private bool HasPersonalDraftChoice(PersonalAppearanceArea area) => area switch
    {
        PersonalAppearanceArea.Shape => PersonalAppearanceDraft.Has(area),
        PersonalAppearanceArea.Density => PersonalAppearanceDraft.Has(area) || CompactDensity,
        PersonalAppearanceArea.Font => PersonalAppearanceDraft.Has(area),
        PersonalAppearanceArea.Reader => PersonalAppearanceDraft.Has(area)
            || !string.Equals(SelectedReadingFontSize?.Value ?? _config?.ReadingFontSize ?? ThemeCustomization.DefaultReadingFontSize,
                ThemeCustomization.DefaultReadingFontSize, StringComparison.Ordinal)
            || !string.Equals(ReaderPalette.Normalize(SelectedReaderColorScheme?.Value ?? _config?.ReaderColorScheme),
                ReaderPalette.AppTheme, StringComparison.Ordinal),
        _ => false
    };

    private void OnResetPersonalShapeClick(object? sender, RoutedEventArgs e) => ResetPersonalAreaFromButton(PersonalAppearanceArea.Shape);
    private void OnResetPersonalDensityClick(object? sender, RoutedEventArgs e) => ResetPersonalAreaFromButton(PersonalAppearanceArea.Density);
    private void OnResetPersonalFontClick(object? sender, RoutedEventArgs e) => ResetPersonalAreaFromButton(PersonalAppearanceArea.Font);
    private void OnResetPersonalReaderClick(object? sender, RoutedEventArgs e) => ResetPersonalAreaFromButton(PersonalAppearanceArea.Reader);

    private void ResetPersonalAreaFromButton(PersonalAppearanceArea area)
    {
        if (_isClosed || !IsEditable) return;
        if (ResetPersonalAppearanceDraft(area)) ShowDraftResetStatus();
    }

    private void OnCompactDensityDraftEdited()
    {
        if (PersonalAppearanceDraft.DensityPercent != null)
            _personalAppearanceDraft = PersonalAppearanceDraft with { DensityPercent = null };
        RaisePersonalAppearanceResetAvailability();
    }

    private void OnReadingFontSizeDraftEdited()
    {
        _readingFontSizeEdited = true;
        if (PersonalAppearanceDraft.ReaderFontDip != null)
            _personalAppearanceDraft = PersonalAppearanceDraft with { ReaderFontDip = null };
        RaisePersonalAppearanceResetAvailability();
    }

    private void SyncConfirmedPersonalReaderFontDip(int? readerFontDip)
    {
        _personalAppearanceDraft = PersonalAppearanceDraft with { ReaderFontDip = readerFontDip };
        _personalAppearanceBaseline = PersonalAppearanceBaseline with { ReaderFontDip = readerFontDip };
    }

    private void ResetReadingFontSizeRowDraft(Config defaults)
    {
        if (PersonalAppearanceDraft.ReaderFontDip != null)
            _personalAppearanceDraft = PersonalAppearanceDraft with { ReaderFontDip = null };
        _readingFontSizeEdited = true;
        SetReadingFontSizeChoiceWithoutDraftEdit(Choice(ReadingFontSizeChoices, defaults.ReadingFontSize) ?? SelectedReadingFontSize);
        _draftRevision++;
        RetireSavedStatus();
        RaisePersonalAppearanceResetAvailability();
        QueueGroupSweep();
    }

    private void SetReadingFontSizeChoiceWithoutDraftEdit(SettingsChoice? choice)
    {
        bool wasSyncing = _syncingPersonalAppearanceDraft;
        _syncingPersonalAppearanceDraft = true;
        try { SelectedReadingFontSize = choice; }
        finally { _syncingPersonalAppearanceDraft = wasSyncing; }
    }

    private void SetCompactDensityWithoutDraftEdit(bool value)
    {
        bool wasSyncing = _syncingPersonalAppearanceDraft;
        _syncingPersonalAppearanceDraft = true;
        try { CompactDensity = value; }
        finally { _syncingPersonalAppearanceDraft = wasSyncing; }
    }

    private void RaisePersonalAppearanceResetAvailability() => Raise(
    [
        nameof(CanResetPersonalShape), nameof(CanResetPersonalDensity),
        nameof(CanResetPersonalFont), nameof(CanResetPersonalReader)
    ]);

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> DesignTokenNumericFields()
    {
        yield return (UiTextPercentInput, UiTextPercent, UiTextPercentLabel, "%", Config.UiTextPercentMinimum, Config.UiTextPercentMaximum, true);
        yield return (MotionDurationPercentInput, MotionDurationPercent, MotionDurationPercentLabel, "%",
            Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum, true);
    }
}
