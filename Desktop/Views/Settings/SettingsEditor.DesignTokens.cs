using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class SettingsEditor
{
    public const decimal UiTextPercentMin = Config.UiTextPercentMinimum, UiTextPercentMax = Config.UiTextPercentMaximum;
    public const decimal SettingsContentMaxWidthMin = Config.SettingsContentMaxWidthMinimum, SettingsContentMaxWidthMax = Config.SettingsContentMaxWidthMaximum;
    public const decimal MotionDurationPercentMin = Config.MotionDurationPercentMinimum, MotionDurationPercentMax = Config.MotionDurationPercentMaximum;

    public const decimal ShapePercentMin = PersonalAppearance.ShapePercentMinimum, ShapePercentMax = PersonalAppearance.ShapePercentMaximum;
    public const decimal DensityPercentMin = PersonalAppearance.DensityPercentMinimum, DensityPercentMax = PersonalAppearance.DensityPercentMaximum;

    private decimal? _uiTextPercent, _motionDurationPercent, _shapePercent, _densityPercent;
    private decimal? _settingsContentMaxWidth;
    public decimal? SettingsContentMaxWidth
    {
        get => _settingsContentMaxWidth;
        set => SetField(ref _settingsContentMaxWidth, value, nameof(SettingsContentMaxWidth));
    }

    public string SettingsContentMaxWidthLabel => Texts.T("settings.designTokens.settingsWidth");
    public string SettingsContentMaxWidthHint => DefaultAndRange(Config.SettingsContentMaxWidthDefault, SettingsContentMaxWidthMin, SettingsContentMaxWidthMax);
    public string SettingsContentMaxWidthHelp => FieldHelp(nameof(SettingsContentMaxWidthInput), SettingsContentMaxWidthHint);

    private SettingsChoice? _selectedOverlayDepth, _selectedMotionEasing;
    private bool _motionFeedback = true, _motionSurfaces = true, _motionContent = true;

    public SettingsChoice? SelectedMotionEasing
    {
        get => _selectedMotionEasing;
        set => SetField(ref _selectedMotionEasing, value, nameof(SelectedMotionEasing));
    }

    public IReadOnlyList<SettingsChoice> MotionEasingChoices { get; private set; } = [];

    public bool MotionFeedback
    {
        get => _motionFeedback;
        set => SetField(ref _motionFeedback, value, nameof(MotionFeedback));
    }

    public bool MotionSurfaces
    {
        get => _motionSurfaces;
        set => SetField(ref _motionSurfaces, value, nameof(MotionSurfaces));
    }

    public bool MotionContent
    {
        get => _motionContent;
        set => SetField(ref _motionContent, value, nameof(MotionContent));
    }

    public string MotionEasingLabel => Texts.T("settings.motion.easing");
    public string MotionEasingHint => Texts.T("settings.motion.easingHint");
    public string MotionFeedbackLabel => Texts.T("settings.motion.feedback");
    public string MotionFeedbackHint => Texts.T("settings.motion.feedbackHint");
    public string MotionSurfacesLabel => Texts.T("settings.motion.surfaces");
    public string MotionSurfacesHint => Texts.T("settings.motion.surfacesHint");
    public string MotionContentLabel => Texts.T("settings.motion.content");
    public string MotionContentHint => Texts.T("settings.motion.contentHint");
    public string MotionCategoriesHint => Texts.T("settings.motion.categoriesHint");
    private PersonalAppearance? _personalAppearanceDraft;
    private PersonalAppearance? _personalAppearanceBaseline;
    private bool _syncingPersonalAppearanceDraft;
    private bool _readingFontSizeEdited;
    private string? _importedReadingFontSize;

    private PersonalAppearance PersonalAppearanceDraft => _personalAppearanceDraft ?? PersonalAppearance.Default;
    private PersonalAppearance PersonalAppearanceBaseline => _personalAppearanceBaseline ?? PersonalAppearance.Default;
    private string? PendingImportedReadingFontSize => _readingFontSizeEdited ? null : _importedReadingFontSize;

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
            _importedReadingFontSize = null;
            // Synchronize the selection before RefreshChoices replaces the bound items.
            // A custom DIP size has no preset to carry over from the previous draft.
            SetReadingFontSizeChoiceWithoutDraftEdit(Choice(ReadingFontSizeChoices, config.EffectiveReadingFontSizeChoice));
        }
        UiTextPercent = config.UiTextPercent;
        SettingsContentMaxWidth = config.SettingsContentMaxWidth;
        MotionDurationPercent = config.MotionDurationPercent;
        SetShapePercentDraft(config.PersonalAppearance.ShapePercent ?? PersonalAppearance.ShapePercentDefault);
        SetDensityPercentDraft(config.PersonalAppearance.DensityPercent ?? PersonalAppearance.DensityPercentDefault);
        ResetNumber(UiTextPercentInput, config.UiTextPercent);
        ResetNumber(SettingsContentMaxWidthInput, config.SettingsContentMaxWidth);
        ResetNumber(MotionDurationPercentInput, config.MotionDurationPercent);
        MotionFeedback = config.MotionCategories.Feedback;
        MotionSurfaces = config.MotionCategories.Surfaces;
        MotionContent = config.MotionCategories.Content;
        string easing = config.MotionEasing;
        string depth = config.OverlayDepth.ToString(CultureInfo.InvariantCulture);
        if (MotionEasingChoices.Count == 0) RefreshDesignTokenLabels(depth, easing);
        else SelectedMotionEasing = Choice(MotionEasingChoices, easing);
        if (OverlayDepthChoices.Count == 0) RefreshDesignTokenLabels(depth);
        else SelectedOverlayDepth = Choice(OverlayDepthChoices, depth);
        RaisePersonalAppearanceResetAvailability();
    }

    private void RefreshDesignTokenLabels(string? depth = null, string? easing = null)
    {
        depth ??= SelectedOverlayDepth?.Value;
        easing ??= SelectedMotionEasing?.Value;
        MotionEasingChoices =
        [
            new(Config.MotionEasingTheme, Texts.T("settings.motion.easingTheme")),
            new(MotionEasingCurve.Standard.Name, Texts.T("settings.motion.easingStandard")),
            new(MotionEasingCurve.CubicOut.Name, Texts.T("settings.motion.easingCubicOut")),
            new(MotionEasingCurve.Linear.Name, Texts.T("settings.motion.easingLinear"))
        ];
        Raise([nameof(MotionEasingChoices), nameof(MotionEasingLabel), nameof(MotionEasingHint), nameof(MotionFeedbackLabel),
            nameof(MotionFeedbackHint), nameof(MotionSurfacesLabel), nameof(MotionSurfacesHint), nameof(MotionContentLabel),
            nameof(MotionContentHint), nameof(MotionCategoriesHint)]);
        SelectedMotionEasing = Choice(MotionEasingChoices, easing ?? Config.MotionEasingTheme);
        OverlayDepthChoices =
        [
            new(Config.OverlayDepthMinimum.ToString(CultureInfo.InvariantCulture), Texts.T("settings.designTokens.depthOff")),
            new(((int)ElevationProfile.Subtle).ToString(CultureInfo.InvariantCulture), Texts.T("settings.designTokens.depthSubtle")),
            new(Config.OverlayDepthDefault.ToString(CultureInfo.InvariantCulture), Texts.T("settings.designTokens.depthStandard"))
        ];
        Raise([nameof(OverlayDepthChoices), nameof(UiTextPercentLabel), nameof(MotionDurationPercentLabel),
            nameof(SettingsContentMaxWidthLabel), nameof(SettingsContentMaxWidthHint), nameof(SettingsContentMaxWidthHelp),
            nameof(OverlayDepthLabel), nameof(OverlayDepthHint), nameof(UiTextPercentHint), nameof(MotionDurationPercentHint),
            nameof(UiTextPercentHelp), nameof(MotionDurationPercentHelp),
            nameof(PersonalAppearanceResetLabel), nameof(PersonalAppearanceResetHint),
            nameof(PersonalAppearanceResetShapeLabel), nameof(PersonalAppearanceResetDensityLabel),
            nameof(PersonalAppearanceResetFontLabel), nameof(PersonalAppearanceResetReaderLabel),
            nameof(ShapePercentLabel), nameof(ShapePercentHint), nameof(ShapePercentHelp),
            nameof(DensityPercentLabel), nameof(DensityPercentHint), nameof(DensityPercentHelp)]);
        SelectedOverlayDepth = Choice(OverlayDepthChoices, depth ?? Config.OverlayDepthDefault.ToString(CultureInfo.InvariantCulture));
    }

    private void SaveDesignTokenDraft(Config candidate)
    {
        candidate.UiTextPercent = GetInteger(UiTextPercent, UiTextPercentLabel, Config.UiTextPercentMinimum, Config.UiTextPercentMaximum);
        candidate.SettingsContentMaxWidth = GetInteger(SettingsContentMaxWidth, SettingsContentMaxWidthLabel, Config.SettingsContentMaxWidthMinimum, Config.SettingsContentMaxWidthMaximum);
        candidate.MotionDurationPercent = GetInteger(MotionDurationPercent, MotionDurationPercentLabel,
            Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum);
        int shape = GetInteger(ReadAppearanceNumber(ShapePercentInput), ShapePercentLabel, PersonalAppearance.ShapePercentMinimum, PersonalAppearance.ShapePercentMaximum);
        int density = GetInteger(ReadAppearanceNumber(DensityPercentInput), DensityPercentLabel, PersonalAppearance.DensityPercentMinimum, PersonalAppearance.DensityPercentMaximum);
        candidate.PersonalAppearance = WithFontPickerDraft(PersonalAppearanceDraft with
        {
            ShapePercent = AppearanceOverride(shape, PersonalAppearanceDraft.ShapePercent, PersonalAppearance.ShapePercentDefault),
            DensityPercent = AppearanceOverride(density, PersonalAppearanceDraft.DensityPercent, PersonalAppearance.DensityPercentDefault)
        });
        candidate.MotionEasing = SelectedMotionEasing?.Value ?? candidate.MotionEasing;
        candidate.MotionCategories = new MotionCategorySwitches(MotionFeedback, MotionSurfaces, MotionContent);
        if (int.TryParse(SelectedOverlayDepth?.Value, CultureInfo.InvariantCulture, out int depth))
            candidate.OverlayDepth = depth;
        candidate.SettingsBaselinePersonalAppearance = PersonalAppearanceBaseline;
    }

    internal bool ResetPersonalAppearanceDraft(PersonalAppearanceArea area)
    {
        if (!HasPersonalDraftChoice(area)) return false;
        Config draft = new()
        {
            PersonalAppearance = PersonalAppearanceDraft,
            CompactDensity = CompactDensity,
            ReadingFontSize = PendingImportedReadingFontSize ?? SelectedReadingFontSize?.Value ?? _config.ReadingFontSize,
            ReaderColorScheme = SelectedReaderColorScheme?.Value ?? _config.ReaderColorScheme,
        };
        draft.ResetPersonalAppearance(area);
        _personalAppearanceDraft = draft.PersonalAppearance;
        bool wasSyncing = _syncingPersonalAppearanceDraft;
        _syncingPersonalAppearanceDraft = true;
        try
        {
            if (area == PersonalAppearanceArea.Shape)
                ResetShapePercentDraft();
            else if (area == PersonalAppearanceArea.Density)
            {
                CompactDensity = draft.CompactDensity;
                ResetDensityPercentDraft();
            }
            else if (area == PersonalAppearanceArea.Font)
                ResetFontPickerDraft();
            else if (area == PersonalAppearanceArea.Reader)
            {
                SelectedReadingFontSize = Choice(ReadingFontSizeChoices, draft.ReadingFontSize);
                SelectedReaderColorScheme = Choice(ReaderColorSchemeChoices, draft.ReaderColorScheme);
                _readingFontSizeEdited = true;
                LoadReaderTypographyDraft(draft);
                ClearResetNumberError(ReaderFontDipInput);
                ClearResetNumberError(ReaderLineHeightPercentInput);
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
        PersonalAppearanceArea.Shape => PersonalAppearanceDraft.Has(area)
            || ReadAppearanceNumber(ShapePercentInput) != PersonalAppearance.ShapePercentDefault,
        PersonalAppearanceArea.Density => PersonalAppearanceDraft.Has(area) || CompactDensity
            || ReadAppearanceNumber(DensityPercentInput) != PersonalAppearance.DensityPercentDefault,
        PersonalAppearanceArea.Font => WithFontPickerDraft(PersonalAppearanceDraft).Has(area),
        PersonalAppearanceArea.Reader => PersonalAppearanceDraft.Has(area)
            || ReadAppearanceNumber(ReaderFontDipInput) != PersonalAppearance.ReaderFontDipDefault
            || ReadAppearanceNumber(ReaderLineHeightPercentInput) != PersonalAppearance.ReaderLineHeightPercentDefault
            || !string.Equals(PendingImportedReadingFontSize ?? SelectedReadingFontSize?.Value ?? _config?.ReadingFontSize ?? ThemeCustomization.DefaultReadingFontSize,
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
        ResetDensityPercentDraft();
        RaisePersonalAppearanceResetAvailability();
    }

    private void ResetShapePercentDraft()
    {
        _personalAppearanceDraft = PersonalAppearanceDraft.Reset(PersonalAppearanceArea.Shape);
        SetShapePercentDraft(PersonalAppearance.ShapePercentDefault);
        ClearResetNumberError(ShapePercentInput);
        Raise([nameof(CanResetPersonalShape)]);
    }

    private void ResetDensityPercentDraft()
    {
        _personalAppearanceDraft = PersonalAppearanceDraft.Reset(PersonalAppearanceArea.Density);
        SetDensityPercentDraft(PersonalAppearance.DensityPercentDefault);
        ClearResetNumberError(DensityPercentInput);
        Raise([nameof(CanResetPersonalDensity)]);
    }

    private void SetShapePercentDraft(int value)
    {
        ShapePercent = value;
        ResetNumber(ShapePercentInput, value);
    }

    private void SetDensityPercentDraft(int value)
    {
        DensityPercent = value;
        ResetNumber(DensityPercentInput, value);
    }

    private static decimal? ReadAppearanceNumber(NumericUpDown input) =>
        decimal.TryParse(input.Text, input.ParsingNumberStyle, input.NumberFormat, out decimal value) ? value : null;

    private void InitializePersonalAppearanceInputs()
    {
        foreach (NumericUpDown input in new NumericUpDown[] { ShapePercentInput, DensityPercentInput, ReaderFontDipInput, ReaderLineHeightPercentInput })
        {
            input.PropertyChanged += (_, e) =>
            {
                if (e.Property == NumericUpDown.TextProperty)
                {
                    RaisePersonalAppearanceResetAvailability();
                    QueueGroupSweep();
                }
            };
        }
    }

    private void OnReadingFontSizeDraftEdited(string choice)
    {
        _readingFontSizeEdited = true;
        if (PersonalAppearanceDraft.ReaderFontDip != null)
            _personalAppearanceDraft = PersonalAppearanceDraft with { ReaderFontDip = null };
        SetReaderFontDip((int)ThemeCustomization.EffectiveReaderFontDip(choice, null));
        ClearResetNumberError(ReaderFontDipInput);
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
        SetReaderFontDip((int)defaults.EffectiveReaderFontDip);
        ClearResetNumberError(ReaderFontDipInput);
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

    // Keep an explicit default written by another settings surface when this editor did not change it.
    private static int? AppearanceOverride(int draft, int? saved, int defaultValue) =>
        draft == (saved ?? defaultValue) ? saved : draft == defaultValue ? null : draft;

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> DesignTokenNumericFields()
    {
        yield return (ShapePercentInput, ShapePercent, ShapePercentLabel, "%", ShapePercentMin, ShapePercentMax, true);
        yield return (DensityPercentInput, DensityPercent, DensityPercentLabel, "%", DensityPercentMin, DensityPercentMax, true);
        yield return (UiTextPercentInput, UiTextPercent, UiTextPercentLabel, "%", Config.UiTextPercentMinimum, Config.UiTextPercentMaximum, true);
        yield return (SettingsContentMaxWidthInput, SettingsContentMaxWidth, SettingsContentMaxWidthLabel, string.Empty, Config.SettingsContentMaxWidthMinimum, Config.SettingsContentMaxWidthMaximum, true);
        yield return (MotionDurationPercentInput, MotionDurationPercent, MotionDurationPercentLabel, "%",
            Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum, true);
    }
}
