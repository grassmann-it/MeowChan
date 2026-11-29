using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private bool _restoreBooruSearchTabs;
    private decimal? _booruSearchPages;
    private decimal? _booruSearchPostsPerPage;

    public bool RestoreBooruSearchTabs
    {
        get => _restoreBooruSearchTabs;
        set => SetField(ref _restoreBooruSearchTabs, value, nameof(RestoreBooruSearchTabs));
    }

    public string RestoreBooruSearchTabsLabel => Texts.T("settings.booru.restoreSearchTabs");
    public string RestoreBooruSearchTabsHint => Texts.T("settings.booru.restoreSearchTabs.hint");

    public decimal? BooruSearchPages { get => _booruSearchPages; set => SetField(ref _booruSearchPages, value, nameof(BooruSearchPages)); }
    public int BooruSearchPagesMinimum => Config.BooruSearchPagesMinimum;
    public int BooruSearchPagesMaximum => Config.BooruSearchPagesMaximum;
    public string BooruSearchPagesLabel => Texts.T("settings.booru.searchPages");
    public string BooruSearchPagesHint => Texts.T("settings.booru.searchPages.hint") + " "
        + Texts.T("settings.reader.range", BooruSearchPagesMinimum, BooruSearchPagesMaximum);
    public string BooruSearchPagesHelp => FieldHelp(nameof(BooruSearchPagesInput), BooruSearchPagesHint);

    public decimal? BooruSearchPostsPerPage { get => _booruSearchPostsPerPage; set => SetField(ref _booruSearchPostsPerPage, value, nameof(BooruSearchPostsPerPage)); }
    public int BooruSearchPostsPerPageMinimum => Config.BooruSearchPostsPerPageMinimum;
    public int BooruSearchPostsPerPageMaximum => Config.BooruSearchPostsPerPageMaximum;
    public string BooruSearchPostsPerPageLabel => Texts.T("settings.booru.searchPostsPerPage");
    public string BooruSearchPostsPerPageHint => Texts.T("settings.booru.searchPostsPerPage.hint") + " "
        + Texts.T("settings.reader.range", BooruSearchPostsPerPageMinimum, BooruSearchPostsPerPageMaximum);
    public string BooruSearchPostsPerPageHelp => FieldHelp(nameof(BooruSearchPostsPerPageInput), BooruSearchPostsPerPageHint);

    private decimal? _booruLocalTagSuggestionCount;
    internal decimal? BooruLocalTagSuggestionCount { get => _booruLocalTagSuggestionCount; set => SetField(ref _booruLocalTagSuggestionCount, value, nameof(BooruLocalTagSuggestionCount)); }
    internal int BooruLocalTagSuggestionCountMinimum => Config.BooruLocalTagSuggestionMinimum;
    internal int BooruLocalTagSuggestionCountMaximum => Config.BooruLocalTagSuggestionMaximum;
    internal string BooruLocalTagSuggestionCountLabel => Texts.T("settings.booru.localTagSuggestionCount");
    internal string BooruLocalTagSuggestionCountHint => Texts.T("settings.booruList.default", Config.BooruLocalTagSuggestionDefault) + " "
        + Texts.T("settings.reader.range", BooruLocalTagSuggestionCountMinimum, BooruLocalTagSuggestionCountMaximum);
    internal string BooruLocalTagSuggestionCountHelp => FieldHelp(nameof(BooruLocalTagSuggestionCountInput), BooruLocalTagSuggestionCountHint);

    private void LoadBooruSearchDraft(Config config)
    {
        LoadBooruTabTitleDraft(config);
        RestoreBooruSearchTabs = config.RestoreBooruSearchTabs;
        BooruSearchPages = config.BooruSearchPages;
        ResetNumber(BooruSearchPagesInput, config.BooruSearchPages);
        BooruSearchPostsPerPage = config.BooruSearchPostsPerPage;
        ResetNumber(BooruSearchPostsPerPageInput, config.BooruSearchPostsPerPage);
        BooruLocalTagSuggestionCount = config.BooruLocalTagSuggestionCount;
        ResetNumber(BooruLocalTagSuggestionCountInput, config.BooruLocalTagSuggestionCount);
    }

    private void ApplyBooruSearchDraft(Config candidate)
    {
        ApplyBooruTabTitleDraft(candidate);
        candidate.RestoreBooruSearchTabs = RestoreBooruSearchTabs;
        candidate.BooruLocalTagSuggestionCount = GetInteger(BooruLocalTagSuggestionCount, BooruLocalTagSuggestionCountLabel,
            BooruLocalTagSuggestionCountMinimum, BooruLocalTagSuggestionCountMaximum);
        candidate.BooruSearchPages = GetInteger(BooruSearchPages, BooruSearchPagesLabel, BooruSearchPagesMinimum, BooruSearchPagesMaximum);
        candidate.BooruSearchPostsPerPage = GetInteger(BooruSearchPostsPerPage, BooruSearchPostsPerPageLabel, BooruSearchPostsPerPageMinimum, BooruSearchPostsPerPageMaximum);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> BooruSearchNumericFields()
    {
        yield return (BooruSearchPagesInput, BooruSearchPages, BooruSearchPagesLabel, string.Empty, BooruSearchPagesMinimum, BooruSearchPagesMaximum, true);
        yield return (BooruLocalTagSuggestionCountInput, BooruLocalTagSuggestionCount, BooruLocalTagSuggestionCountLabel, string.Empty,
            BooruLocalTagSuggestionCountMinimum, BooruLocalTagSuggestionCountMaximum, true);
        yield return (BooruSearchPostsPerPageInput, BooruSearchPostsPerPage, BooruSearchPostsPerPageLabel, string.Empty, BooruSearchPostsPerPageMinimum, BooruSearchPostsPerPageMaximum, true);
    }

    private void NotifyBooruSearchHelpChanged() => Raise([nameof(BooruSearchPagesHelp), nameof(BooruSearchPostsPerPageHelp), nameof(BooruLocalTagSuggestionCountHelp)]);

    private void RefreshBooruSearchLabels()
    {
        RefreshBooruTabTitleLabels();
        Raise([nameof(RestoreBooruSearchTabsLabel), nameof(RestoreBooruSearchTabsHint), nameof(BooruSearchPagesLabel),
            nameof(BooruSearchPagesHint), nameof(BooruSearchPostsPerPageLabel), nameof(BooruSearchPostsPerPageHint),
            nameof(BooruLocalTagSuggestionCountLabel), nameof(BooruLocalTagSuggestionCountHint)]);
        NotifyBooruSearchHelpChanged();
    }
}
