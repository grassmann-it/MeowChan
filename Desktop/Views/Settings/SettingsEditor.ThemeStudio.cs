using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan;

// TS-40: the live apply and rollback of the studio's non-colour values and their synchronization with the settings draft.
public partial class SettingsEditor
{
    // The personal layer the studio last put on the window; the document trial of a named theme re-applies colours with it instead of the profile's.
    private PersonalDesignOverrides? _trialPersonal;

    private ThemeStudioHost CreateStudioHost()
    {
        ThemeStudioDimensions saved = ThemeStudioDimensions.From(_config);
        return new ThemeStudioHost(saved, new ThemeStudioCapabilities(Shape: true, DensityFactor: true),
            dimensions => ApplyTrialDimensions(new ThemeStudioEdit(saved, dimensions)), AssetConfig: _config);
    }

    private void ApplyTrialDimensions(ThemeStudioEdit edit)
    {
        ThemeStudioDimensions saved = ThemeStudioDimensions.From(_config);
        ThemeStudioDimensions dimensions = edit.MergeInto(saved);
        PersonalDesignOverrides savedPersonal = _config.PersonalDesignTokens;
        PersonalDesignOverrides personal = dimensions.ToPersonal(savedPersonal);
        _trialPersonal = personal == savedPersonal ? null : personal;
        MotionPolicy.WhileThemeChanges(() => ThemeRuntime.ApplyPersonal(personal));
        Desktop.MascotStore.SetMode(Config.NormalizeMascotMode(dimensions.Mascot));
        IconRuntime.Apply(_config, dimensions.Icons ?? IconRuntime.UseTheme);
        ThemeStudioLive.PublishReaderScheme(dimensions.ReaderScheme == saved.ReaderScheme ? null : dimensions.ReaderScheme);
    }

    /// <summary>Updates the fields saved by the studio while keeping other edits in Settings.</summary>
    private void SyncStudioDraftsFromConfig(ThemeStudioDimensions before)
    {
        ThemeStudioDimensions saved = ThemeStudioDimensions.From(_config);
        if (saved.ShapePercent != before.ShapePercent)
        {
            _personalAppearanceDraft = PersonalAppearanceDraft with { ShapePercent = saved.ShapePercent };
            _personalAppearanceBaseline = PersonalAppearanceBaseline with { ShapePercent = saved.ShapePercent };
            SetShapePercentDraft(saved.ShapePercent ?? PersonalAppearance.ShapePercentDefault);
            ClearResetNumberError(ShapePercentInput);
        }
        if (saved.DensityPercent != before.DensityPercent)
        {
            _personalAppearanceDraft = PersonalAppearanceDraft with { DensityPercent = saved.DensityPercent };
            _personalAppearanceBaseline = PersonalAppearanceBaseline with { DensityPercent = saved.DensityPercent };
            SetDensityPercentDraft(saved.DensityPercent ?? PersonalAppearance.DensityPercentDefault);
            ClearResetNumberError(DensityPercentInput);
        }
        if (saved.Density != before.Density)
        {
            _initialCompactDensity = _config.CompactDensity;
            SetCompactDensityWithoutDraftEdit(_config.CompactDensity);
        }
        if (saved.UiTextPercent != before.UiTextPercent)
        {
            UiTextPercent = saved.UiTextPercent;
            ResetNumber(UiTextPercentInput, saved.UiTextPercent);
            ClearResetNumberError(UiTextPercentInput);
        }
        if (saved.MotionPercent != before.MotionPercent)
        {
            MotionDurationPercent = saved.MotionPercent;
            ResetNumber(MotionDurationPercentInput, saved.MotionPercent);
            ClearResetNumberError(MotionDurationPercentInput);
        }
        if (saved.OverlayDepth != before.OverlayDepth)
            SelectedOverlayDepth = Choice(OverlayDepthChoices, saved.OverlayDepth.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (saved.ReaderScheme != before.ReaderScheme)
        {
            _initialReaderColorScheme = saved.ReaderScheme;
            RefreshReaderColorSchemes(saved.ReaderScheme);
        }
        if (saved.Mascot != before.Mascot)
        {
            RefreshMascotModeChoices(_config.MascotMode);
            Desktop.MascotStore.SetMode(_config.MascotMode);
        }
        if (saved.Icons != before.Icons) RefreshIconPackChoices(_config.IconPreference);
        RaisePersonalAppearanceResetAvailability();
    }
}
