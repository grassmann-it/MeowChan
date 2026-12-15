using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>Draft binding for how many frequently used own tags the reader tag bar offers as quick suggestions (0 turns them off).</summary>
public partial class SettingsEditor
{
    private decimal? _readerTagQuickSuggestionLimit = Config.ReaderTagQuickSuggestionLimitDefault;

    public decimal? ReaderTagQuickSuggestionLimit
    {
        get => _readerTagQuickSuggestionLimit;
        set => SetField(ref _readerTagQuickSuggestionLimit, value, nameof(ReaderTagQuickSuggestionLimit));
    }

    public decimal ReaderTagQuickSuggestionLimitMinimum => Config.ReaderTagQuickSuggestionLimitMinimum;
    public decimal ReaderTagQuickSuggestionLimitMaximum => Config.ReaderTagQuickSuggestionLimitMaximum;
    public string ReaderTagQuickSuggestionLimitLabel => Texts.T("tags.quickLimit");
    public string ReaderTagQuickSuggestionLimitHint => Texts.T("tags.quickLimitHint") + " "
        + DefaultAndRange(ResetDefaults.Values.ReaderTagQuickSuggestionLimit, ReaderTagQuickSuggestionLimitMinimum, ReaderTagQuickSuggestionLimitMaximum);
    public string ReaderTagQuickSuggestionLimitHelp => FieldHelp(nameof(ReaderTagQuickSuggestionLimitInput), ReaderTagQuickSuggestionLimitHint);

    private void LoadReaderTagQuickSuggestionDraft(Config config)
    {
        ReaderTagQuickSuggestionLimit = config.ReaderTagQuickSuggestionLimit;
        ResetNumber(ReaderTagQuickSuggestionLimitInput, config.ReaderTagQuickSuggestionLimit);
    }

    private void ApplyReaderTagQuickSuggestionDraft(Config candidate)
    {
        candidate.ReaderTagQuickSuggestionLimit = GetInteger(ReaderTagQuickSuggestionLimit, ReaderTagQuickSuggestionLimitLabel,
            Config.ReaderTagQuickSuggestionLimitMinimum, Config.ReaderTagQuickSuggestionLimitMaximum);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> ReaderTagNumericFields()
    {
        yield return (ReaderTagQuickSuggestionLimitInput, ReaderTagQuickSuggestionLimit, ReaderTagQuickSuggestionLimitLabel,
            Texts.T("settings.unitCount"), Config.ReaderTagQuickSuggestionLimitMinimum, Config.ReaderTagQuickSuggestionLimitMaximum, true);
    }

    private void NotifyReaderTagHelpChanged() => Raise(new[] { nameof(ReaderTagQuickSuggestionLimitHelp) });

    private void RaiseReaderTagTextsChanged() => Raise(new[]
    {
        nameof(ReaderTagQuickSuggestionLimitLabel), nameof(ReaderTagQuickSuggestionLimitHint), nameof(ReaderTagQuickSuggestionLimitHelp)
    });
}
