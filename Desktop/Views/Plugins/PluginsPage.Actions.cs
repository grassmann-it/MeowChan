using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;
using Ursa.Controls;

namespace MeowChan;

public partial class PluginsPage
{
    internal static readonly string[] PluginActionCommandIds =
    {
        "plugins.enable", "plugins.disable", "plugins.details", "plugins.show-settings", "plugins.watches",
        "plugins.select-candidate", "plugins.rollback", "plugins.show-grants", "plugins.show-developer-tools", "plugins.actions"
    };

    private sealed record ListActionContext(PluginSelectionList List, string RowId, ListBoxItem? MenuRow = null)
    {
        internal PluginListRow? ResolveRow() => MenuRow is null ? List.Current
            : ReferenceEquals(List.Realized(RowId), MenuRow) ? MenuRow.DataContext as PluginListRow : null;
    }
    private sealed record PluginActionInvocation(string CommandId, PluginActionTarget Target, long OperationGeneration,
        string? SourceId = null, ListActionContext? ListContext = null);
    private PluginActionInvocation CapturePluginActionInvocation(string id, PluginActionTarget target) =>
        new(id, target, _operationGeneration);
    internal ContextMenu? PluginActionMenu { get; private set; }
    private PluginActionTarget? _pluginMenuTarget;
    private ListActionContext? _pluginMenuListContext;
    private bool _pluginMenuWasBusy;
    private bool _pluginMenuReturnFocus;
    private string? _pluginMenuLanguage;

    private void InitializePluginActions()
    {
        var list = PluginList;
        list.AddHandler(PointerPressedEvent, OnPluginActionPointerPressed, RoutingStrategies.Tunnel);
        list.AddHandler(ContextRequestedEvent, OnPluginActionContextRequested, RoutingStrategies.Tunnel);
        Button more = C<Button>("PluginMoreActions");
        WorkViewMoreSurface.PrepareKeyboardToggle(more);
        WorkViewMoreSurface.PrepareKeyboardToggle(C<Button>("PluginWatches"));
        WorkViewMoreSurface.PrepareKeyboardToggle(C<Button>("PluginsMoreButton"));
        CommandBindings.Apply(more, "plugins.actions", iconOnly: true);
    }

    private PluginCatalogEntry? PluginActionEntry(PluginActionTarget target) =>
        _entries.GetValueOrDefault(target.Key);

    private PluginActionTarget? CaptureSelectedPluginActionTarget() =>
        Selected is { } entry && _catalog != null && Included(entry)
            ? PluginActionTarget.Capture(entry, _catalog.Profile.Revision) : null;

    // A group can keep its chosen candidate. The cursor decides which group or source owns the shortcut.
    private PluginCatalogEntry? ListActionEntry(PluginSelectionList list, PluginListRow row) =>
        list == PluginList ? _entries.GetValueOrDefault(EntryKeyForRow(row)) : ResolveSourcePlugin?.Invoke(row.Id);

    private PluginActionInvocation? CaptureShortcutAction(string id)
    {
        if (_catalog == null || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual focus) return null;
        var list = ActiveList;
        if (focus.GetSelfAndVisualAncestors().Contains(list))
        {
            if (!list.IsEffectivelyVisible || !MainWindow.IsListCommandSource(focus, list)
                || list.Current is not { IsGroup: false } row
                || ItemActivation.ItemAt<PluginListRow>(focus, list) is { } focusedRow && focusedRow.Id != row.Id
                || ListActionEntry(list, row) is not { } entry || !Included(entry))
                return null;
            return CapturePluginActionInvocation(id, PluginActionTarget.Capture(entry, _catalog.Profile.Revision))
                with { ListContext = new(list, row.Id) };
        }
        bool detail = IsFocusInPluginDetail() || FocusedSourcePluginKey?.Invoke() is { } sourceKey
            && _entries.GetValueOrDefault(sourceKey) is { } source && RepresentativeOrSelf(source).Key == _selectedKey;
        return detail && CaptureSelectedPluginActionTarget() is { } target ? CapturePluginActionInvocation(id, target) : null;
    }

    private bool IsCurrentActionTarget(PluginActionTarget target, ListActionContext? listContext) =>
        listContext is { List: var list, RowId: var id }
            ? ReferenceEquals(ActiveList, list) && list.IsEffectivelyVisible && listContext.ResolveRow() is { IsGroup: false } row
                && row.Id == id && ListActionEntry(list, row)?.Key == target.Key
            : _selectedKey == target.Key;

    internal bool CanExecutePluginAction(string id) => CaptureShortcutAction(id) is { } action &&
        PluginActionUnavailableReasonKey(action) == null;

