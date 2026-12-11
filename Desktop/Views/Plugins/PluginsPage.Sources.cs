using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;

namespace MeowChan;

internal enum SourcesPluginsFilter { Sources, ImageFilters, AllPlugins }

internal static class SourcesPluginsFilterPolicy
{
    internal static bool Includes(PluginCatalogEntry entry, SourcesPluginsFilter filter) => filter switch
    {
        SourcesPluginsFilter.Sources => entry.IsSource,
        SourcesPluginsFilter.ImageFilters => entry.IsFilter,
        _ => true
    };
}

// This management control now lives inside SourcesPage, not in a separate workspace destination. Keeping the existing
// action/draft/repair owner intact also keeps captured revisions, generations and all confirmation dialogs intact.
public partial class PluginsPage
{
    internal event EventHandler? CatalogChanged;
    internal event EventHandler? PresentationChanged;
    internal event EventHandler? SourceOverviewRequested;
    internal event EventHandler? SourcePluginPaneChanged;
    private bool _sourcePluginPaneVisible;
    /// <summary>Set by the Sources page: focuses its selected source card (or the detail heading, narrow). False when it has none.</summary>
    internal Func<bool>? FocusSourceCard { get; set; }
    internal Func<string?>? FocusedSourcePluginKey { get; set; }
    internal Func<bool>? OpenFocusedSourceActions { get; set; }
    internal IReadOnlyList<PluginCatalogEntry> CatalogEntries => _catalog?.Entries ?? Array.Empty<PluginCatalogEntry>();
    internal string? PluginActionMenuTargetKey => _pluginMenuTarget?.Key;
    internal SourcesPluginsFilter Filter => (SourcesPluginsFilter)Math.Max(0, C<ComboBox>("PluginCategory").SelectedIndex);
    internal bool ShowingSourcePluginDetails => SourceContent != null && Filter == SourcesPluginsFilter.Sources
        && _showDetails && Selected is { } entry && Included(entry);

    /// <summary>The source overview supplied by SourcesPage. It shares this control's header, operations and inventory banners.</summary>
    public Control? SourceContent
    {
        get => C<ContentControl>("SourceContentHost").Content as Control;
        set { C<ContentControl>("SourceContentHost").Content = value; SetFilter(SourcesPluginsFilter.Sources); }
    }

    private bool _sourceOperationBusy;
    internal void SetSourceOperationBusy(bool busy)
    {
        if (_sourceOperationBusy == busy) return;
        _sourceOperationBusy = busy;
        if (busy)
        {
            ClosePluginActionMenu();
            ClosePluginSurfaceMenu();
        }
        FitHeaderActions();
        C<WrapPanel>("PluginsHeaderActions").IsEnabled = !busy;
        UpdateTestButtons();
        UpdateListInteraction();
        if (!busy && !_busy && _testStatusKey == null) C<TextBlock>("PluginTestStatus").Text = string.Empty;
        FitStatusRow();
        if (!busy) ScheduleCatalogRefresh();
    }

    internal void ClosePluginMenus()
    {
        ClosePluginActionMenu();
        ClosePluginSurfaceMenu();
    }

    internal void CloseSourceDetailMenu()
    {
        if (PluginActionMenu?.PlacementTarget is Button { Name: "SourcePluginMore" }) ClosePluginActionMenu();
        if (_pluginSurfaceMenu?.PlacementTarget is Button { Name: "SourcesMoreButton" }) ClosePluginSurfaceMenu();
    }

    internal bool TryDismissMergedLayer()
    {
        if (PluginActionMenu?.IsOpen == true) { ClosePluginActionMenu(restoreFocus: true); return true; }
        if (ClosePluginSurfaceMenu()) return true;
        if (IsDiscardConfirmationOpen) { CancelDiscardConfirmation(); return true; }
        if (_sourceOperationBusy) return false;
        if (_busy) { OnCancelClick(this, new Avalonia.Interactivity.RoutedEventArgs()); return true; }
        if (ShowingSourcePluginDetails || IsFocusInPluginDetail())
        {
            if (CurrentDraft?.HasDiscardableChanges == true)
            {
                Button save = C<Button>("PluginSave");
                if (!save.IsEnabled || !save.Focus()) C<Button>("PluginDiscard").Focus();
                return true;
            }
            return C<Button>("PluginBack").IsEffectivelyVisible && TryNavigateBack();
        }
        return false;
    }

    internal void SetFilter(SourcesPluginsFilter filter)
    {
        if (_ended || _busy || IsDiscardConfirmationOpen) return;
        bool unchanged = Filter == filter && !_showDetails && _olderBuildsGroup == null;
        ClosePluginActionMenu();
        ClosePluginSurfaceMenu();
        _showDetails = false;
        _olderBuildsGroup = null;
        if (unchanged) return;
        C<ComboBox>("PluginCategory").SelectedIndex = (int)filter;
        RenderList(); RenderDetails();
    }

    internal async Task ActivateMergedAsync(SourcesPluginsFilter filter = SourcesPluginsFilter.Sources)
    {
        SetFilter(filter);
        await ActivateAsync();
    }

    internal void SelectSourcePlugin(string key, bool details = false)
    {
        if (_busy || IsDiscardConfirmationOpen) return;
        SelectCore(key, openDetails: details);
        if (details) FocusPluginHeading();
    }

    private void FocusPluginHeading() => Dispatcher.UIThread.Post(() =>
    {
        TextBlock heading = C<TextBlock>("PluginHeading");
        if (_ended || !heading.IsEffectivelyVisible) return;
        heading.Focusable = true; heading.BringIntoView(); heading.Focus();
    }, DispatcherPriority.Loaded);

