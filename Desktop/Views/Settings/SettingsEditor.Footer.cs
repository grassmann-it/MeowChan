using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

// The "Footer" group of Settings › Appearance (F1): which main pages have a footer button of their own and in which order. The list itself is
// the FooterLayoutEditor; this file holds its texts, its draft life (load, cancel, reset, save) and the link to the saved layout. The layout is a
// profile setting (Config.FooterPages); a work view can still move buttons under More, and Ctrl+1, 2, 3 ... follow the shown buttons.
public partial class SettingsEditor
{
    private FooterLayoutEditor? _footerEditor;
    // The layout the draft was loaded from: a change of the confirmed layout from outside (the Booru hint) replaces the draft only if it is untouched.
    private FooterLayout _footerBaseline = FooterLayout.Default;
    private FooterDisplayPreferences _footerDisplaysBaseline;
    private bool _resetFooterDisplaysRequested;

    public string FooterLayoutLabel => Texts.T("settings.footer.title");
    public string FooterLayoutHelp => Texts.T("settings.footer.help");
    public string ShowBooruActionsLabel => Texts.T("settings.footer.booruActions");
    public string ShowBooruActionsHint => Texts.T("settings.footer.booruActions.hint");
    public string TitleBarStatusLabel => Texts.T("settings.titleBar.status");
    public string TitleBarStatusHint => Texts.T("settings.titleBar.status.hint");
    public string TitleBarGraphLabel => Texts.T("settings.titleBar.elements.graph");
    public string TitleBarNetworkLabel => Texts.T("settings.titleBar.elements.network");
    public string TitleBarDiskLabel => Texts.T("settings.titleBar.elements.disk");
    public string TitleBarDownloadsLabel => Texts.T("footer.statistics.active");
    public string TitleBarProblemsLabel => Texts.T("footer.statistics.problems");
    public string FooterIconsOnlyLabel => Texts.T("settings.footer.iconsOnly");
    public string FooterIconsOnlyHint => Texts.T("settings.footer.iconsOnly.hint");

    private bool _footerIconsOnly, _showTitleBarStatus;
    private bool _showTitleBarGraph, _showTitleBarNetwork, _showTitleBarDisk, _showTitleBarDownloads, _showTitleBarProblems;
    public bool FooterIconsOnly
    {
        get => _footerIconsOnly;
        set => SetField(ref _footerIconsOnly, value, nameof(FooterIconsOnly));
    }

    public bool ShowTitleBarStatus
    {
        get => _showTitleBarStatus;
        set => SetField(ref _showTitleBarStatus, value, nameof(ShowTitleBarStatus));
    }

    public bool ShowTitleBarGraph
    {
        get => _showTitleBarGraph;
        set => SetField(ref _showTitleBarGraph, value, nameof(ShowTitleBarGraph));
    }

    public bool ShowTitleBarNetwork
    {
        get => _showTitleBarNetwork;
        set => SetField(ref _showTitleBarNetwork, value, nameof(ShowTitleBarNetwork));
    }

    public bool ShowTitleBarDisk
    {
        get => _showTitleBarDisk;
        set => SetField(ref _showTitleBarDisk, value, nameof(ShowTitleBarDisk));
    }

    public bool ShowTitleBarDownloads
    {
        get => _showTitleBarDownloads;
        set => SetField(ref _showTitleBarDownloads, value, nameof(ShowTitleBarDownloads));
    }

    public bool ShowTitleBarProblems
    {
        get => _showTitleBarProblems;
        set => SetField(ref _showTitleBarProblems, value, nameof(ShowTitleBarProblems));
    }

    // "Show Booru actions": the profile's Config.ShowBooruTools (the master of the Booru page and the Danbooru tools). It used to be the check box
    // at the right of the footer; it is a draft like every other setting of this page now.
    private bool _showBooruActions = true;
    private bool _showBooruActionsBaseline = true;
    public bool ShowBooruActions
    {
        get => _showBooruActions;
        set { SetField(ref _showBooruActions, value, nameof(ShowBooruActions)); UpdateFooterNumberingContext(); }
    }

    // The footer list counts the digits in the work view of the draft with the draft's Booru switch (the Ctrl/Cmd+digit hints follow both live).
    internal void UpdateFooterNumberingContext() =>
        _footerEditor?.SetNumberingContext(WorkViewSetting.Parse(SelectedWorkspaceMode?.Value ?? _config?.WorkspaceMode), _showBooruActions);

    /// <summary>The footer list (built with the page).</summary>
    internal FooterLayoutEditor FooterEditor => _footerEditor ??= CreateFooterEditor();

    private FooterLayoutEditor CreateFooterEditor()
    {
        var editor = new FooterLayoutEditor();
        editor.LayoutChanged += (_, _) =>
        {
            _draftRevision++;
            RetireSavedStatus();
            RefreshTopicSummaries();
        };
        FooterLayoutHost.Content = editor;
        return editor;
    }

    private void LoadFooterDraft(Config config)
    {
        _footerBaseline = config.FooterLayout;
        _footerDisplaysBaseline = FooterDisplayPreferences.FromConfig(config);
        _resetFooterDisplaysRequested = false;
        LoadFooterDisplayDraft(_footerDisplaysBaseline);
        _showBooruActionsBaseline = config.ShowBooruTools;
        ShowBooruActions = config.ShowBooruTools;
        FooterEditor.SetNumberingContext(WorkViewSetting.Parse(SelectedWorkspaceMode?.Value ?? config.WorkspaceMode), config.ShowBooruTools);
        FooterEditor.Load(_footerBaseline);
    }