    internal string? PluginActionDisabledReason(string id) => CaptureShortcutAction(id) is { } action
        ? PluginActionUnavailableReason(action) : Texts.T("plugins.reason.noActivation");

    private string? PluginActionUnavailableReason(PluginActionInvocation action) =>
        PluginActionUnavailableReasonKey(action) is { } key ? RulesPluginsEarlyCatalog.T(key) : null;

    // Resolve provenance before translating; never infer keys from menu text.
    private string? PluginActionUnavailableReasonKey(PluginActionInvocation action)
    {
        if (_ended || !IsEffectivelyVisible || !IsEffectivelyEnabled || IsDiscardConfirmationOpen || _sourceOperationBusy)
            return "plugins.unavailable";
        if (_busy && action.CommandId != "plugins.actions") return "plugins.reason.busy";
        if (action.OperationGeneration != _operationGeneration || _catalog == null || PluginActionEntry(action.Target) is not { } entry || !Included(entry)
            || !IsCurrentActionTarget(action.Target, action.ListContext) || !action.Target.Matches(entry, _catalog.Profile.Revision))
            return "plugins.reason.targetChanged";
        if (action.CommandId == "plugins.actions") return null;
        var presentation = ListPresentation(entry);
        return action.CommandId switch
        {
            "plugins.enable" => !IsLiveInventoryReady ? "plugins.early.waitLiveInventory" :
                _services == null || entry.PluginId == null || entry.Activation == null ? "plugins.reason.noActivation" :
                entry.Activation.Enabled ? "plugins.reason.alreadyEnabled" : EnableReviewBlockReason(entry),
            "plugins.disable" => !IsLiveInventoryReady ? "plugins.early.waitLiveInventory" :
                _services == null || entry.PluginId == null || entry.Activation == null ? "plugins.reason.noActivation" :
                !entry.Activation.Enabled ? "plugins.reason.alreadyDisabled" : null,
            "plugins.select-candidate" => !IsLiveInventoryReady ? "plugins.early.waitLiveInventory" :
                _services == null || entry.PluginId == null || !presentation.CanSelectCandidate ? "plugins.reason.noCandidate" :
                !presentation.CandidateChoiceRequired ? "plugins.reason.alreadySelected" : ReviewBlockReason(presentation),
            "plugins.rollback" => !IsLiveInventoryReady ? "plugins.early.waitLiveInventory" :
                _services == null || entry.PluginId == null || entry.Activation?.LastGood == null ? "plugins.reason.noRollback" : null,
            "plugins.show-settings" => HasPluginSettings(entry) ? null : "plugins.reason.noSettings",
            "plugins.watches" => OpenSourceWatches == null || presentation.Sources.Count == 0
                || action.SourceId != null && !presentation.Sources.Any(source => source.SourceId == action.SourceId)
                    ? "plugins.reason.noWatches" : null,
            "plugins.show-grants" => presentation.Filters.Count > 0 ? null : "plugins.reason.noGrants",
            "plugins.copyPluginId" => entry.PluginId == null && entry.Description?.PluginId == null ? "plugins.reason.noActivation" : null,
            "plugins.repair.review" => !IsLiveInventoryReady ? "plugins.early.waitLiveInventory" :
                presentation.NeedsRepairReview ? BundledReviewBlockReasonKey() : "plugins.reason.targetChanged",
            "plugins.show-developer-tools" or "plugins.details" => null,
            _ => "plugins.unavailable"
        };
    }

    private string? EnableReviewBlockReason(PluginCatalogEntry entry) =>
        ReviewBlockReason(ListPresentation(RepresentativeOrSelf(entry)));

    private static string? ReviewBlockReason(PluginEntryPresentation presentation) =>
        presentation.NeedsRepairReview ? "sources.inline.needsRepair"
        : presentation.HasAutomaticSdkTransition ? "plugins.sdkTransition.action" : null;

    private static bool HasPluginSettings(PluginCatalogEntry entry) =>
        PluginEntryPresentation.Create(entry).DescriptionMetadata is { } description &&
        (description.Settings.Fields.Count > 0 || description.Sources.Any(source => source.Settings.Fields.Count > 0));

    internal bool HasPendingBundledRepairs() => _groups.Any(group =>
    {
        PluginCatalogEntry[] members = group.ToArray();
        if (members.Length == 0) return false;
        PluginCatalogEntry representative = members.FirstOrDefault(member => member.CandidateId != null && member.CandidateId == member.Activation?.StartupCandidateId)
            ?? members.FirstOrDefault(member => member.CandidateId != null && member.CandidateId == member.Activation?.Pending?.CandidateId)
            ?? members.FirstOrDefault(member => member.CandidateId != null && member.CandidateId == member.Activation?.Active?.CandidateId)
            ?? members.FirstOrDefault(member => member.Candidate?.IsPresent == true)
            ?? members[0];
        return ListPresentation(representative).NeedsRepairReview;
    });

