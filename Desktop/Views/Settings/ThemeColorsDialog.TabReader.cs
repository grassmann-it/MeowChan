using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Views.Settings;

// TS-40, tab "Reader": the reader colour scheme (App theme or one preset). A theme only suggests reader colours while "App theme" is chosen; a preset
// the user chose is never overwritten. The live reader follows through ThemeStudioLive; Cancel puts the saved scheme back.
internal sealed partial class ThemeColorsDialog
{
    private readonly TextBlock _readerLabel = new(), _readerHint = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" } };
    private readonly ComboBox _readerBox = new() { Name = "ThemeStudioReaderScheme" };
    private bool _refreshingReader;

    internal ComboBox ReaderBox => _readerBox;

    private static string[] ReaderSchemes() => [ReaderPalette.AppTheme, .. ReaderPalette.Presets.Select(preset => preset.Name)];

    private void AddReaderTab()
    {
        _readerBox.SelectionChanged += (_, _) =>
        {
            if (_refreshingReader || _readerBox.SelectedIndex < 0) return;
            string scheme = ReaderSchemes()[_readerBox.SelectedIndex];
            _studioDraft!.Edit(d => d with { ReaderScheme = scheme }, ThemeChangeKind.Structural);
        };
        AutomationProperties.SetLabeledBy(_readerBox, _readerLabel);
        AddStudioTab("reader", "theme.studio.tab.reader", StudioPageOf("ThemeStudioReaderPage", StudioChoiceRow(_readerLabel, _readerBox, _readerHint)),
            RefreshReaderTab, ApplyReaderTexts);
    }

    private void RefreshReaderTab()
    {
        _refreshingReader = true;
        try { _readerBox.SelectedIndex = System.Array.IndexOf(ReaderSchemes(), _studioDraft!.Draft.ReaderScheme); }
        finally { _refreshingReader = false; }
    }

    private void ApplyReaderTexts()
    {
        _readerLabel.Text = Texts.T("settings.reader.palette");
        _readerHint.Text = Texts.T("theme.studio.reader.hint");
        AutomationProperties.SetName(_readerBox, _readerLabel.Text);
        _refreshingReader = true;
        try
        {
            _readerBox.Items.Clear();
            foreach (string scheme in ReaderSchemes())
                _readerBox.Items.Add(scheme == ReaderPalette.AppTheme ? Texts.T("settings.reader.palette.app") : scheme);
            _readerBox.SelectedIndex = System.Array.IndexOf(ReaderSchemes(), _studioDraft!.Draft.ReaderScheme);
        }
        finally { _refreshingReader = false; }
    }
}
