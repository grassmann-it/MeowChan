using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>Draft binding for the mass-retry confirmation threshold (Downloads): from how many threads or diagnostic targets onward MeowChan asks before retrying.</summary>
public partial class SettingsEditor
{
    private decimal? _bulkRetryConfirmTargets = Config.BulkRetryConfirmTargetsDefault;

    public decimal? BulkRetryConfirmTargets
    {
        get => _bulkRetryConfirmTargets;
        set => SetField(ref _bulkRetryConfirmTargets, value, nameof(BulkRetryConfirmTargets));
    }

    public decimal BulkRetryConfirmTargetsMinimum => Config.BulkRetryConfirmTargetsMinimum;
    public decimal BulkRetryConfirmTargetsMaximum => Config.BulkRetryConfirmTargetsMaximum;
    public string BulkRetryConfirmTargetsLabel => Texts.T("settings.bulkRetryConfirmTargets");
    public string BulkRetryConfirmTargetsHint => Texts.T("settings.bulkRetryConfirmTargetsHint",
        Config.BulkRetryConfirmTargetsDefault, Config.BulkRetryConfirmTargetsMinimum, Config.BulkRetryConfirmTargetsMaximum);
    public string BulkRetryConfirmTargetsHelp => FieldHelp(nameof(BulkRetryConfirmTargetsInput), BulkRetryConfirmTargetsHint);

    private void LoadBulkRetryDraft(Config config)
    {
        BulkRetryConfirmTargets = config.BulkRetryConfirmTargets;
        ResetNumber(BulkRetryConfirmTargetsInput, config.BulkRetryConfirmTargets);
    }

    private void ApplyBulkRetryDraft(Config candidate)
    {
        candidate.BulkRetryConfirmTargets = GetInteger(BulkRetryConfirmTargets, BulkRetryConfirmTargetsLabel,
            Config.BulkRetryConfirmTargetsMinimum, Config.BulkRetryConfirmTargetsMaximum);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> BulkRetryNumericFields()
    {
        yield return (BulkRetryConfirmTargetsInput, BulkRetryConfirmTargets, BulkRetryConfirmTargetsLabel, Texts.T("settings.unitCount"),
            Config.BulkRetryConfirmTargetsMinimum, Config.BulkRetryConfirmTargetsMaximum, true);
    }

    private void NotifyBulkRetryHelpChanged() => Raise([nameof(BulkRetryConfirmTargetsHelp)]);

    private void RaiseBulkRetryTextsChanged() => Raise(
    [
        nameof(BulkRetryConfirmTargetsLabel), nameof(BulkRetryConfirmTargetsHint), nameof(BulkRetryConfirmTargetsHelp)
    ]);
}