    private void RefreshPluginActions()
    {
        if (PluginActionMenu != null && (_pluginMenuTarget == null || _catalog == null
            || PluginActionEntry(_pluginMenuTarget) is not { } menuEntry || !Included(menuEntry)
            || !_pluginMenuTarget.Matches(menuEntry, _catalog.Profile.Revision)
            || _pluginMenuWasBusy != _busy || _pluginMenuLanguage != Texts.Language || !IsEffectivelyEnabled || _sourceOperationBusy
            || !_busy && !IsCurrentActionTarget(_pluginMenuTarget, _pluginMenuListContext)))
            ClosePluginActionMenu();

        FitHeaderActions();
        UpdateAddAction();
        PluginActionTarget? target = CaptureSelectedPluginActionTarget();
        Button more = C<Button>("PluginMoreActions");
        CommandBindings.BindExisting(more, "plugins.actions");
        string moreLabel = target == null ? Texts.T("plugins.actions") : Texts.T("plugins.actionsFor", Selected!.Name);
        AutomationProperties.SetName(more, moreLabel);
        ToolTip.SetTip(more, moreLabel);
        more.IsEnabled = target != null && !IsDiscardConfirmationOpen && !_ended;
        if (target == null) return;
        PluginCatalogEntry entry = Selected!;
        BindAction("PluginEnabled", entry.Activation?.Enabled == true ? "plugins.disable" : "plugins.enable");
        BindAction("PluginSelectCandidate", "plugins.select-candidate");
        BindAction("PluginRollback", "plugins.rollback");
        PluginEntryPresentation view = ListPresentation(entry);
        BindAction("PluginWatches", "plugins.watches", opensMenu: view.Sources.Count > 1);
        if (this.FindControl<Button>("PluginSettingsAction") != null) BindAction("PluginSettingsAction", "plugins.show-settings");
        // One primary action at a time: the repair review or SDK transition outranks a plain build choice,
        // and a disabled plugin already pointing at this build asks for Enable rather than a redundant build selection.
        Button selectCandidate = C<Button>("PluginSelectCandidate");
        selectCandidate.IsVisible = view.CandidateChoiceRequired && !view.NeedsRepairReview && !view.HasAutomaticSdkTransition
            && (entry.Activation?.Enabled == true || !view.IsSelectedCandidate || entry.SavedBuildDraft != null || view.IsRollbackPinned);
        Button sdkTransition = C<Button>("PluginApproveSdkTransition");
        sdkTransition.Content = Texts.T("plugins.sdkTransition.action");
        CommandBindings.EnsureIconBeforeText(sdkTransition, "check", opensMenu: true);
        sdkTransition.IsVisible = view.HasAutomaticSdkTransition && !view.NeedsRepairReview;
        sdkTransition.IsEnabled = IsLiveInventoryReady && view.HasAutomaticSdkTransition && CanUseLists();
        AutomationProperties.SetName(sdkTransition, Texts.T("plugins.sdkTransition.action"));
        AutomationProperties.SetHelpText(sdkTransition, view.HasAutomaticSdkTransition && view.AutomaticSdkTransition is { } transition
            ? Texts.T("plugins.sdkTransition.automaticHint", transition.FromSdkVersion, transition.ToSdkVersion, transition.ExecutionRevision)
            : string.Empty);
        Button reviewRepair = C<Button>("PluginReviewRepair");
        // One name for every entry point of the review dialog (Plugins header, this card, the Danbooru page, the dialog title).
        reviewRepair.Content = Texts.T("plugins.repair.review");
        CommandBindings.EnsureIconBeforeText(reviewRepair, "check");
        reviewRepair.Tag = view.HasBundledChangeReview ? entry.ChangeReview : null;
        reviewRepair.IsVisible = view.NeedsRepairReview;
        reviewRepair.IsEnabled = view.NeedsRepairReview && !_sourceOperationBusy && !IsDiscardConfirmationOpen &&
            BundledReviewBlockReasonKey() is null;
        AutomationProperties.SetName(reviewRepair, Texts.T("plugins.repair.review"));
        AutomationProperties.SetHelpText(reviewRepair, !view.NeedsRepairReview ? string.Empty
            : view.HasBundledChangeReview ? Texts.T("plugins.step.next.review", Texts.T("plugins.repair.review"))
            : view.HasSdkMismatch ? PluginContentPresentation.SdkMismatchHint() : view.ActivationProblem ?? string.Empty);
        bool saveIsPrimary = C<Border>("PluginDraftFooter").IsVisible && C<Button>("PluginSave").Classes.Contains("primary");
        selectCandidate.Classes.Set("primary", !saveIsPrimary && selectCandidate.IsEnabled);
        sdkTransition.Classes.Set("primary", !saveIsPrimary && sdkTransition.IsEnabled);
        reviewRepair.Classes.Set("primary", !saveIsPrimary && reviewRepair.IsEnabled);
        C<WrapPanel>("PluginStatusActions").IsVisible = reviewRepair.IsVisible || sdkTransition.IsVisible || selectCandidate.IsVisible;
        // The object menu lists Watches with its source chooser in every view.
        WorkViewGate.Apply(C<Button>("PluginWatches"), _workView, view.Sources.Count > 0 && !_narrow);
        C<Button>("PluginEnabled").Classes.Set("primary", !saveIsPrimary && !C<WrapPanel>("PluginStatusActions").IsVisible
            && !_busy && entry.Activation?.Enabled == false && C<Button>("PluginEnabled").IsEnabled);
        if (selectCandidate.IsVisible) ShowReasons("PluginActivationReasons", "PluginEnabled", "PluginSelectCandidate");
        else ShowReasons("PluginActivationReasons", "PluginEnabled");
        if (this.FindControl<SelectableTextBlock>("PluginRecoveryReasons") != null)
            ShowReasons("PluginRecoveryReasons", "PluginRollback");
        if (this.FindControl<SelectableTextBlock>("PluginActionHint") is { } hint)
        {
            hint.Text = Texts.T("plugins.actionsDirtyHint");
            hint.IsVisible = _drafts.Values.Any(draft => draft.Dirty);
            AutomationProperties.SetName(hint, hint.Text);
        }

        void BindAction(string controlName, string id, bool opensMenu = false)
        {
            Button button = C<Button>(controlName);
            var action = CapturePluginActionInvocation(id, target);
            string? reason = PluginActionUnavailableReason(action);
            button.Tag = action;
            CommandBindings.ApplyLabeled(button, id, CommandCatalog.Label(id), describe: null, opensMenu: opensMenu);
            button.IsEnabled = reason == null;
            _actionReasons[controlName] = reason;
            AutomationProperties.SetHelpText(button, CommandBindings.Tooltip(id, reason) + " · " + Texts.T("plugins.lifecycleHint")
                + (_drafts.Values.Any(draft => draft.Dirty) ? " · " + Texts.T("plugins.actionsDirtyHint") : string.Empty));
        }
    }

