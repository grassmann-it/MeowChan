using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Taggers;
using MeowChan.Tags;

namespace MeowChan;

public partial class SettingsEditor
{
    internal decimal LocalTaggerManifestKiBMinimum => LocalTaggerModelSettings.ManifestKiBRange.Minimum;
    internal decimal LocalTaggerManifestKiBMaximum => LocalTaggerModelSettings.ManifestKiBRange.Maximum;
    internal decimal LocalTaggerWeightsMiBMinimum => LocalTaggerModelSettings.WeightsMiBRange.Minimum;
    internal decimal LocalTaggerWeightsMiBMaximum => LocalTaggerModelSettings.WeightsMiBRange.Maximum;
    internal decimal LocalTaggerInputTensorMiBMinimum => LocalTaggerModelSettings.InputTensorMiBRange.Minimum;
    internal decimal LocalTaggerInputTensorMiBMaximum => LocalTaggerModelSettings.InputTensorMiBRange.Maximum;

    internal string LocalTaggerLimitsLabel => Texts.T("localTagger.title");

    private decimal? _localTaggerManifestKiB;
    internal decimal? LocalTaggerManifestKiB { get => _localTaggerManifestKiB; set => SetField(ref _localTaggerManifestKiB, value, nameof(LocalTaggerManifestKiB)); }
    internal string LocalTaggerManifestKiBLabel => Texts.T("budgets.localTaggerManifest");
    internal string LocalTaggerManifestKiBHint => ModelLimitHint(LocalTaggerModelSettings.ManifestKiBRange);
    internal string LocalTaggerManifestKiBHelp => FieldHelp(nameof(LocalTaggerManifestKiBInput), LocalTaggerManifestKiBHint + " " + BudgetRestartHint);

    private decimal? _localTaggerWeightsMiB;
    internal decimal? LocalTaggerWeightsMiB { get => _localTaggerWeightsMiB; set => SetField(ref _localTaggerWeightsMiB, value, nameof(LocalTaggerWeightsMiB)); }
    internal string LocalTaggerWeightsMiBLabel => Texts.T("budgets.localTaggerWeights");
    internal string LocalTaggerWeightsMiBHint => ModelLimitHint(LocalTaggerModelSettings.WeightsMiBRange);
    internal string LocalTaggerWeightsMiBHelp => FieldHelp(nameof(LocalTaggerWeightsMiBInput), LocalTaggerWeightsMiBHint + " " + BudgetRestartHint);

    private decimal? _localTaggerInputTensorMiB;
    internal decimal? LocalTaggerInputTensorMiB { get => _localTaggerInputTensorMiB; set => SetField(ref _localTaggerInputTensorMiB, value, nameof(LocalTaggerInputTensorMiB)); }
    internal string LocalTaggerInputTensorMiBLabel => Texts.T("budgets.localTaggerInputTensor");
    internal string LocalTaggerInputTensorMiBHint => ModelLimitHint(LocalTaggerModelSettings.InputTensorMiBRange);
    internal string LocalTaggerInputTensorMiBHelp => FieldHelp(nameof(LocalTaggerInputTensorMiBInput), LocalTaggerInputTensorMiBHint + " " + BudgetRestartHint);

    private static string ModelLimitHint(TagSuggestionSettingRange range) =>
        Texts.T("settings.booruList.default", range.Default) + " " + Texts.T("settings.reader.range", range.Minimum, range.Maximum);

    private decimal? _tagSuggestionConfidencePercent;
    internal decimal? TagSuggestionConfidencePercent { get => _tagSuggestionConfidencePercent; set => SetField(ref _tagSuggestionConfidencePercent, value, nameof(TagSuggestionConfidencePercent)); }
    internal int TagSuggestionConfidencePercentMinimum => TagSuggestionSettings.ConfidenceThresholdRange.Minimum;
    internal int TagSuggestionConfidencePercentMaximum => TagSuggestionSettings.ConfidenceThresholdRange.Maximum;
    internal string TagSuggestionConfidencePercentLabel => Texts.T("budgets.tagSuggestionConfidencePercent");
    internal string TagSuggestionConfidencePercentHint => Texts.T("settings.booruList.default", TagSuggestionSettings.ConfidenceThresholdRange.Default) + " "
        + Texts.T("settings.reader.range", TagSuggestionConfidencePercentMinimum, TagSuggestionConfidencePercentMaximum);
    internal string TagSuggestionConfidencePercentHelp => FieldHelp(nameof(TagSuggestionConfidencePercentInput), TagSuggestionConfidencePercentHint);

    private decimal? _tagSuggestionStoreMiB;
    internal decimal? TagSuggestionStoreMiB { get => _tagSuggestionStoreMiB; set => SetField(ref _tagSuggestionStoreMiB, value, nameof(TagSuggestionStoreMiB)); }
    internal int TagSuggestionStoreMiBMinimum => TagSuggestionSettings.StoreLimitMiBRange.Minimum;
    internal int TagSuggestionStoreMiBMaximum => TagSuggestionSettings.StoreLimitMiBRange.Maximum;
    internal string TagSuggestionStoreMiBLabel => Texts.T("budgets.tagSuggestionStoreMiB");
    internal string TagSuggestionStoreMiBHint => Texts.T("settings.booruList.default", TagSuggestionSettings.StoreLimitMiBRange.Default) + " "
        + Texts.T("settings.reader.range", TagSuggestionStoreMiBMinimum, TagSuggestionStoreMiBMaximum);
    internal string TagSuggestionStoreMiBHelp => FieldHelp(nameof(TagSuggestionStoreMiBInput), TagSuggestionStoreMiBHint);

    private void SaveLocalTaggerLimits(Config candidate)
    {
        candidate.TagSuggestionConfidencePercent = GetInteger(TagSuggestionConfidencePercent, TagSuggestionConfidencePercentLabel,
            TagSuggestionConfidencePercentMinimum, TagSuggestionConfidencePercentMaximum);
        candidate.TagSuggestionStoreMiB = GetInteger(TagSuggestionStoreMiB, TagSuggestionStoreMiBLabel,
            TagSuggestionStoreMiBMinimum, TagSuggestionStoreMiBMaximum);
        candidate.LocalTaggerManifestKiB = GetInteger(LocalTaggerManifestKiB, LocalTaggerManifestKiBLabel,
            (int)LocalTaggerManifestKiBMinimum, (int)LocalTaggerManifestKiBMaximum);
        candidate.LocalTaggerWeightsMiB = GetInteger(LocalTaggerWeightsMiB, LocalTaggerWeightsMiBLabel,
            (int)LocalTaggerWeightsMiBMinimum, (int)LocalTaggerWeightsMiBMaximum);
        candidate.LocalTaggerInputTensorMiB = GetInteger(LocalTaggerInputTensorMiB, LocalTaggerInputTensorMiBLabel,
            (int)LocalTaggerInputTensorMiBMinimum, (int)LocalTaggerInputTensorMiBMaximum);
    }
}
