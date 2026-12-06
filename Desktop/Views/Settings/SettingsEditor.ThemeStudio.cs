using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan;

// TS-40: the live apply and rollback of the studio's non-colour values and their synchronization with the settings draft.
public partial class SettingsEditor
{
    // The personal layer the studio last put on the window; the document trial of a named theme re-applies colours with it instead of the profile's.
    private PersonalDesignOverrides? _trialPersonal;

    private ThemeStudioHost CreateStudioHost() => new(ThemeStudioDimensions.From(_config), new ThemeStudioCapabilities(),
        ApplyTrialDimensions);

    private void ApplyTrialDimensions(ThemeStudioDimensions dimensions)
    {
        PersonalDesignOverrides personal = dimensions.ToPersonal();
        _trialPersonal = personal;
        MotionPolicy.WhileThemeChanges(() => ThemeRuntime.ApplyPersonal(personal));
        ThemeStudioLive.PublishReaderScheme(dimensions.ReaderScheme);
    }

    /// <summary>The studio saved these values straight into the profile: the settings window's own fields show them and count them as saved.</summary>
    private void SyncStudioDraftsFromConfig()
    {
        _initialCompactDensity = _config.CompactDensity;
        CompactDensity = _config.CompactDensity;
        LoadDesignTokenDraft(_config);
        _initialReaderColorScheme = _config.ReaderColorScheme;
        RefreshReaderColorSchemes(_config.ReaderColorScheme);
    }
}