    private Task ExecutePluginControlActionAsync(string controlName) => this.FindControl<Button>(controlName)?.Tag is PluginActionInvocation action
        ? ExecutePluginActionAsync(action, C<Button>(controlName)) : Task.CompletedTask;

    internal Task ExecutePluginShortcutAsync(string id)
    {
        if (CaptureShortcutAction(id) is not { } action) return Task.CompletedTask;
        Control origin = action.ListContext is { } context
            ? (Control?)context.List.Realized(context.RowId) ?? context.List
            : TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control ?? C<Button>("PluginMoreActions");
        return ExecutePluginActionAsync(action, origin);
    }

    private async Task ExecutePluginActionAsync(PluginActionInvocation action, Control origin)
    {
        string? reasonKey = PluginActionUnavailableReasonKey(action);
        if (reasonKey != null) { ClosePluginActionMenu(); ErrorLocalized(reasonKey); return; }
        // Do not let a detached popup or a background window invoke a stale command.
        if (!CommandRouter.IsRoutingContextActive(this, this)) return;
        if (action.CommandId == "plugins.actions")
        {
            if (Filter != SourcesPluginsFilter.Sources || OpenFocusedSourceActions?.Invoke() != true)
                OpenPluginActionMenu(action.Target.Key, origin, details: action.ListContext == null && _showDetails);
            return;
        }
        if (action.CommandId == "plugins.watches" && action.SourceId == null
            && PluginActionEntry(action.Target) is { } sourceEntry && PluginEntryPresentation.Create(sourceEntry).Sources.Count > 1)
        { OpenPluginSourcesMenu(action, origin); return; }

        ClosePluginActionMenu();
        if (action.ListContext is { List: var list, RowId: var rowId } && list == _sourceList
            && action.CommandId is "plugins.details" or "plugins.show-settings" or "plugins.show-grants" or "plugins.show-developer-tools")
            OpenSourceWatches?.Invoke(rowId);
        switch (action.CommandId)
        {
            case "plugins.enable":
            case "plugins.disable":
                // The captured command is the intent. Never invert a later mutable Enabled value.
                bool enabled = action.CommandId == "plugins.enable";
                await ExecuteCommandAsync((services, _, token) => services.SetPluginEnabledAsync(
                    action.Target.PluginId!, enabled, action.Target.ProfileRevision, token));
                break;
            case "plugins.select-candidate":
                await ExecuteCommandAsync((services, _, token) => services.ProfileStore.SelectCandidateAsync(
                    action.Target.PluginId!, action.Target.CandidateId!, action.Target.ProfileRevision, token));
                break;
            case "plugins.rollback":
                await ExecuteCommandAsync((services, _, token) => services.ProfileStore.SelectRollbackAsync(
                    action.Target.PluginId!, action.Target.ProfileRevision, token));
                break;
            case "plugins.details": Select(action.Target.Key); FocusPluginHeading(); break;
            case "plugins.copyPluginId":
                await CopyPluginActionIdAsync(action, origin);
                break;
            case "plugins.repair.review":
                if (action.ListContext?.List == _sourceList && action.ListContext is { RowId: var sourceRowId })
                    OpenSourceWatches?.Invoke(sourceRowId);
                Select(action.Target.Key);
                await RunRepairReviewAsync(PluginActionEntry(action.Target)?.ChangeReview, C<Button>("PluginReviewRepair"));
                break;
            case "plugins.show-settings":
                Select(action.Target.Key);
                RevealPluginActionSection(action.Target, C<Expander>("PluginSettingsExpander"));
                break;
            case "plugins.show-grants":
                Select(action.Target.Key); RevealPluginActionSection(action.Target, C<Expander>("PluginGrantExpander")); break;
            case "plugins.show-developer-tools":
                Select(action.Target.Key); RevealDeveloperArea(expand: false);
                RevealPluginActionSection(action.Target, C<Expander>("PluginDeveloperExpander")); break;
            case "plugins.watches":
                var sources = PluginEntryPresentation.Create(PluginActionEntry(action.Target)!).Sources;
                string? sourceId = action.SourceId ?? (sources.Count == 1 ? sources[0].SourceId : null);
                if (sourceId != null) OpenSourceWatches?.Invoke(sourceId);
                break;
        }

        async Task ExecuteCommandAsync(Func<PluginManagementServices, long, CancellationToken, Task<PluginProfileSnapshot>> command)
        {
            if (await CommandAsync(command) is { } generation)
                RestorePluginMenuFocus(action.Target.Key, origin, action.ListContext, generation);
        }
    }

