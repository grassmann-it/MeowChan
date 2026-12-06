using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class SettingsEditor
{
    private SettingsChoice? _selectedReaderColorScheme;
    private string? _initialReaderColorScheme;

    public SettingsChoice? SelectedReaderColorScheme
    {
        get => _selectedReaderColorScheme;
        set
        {
            if (_selectedReaderColorScheme == value) return;
            SetField(ref _selectedReaderColorScheme, value, nameof(SelectedReaderColorScheme));
            if (!_refreshingLanguageLabels) RaisePersonalAppearanceResetAvailability();
        }
    }

    public IReadOnlyList<SettingsChoice> ReaderColorSchemeChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string ReaderColorSchemeLabel => Texts.T(ReaderQuickSettings.ColorSchemeLabelKey);
    public string ReaderColorSchemeHint => Texts.T(ReaderQuickSettings.ColorSchemeHintKey);

    private void RefreshReaderColorSchemes(string current)
    {
        ReaderColorSchemeChoices = ReaderQuickSettings.ColorSchemeField.Choices
            .Select(option => new SettingsChoice(option.Value, option.Label)).ToArray();
        Raise([nameof(ReaderColorSchemeChoices), nameof(ReaderColorSchemeLabel), nameof(ReaderColorSchemeHint)]);
        SelectedReaderColorScheme = Choice(ReaderColorSchemeChoices, ReaderPalette.Normalize(current));
    }
}