    private void LoadFooterDisplayDraft(FooterDisplayPreferences displays)
    {
        ShowTitleBarStatus = displays.TitleBarStatus;
        ShowTitleBarGraph = displays.TitleBarGraph;
        ShowTitleBarNetwork = displays.TitleBarNetwork;
        ShowTitleBarDisk = displays.TitleBarDisk;
        ShowTitleBarDownloads = displays.TitleBarDownloads;
        ShowTitleBarProblems = displays.TitleBarProblems;
        FooterIconsOnly = displays.IconsOnly;
    }

    /// <summary>Refresh the footer layout after a hint change, keeping any edits in the draft.</summary>
    internal void RefreshConfirmedFooter()
    {
        if (_isClosed) return;
        FooterLayout confirmed = _config.FooterLayout;
        if (FooterEditor.Layout.Equals(_footerBaseline)) FooterEditor.Load(confirmed);
        _footerBaseline = confirmed;
        if (_showBooruActions == _showBooruActionsBaseline) ShowBooruActions = _config.ShowBooruTools;
        _showBooruActionsBaseline = _config.ShowBooruTools;
    }

    internal void RefreshConfirmedFooterDisplays()
    {
        if (_isClosed) return;
        FooterDisplayPreferences displays = FooterDisplayPreferences.FromConfig(_config);
        if (!_resetFooterDisplaysRequested)
        {
            if (ShowTitleBarStatus == _footerDisplaysBaseline.TitleBarStatus) ShowTitleBarStatus = displays.TitleBarStatus;
            if (ShowTitleBarGraph == _footerDisplaysBaseline.TitleBarGraph) ShowTitleBarGraph = displays.TitleBarGraph;
            if (ShowTitleBarNetwork == _footerDisplaysBaseline.TitleBarNetwork) ShowTitleBarNetwork = displays.TitleBarNetwork;
            if (ShowTitleBarDisk == _footerDisplaysBaseline.TitleBarDisk) ShowTitleBarDisk = displays.TitleBarDisk;
            if (ShowTitleBarDownloads == _footerDisplaysBaseline.TitleBarDownloads) ShowTitleBarDownloads = displays.TitleBarDownloads;
            if (ShowTitleBarProblems == _footerDisplaysBaseline.TitleBarProblems) ShowTitleBarProblems = displays.TitleBarProblems;
            if (FooterIconsOnly == _footerDisplaysBaseline.IconsOnly) FooterIconsOnly = displays.IconsOnly;
        }
        _footerDisplaysBaseline = displays;
        RefreshToggleGroupBaseline(ShowTitleBarStatusInput, displays.TitleBarStatus);
        RefreshToggleGroupBaseline(ShowTitleBarGraphInput, displays.TitleBarGraph);
        RefreshToggleGroupBaseline(ShowTitleBarNetworkInput, displays.TitleBarNetwork);
        RefreshToggleGroupBaseline(ShowTitleBarDiskInput, displays.TitleBarDisk);
        RefreshToggleGroupBaseline(ShowTitleBarDownloadsInput, displays.TitleBarDownloads);
        RefreshToggleGroupBaseline(ShowTitleBarProblemsInput, displays.TitleBarProblems);
        RefreshToggleGroupBaseline(FooterIconsOnlyInput, displays.IconsOnly);
        QueueGroupSweep();
    }

    private void ResetFooterDraft(Config? source = null)
    {
        Config values = source ?? new Config();
        FooterEditor.SetNumberingContext(WorkViewSetting.Parse(SelectedWorkspaceMode?.Value ?? values.WorkspaceMode), values.ShowBooruTools);
        FooterEditor.Load(values.FooterLayout);
        ShowBooruActions = values.ShowBooruTools;
        LoadFooterDisplayDraft(FooterDisplayPreferences.FromConfig(values));
        _resetFooterDisplaysRequested = true;
    }

    private void ApplyFooterDraft(Config candidate)
    {
        candidate.FooterPages = FooterEditor.Layout.ToStored();
        candidate.ShowBooruTools = ShowBooruActions;
        candidate.ShowTitleBarStatus = ShowTitleBarStatus;
        candidate.ShowTitleBarGraph = ShowTitleBarGraph;
        candidate.ShowTitleBarNetwork = ShowTitleBarNetwork;
        candidate.ShowTitleBarDisk = ShowTitleBarDisk;
        candidate.ShowTitleBarDownloads = ShowTitleBarDownloads;
        candidate.ShowTitleBarProblems = ShowTitleBarProblems;
        candidate.FooterIconsOnly = FooterIconsOnly;
        candidate.SettingsBaselineFooterDisplays = _resetFooterDisplaysRequested ? null : _footerDisplaysBaseline;
    }

    private void RaiseFooterTextsChanged()
    {
        if (_isClosed) return;
        foreach (string property in new[] { nameof(FooterLayoutLabel), nameof(FooterLayoutHelp),
            nameof(ShowBooruActionsLabel), nameof(ShowBooruActionsHint), nameof(FooterIconsOnlyLabel), nameof(FooterIconsOnlyHint),
            nameof(TitleBarStatusLabel), nameof(TitleBarStatusHint),
            nameof(TitleBarGraphLabel), nameof(TitleBarNetworkLabel), nameof(TitleBarDiskLabel),
            nameof(TitleBarDownloadsLabel), nameof(TitleBarProblemsLabel) })
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
    }
}
