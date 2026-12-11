using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>Draft binding for the size of the reader find history (0 turns the history off).</summary>
public partial class SettingsEditor
{
    private decimal? _readerFindHistoryLimit = Config.ReaderFindHistoryLimitDefault;

    public decimal? ReaderFindHistoryLimit
    {
        get => _readerFindHistoryLimit;
        set => SetField(ref _readerFindHistoryLimit, value, nameof(ReaderFindHistoryLimit));
    }

    public decimal ReaderFindHistoryLimitMinimum => Config.ReaderFindHistoryLimitMinimum;
    public decimal ReaderFindHistoryLimitMaximum => Config.ReaderFindHistoryLimitMaximum;
    public string ReaderFindHistoryLimitLabel => Texts.T("readerFind.historyLimit");
    public string ReaderFindHistoryLimitHint => Texts.T("readerFind.historyLimitHint") + " "
        + DefaultAndRange(ResetDefaults.Values.ReaderFindHistoryLimit, ReaderFindHistoryLimitMinimum, ReaderFindHistoryLimitMaximum);
    public string ReaderFindHistoryLimitHelp => FieldHelp(nameof(ReaderFindHistoryLimitInput), ReaderFindHistoryLimitHint);

    private void LoadReaderFindHistoryDraft(Config config)
    {
        ReaderFindHistoryLimit = config.ReaderFindHistoryLimit;
        ResetNumber(ReaderFindHistoryLimitInput, config.ReaderFindHistoryLimit);
    }

    private void ApplyReaderFindHistoryDraft(Config candidate)
    {
        candidate.ReaderFindHistoryLimit = GetInteger(ReaderFindHistoryLimit, ReaderFindHistoryLimitLabel,
            Config.ReaderFindHistoryLimitMinimum, Config.ReaderFindHistoryLimitMaximum);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> ReaderFindNumericFields()
    {
        yield return (ReaderFindHistoryLimitInput, ReaderFindHistoryLimit, ReaderFindHistoryLimitLabel,
            Texts.T("settings.unitCount"), Config.ReaderFindHistoryLimitMinimum, Config.ReaderFindHistoryLimitMaximum, true);
    }

    private void NotifyReaderFindHelpChanged() => Raise(new[] { nameof(ReaderFindHistoryLimitHelp) });

    private void RaiseReaderFindTextsChanged() => Raise(new[]
    {
        nameof(ReaderFindHistoryLimitLabel), nameof(ReaderFindHistoryLimitHint), nameof(ReaderFindHistoryLimitHelp)
    });
}
