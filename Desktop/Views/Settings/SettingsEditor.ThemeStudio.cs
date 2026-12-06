using System;
using System.Threading.Tasks;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan;

// TS-40: the studio's side of the settings window: the live apply of the non-colour values (the trial and its rollback share one path) and their commit.
public partial class SettingsEditor
{
    // The personal layer the studio last put on the window; the document trial of a named theme re-applies colours with it instead of the profile's.
    private PersonalDesignOverrides? _trialPersonal;

    private ThemeStudioHost CreateStudioHost() => new(ThemeStudioDimensions.From(_config), new ThemeStudioCapabilities(),
        ApplyTrialDimensions, CommitStudioDimensionsAsync);

    private void ApplyTrialDimensions(ThemeStudioDimensions dimensions)
    {
        PersonalDesignOverrides personal = dimensions.ToPersonal();
        _trialPersonal = personal;
        MotionPolicy.WhileThemeChanges(() => ThemeRuntime.ApplyPersonal(personal));
        ThemeStudioLive.PublishReaderScheme(dimensions.ReaderScheme);
    }

    private async Task CommitStudioDimensionsAsync(ThemeStudioDimensions dimensions)
    {
        EnsureThemeCanBeSaved();
        IsBusy = true;
        try
        {
            await ThemeColorsCommit.CommitDimensionsAsync(_config, dimensions, _applySettings, _applySettingsPublishesConfig);
            if (!_isClosed && _applySettings == null) ThemeRuntime.TryApplyConfiguration(_config, out _);
            _trialPersonal = null;
            if (!_isClosed) SyncStudioDraftsFromConfig();
            ClearThemeError();
        }
        finally { IsBusy = false; }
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
