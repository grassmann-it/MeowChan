using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class SettingsEditor
{
    private SettingsChoice? _selectedReaderColorScheme;

    public SettingsChoice? SelectedReaderColorScheme
    {
        get => _selectedReaderColorScheme;
        set => SetField(ref _selectedReaderColorScheme, value, nameof(SelectedReaderColorScheme));
    }

    public IReadOnlyList<SettingsChoice> ReaderColorSchemeChoices { get; private set; } = Array.Empty<SettingsChoice>();
    public string ReaderColorSchemeLabel => Texts.T("settings.reader.palette");
    public string ReaderColorSchemeHint => Texts.T("settings.reader.palette.hint");

    private void RefreshReaderColorSchemes(string current)
    {
        ReaderColorSchemeChoices = ReaderPalette.Presets.Select(preset => preset.Name).Prepend(ReaderPalette.AppTheme)
            .Select(name => new SettingsChoice(name, ReaderPalette.Label(name))).ToArray();
        Raise([nameof(ReaderColorSchemeChoices), nameof(ReaderColorSchemeLabel), nameof(ReaderColorSchemeHint)]);
        SelectedReaderColorScheme = Choice(ReaderColorSchemeChoices, ReaderPalette.Normalize(current));
    }
}
