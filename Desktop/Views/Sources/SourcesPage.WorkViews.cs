using System;
using System.Linq;
using MeowChan.Desktop;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class SourcesPage
{
    private WorkView _workView = WorkView.Advanced;
    private SourceListRow? _sourceMenuTarget;
    private string? _sourceMenuLanguage;
    private bool _sourceMenuWasBusy;

    internal WorkView WorkView => _workView;

    internal void ApplyWorkView(WorkView view, bool viewChanged)
    {
        if (_ended) return;
        _workView = view;
        if (viewChanged)
        {
            CloseSourceContextMenu();
            SourcePluginManagement.CloseSourceDetailMenu();
            ReloadSplitSize();
        }
        WorkViewPresenter.ApplyExpander(CapabilitiesExpander, view, viewChanged);
        WorkViewPresenter.ApplyExpander(AdapterDetails, view, viewChanged);
        RefreshWorkViewPresentation();
    }

    private void RefreshWorkViewPresentation()
    {
        var row = Selected;
        if (!ReferenceEquals(_sourceMenuTarget, row) || _sourceMenuLanguage != Texts.Language || _sourceMenuWasBusy != IsBusy)
        {
            if (_sourceMenuTarget != null) SourcePluginManagement.CloseSourceDetailMenu();
            _sourceMenuTarget = row;
            _sourceMenuLanguage = Texts.Language;
            _sourceMenuWasBusy = IsBusy;
        }
        ValidateSourceContextMenu();

        WorkViewGate.Apply(this.FindControl<Button>("SourceWebsiteButton")!, _workView);
        WorkViewGate.Apply(SourceAddToDownloadsButton, _workView, row?.IsBooruOnly == false);
        WorkViewGate.Apply(SourceRulesButton, _workView);
        WorkViewGate.Apply(SourceDiagnosticsButton, _workView);
        WorkViewGate.Apply(SourcePluginButton, _workView, row?.Plugin != null);
        this.FindControl<Button>("SourceAttentionDetails")!.IsVisible = false;

        Button pluginMore = this.FindControl<Button>("SourcePluginMore")!;
        pluginMore.IsVisible = row?.Plugin != null;
        WorkViewMoreSurface.Entry[] entries = row == null || pluginMore.IsVisible ? [] : SourceMoreEntries(row);
        WorkViewMoreSurface.Configure(SourcesMoreButton, entries);
        if (pluginMore.IsVisible && row != null)
        {
            string label = Texts.T("plugins.actionsFor", row.Name);
            AutomationProperties.SetName(pluginMore, label);
            ToolTip.SetTip(pluginMore, label);
            pluginMore.IsEnabled = !IsBusy && !SourcePluginManagement.IsDiscardConfirmationOpen;
        }
    }

    private WorkViewMoreSurface.Entry[] SourceMoreEntries(SourceListRow row)
    {
        var menu = new ContextMenuBuilder();
        AppendSourceActions(menu, row);
        return WorkViewMoreSurface.Entries(menu.ToModel());
    }

    private void OnSourcesMoreClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button origin || Selected is not { } row || _ended || IsBusy) return;
        if (row.Plugin is { } plugin)
        {
            SourcePluginManagement.OpenPluginActionMenu(SourcePluginManagement.RepresentativeOrSelf(plugin).Key,
                origin, details: true, appendSourceActions: builder => AppendSourceActions(builder, row));
            return;
        }

        WorkViewMoreSurface.Open(origin, SourceMoreEntries(row));
    }

    private void AppendSourceActions(ContextMenuBuilder menu, SourceListRow row, bool fromList = false)
    {
        menu.Section();
        bool Current() => !_ended && !IsBusy && SourcePluginManagement.Filter == SourcesPluginsFilter.Sources
            && (fromList ? SourceList.IsEffectivelyVisible && _rows.Any(item => ReferenceEquals(item, row))
                         : ReferenceEquals(Selected, row));
        if (InMenu(this.FindControl<Button>("SourceWebsiteButton")!))
            Add("location.open-source", "sources.website", () => OpenActions.Start(() => OpenFrozenSourceAsync(row), "sources.website.open"), requiresSession: false);
        if (InMenu(SourceRulesButton))
            Add("rules.edit-scope", "sources.rules", () => _editRules?.Invoke(row.Id), _editRules != null, requiresSession: false, requiresRules: true);
        if (InMenu(SourceDiagnosticsButton))
            Add("navigation.diagnostics", "sources.diagnostics", () => _openDiagnostics?.Invoke(row.Id), _openDiagnostics != null);
        if (!row.IsBooruOnly && InMenu(SourceAddToDownloadsButton))
            Add("input.focus-url", "sources.addInDownloads", () => OnAddToDownloadsClick(this, new RoutedEventArgs()), _addToDownloads != null);

        bool InMenu(Button button) => fromList || WorkViewGate.HiddenByView(button);

        void Add(string id, string label, Action run, bool hasHandler = true, bool requiresSession = true, bool requiresRules = false)
        {
            bool Available() => Current() && hasHandler && (!requiresSession || _available) && (!requiresRules || _available || _rulesReadable);
            string? Reason() => Available() ? null : IsBusy ? Texts.T("menu.unavailable.busy") : UnavailableReason();
            menu.Command(id, run, Available(), Reason(), Texts.T(label), availableWhen: Available, reasonWhen: Reason);
        }
    }
}
