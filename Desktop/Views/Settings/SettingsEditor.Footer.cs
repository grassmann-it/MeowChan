using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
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
    public string FooterDisplaysLabel => Texts.T("settings.footer.displays");
    public string FooterNetworkLabel => IoStatsDisplay.NetworkTitle();
    public string FooterDiskLabel => IoStatsDisplay.DiskTitle();
    public string FooterIoLabel => Texts.T("settings.footer.io");
    public string FooterIoHint => Texts.T("settings.footer.io.hint");
    public string TitleBarStatusLabel => Texts.T("settings.titleBar.status");
    public string TitleBarStatusHint => Texts.T("settings.titleBar.status.hint");
    public string TitleBarGraphLabel => Texts.T("settings.titleBar.elements.graph");
    public string TitleBarNetworkLabel => Texts.T("settings.titleBar.elements.network");
    public string TitleBarDiskLabel => Texts.T("settings.titleBar.elements.disk");
    public string TitleBarDownloadsLabel => Texts.T("footer.statistics.active");
    public string TitleBarProblemsLabel => Texts.T("footer.statistics.problems");
    public string FooterStatusLabel => Texts.T("settings.footer.statistics");
    public string FooterNetworkHint => Texts.T("settings.footer.network.hint");
    public string FooterDiskHint => Texts.T("settings.footer.disk.hint");
    public string FooterStatusHint => Texts.T("settings.footer.statistics.hint");
    public string FooterIconsOnlyLabel => Texts.T("settings.footer.iconsOnly");
    public string FooterIconsOnlyHint => Texts.T("settings.footer.iconsOnly.hint");
    public string FooterStatusMinWidthLabel => Texts.T("settings.footer.statusMinWidth");
    public string FooterStatusMinWidthHint => Texts.T("settings.footer.statusMinWidth.hint");
    public string FooterStatusMinWidthHelp => FieldHelp(nameof(FooterStatusMinWidthInput), FooterStatusMinWidthHint);
    public decimal FooterStatusMinWidthMinimum => Config.FooterStatusMinWidthMinimum;
    public decimal FooterStatusMinWidthMaximum => Config.FooterStatusMinWidthMaximum;

    private bool _showFooterNetwork, _showFooterDisk, _footerIconsOnly, _showTitleBarStatus;
    private bool _showTitleBarGraph, _showTitleBarNetwork, _showTitleBarDisk, _showTitleBarDownloads, _showTitleBarProblems;
    private decimal? _footerStatusMinWidth = Config.FooterStatusMinWidthDefault;
    public bool FooterIconsOnly
    {
        get => _footerIconsOnly;
        set => SetField(ref _footerIconsOnly, value, nameof(FooterIconsOnly));
    }

    /// <summary>UIX-12: width in DIP kept free for the status strip inside the single bottom band (default 144, 80 to 480).</summary>
    public decimal? FooterStatusMinWidth
    {
        get => _footerStatusMinWidth;
        set => SetField(ref _footerStatusMinWidth, value, nameof(FooterStatusMinWidth));
    }

    public bool ShowFooterNetwork
    {
        get => _showFooterNetwork;
        set => SetField(ref _showFooterNetwork, value, nameof(ShowFooterNetwork));
    }

    public bool ShowFooterDisk
    {
        get => _showFooterDisk;
        set => SetField(ref _showFooterDisk, value, nameof(ShowFooterDisk));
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

    public IReadOnlyList<SettingsChoice> FooterStatisticsChoices { get; private set; } = [];
    public IReadOnlyList<SettingsChoice> FooterIoChoices { get; private set; } = [];
    private SettingsChoice? _selectedFooterIo;
    public SettingsChoice? SelectedFooterIo
    {
        get => _selectedFooterIo;
        set => SetField(ref _selectedFooterIo, value, nameof(SelectedFooterIo));
    }

    private FooterIoPlacement FooterIoSelection => SelectedFooterIo is { } choice
        ? FooterIoPlacementCatalog.Parse(choice.Value) : _footerDisplaysBaseline.IoPlacement;

    private void SelectFooterIo(FooterIoPlacement placement)
    {
        if (FooterIoChoices.Count != 0) SelectedFooterIo = FooterIoChoices[(int)placement];
    }

    private SettingsChoice? _selectedFooterStatistics;
    public SettingsChoice? SelectedFooterStatistics
    {
        get => _selectedFooterStatistics;
        set => SetField(ref _selectedFooterStatistics, value, nameof(SelectedFooterStatistics));
    }

    private FooterStatisticsMode FooterStatisticsSelection =>
        Enum.TryParse(SelectedFooterStatistics?.Value, out FooterStatisticsMode mode) ? mode : _footerDisplaysBaseline.StatisticsMode;

    private void SelectFooterStatistics(FooterStatisticsMode mode)
    {
        if (FooterStatisticsChoices.Count != 0) SelectedFooterStatistics = FooterStatisticsChoices[(int)mode];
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
        FooterStatusMinWidth = config.FooterStatusMinWidth;
        ResetNumber(FooterStatusMinWidthInput, config.FooterStatusMinWidth);
        _showBooruActionsBaseline = config.ShowBooruTools;
        ShowBooruActions = config.ShowBooruTools;
        FooterEditor.SetNumberingContext(WorkViewSetting.Parse(SelectedWorkspaceMode?.Value ?? config.WorkspaceMode), config.ShowBooruTools);
        FooterEditor.Load(_footerBaseline);
    }

    private void LoadFooterDisplayDraft(FooterDisplayPreferences displays)
    {
        ShowFooterNetwork = displays.Network;
        ShowFooterDisk = displays.Disk;
        ShowTitleBarStatus = displays.TitleBarStatus;
        ShowTitleBarGraph = displays.TitleBarGraph;
        ShowTitleBarNetwork = displays.TitleBarNetwork;
        ShowTitleBarDisk = displays.TitleBarDisk;
        ShowTitleBarDownloads = displays.TitleBarDownloads;
        ShowTitleBarProblems = displays.TitleBarProblems;
        SelectFooterIo(displays.IoPlacement);
        SelectFooterStatistics(displays.StatisticsMode);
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
            if (ShowFooterNetwork == _footerDisplaysBaseline.Network) ShowFooterNetwork = displays.Network;
            if (ShowFooterDisk == _footerDisplaysBaseline.Disk) ShowFooterDisk = displays.Disk;
            if (ShowTitleBarStatus == _footerDisplaysBaseline.TitleBarStatus) ShowTitleBarStatus = displays.TitleBarStatus;
            if (ShowTitleBarGraph == _footerDisplaysBaseline.TitleBarGraph) ShowTitleBarGraph = displays.TitleBarGraph;
            if (ShowTitleBarNetwork == _footerDisplaysBaseline.TitleBarNetwork) ShowTitleBarNetwork = displays.TitleBarNetwork;
            if (ShowTitleBarDisk == _footerDisplaysBaseline.TitleBarDisk) ShowTitleBarDisk = displays.TitleBarDisk;
            if (ShowTitleBarDownloads == _footerDisplaysBaseline.TitleBarDownloads) ShowTitleBarDownloads = displays.TitleBarDownloads;
            if (ShowTitleBarProblems == _footerDisplaysBaseline.TitleBarProblems) ShowTitleBarProblems = displays.TitleBarProblems;
            if (FooterIoSelection == _footerDisplaysBaseline.IoPlacement) SelectFooterIo(displays.IoPlacement);
            if (FooterStatisticsSelection == _footerDisplaysBaseline.StatisticsMode) SelectFooterStatistics(displays.StatisticsMode);
            if (FooterIconsOnly == _footerDisplaysBaseline.IconsOnly) FooterIconsOnly = displays.IconsOnly;
        }
        _footerDisplaysBaseline = displays;
        RefreshToggleGroupBaseline(ShowFooterNetworkInput, displays.Network);
        RefreshToggleGroupBaseline(ShowFooterDiskInput, displays.Disk);
        RefreshToggleGroupBaseline(ShowTitleBarStatusInput, displays.TitleBarStatus);
        RefreshToggleGroupBaseline(ShowTitleBarGraphInput, displays.TitleBarGraph);
        RefreshToggleGroupBaseline(ShowTitleBarNetworkInput, displays.TitleBarNetwork);
        RefreshToggleGroupBaseline(ShowTitleBarDiskInput, displays.TitleBarDisk);
        RefreshToggleGroupBaseline(ShowTitleBarDownloadsInput, displays.TitleBarDownloads);
        RefreshToggleGroupBaseline(ShowTitleBarProblemsInput, displays.TitleBarProblems);
        RefreshGroupBaseline(FooterIoInput, ((int)displays.IoPlacement).ToString(CultureInfo.InvariantCulture));
        RefreshGroupBaseline(FooterStatisticsInput, ((int)displays.StatisticsMode).ToString(CultureInfo.InvariantCulture));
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
        FooterStatusMinWidth = values.FooterStatusMinWidth;
        ResetNumber(FooterStatusMinWidthInput, values.FooterStatusMinWidth);
        _resetFooterDisplaysRequested = true;
    }

    private void ApplyFooterDraft(Config candidate)
    {
        candidate.FooterPages = FooterEditor.Layout.ToStored();
        candidate.ShowBooruTools = ShowBooruActions;
        candidate.ShowFooterNetwork = ShowFooterNetwork;
        candidate.ShowFooterDisk = ShowFooterDisk;
        candidate.ShowTitleBarStatus = ShowTitleBarStatus;
        candidate.ShowTitleBarGraph = ShowTitleBarGraph;
        candidate.ShowTitleBarNetwork = ShowTitleBarNetwork;
        candidate.ShowTitleBarDisk = ShowTitleBarDisk;
        candidate.ShowTitleBarDownloads = ShowTitleBarDownloads;
        candidate.ShowTitleBarProblems = ShowTitleBarProblems;
        candidate.FooterIoMode = FooterIoSelection.ToString();
        FooterStatisticsMode mode = FooterStatisticsSelection;
        candidate.ShowFooterStatus = mode != FooterStatisticsMode.Off;
        candidate.FooterStatisticsDetailed = mode == FooterStatisticsMode.Detailed
            || mode == FooterStatisticsMode.Off && !_resetFooterDisplaysRequested && _footerDisplaysBaseline.Detailed;
        candidate.FooterIconsOnly = FooterIconsOnly;
        candidate.FooterStatusMinWidth = GetInteger(FooterStatusMinWidth, FooterStatusMinWidthLabel,
            Config.FooterStatusMinWidthMinimum, Config.FooterStatusMinWidthMaximum);
        candidate.SettingsBaselineFooterDisplays = _resetFooterDisplaysRequested ? null : _footerDisplaysBaseline;
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> FooterNumericFields()
    {
        yield return (FooterStatusMinWidthInput, FooterStatusMinWidth, FooterStatusMinWidthLabel, Texts.T("settings.unitDip"),
            Config.FooterStatusMinWidthMinimum, Config.FooterStatusMinWidthMaximum, true);
    }

    private void RefreshFooterDisplayChoices()
    {
        FooterIoPlacement placement = FooterIoSelection;
        FooterIoChoices = Array.ConvertAll(Enum.GetValues<FooterIoPlacement>(),
            value => new SettingsChoice(value.ToString(), FooterIoPlacementCatalog.Label(value)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(FooterIoChoices)));
        SelectFooterIo(placement);

        FooterStatisticsMode mode = FooterStatisticsSelection;
        FooterStatisticsChoices =
        [
            new(nameof(FooterStatisticsMode.Off), Texts.T("settings.footer.statistics.off")),
            new(nameof(FooterStatisticsMode.Compact), Texts.T("settings.footer.statistics.compact")),
            new(nameof(FooterStatisticsMode.Detailed), Texts.T("settings.footer.statistics.detailed"))
        ];
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(FooterStatisticsChoices)));
        SelectFooterStatistics(mode);
    }

    private void RaiseFooterTextsChanged()
    {
        if (_isClosed) return;
        foreach (string property in new[] { nameof(FooterLayoutLabel), nameof(FooterLayoutHelp),
            nameof(ShowBooruActionsLabel), nameof(ShowBooruActionsHint), nameof(FooterDisplaysLabel), nameof(FooterNetworkLabel), nameof(FooterDiskLabel), nameof(FooterStatusLabel),
            nameof(FooterNetworkHint), nameof(FooterDiskHint), nameof(FooterIoLabel), nameof(FooterIoHint), nameof(FooterStatusHint), nameof(FooterIconsOnlyLabel), nameof(FooterIconsOnlyHint),
            nameof(TitleBarStatusLabel), nameof(TitleBarStatusHint),
            nameof(TitleBarGraphLabel), nameof(TitleBarNetworkLabel), nameof(TitleBarDiskLabel),
            nameof(TitleBarDownloadsLabel), nameof(TitleBarProblemsLabel),
            nameof(FooterStatusMinWidthLabel), nameof(FooterStatusMinWidthHint), nameof(FooterStatusMinWidthHelp) })
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
    }
}