    private async Task CopyPluginActionIdAsync(PluginActionInvocation action, Control origin)
    {
        if (PluginActionEntry(action.Target) is not { } entry || (entry.PluginId ?? entry.Description?.PluginId) is not { } pluginId) return;
        if (Selected?.Key == entry.Key && _copyablePluginId == pluginId && C<Button>("PluginIdChip").IsEffectivelyVisible)
        {
            OnCopyPluginIdClick(C<Button>("PluginIdChip"), new RoutedEventArgs());
            RestorePluginActionFocus(action, origin);
            return;
        }
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                ?? throw new InvalidOperationException(Texts.T("plugins.clipboardUnavailable"));
            await clipboard.SetTextAsync(pluginId);
            if (!_ended && IsCurrentActionTarget(action.Target, action.ListContext))
                SetTestStatus("plugins.pluginIdCopied");
        }
        catch (Exception exception)
        {
            if (!_ended && IsCurrentActionTarget(action.Target, action.ListContext))
                ErrorLocalized("plugins.technicalDetailsCopyFailed", exception.Message);
        }
        RestorePluginActionFocus(action, origin);
    }

    private async Task RunRepairReviewAsync(BundledChangeOffer? offer, Button origin)
    {
        await OpenActions.RunAsync(() => ReviewBundledBuildsCoreAsync(offer, origin), "plugins.bundled.review");
    }

    private void OnPluginReviewRepairClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button origin) OpenActions.Start(() => RunRepairReviewAsync(origin.Tag as BundledChangeOffer, origin), "plugins.bundled.review");
    }

    private void RevealPluginActionSection(PluginActionTarget target, Control section)
    {
        if (section is Expander expander) expander.IsExpanded = true;
        foreach (Expander parent in section.GetVisualAncestors().OfType<Expander>()) parent.IsExpanded = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_ended || _selectedKey != target.Key || !section.IsAttachedToVisualTree() || !section.IsEffectivelyVisible) return;
            section.Focusable = true; section.BringIntoView(); section.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void OnPluginMoreActionsClick(object? sender, RoutedEventArgs e)
    { if (_selectedKey is { } key) OpenPluginActionMenu(key, C<Button>("PluginMoreActions"), details: true); }

    private void OnPluginActionPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var list = PluginList;
        if (!ContextClick.IsPress(e, list) || !MainWindow.IsListCommandSource(e.Source, list)) return;
        e.Handled = true;
        if (ItemActivation.ItemAt<PluginListRow>(e.Source, list) is not { IsGroup: false } data
            || list.Realized(data.Id) is not { } row) { ClosePluginActionMenu(); return; }
        string key = EntryKeyForRow(data);
        OpenPluginActionMenu(key, row!, anchor: e.GetPosition(row!));
    }

    private void OnPluginActionContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var list = PluginList;
        if (!MainWindow.IsListCommandSource(e.Source, list)) return;
        e.Handled = true;
        // Pointer requests were resolved against a real row in PointerPressed, never the old selection.
        if (e.TryGetPosition(list, out _)) return;
        if (list.Current is { IsGroup: false } data && list.Realized(data.Id) is { } row)
            OpenPluginActionMenu(EntryKeyForRow(data), row, openerCommand: "menu.context-open");
    }

    private bool TryHandlePluginActionKeyDown(KeyEventArgs e)
    {
        var list = PluginList;
        if (e.Handled || ShortcutService.IsCapturing || !MainWindow.IsListCommandSource(e.Source, list)) return false;
        if (CommandBindings.Matches(e, "menu.context-open") || e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (list.Current is { IsGroup: false } data && list.Realized(data.Id) is { } row)
                OpenPluginActionMenu(EntryKeyForRow(data), row, openerCommand: "menu.context-open");
            ContextClick.ConsumeOpeningKeyRelease(PluginActionMenu, e.Key, list);
            return true;
        }
        // Menu remains native. A removed/rebound Shift+F10 must not invoke its old native accelerator.
        if (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift) { e.Handled = true; return true; }
        return false;
    }

    internal void OpenPluginActionMenu(string key, Control origin, bool details = false, Point? anchor = null, string openerCommand = "plugins.actions",
        Action<ContextMenuBuilder>? appendSourceActions = null)
    {
        if (_ended || IsDiscardConfirmationOpen || _sourceOperationBusy || !IsEffectivelyVisible || _catalog == null
            || _entries.GetValueOrDefault(key) is not { } entry || !Included(entry)) return;
        if (anchor == null && TryClosePluginMenu(origin, key, openerCommand)) return;
        ClosePluginActionMenu();
        ClosePluginSurfaceMenu();
        // A row menu carries its own target while the current detail stays open.
        var list = ActiveList;
        ListActionContext? listContext = origin is ListBoxItem { DataContext: PluginListRow { IsGroup: false } row } item
            && ReferenceEquals(list.Realized(row.Id), item) ? new(list, row.Id, item) : null;
        if (!_busy && listContext == null && _selectedKey != key) SelectCore(key, openDetails: false);
        var target = PluginActionTarget.Capture(entry, _catalog.Profile.Revision);
        var reasons = new List<string>();
        string menuName = appendSourceActions != null && AutomationProperties.GetName(origin) is { Length: > 0 } sourceName
            ? sourceName : Texts.T("plugins.actionsFor", entry.Name);
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(menuName);
        if (!details || appendSourceActions != null) Add("plugins.details");
        Add(entry.Activation?.Enabled == true ? "plugins.disable" : "plugins.enable");
        builder.Section();
        if (HasPluginSettings(entry)) Add("plugins.show-settings");
        PluginEntryPresentation view = PluginEntryPresentation.Create(entry);
        IReadOnlyList<SourceDescription> sources = view.Sources;
        if (sources.Count > 0) Add("plugins.watches");
        if (entry.PluginId != null || entry.Description?.PluginId != null)
            Add("plugins.copyPluginId");
        var state = ListPresentation(entry);
        builder.Section();
        if (state.NeedsRepairReview) Add("plugins.repair.review");
        else if (view.CandidateChoiceRequired && !state.HasAutomaticSdkTransition) Add("plugins.select-candidate");
        if (details && view.Filters.Count > 0) Add("plugins.show-grants");
        if (details) Add("plugins.show-developer-tools");
        appendSourceActions?.Invoke(builder);
        // Information and reasons are appended through the builder: Build makes the menu one ItemsSource, so menu.Items.Add afterwards would throw.
        if (_drafts.Values.Any(draft => draft.Dirty)) builder.Append(PluginMenuInformation(Texts.T("plugins.actionsDirtyHint")));
        builder.Append(PluginMenuReasons(reasons));
        ContextMenu menu = builder.Build()!;
        if (sources.Count > 1 && menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "plugins.watches")) is { } watches)
        {
            watches.Command = null;
            watches.ItemsSource = ContextMenuBuilder.BuildItems(BuildPluginSourcesMenu(
                CapturePluginActionInvocation("plugins.watches", target) with { ListContext = listContext }, origin, sources).ToModel());
        }
        OpenPreparedPluginMenu(menu, target, origin, openerCommand, anchor, listContext);

        void Add(string id)
        {
            PluginActionInvocation action = CapturePluginActionInvocation(id, target) with { ListContext = listContext };
            bool CanExecute() => PluginActionUnavailableReason(action) == null;
            string? Reason() => PluginActionUnavailableReason(action);
            string? why = Reason();
            string label = AddPluginMenuItem(builder, action, origin, CanExecute, Reason);
            if (why != null) reasons.Add(label + ": " + why);
        }
    }

    private string AddPluginMenuItem(ContextMenuBuilder menu, PluginActionInvocation action, Control origin,
        Func<bool> canExecute, Func<string?> reason)
    {
        string id = action.CommandId;
        void Execute()
        {
            if (origin is ListBoxItem row) row.ContextMenu?.Close();
            OpenActions.Start(() => ExecutePluginActionAsync(action, origin), id);
        }

        string label;
        if (id is "plugins.copyPluginId" or "plugins.repair.review")
        {
            label = Texts.T(id);
            menu.Item(id, label, Execute, canExecute(), reason(), canExecute, reason, icon: id == "plugins.copyPluginId" ? "copy" : "check");
        }
        else
        {
            label = CommandCatalog.Label(id);
            menu.Command(id, Execute, canExecute(), reason(), label, showShortcut: action.SourceId == null,
                availableWhen: canExecute, reasonWhen: reason, keyContext: "plugins");
        }
        return label;
    }

    private ContextMenuBuilder BuildPluginSourcesMenu(PluginActionInvocation invocation, Control origin, IReadOnlyList<SourceDescription> sources)
    {
        ContextMenuBuilder builder = new ContextMenuBuilder();
        for (int index = 0; index < sources.Count; index++)
        {
            SourceDescription source = sources[index];
            PluginActionInvocation action = invocation with { SourceId = source.SourceId };
            bool CanExecute() => PluginActionUnavailableReason(action) == null;
            // The general Watches shortcut opens the chooser. A particular source has no separate gesture.
            builder.Command("plugins.watches",
                () => _ = ExecutePluginActionAsync(action, origin),
                label: source.Name + " · " + source.SourceId, entryId: "plugins.watches." + index,
                showShortcut: false, availableWhen: CanExecute,
                reasonWhen: () => PluginActionUnavailableReason(action));
        }
        return builder;
    }

    private void OpenPluginSourcesMenu(PluginActionInvocation action, Control origin)
    {
        var target = action.Target;
        if (TryClosePluginMenu(origin, target.Key, "plugins.watches")) return;
        ClosePluginActionMenu();
        IReadOnlyList<SourceDescription> sources = PluginEntryPresentation.Create(PluginActionEntry(target)!).Sources;
        if (BuildPluginSourcesMenu(action, origin, sources).Build() is { } menu)
            OpenPreparedPluginMenu(menu, target, origin, "plugins.watches", listContext: action.ListContext);
    }

    private static Control PluginMenuInformation(string text)
    {
        var item = new MenuItem { Header = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 } };
        AutomationProperties.SetName(item, text); AutomationProperties.SetHelpText(item, text);
        return item;
    }

    private static Control[] PluginMenuReasons(IReadOnlyList<string> reasons)
    {
        if (reasons.Count == 0) return [];
        var info = new MenuItem { Header = Texts.T("plugins.unavailableActions"), Icon = CommandBindings.Icon("thread.details") };
        AutomationProperties.SetName(info, Texts.T("plugins.unavailableActions"));
        AutomationProperties.SetHelpText(info, string.Join(Environment.NewLine, reasons));
        foreach (string reason in reasons)
        {
            var explanation = new MenuItem { Header = new TextBlock { Text = reason, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 } };
            AutomationProperties.SetName(explanation, reason); info.Items.Add(explanation);
        }
        return [new Separator(), info];
    }

    private string? _pluginMenuCommand;

    private bool TryClosePluginMenu(Control origin, string key, string command)
    {
        if (PluginActionMenu is not { IsOpen: true } menu || !ReferenceEquals(menu.PlacementTarget, origin)
            || _pluginMenuTarget?.Key != key || (_pluginMenuCommand == "plugins.watches") != (command == "plugins.watches"))
        {
            // A click can follow the light-dismiss press after the shared button has another target.
            return origin is Button button && PopupToggle.ConsumeAnchorPress(button, (key, command));
        }
        ClosePluginActionMenu(restoreFocus: true);
        return true;
    }

    private void OpenPreparedPluginMenu(ContextMenu menu, PluginActionTarget target, Control origin, string command,
        Point? anchor = null, ListActionContext? listContext = null)
    {
        PluginActionMenu = menu; _pluginMenuTarget = target; _pluginMenuCommand = command; _pluginMenuLanguage = Texts.Language;
        _pluginMenuListContext = listContext;
        _pluginMenuReturnFocus = true; _pluginMenuWasBusy = _busy;
        string? returnKey = _selectedKey;
        Control returnOrigin = _busy && returnKey != target.Key
            ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control ?? PluginList
            : origin;
        origin.BringIntoView();
        menu.PlacementTarget = origin;
        if (anchor is { } pointer)
        {
            menu.Placement = PlacementMode.AnchorAndGravity;
            menu.PlacementRect = new Rect(pointer, new Size(1, 1));
            menu.PlacementAnchor = PopupAnchor.TopLeft;
            menu.PlacementGravity = PopupGravity.BottomRight;
        }
        else
        {
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        }
        // Long translated Next-start labels and version strings must fit beside the shortcut column.
        void WrapLabels()
        {
            double headerWidth = Math.Clamp((TopLevel.GetTopLevel(this)?.Bounds.Width ?? 640) - 180, 160, 400);
            void Wrap(System.Collections.IEnumerable items)
            {
                foreach (MenuItem item in items.OfType<MenuItem>())
                {
                    if (item.Header is string label) item.Header = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = headerWidth };
                    Wrap(item.Items);
                }
            }
            Wrap(menu.Items);
        }
        WrapLabels();
        ShortcutService.Changed += WrapLabels;
        menu.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (!PopupToggle.CanToggleMenuFromKey(menu, args)) return;
            using var context = EffectiveShortcutBindings.EnterKeyContext("plugins");
            if ((args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
                || ShortcutService.Current.Matches(args, command))
            {
                args.Handled = true;
                ClosePluginActionMenu(restoreFocus: true);
            }
        }, RoutingStrategies.Tunnel);
        menu.Closed += (_, _) =>
        {
            ShortcutService.Changed -= WrapLabels;
            if (!ReferenceEquals(PluginActionMenu, menu)) return;
            bool restore = _pluginMenuReturnFocus;
            PluginActionMenu = null; _pluginMenuTarget = null; _pluginMenuLanguage = null; _pluginMenuCommand = null;
            _pluginMenuListContext = null;
            if (restore) RestorePluginMenuFocus(returnKey, returnOrigin, listContext);
        };
        // Explicit Open bypasses Opening in Avalonia 12: all items and targets are ready now.
        if (origin is Button button) PopupToggle.Track(button, menu, (target.Key, command));
        menu.Open(origin);
    }

    private void ClosePluginActionMenu(bool restoreFocus = false)
    {
        _pluginMenuReturnFocus = restoreFocus;
        PluginActionMenu?.Close();
    }

    private void RestorePluginActionFocus(PluginActionInvocation action, Control origin)
        => RestorePluginMenuFocus(action.Target.Key, origin, action.ListContext);

    private void RestorePluginMenuFocus(string? key, Control origin, ListActionContext? listContext = null, long? generation = null)
    {
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(origin);
        Dispatcher.UIThread.Post(() =>
        {
            if (_ended || !IsEffectivelyVisible || IsDiscardConfirmationOpen || PluginActionMenu is { IsOpen: true }) return;
            if (generation is { } current && current != _operationGeneration) return;
            // Light-dismiss passes the press to the next button. Moving focus before release cancels its click.
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button { IsPressed: true }) return;
            if (listContext is { List: var list, RowId: var id })
            {
                if (ActiveList == list && (listContext.MenuRow != null || list.Current?.Id == id)) list.FocusCursor(method);
                return;
            }
            if (_selectedKey == key && origin is ListBoxItem { DataContext: PluginListRow data } && data.Id != CardKey(key)
                && !Equals(data.Target, key) && PluginList.FocusId(CardKey(key), method: method)) return;
            if (_selectedKey == key && origin.IsAttachedToVisualTree() && origin.IsEffectivelyVisible && origin.IsEffectivelyEnabled && origin.Focusable)
            { if (origin.Focus(method)) return; }
            if (_selectedKey == key && PluginList.FocusId(CardKey(key), method: method)) return;
            if (Selected == null) FocusListOrFilter();
        }, DispatcherPriority.Loaded);
    }
}
