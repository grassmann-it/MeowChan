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
        + Texts.T("settings.booruList.default", Config.BooruSearchPagesDefault) + " "
        + Texts.T("settings.reader.range", BooruSearchPagesMinimum, BooruSearchPagesMaximum);
    public string BooruSearchPagesHelp => FieldHelp(nameof(BooruSearchPagesInput), BooruSearchPagesHint);

    public decimal? BooruSearchPostsPerPage { get => _booruSearchPostsPerPage; set => SetField(ref _booruSearchPostsPerPage, value, nameof(BooruSearchPostsPerPage)); }
    public int BooruSearchPostsPerPageMinimum => Config.BooruSearchPostsPerPageMinimum;
    public int BooruSearchPostsPerPageMaximum => Config.BooruSearchPostsPerPageMaximum;
    public string BooruSearchPostsPerPageLabel => Texts.T("settings.booru.searchPostsPerPage");
    public string BooruSearchPostsPerPageHint => Texts.T("settings.booru.searchPostsPerPage.hint") + " "
        + Texts.T("settings.booruList.default", Config.BooruSearchPostsPerPageDefault) + " "
        + Texts.T("settings.reader.range", BooruSearchPostsPerPageMinimum, BooruSearchPostsPerPageMaximum);
    public string BooruSearchPostsPerPageHelp => FieldHelp(nameof(BooruSearchPostsPerPageInput), BooruSearchPostsPerPageHint);

    private decimal? _booruPreviewRetries;
    public decimal? BooruPreviewRetries { get => _booruPreviewRetries; set => SetField(ref _booruPreviewRetries, value, nameof(BooruPreviewRetries)); }
    public int BooruPreviewRetriesMinimum => Config.BooruPreviewRetriesMinimum;
    public int BooruPreviewRetriesMaximum => Config.BooruPreviewRetriesMaximum;
    public string BooruPreviewRetriesLabel => Texts.T("settings.booru.previewRetries");
    public string BooruPreviewRetriesHint => Texts.T("settings.booru.previewRetries.hint") + " "
        + Texts.T("settings.booruList.default", Config.BooruPreviewRetriesDefault) + " "
        + Texts.T("settings.reader.range", BooruPreviewRetriesMinimum, BooruPreviewRetriesMaximum);
    public string BooruPreviewRetriesHelp => FieldHelp(nameof(BooruPreviewRetriesInput), BooruPreviewRetriesHint);

    private decimal? _booruPreviewBackoffSeconds;
    public decimal? BooruPreviewBackoffSeconds { get => _booruPreviewBackoffSeconds; set => SetField(ref _booruPreviewBackoffSeconds, value, nameof(BooruPreviewBackoffSeconds)); }
    public int BooruPreviewBackoffSecondsMinimum => Config.BooruPreviewBackoffSecondsMinimum;
    public int BooruPreviewBackoffSecondsMaximum => Config.BooruPreviewBackoffSecondsMaximum;
    public string BooruPreviewBackoffSecondsLabel => Texts.T("settings.booru.previewBackoffSeconds");
    public string BooruPreviewBackoffSecondsHint => Texts.T("settings.booru.previewBackoffSeconds.hint", BooruPreviewBackoffSecondsMaximum) + " "
        + Texts.T("settings.booruList.default", Config.BooruPreviewBackoffSecondsDefault) + " "
        + Texts.T("settings.reader.range", BooruPreviewBackoffSecondsMinimum, BooruPreviewBackoffSecondsMaximum);
    public string BooruPreviewBackoffSecondsHelp => FieldHelp(nameof(BooruPreviewBackoffSecondsInput), BooruPreviewBackoffSecondsHint);

    private decimal? _booruLocalTagSuggestionCount;
    internal decimal? BooruLocalTagSuggestionCount { get => _booruLocalTagSuggestionCount; set => SetField(ref _booruLocalTagSuggestionCount, value, nameof(BooruLocalTagSuggestionCount)); }
    internal int BooruLocalTagSuggestionCountMinimum => Config.BooruLocalTagSuggestionMinimum;
    internal int BooruLocalTagSuggestionCountMaximum => Config.BooruLocalTagSuggestionMaximum;
    internal string BooruLocalTagSuggestionCountLabel => Texts.T("settings.booru.localTagSuggestionCount");
    internal string BooruLocalTagSuggestionCountHint => Texts.T("settings.booruList.default", Config.BooruLocalTagSuggestionDefault) + " "
        + Texts.T("settings.reader.range", BooruLocalTagSuggestionCountMinimum, BooruLocalTagSuggestionCountMaximum);
    internal string BooruLocalTagSuggestionCountHelp => FieldHelp(nameof(BooruLocalTagSuggestionCountInput), BooruLocalTagSuggestionCountHint);

    private decimal? _booruClosedTabsDepth;
    public decimal? BooruClosedTabsDepth { get => _booruClosedTabsDepth; set => SetField(ref _booruClosedTabsDepth, value, nameof(BooruClosedTabsDepth)); }
    public int BooruClosedTabsDepthMinimum => Config.BooruClosedTabsDepthMinimum;
    public int BooruClosedTabsDepthMaximum => Config.BooruClosedTabsDepthMaximum;
    public string BooruClosedTabsDepthLabel => Texts.T("settings.booru.closedTabsDepth");
    public string BooruClosedTabsDepthHint => Texts.T("settings.booru.closedTabsDepth.hint",
        Config.BooruClosedTabsDepthDefault, BooruClosedTabsDepthMinimum, BooruClosedTabsDepthMaximum);
    public string BooruClosedTabsDepthHelp => FieldHelp(nameof(BooruClosedTabsDepthInput), BooruClosedTabsDepthHint);

    private decimal? _booruTabMinWidth;
    private decimal? _booruTabMaxWidth;
    public decimal? BooruTabMinWidth
    {
        get => _booruTabMinWidth;
        set
        {
            if (_booruTabMinWidth == value) return;
            SetField(ref _booruTabMinWidth, value, nameof(BooruTabMinWidth));
            Raise([nameof(BooruTabMaxWidthHint), nameof(BooruTabMaxWidthHelp)]);
        }
    }
    public decimal? BooruTabMaxWidth { get => _booruTabMaxWidth; set => SetField(ref _booruTabMaxWidth, value, nameof(BooruTabMaxWidth)); }
    public int BooruTabWidthMinimum => Config.BooruTabWidthMinimum;
    public int BooruTabWidthMaximum => Config.BooruTabWidthMaximum;
    public string BooruTabMinWidthLabel => Texts.T("settings.booru.tabMinWidth");
    public string BooruTabMaxWidthLabel => Texts.T("settings.booru.tabMaxWidth");
    public string BooruTabMinWidthHint => Texts.T("settings.booru.tabWidth.hint", Config.BooruTabMinWidthDefault) + " "
        + Texts.T("settings.reader.range", BooruTabWidthMinimum, BooruTabWidthMaximum);
    private decimal EffectiveTabMinimum =>
        BooruTabMinWidth is { } min && min >= BooruTabWidthMinimum && min <= BooruTabWidthMaximum
            ? min : BooruTabWidthMinimum;
    public string BooruTabMaxWidthHint => Texts.T("settings.booru.tabWidth.hint", Config.BooruTabMaxWidthDefault) + " "
        + Texts.T("settings.reader.range", EffectiveTabMinimum, BooruTabWidthMaximum);
    public string BooruTabMinWidthHelp => FieldHelp(nameof(BooruTabMinWidthInput), BooruTabMinWidthHint);
    public string BooruTabMaxWidthHelp => FieldHelp(nameof(BooruTabMaxWidthInput), BooruTabMaxWidthHint);

    private void LoadBooruSearchDraft(Config config)
    {
        LoadBooruTabTitleDraft(config);
        RestoreBooruSearchTabs = config.RestoreBooruSearchTabs;
        BooruSearchPages = config.BooruSearchPages;
        ResetNumber(BooruSearchPagesInput, config.BooruSearchPages);
        BooruSearchPostsPerPage = config.BooruSearchPostsPerPage;
        ResetNumber(BooruSearchPostsPerPageInput, config.BooruSearchPostsPerPage);
        BooruPreviewRetries = config.BooruPreviewRetries;
        ResetNumber(BooruPreviewRetriesInput, config.BooruPreviewRetries);
        BooruPreviewBackoffSeconds = config.BooruPreviewBackoffSeconds;
        ResetNumber(BooruPreviewBackoffSecondsInput, config.BooruPreviewBackoffSeconds);
        BooruLocalTagSuggestionCount = config.BooruLocalTagSuggestionCount;
        ResetNumber(BooruLocalTagSuggestionCountInput, config.BooruLocalTagSuggestionCount);
        BooruClosedTabsDepth = config.BooruClosedTabsDepth;
        ResetNumber(BooruClosedTabsDepthInput, config.BooruClosedTabsDepth);
        BooruTabMinWidth = config.BooruTabMinWidth;
        ResetNumber(BooruTabMinWidthInput, config.BooruTabMinWidth);
        BooruTabMaxWidth = config.BooruTabMaxWidth;
        ResetNumber(BooruTabMaxWidthInput, config.BooruTabMaxWidth);
    }

    private void ApplyBooruSearchDraft(Config candidate)
    {
        ApplyBooruTabTitleDraft(candidate);
        candidate.RestoreBooruSearchTabs = RestoreBooruSearchTabs;
        candidate.BooruLocalTagSuggestionCount = GetInteger(BooruLocalTagSuggestionCount, BooruLocalTagSuggestionCountLabel,
            BooruLocalTagSuggestionCountMinimum, BooruLocalTagSuggestionCountMaximum);
        candidate.BooruSearchPages = GetInteger(BooruSearchPages, BooruSearchPagesLabel, BooruSearchPagesMinimum, BooruSearchPagesMaximum);
        candidate.BooruSearchPostsPerPage = GetInteger(BooruSearchPostsPerPage, BooruSearchPostsPerPageLabel, BooruSearchPostsPerPageMinimum, BooruSearchPostsPerPageMaximum);
        candidate.BooruPreviewRetries = GetInteger(BooruPreviewRetries, BooruPreviewRetriesLabel, BooruPreviewRetriesMinimum, BooruPreviewRetriesMaximum);
        candidate.BooruPreviewBackoffSeconds = GetInteger(BooruPreviewBackoffSeconds, BooruPreviewBackoffSecondsLabel, BooruPreviewBackoffSecondsMinimum, BooruPreviewBackoffSecondsMaximum);
        candidate.BooruClosedTabsDepth = GetInteger(BooruClosedTabsDepth, BooruClosedTabsDepthLabel, BooruClosedTabsDepthMinimum, BooruClosedTabsDepthMaximum);
        candidate.BooruTabMinWidth = GetInteger(BooruTabMinWidth, BooruTabMinWidthLabel, BooruTabWidthMinimum, BooruTabWidthMaximum);
        candidate.BooruTabMaxWidth = GetInteger(BooruTabMaxWidth, BooruTabMaxWidthLabel, candidate.BooruTabMinWidth, BooruTabWidthMaximum);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> BooruSearchNumericFields()
    {
        yield return (BooruSearchPagesInput, BooruSearchPages, BooruSearchPagesLabel, string.Empty, BooruSearchPagesMinimum, BooruSearchPagesMaximum, true);
        yield return (BooruLocalTagSuggestionCountInput, BooruLocalTagSuggestionCount, BooruLocalTagSuggestionCountLabel, string.Empty,
            BooruLocalTagSuggestionCountMinimum, BooruLocalTagSuggestionCountMaximum, true);
        yield return (BooruSearchPostsPerPageInput, BooruSearchPostsPerPage, BooruSearchPostsPerPageLabel, string.Empty, BooruSearchPostsPerPageMinimum, BooruSearchPostsPerPageMaximum, true);
        yield return (BooruPreviewRetriesInput, BooruPreviewRetries, BooruPreviewRetriesLabel, string.Empty, BooruPreviewRetriesMinimum, BooruPreviewRetriesMaximum, true);
        yield return (BooruPreviewBackoffSecondsInput, BooruPreviewBackoffSeconds, BooruPreviewBackoffSecondsLabel, string.Empty, BooruPreviewBackoffSecondsMinimum, BooruPreviewBackoffSecondsMaximum, true);
        yield return (BooruClosedTabsDepthInput, BooruClosedTabsDepth, BooruClosedTabsDepthLabel, string.Empty,
            BooruClosedTabsDepthMinimum, BooruClosedTabsDepthMaximum, true);
        yield return (BooruTabMinWidthInput, BooruTabMinWidth, BooruTabMinWidthLabel, string.Empty,
            BooruTabWidthMinimum, BooruTabWidthMaximum, true);
        yield return (BooruTabMaxWidthInput, BooruTabMaxWidth, BooruTabMaxWidthLabel, string.Empty,
            EffectiveTabMinimum, BooruTabWidthMaximum, true);
    }

    private void NotifyBooruSearchHelpChanged() => Raise([nameof(BooruSearchPagesHelp), nameof(BooruSearchPostsPerPageHelp),
        nameof(BooruPreviewRetriesHelp), nameof(BooruPreviewBackoffSecondsHelp),
        nameof(BooruLocalTagSuggestionCountHelp), nameof(BooruClosedTabsDepthHelp), nameof(BooruTabMinWidthHelp), nameof(BooruTabMaxWidthHelp)]);

    private void RefreshBooruSearchLabels()
    {
        RefreshBooruTabTitleLabels();
        Raise([nameof(RestoreBooruSearchTabsLabel), nameof(RestoreBooruSearchTabsHint), nameof(BooruSearchPagesLabel),
            nameof(BooruSearchPagesHint), nameof(BooruSearchPostsPerPageLabel), nameof(BooruSearchPostsPerPageHint),
            nameof(BooruPreviewRetriesLabel), nameof(BooruPreviewRetriesHint), nameof(BooruPreviewBackoffSecondsLabel), nameof(BooruPreviewBackoffSecondsHint),
            nameof(BooruLocalTagSuggestionCountLabel), nameof(BooruLocalTagSuggestionCountHint),
            nameof(BooruClosedTabsDepthLabel), nameof(BooruClosedTabsDepthHint), nameof(BooruTabMinWidthLabel), nameof(BooruTabMaxWidthLabel),
            nameof(BooruTabMinWidthHint), nameof(BooruTabMaxWidthHint)]);
        NotifyBooruSearchHelpChanged();
    }
}
