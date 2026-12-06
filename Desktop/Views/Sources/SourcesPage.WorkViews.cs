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
        SourcesMoreButton.IsVisible = row != null && !pluginMore.IsVisible;
        if (row == null) return;
        Button owner = pluginMore.IsVisible ? pluginMore : SourcesMoreButton;
        string label = Texts.T("plugins.actionsFor", row.Name);
        if (!pluginMore.IsVisible) WorkViewMoreSurface.Apply(owner, label);
        else AutomationProperties.SetName(owner, label);
        ToolTip.SetTip(owner, label);
        owner.IsEnabled = !IsBusy && !SourcePluginManagement.IsDiscardConfirmationOpen;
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

        var menu = new ContextMenuBuilder().Named(AutomationProperties.GetName(origin)!);
        AppendSourceActions(menu, row);
        SourcePluginManagement.OpenPluginSurfaceMenu(origin, menu);
    }

    private void AppendSourceActions(ContextMenuBuilder menu, SourceListRow row, bool fromList = false)
    {
        menu.Section();
        bool Current() => !_ended && !IsBusy && SourcePluginManagement.Filter == SourcesPluginsFilter.Sources
            && (fromList ? SourceList.IsEffectivelyVisible && _rows.Any(item => ReferenceEquals(item, row))
                         : ReferenceEquals(Selected, row));
        Add("location.open-source", "sources.website", () => OpenActions.Start(() => OpenFrozenSourceAsync(row), "sources.website.open"), requiresSession: false);
        Add("rules.edit-scope", "sources.rules", () => _editRules?.Invoke(row.Id), _editRules != null);
        Add("navigation.diagnostics", "sources.diagnostics", () => _openDiagnostics?.Invoke(row.Id), _openDiagnostics != null);
        if (!row.IsBooruOnly)
            Add("input.focus-url", "sources.addInDownloads", () => OnAddToDownloadsClick(this, new RoutedEventArgs()), _addToDownloads != null);

        void Add(string id, string label, Action run, bool hasHandler = true, bool requiresSession = true)
        {
            bool Available() => Current() && hasHandler && (!requiresSession || _available);
            string? Reason() => Available() ? null : IsBusy ? Texts.T("menu.unavailable.busy") : UnavailableReason();
            menu.Command(id, run, Available(), Reason(), Texts.T(label), availableWhen: Available, reasonWhen: Reason);
        }
    }
}