    private bool ReturnToSourceOverview()
    {
        if (_busy || IsDiscardConfirmationOpen) return false;
        ClosePluginActionMenu();
        ClosePluginSurfaceMenu();
        _showDetails = false;
        _olderBuildsGroup = null;
        ApplyPaneVisibility();
        SourceOverviewRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal void CopySourcePluginPresentation(TextBlock summary, WrapPanel steps, TextBlock next, TextBlock shared,
        Button enabled, Button candidate, Button sdk, string sourceId, Button? review = null)
    {
        if (Selected is not { } entry) return;
        PluginEntryPresentation presentation = PluginEntryPresentation.Create(entry, WorkersFor(entry), CurrentDraft, _catalog?.Profile.Revision, sdkMismatch: _services?.HasSdkMismatch);
        summary.Text = presentation.IsActiveCandidate ? Texts.T("plugins.candidate.current") : string.Empty;
        summary.IsVisible = presentation.IsActiveCandidate;
        RenderLifecycleSteps(steps, entry, presentation, deviationsOnly: true);
        next.Text = LifecycleNextText(entry, presentation);
        next.IsVisible = !string.IsNullOrEmpty(next.Text);
        string[] siblings = presentation.Sources.Where(source => source.SourceId != sourceId).Select(source => source.Name).ToArray();
        shared.Text = siblings.Length > 0 ? Texts.T("sources.appliesTogether", string.Join(", ", siblings)) : string.Empty;
        shared.IsVisible = siblings.Length > 0;
        CopyAction("PluginEnabled", enabled);
        CopyAction("PluginSelectCandidate", candidate);
        CopyAction("PluginApproveSdkTransition", sdk);
        if (review is not null) CopyAction("PluginReviewRepair", review);
        void CopyAction(string name, Button target)
        {
            Button original = C<Button>(name);
            string id = name == "PluginEnabled" ? entry.Activation?.Enabled == true ? "plugins.disable" : "plugins.enable"
                : "plugins.select-candidate";
            if (name is "PluginApproveSdkTransition" or "PluginReviewRepair")
            {
                string label = Texts.T(name == "PluginReviewRepair" ? "plugins.repair.review" : "plugins.sdkTransition.action");
                var face = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                    Children = { CommandBindings.NamedIcon("check"), new TextBlock { Text = label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } } };
                target.Content = name == "PluginApproveSdkTransition" ? WorkspaceIcons.WithFlyoutChevron(face) : face;
                AutomationProperties.SetName(target, label);
            }
            else CommandBindings.ApplyLabeled(target, id, CommandCatalog.Label(id));
            target.IsVisible = original.IsVisible;
            target.IsEnabled = original.IsEnabled;
            // Reuse the exact action invocation, not a second activation implementation.
            target.Tag = original.Tag;
            AutomationProperties.SetHelpText(target, AutomationProperties.GetHelpText(original));
        }
    }

    internal Task ExecuteSourcePluginActionAsync(Button action) => action.Tag is PluginActionInvocation invocation
        ? ExecutePluginActionAsync(invocation, action) : Task.CompletedTask;

    internal void AppendSourcePluginActions(ContextMenuBuilder menu, string key, string sourceId, ListBoxItem origin)
    {
        if (_catalog == null || _sourceList == null || _entries.GetValueOrDefault(key) is not { } entry) return;
        var target = PluginActionTarget.Capture(entry, _catalog.Profile.Revision);
        var listContext = new ListActionContext(_sourceList, sourceId, origin);
        var presentation = ListPresentation(entry);
        menu.Section();
        Add("plugins.details");
        Add(entry.Activation?.Enabled == true ? "plugins.disable" : "plugins.enable");
        if (presentation.Sources.Any(source => source.SourceId == sourceId)) Add("plugins.watches");
        if (entry.PluginId != null || entry.Description?.PluginId != null) Add("plugins.copyPluginId");
        menu.Section();
        if (presentation.NeedsRepairReview) Add("plugins.repair.review");
        if (HasPluginSettings(entry)) Add("plugins.show-settings");
        if (presentation.Filters.Count > 0) Add("plugins.show-grants");
        Add("plugins.show-developer-tools");

        void Add(string id)
        {
            var invocation = CapturePluginActionInvocation(id, target) with
            { ListContext = listContext, SourceId = id == "plugins.watches" ? sourceId : null };
            string? Reason() => PluginActionUnavailableReason(invocation);
            AddPluginMenuItem(menu, invocation, origin, () => Reason() == null, Reason);
        }
    }

    /// <summary>Opens the plugin's details and there the bundled repair review, as the plugin page's own button does.</summary>
    internal void ReviewSourceRepair(BundledChangeOffer? offer = null)
    {
        if (Selected is not { } entry || _busy || IsDiscardConfirmationOpen) return;
        offer ??= entry.ChangeReview;
        SelectSourcePlugin(entry.Key, details: true);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_ended && Selected?.Key == entry.Key && ShowingSourcePluginDetails)
                OpenActions.Start(() => RunRepairReviewAsync(offer, C<Button>("PluginReviewRepair")), "plugins.bundled.review");
        }, DispatcherPriority.Loaded);
    }

    internal void ApproveSourceSdk()
    {
        if (Selected is not { } entry || _busy || IsDiscardConfirmationOpen) return;
        SelectSourcePlugin(entry.Key, details: true);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_ended && Selected?.Key == entry.Key && ShowingSourcePluginDetails)
                OnApproveSdkTransitionClick(C<Button>("PluginApproveSdkTransition"), new Avalonia.Interactivity.RoutedEventArgs());
        }, DispatcherPriority.Loaded);
    }
}
