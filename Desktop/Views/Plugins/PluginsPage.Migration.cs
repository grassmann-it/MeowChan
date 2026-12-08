using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;

namespace MeowChan;

public partial class PluginsPage
{
    private Window? _migrationWindow;
    private PluginMultiApproval? _migrationApproval;
    private long _migrationCatalogEpoch;

    private void CloseBundledRepairPreview()
    {
        _migrationApproval?.Stop();
        _migrationWindow?.Close();
    }

    private void OnReviewBundledRepairsClick(object? sender, RoutedEventArgs e) =>
        OpenActions.Start(() => RunRepairReviewAsync((sender as Button)?.Tag as BundledChangeOffer,
            C<Button>("PluginsReviewRepairs")), "plugins.bundled.review");

    /// <summary>
    /// Why the review dialog cannot open right now, as a text key, or null. Visibility and routing are the caller's
    /// navigation concern; these are the page's own states, shared with the shell and Booru routes.
    /// </summary>
    internal string? BundledReviewBlockReasonKey() =>
        _ended || _services is null ? "booru.ui.repair.notReady"
        : !IsLiveInventoryReady ? "plugins.early.waitLiveInventory"
        : _migrationWindow is not null ? "plugins.repair.reviewOpen"
        : _busy ? "booru.ui.repair.busy"
        : _drafts.Values.Any(draft => draft.HasDiscardableChanges) ? "plugins.repair.finishDraft"
        : null;

    // Shared with the Danbooru sdk-mismatch recovery route. Includes explicit reselections
    // (not only automatic repairs); a pin is released only by confirming its row (shown on that row).
    /// <returns>True when the review dialog was shown (and has closed again).</returns>
    internal Task<bool> ReviewBundledBuildsAsync() => ReviewBundledBuildsCoreAsync(null);

    private async Task<bool> ReviewBundledBuildsCoreAsync(BundledChangeOffer? offer, Button? origin = null)
    {
        if (_ended || _busy || _migrationWindow is not null || _services is null || !IsEffectivelyVisible ||
            !CommandRouter.IsRoutingContextActive(this, this) || TopLevel.GetTopLevel(this) is not Window owner) return false;
        if (!IsLiveInventoryReady)
        { ErrorLocalized("plugins.early.waitLiveInventory"); return false; }
        if (_drafts.Values.Any(draft => draft.HasDiscardableChanges))
        { ErrorLocalized("plugins.repair.finishDraft"); return false; }
        bool shown = false;
        NavigationMethod returnMethod = WorkspaceFocusInput.ForTransfer(origin);
        var services = _services;
        long catalogEpoch = Interlocked.Read(ref _migrationCatalogEpoch);
        string language = Texts.Language;
        var (generation, token) = BeginOperation();
        try
        {
            BundledCandidateRepairPreview preview = await services.ProfileStore.PreviewBundledRepairsAsync(token);
            if (!Current(generation) || !IsEffectivelyVisible || Texts.Language != language || Interlocked.Read(ref _migrationCatalogEpoch) != catalogEpoch) return false;
            BundledCandidateReselectionPreview selections = await services.ProfileStore.PreviewBundledReselectionsAsync(token);
            if (!Current(generation) || !IsEffectivelyVisible || Texts.Language != language || Interlocked.Read(ref _migrationCatalogEpoch) != catalogEpoch) return false;
            if (offer is not null && (_catalog?.Profile.Revision != offer.ProfileRevision ||
                Selected?.PluginId != offer.Row.PluginId || preview.ProfileRevision != offer.ProfileRevision ||
                selections.ProfileRevision != offer.ProfileRevision || !preview.Rows.Contains(offer.Row)))
            { ErrorLocalized("plugins.reason.targetChanged"); return false; }
            // Modals plan MD3: the list step on the dialog factory (fits the owner's screen); the title stands in the title bar only.
            // The title is the one name every entry point uses (Plugins header, plugin card, Danbooru page).
            Window window = DialogWindow.Create(Texts.T("plugins.repair.review"), DialogSize.L, modal: true);
            _migrationWindow = window;
            PluginMultiApproval approval = new(services.ProfileStore);
            _migrationApproval = approval;
            // The review owns this page operation while it is open: the page shows that instead of a spinner and a Cancel
            // the modal keeps out of reach. Cancelling the operation (the page is deactivated or its selection is replaced)
            // closes the review like its own Close: a save in flight finishes first, nothing else is written.
            RenderDetails();
            using CancellationTokenRegistration closeOnCancel = token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_migrationWindow, window) || !window.IsVisible) return;
                approval.Stop();
                window.Close();
            }));
            bool saving = false, closeRequested = false;
            bool coherent = preview.ProfileRevision == selections.ProfileRevision;
            bool SessionCurrent() => Current(generation) && ReferenceEquals(_services, services) &&
                ReferenceEquals(_migrationWindow, window) && IsEffectivelyVisible &&
                ReferenceEquals(TopLevel.GetTopLevel(this), owner) && owner.IsVisible &&
                Texts.Language == language && Interlocked.Read(ref _migrationCatalogEpoch) == catalogEpoch;
            // The modal owns input during a save; the disabled/inactive owner must NOT route it.
            bool Admit() => SessionCurrent() && !closeRequested && window.IsVisible &&
                ReferenceEquals(window.Owner, owner) && CommandRouter.IsRoutingContextActive(window, window);
            StackPanel rows = new() { Spacing = 16 };
            StackPanel repairRows = new() { Spacing = 16 };
            StackPanel selectionRows = new() { Spacing = 16 };
            StackPanel receipts = new() { Spacing = 8 };
            List<(CheckBox Selection, Func<PluginApprovalChoice?> Prepare)> choices = new();
            TextBlock countSummary = RepairText("");
            countSummary.FontWeight = FontWeight.SemiBold;
            AutomationProperties.SetAutomationId(countSummary, "BundledApprovalSummary");
            StackPanel helpText = new() { Spacing = 8 };
            foreach (string key in new[] { "plugins.repair.intro", "plugins.repair.policy", "plugins.reselection.policy",
                "plugins.reselection.backup", "plugins.repair.reauthorize.policy", "plugins.approval.policy" })
                helpText.Children.Add(RepairText(Texts.T(key)));
            Expander help = new()
            {
                Header = RepairText(Texts.T("plugins.repair.help")),
                Content = new ScrollViewer { Content = helpText, MaxHeight = 168 }
            };
            WorkspaceBanner success = new()
            {
                Type = NotificationType.Success, ShowSeverityIcon = true,
                Child = RepairText(Texts.T("plugins.repair.saved")), IsVisible = false
            };
            AutomationProperties.SetAutomationId(success, "BundledApprovalSuccess");
            AutomationProperties.SetLiveSetting((TextBlock)success.Child!, AutomationLiveSetting.Polite);
            AutomationProperties.SetAutomationId(help, "BundledApprovalHelp");
            TextBlock steps = RepairText(Texts.T("plugins.repair.steps"));
            // Only the summary, the steps and the outcome stay fixed; the six-paragraph policy used to steal 250+ dip of header.
            StackPanel header = new() { Spacing = 8, Children = { countSummary, steps, success } };
            // Neutral progress/outcome text sits politely above the footer actions; only real problems use the
            // assertive error strip. Exactly one of the two carries a message at a time, so nothing is announced twice.
            TextBlock status = RepairText("");
            status.Focusable = true;
            status.Classes.Add("workspace-meta");
            // Long outcomes scroll inside the footer instead of pushing the actions out of a small window.
            ScrollViewer statusHost = new()
            {
                Content = status, MaxHeight = 96, IsVisible = false,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
            };
            AutomationProperties.SetAutomationId(status, "BundledApprovalStatus");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            TextBlock issue = RepairText("");
            issue.Focusable = true;
            AutomationProperties.SetAutomationId(issue, "BundledApprovalIssue");
            Button submit = new();
            AutomationProperties.SetAutomationId(submit, "BundledApprovalSubmit");
            Button reload = new() { Content = RepairText(Texts.T("plugins.approval.reload")) };
            AutomationProperties.SetAutomationId(reload, "BundledApprovalReload");
            Button cancel = new() { Content = Texts.T("plugins.repair.cancel") };
            AutomationProperties.SetName(cancel, Texts.T("plugins.repair.cancel"));
            AutomationProperties.SetAutomationId(cancel, "BundledApprovalClose");
            bool actionable = false, closeIsPrimary = false;
            void Emphasise(bool close)
            {
                // Submit is the primary action until a successful save leaves nothing to act on; then Close is.
                closeIsPrimary = close;
                submit.Classes.Set("primary", !close);
                cancel.Classes.Set("primary", close); cancel.Classes.Set("subtle", !close);
                string label = Texts.T(close ? "action.close" : "plugins.repair.cancel");
                cancel.Content = label;
                AutomationProperties.SetName(cancel, label);
                success.IsVisible = close;
                if (close)
                {
                    statusHost.IsVisible = false;
                    countSummary.IsVisible = steps.IsVisible = false;
                }
            }
            void UpdateSubmit()
            {
                int count = choices.Count(item => item.Selection.IsEnabled && item.Selection.IsChecked == true);
                string label = PluginCatalog.ApprovalSubmitLabel(count);
                submit.Content = RepairText(label);
                AutomationProperties.SetName(submit, label);
                submit.IsVisible = choices.Count > 0 && !closeIsPrimary;
                submit.IsEnabled = !saving && coherent && count > 0;
            }
            void RegisterChoice(CheckBox selection, Func<PluginApprovalChoice?> prepare)
            {
                choices.Add((selection, prepare));
                selection.IsCheckedChanged += (_, _) => UpdateSubmit();
                selection.Click += (_, _) => UpdateSubmit();
            }
            void SetStatus(string key)
            {
                bool problem = PluginMultiApproval.IsProblem(key);
                TextBlock target = problem ? issue : status, other = problem ? status : issue;
                other.Text = ""; AutomationProperties.SetName(other, "");
                target.Text = Texts.T(key); AutomationProperties.SetName(target, target.Text);
                statusHost.IsVisible = !problem; // The error strip hides itself while its text is empty.
            }
            TextBlock Message() => string.IsNullOrEmpty(issue.Text) ? status : issue;
            async Task ReloadAsync()
            {
                // One bounded pair of reads. A mixed snapshot never becomes actionable.
                coherent = false;
                preview = await services.ProfileStore.PreviewBundledRepairsAsync(token);
                if (!SessionCurrent() || closeRequested) return;
                selections = await services.ProfileStore.PreviewBundledReselectionsAsync(token);
                if (!SessionCurrent() || closeRequested) return;
                coherent = preview.ProfileRevision == selections.ProfileRevision;
            }
            void RenderReceipts()
            {
                receipts.Children.Clear();
                foreach (var receipt in approval.Receipts) receipts.Children.Add(BundledReceiptCard(receipt));
                // Plugins switch builds only during startup (the session's bundled startup activation); there is no
                // in-session activation and no relaunch of the same profile, so a saved approval says plainly how to use it now.
                if (BundledRepairPresentation.NeedsRestartNote(approval.Receipts.Select(receipt => receipt.State)))
                {
                    TextBlock note = RepairText(Texts.T("plugins.repair.restartNote"));
                    note.FontWeight = FontWeight.SemiBold;
                    AutomationProperties.SetAutomationId(note, "BundledApprovalRestartNote");
                    receipts.Children.Add(note);
                }
            }
            async Task SaveAsync(IReadOnlyList<PluginApprovalChoice> selected)
            {
                if (saving || !coherent || !Admit()) return;
                saving = true;
                repairRows.IsEnabled = selectionRows.IsEnabled = reload.IsEnabled = false;
                UpdateSubmit();
                SetStatus("plugins.approval.saving");
                try
                {
                    await approval.SubmitAsync(selected, Admit, token);
                    // Even close/deactivation waits for this task. Cancellation never means rollback.
                    if (!SessionCurrent() || closeRequested) return;
                    RenderReceipts();
                    try
                    {
                        await ReloadAsync();
                        if (!SessionCurrent() || closeRequested) return;
                        RenderRows(); // All unconsumed checkboxes are freshly UNCHECKED, also on failure.
                        SetStatus(approval.IssueKey ?? (!coherent ? "plugins.approval.needsReview" :
                            selected.Count == 1 && selected[0].Kind == PluginApprovalKind.ChangeReview
                                ? "plugins.changeReview.saved" : "plugins.approval.reviewAgain"));
                        // The dialog stays open so receipts remain readable; with nothing left, Close is the next step.
                        Emphasise(approval.IssueKey is null && coherent && !actionable);
                    }
                    catch (Exception)
                    {
                        coherent = false;
                        if (SessionCurrent() && !closeRequested)
                        {
                            RenderRows();
                            SetStatus("plugins.approval.refreshFailed"); // Existing Saved receipts are not undone.
                        }
                    }
                    receipts.BringIntoView();
                    if (closeIsPrimary) cancel.Focus(); else Message().Focus();
                }
                finally
                {
                    saving = false;
                    if (closeRequested || !SessionCurrent()) window.Close();
                    else { repairRows.IsEnabled = selectionRows.IsEnabled = reload.IsEnabled = true; UpdateSubmit(); }
                }
            }
            void RenderRows()
            {
                repairRows.Children.Clear(); selectionRows.Children.Clear(); rows.Children.Clear();
                choices.Clear();
                AutomationProperties.SetAutomationId(repairRows, "BundledProvenRepairs");
                AutomationProperties.SetAutomationId(selectionRows, "BundledNewSelections");
                // The backend can still preview a saved selection as a different kind of repair
                // until startup applies it. Its receipt is the only card for it in this dialog.
                var repairOffers = preview.Rows.Where(row => approval.MayOffer(row.PluginId) &&
                    (offer is null || row.PluginId == offer.Row.PluginId)).ToArray();
                var reselectionOffers = selections.Rows.Where(row => offer is null && approval.MayOffer(row.PluginId)).ToArray();
                int pluginCount = repairOffers.Select(row => row.PluginId)
                    .Union(reselectionOffers.Select(row => row.PluginId), StringComparer.Ordinal).Count();
                countSummary.Text = Texts.T("plugins.repair.summary", pluginCount);
                help.IsVisible = pluginCount > 0;
                countSummary.IsVisible = pluginCount > 0;
                steps.IsVisible = pluginCount > 0;
                if (pluginCount == 0 && approval.Receipts.Count == 0)
                    repairRows.Children.Add(RepairText(Texts.T("plugins.repair.empty")));
                int repairRowIndex = 0;
                bool changeOffered = false;
                foreach (BundledCandidateRepair row in repairOffers.OrderByDescending(row => row.CanReviewChanges || row.CanReauthorize || row.CanConfirm))
                {
                    string automationPrefix = "BundledRepairReauthorization" + repairRowIndex++;
                    if (!row.CanConfirm && !row.CanReauthorize && !row.CanReviewChanges &&
                        reselectionOffers.Any(selection => selection.PluginId == row.PluginId && selection.CanConfirm)) continue;
                    if (row.CanReviewChanges)
                    {
                        changeOffered |= AddBundledChangeReviewRow(repairRows, row, preview.ProfileRevision, approval, SaveAsync,
                            () => coherent, () => saving, RegisterChoice);
                        continue;
                    }
                    BundledRepairPermissions? permissions = ReadBundledRepairPermissions(row);
                    // One card per plugin: its name, one plain status line, the reason, the action; identities and hashes
                    // live in the collapsed technical details. What may be confirmed is unchanged (the row's own flags).
                    StackPanel content = new() { Spacing = 8 };
                    content.Children.Add(new TextBlock
                    {
                        Text = BundledRepairPresentation.DisplayName(row.PluginId, _catalog?.Profile, row.NewCandidateId, row.OldCandidateId),
                        FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
                    });
                    content.Children.Add(RepairStatusBadge(BundledRepairPresentation.Status(row), "BundledRepairStatus:" + row.PluginId));
                    if (!row.CanReauthorize || permissions is not null)
                        content.Children.Add(RepairText(Texts.T(BundledRepairPresentation.ReasonKey(row, permissions is not null))));
                    if (row.CanReauthorize)
                    {
                        // Keep this permission decision bound to the exact backend row, fingerprint and profile revision.
                        var choice = new PluginApprovalChoice(PluginApprovalKind.Reauthorization, preview.ProfileRevision, Repair: row);
                        if (permissions is not null)
                        {
                            foreach (string sourceId in permissions.SourceIds)
                                content.Children.Add(RepairText(Texts.T("plugins.repair.reauthorize.source", sourceId)));
                            foreach (PluginGrantSnapshot grant in permissions.FilterGrants)
                                content.Children.Add(RepairText(Texts.T("plugins.repair.reauthorize.filter", grant.FilterKey,
                                    grant.Scope.SourceId, grant.Scope.BoardId ?? Texts.T("plugins.allBoards"),
                                    grant.Scope.RuleId ?? Texts.T("plugins.allRules"), grant.Access)));
                        }
                        else content.Children.Add(RepairText(Texts.T("plugins.repair.reauthorize.unavailable")));
                        string acknowledgementText = Texts.T("plugins.repair.ackRights");
                        CheckBox acknowledgement = new()
                        {
                            Content = RepairText(acknowledgementText), IsChecked = false, IsThreeState = false,
                            IsEnabled = coherent && approval.MayOffer(row.PluginId) && permissions is not null
                        };
                        AutomationProperties.SetAutomationId(acknowledgement, automationPrefix + "Acknowledge");
                        AutomationProperties.SetName(acknowledgement, acknowledgementText);
                        Button reauthorize = new()
                        {
                            Content = RepairText(Texts.T("plugins.repair.reauthorize.confirm")), IsEnabled = false,
                            HorizontalAlignment = HorizontalAlignment.Left
                        };
                        AutomationProperties.SetAutomationId(reauthorize, automationPrefix + "Confirm");
                        AutomationProperties.SetName(reauthorize, Texts.T("plugins.repair.reauthorize.confirmNamed", row.PluginId));
                        RegisterChoice(acknowledgement, () => choice);
                        void UpdateAcknowledgement()
                        {
                            reauthorize.IsEnabled = !saving && coherent && approval.MayOffer(row.PluginId) &&
                                permissions is not null && row.CanReauthorize && acknowledgement.IsChecked == true;
                            UpdateSubmit();
                        }
                        acknowledgement.IsCheckedChanged += (_, _) => UpdateAcknowledgement();
                        // Avalonia raises IsCheckedChanged before the native ToggleButton click has fully
                        // settled on some backends. Recompute synchronously from the final click state so the
                        // accessible label and the visible label cannot lag behind the checked rows.
                        acknowledgement.Click += (_, _) => UpdateAcknowledgement();
                        reauthorize.Click += async (_, _) =>
                        {
                            if (!saving && coherent && approval.MayOffer(row.PluginId) && permissions is not null &&
                                row.CanReauthorize && acknowledgement.IsChecked == true)
                                await SaveAsync(new[] { choice });
                        };
                        content.Children.Add(acknowledgement);
                        content.Children.Add(reauthorize);
                    }
                    else
                    {
                        var choice = new PluginApprovalChoice(PluginApprovalKind.Repair, preview.ProfileRevision, Repair: row);
                        if (row.CanConfirm)
                        {
                            CheckBox selection = ApprovalSelection(row.PluginId, "BundledRepairSelect:");
                            selection.IsEnabled = coherent && approval.MayOffer(row.PluginId);
                            RegisterChoice(selection, () => choice);
                            content.Children.Add(selection);
                        }
                        Button confirm = new()
                        {
                            Content = RepairText(Texts.T("plugins.repair.confirm")), IsEnabled = coherent && approval.MayOffer(row.PluginId) && row.CanConfirm,
                            HorizontalAlignment = HorizontalAlignment.Left
                        };
                        AutomationProperties.SetName(confirm, Texts.T("plugins.repair.confirmNamed", row.PluginId));
                        AutomationProperties.SetAutomationId(confirm, "BundledRepairConfirm:" + row.PluginId);
                        confirm.Click += async (_, _) =>
                        {
                            if (!saving && coherent && approval.MayOffer(row.PluginId) && row.CanConfirm)
                                await SaveAsync(new[] { choice });
                        };
                        if (row.CanConfirm) content.Children.Add(confirm);
                    }
                    content.Children.Add(RepairTechnicalDetails(row.PluginId, row.OldCandidateId, row.NewCandidateId, row.SlotId,
                        row.OldPath, row.NewPath, row.OldExecutionRevision, row.NewExecutionRevision, "BundledRepairTechnical:" + row.PluginId));
                    repairRows.Children.Add(RepairCard(content));
                }
                foreach (BundledCandidateReselection row in reselectionOffers.OrderByDescending(row => row.CanConfirm))
                {
                    // Capture the exact backend row and revision. Never reconstruct settings or infer old provenance.
                    var choice = new PluginApprovalChoice(PluginApprovalKind.Reselection, selections.ProfileRevision, Selection: row, AcknowledgeReselection: true);
                    StackPanel content = new() { Spacing = 8 };
                    content.Children.Add(new TextBlock
                    {
                        Text = BundledRepairPresentation.DisplayName(row.PluginId, _catalog?.Profile, row.NewCandidateId, row.OldCandidateId),
                        FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
                    });
                    content.Children.Add(RepairStatusBadge(BundledRepairPresentation.Status(row), "BundledReselectionStatus:" + row.PluginId));
                    content.Children.Add(RepairText(ReselectionReason(row)));
                    // A confirmable row of a pinned plugin is the pinned same-bundle rebuild: confirming replaces the pinned
                    // build. Say so before the choice instead of letting the policy line read as "pins are never changed".
                    if (ReleasesPin(row))
                    {
                        TextBlock pin = RepairText(Texts.T("plugins.reselection.releasesPin"));
                        pin.FontWeight = FontWeight.SemiBold;
                        AutomationProperties.SetAutomationId(pin, "BundledReselectionReleasesPin:" + row.PluginId);
                        content.Children.Add(pin);
                    }
                    if (row.CanConfirm)
                    {
                        bool offered = coherent && approval.MayOffer(row.PluginId);
                        CheckBox acknowledgement = new()
                        {
                            Content = RepairText(Texts.T("plugins.reselection.acknowledge")),
                            IsChecked = false, IsEnabled = offered
                        };
                        AutomationProperties.SetName(acknowledgement, Texts.T("plugins.reselection.acknowledge"));
                        AutomationProperties.SetAutomationId(acknowledgement, "BundledReselectionAcknowledge:" + row.PluginId);
                        CheckBox selection = ApprovalSelection(row.PluginId, "BundledReselectionSelect:");
                        selection.IsEnabled = false;
                        RegisterChoice(selection, () => acknowledgement.IsChecked == true ? choice : null);
                        Button confirm = new()
                        {
                            Content = RepairText(Texts.T("plugins.reselection.confirm")), IsEnabled = false,
                            HorizontalAlignment = HorizontalAlignment.Left
                        };
                        AutomationProperties.SetName(confirm, Texts.T("plugins.reselection.confirmNamed", row.PluginId));
                        acknowledgement.IsCheckedChanged += (_, _) =>
                        {
                            selection.IsEnabled = confirm.IsEnabled = offered && acknowledgement.IsChecked == true;
                            if (!selection.IsEnabled) selection.IsChecked = false;
                            UpdateSubmit();
                        };
                        confirm.Click += async (_, _) =>
                        {
                            if (offered && acknowledgement.IsChecked == true) await SaveAsync(new[] { choice });
                        };
                        content.Children.Add(acknowledgement);
                        content.Children.Add(selection);
                        content.Children.Add(confirm);
                    }
                    content.Children.Add(RepairTechnicalDetails(row.PluginId, row.OldCandidateId, row.NewCandidateId, row.SlotId,
                        row.OldPath, row.NewPath, row.OldExecutionRevision, row.NewExecutionRevision, "BundledReselectionTechnical:" + row.PluginId));
                    Expander configurationDetails = new() { Header = RepairText(Texts.T("plugins.reselection.configuration")), IsExpanded = false };
                    TextBox configuration = new()
                    {
                        // Keep the copyable configuration exact; its accessible label belongs outside the JSON.
                        Text = row.ConfigurationJson ?? Texts.T("plugins.reselection.configurationUnavailable"),
                        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 240,
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    AutomationProperties.SetAutomationId(configurationDetails, "BundledReselectionConfiguration:" + row.PluginId);
                    AutomationProperties.SetName(configurationDetails, Texts.T("plugins.reselection.configuration"));
                    AutomationProperties.SetName(configuration, Texts.T("plugins.reselection.configuration"));
                    configurationDetails.Content = configuration;
                    content.Children.Add(configurationDetails);
                    selectionRows.Children.Add(RepairCard(content));
                }
                actionable = changeOffered || choices.Any(item => item.Selection.IsEnabled) ||
                    coherent && reselectionOffers.Any(row => row.CanConfirm);
                if (receipts.Children.Count != 0) rows.Children.Add(receipts);
                if (reselectionOffers.Any(row => row.CanConfirm))
                {
                    rows.Children.Add(selectionRows);
                    rows.Children.Add(repairRows);
                }
                else
                {
                    rows.Children.Add(repairRows);
                    rows.Children.Add(selectionRows);
                }
                UpdateSubmit();
            }
            RenderRows();
            if (!coherent) SetStatus("plugins.approval.needsReview");
            submit.Click += async (_, _) =>
            {
                if (saving || !coherent || !Admit()) return;
                List<PluginApprovalChoice> frozen = new();
                foreach (var item in choices.Where(item => item.Selection.IsEnabled && item.Selection.IsChecked == true))
                {
                    if (item.Prepare() is not { } choice) return;
                    frozen.Add(choice);
                }
                if (frozen.Count != 0) await SaveAsync(frozen);
            };
            reload.Click += async (_, _) =>
            {
                if (saving || !Admit()) return;
                saving = true; repairRows.IsEnabled = selectionRows.IsEnabled = reload.IsEnabled = false; UpdateSubmit();
                try
                {
                    await ReloadAsync();
                    if (SessionCurrent() && !closeRequested)
                    {
                        RenderRows(); SetStatus(coherent ? "plugins.approval.reviewAgain" : "plugins.approval.needsReview");
                        Emphasise(closeIsPrimary && coherent && !actionable);
                    }
                }
                catch (Exception)
                {
                    coherent = false;
                    if (SessionCurrent() && !closeRequested)
                    {
                        RenderRows();
                        Emphasise(false);
                        SetStatus("plugins.approval.refreshFailed");
                    }
                }
                finally
                {
                    saving = false;
                    if (closeRequested || !SessionCurrent()) window.Close();
                    else { repairRows.IsEnabled = selectionRows.IsEnabled = reload.IsEnabled = true; UpdateSubmit(); }
                }
            };
            cancel.Click += (_, _) => window.Close();
            window.Closing += (_, args) =>
            {
                closeRequested = true; approval.Stop();
                if (saving) { args.Cancel = true; SetStatus("plugins.approval.stopping"); }
            };
            // One right-aligned row like the other dialogs (submit right-most); it wraps (and long labels wrap) at narrow
            // widths, and the status keeps the full width above it. Reload manages the review, so it is a leading action.
            Emphasise(false);
            Border footer = DialogFooter.Build(submit, new Control[] { cancel }, statusHost, statusAbove: true, leading: new Control[] { reload });
            if (footer.Child is StackPanel stack)
                foreach (WrapPanel panel in stack.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<WrapPanel>()))
                    AutomationProperties.SetAutomationId(panel, "BundledApprovalActions");
            Border body = new() { Child = new StackPanel { Spacing = 16, Children = { help, rows } } };
            body.Classes.Add("workspace-dialog-body");
            DialogWindow.Frame(window, DialogFrame.Build(header, body, footer, DialogFrame.ErrorStrip(issue)), modal: true);
            // Escape closes like ×; a save in flight turns it into a stop request (the Closing guard), never a hard close.
            DialogEscape.Attach(window);
            window.Opened += (_, _) => cancel.Focus(returnMethod);
            shown = true;
            await window.ShowDialog<object?>(owner);
            returnMethod = WorkspaceFocusInput.Current;
            if (approval.InFlight is { } inFlight) await inFlight;
            _migrationWindow = null; _migrationApproval = null;
            if (Current(generation)) await RefreshAsync(); // Never refresh page selection under the open modal.
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { if (Current(generation)) ErrorFailure("plugins.error.repair", exception); }
        finally
        {
            CloseBundledRepairPreview(); _migrationWindow = null; _migrationApproval = null;
            FinishOperation(generation);
            if (shown && !_ended && IsEffectivelyVisible && generation == _operationGeneration)
                RestoreRepairReviewFocus(origin, returnMethod);
        }
        return shown;
    }

    private void RestoreRepairReviewFocus(Button? origin, NavigationMethod method)
    {
        Button preferred = origin ?? C<Button>("PluginsReviewRepairs");
        if (CanReturnPluginFocus(preferred) && preferred.Focus(method)) return;
        Button more = C<Button>(ReferenceEquals(preferred, C<Button>("PluginReviewRepair"))
            ? "PluginMoreActions" : "PluginsMoreButton");
        if (CanReturnPluginFocus(more) && more.Focus(method)) return;
        if (CanReturnPluginFocus(PluginList) && PluginList.FocusCursor(method)) return;
        FocusListOrFilter();
    }

    private static bool CanReturnPluginFocus(Control control) =>
        control.Focusable && control.IsAttachedToVisualTree() && control.IsEffectivelyVisible && control.IsEffectivelyEnabled;

    private static BundledRepairPermissions? ReadBundledRepairPermissions(BundledCandidateRepair row)
    {
        if (!row.CanReauthorize || string.IsNullOrWhiteSpace(row.PermissionReviewJson) ||
            string.IsNullOrWhiteSpace(row.PermissionFingerprint) || string.IsNullOrWhiteSpace(row.NewExecutionRevision)) return null;
        try
        {
            BundledRepairPermissions permissions = SdkJson.Deserialize<BundledRepairPermissions>(
                Encoding.UTF8.GetBytes(row.PermissionReviewJson));
            // Fail closed if the UI cannot faithfully show every right; the backend revalidates on confirmation.
            if (permissions.FilterGrants is null || permissions.SourceIds is null ||
                permissions.FilterGrants.Count + permissions.SourceIds.Count == 0 ||
                permissions.SourceIds.Any(string.IsNullOrWhiteSpace) ||
                permissions.FilterGrants.Any(grant => grant is null || grant.Scope is null ||
                    grant.PluginId != row.PluginId || string.IsNullOrWhiteSpace(grant.FilterKey) ||
                    string.IsNullOrWhiteSpace(grant.Scope.SourceId))) return null;
            return permissions;
        }
        catch (JsonException) { return null; }
    }

    private static string ReselectionReason(BundledCandidateReselection row) => row.BlockedReason switch
    {
        null => Texts.T(row.CanConfirm ? "plugins.reselection.ready" : "plugins.reselection.blocked.unknown"),
        "pinned" or "unproven-configuration" or "pending-choice" or "ambiguous" or "no-proven-target" or
        "configuration-incompatible" or "inherited-grants" or "source-owner-conflict" or
        "source-identity-changed" or "proven-history" or "selection-available" => Texts.T("plugins.reselection.blocked." + row.BlockedReason),
        _ => Texts.T("plugins.reselection.blocked.unknown")
    };

    private bool ReleasesPin(BundledCandidateReselection row) => row.CanConfirm &&
        _catalog?.Profile.Plugins.FirstOrDefault(plugin => string.Equals(plugin.PluginId, row.PluginId, StringComparison.Ordinal))?.Pinned is not null;

    private static TextBlock RepairText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static Border RepairCard(Control content) =>
        new() { Child = content, Classes = { "workspace-card" }, HorizontalAlignment = HorizontalAlignment.Stretch };

    private static CheckBox ApprovalSelection(string pluginId, string automationPrefix)
    {
        string label = Texts.T("plugins.repair.select");
        CheckBox selection = new() { Content = RepairText(label), IsChecked = false };
        AutomationProperties.SetName(selection, Texts.T("plugins.repair.selectNamed", pluginId));
        AutomationProperties.SetAutomationId(selection, automationPrefix + pluginId);
        return selection;
    }

    private static Border RepairStatusBadge(BundledRepairStatus status, string automationId)
    {
        TextBlock text = RepairText(Texts.T(BundledRepairPresentation.StatusKey(status)));
        AutomationProperties.SetAutomationId(text, automationId);
        Border badge = new() { Child = text, HorizontalAlignment = HorizontalAlignment.Left,
            Classes = { "workspace-status", "status-pill" },
            [!Border.PaddingProperty] = new DynamicResourceExtension("Workspace.Inset.Chip"), [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Radius.Control") };
        string? tone = status switch
        {
            BundledRepairStatus.Blocked or BundledRepairStatus.MissingCandidate => null,
            BundledRepairStatus.NeedsRights or BundledRepairStatus.NeedsChangeReview => "workspace-status-warning",
            _ => "workspace-status-active"
        };
        if (tone != null) badge.Classes.Add(tone);
        return badge;
    }

    /// <summary>The collapsed identities of one row: plugin ID, candidates, slot, paths and execution revisions.</summary>
    private static Expander RepairTechnicalDetails(string pluginId, string oldCandidateId, string? newCandidateId, string? slotId,
        string? oldPath, string? newPath, string? oldExecution, string? newExecution, string automationId)
    {
        string unknown = Texts.T("plugins.repair.unknown");
        Expander technical = new()
        {
            Header = PluginChangeReviewCatalog.T("plugins.changeReview.technical"), IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = RepairText(Texts.T("plugins.repair.pluginId", pluginId) + "\n" +
                Texts.T("plugins.repair.identities", oldCandidateId, newCandidateId ?? unknown, slotId ?? unknown) + "\n" +
                Texts.T("plugins.repair.paths", oldPath ?? unknown, newPath ?? unknown) + "\n" +
                Texts.T("plugins.repair.executions", oldExecution ?? unknown, newExecution ?? unknown))
        };
        AutomationProperties.SetAutomationId(technical, automationId);
        return technical;
    }

    /// <summary>
    /// What one dispatched approval came to: the plugin's name and a plain status line. The exact receipt line (plugin ID,
    /// execution revision, state) stays in the collapsed technical details.
    /// </summary>
    private Border BundledReceiptCard(PluginApprovalReceipt receipt)
    {
        PluginApprovalChoice choice = receipt.Choice;
        StackPanel content = new() { Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = BundledRepairPresentation.DisplayName(choice.PluginId, _catalog?.Profile,
                choice.Repair?.NewCandidateId ?? choice.Selection?.NewCandidateId, choice.Repair?.OldCandidateId ?? choice.Selection?.OldCandidateId),
            FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        TextBlock state = RepairText(Texts.T(BundledRepairPresentation.ReceiptStatusKey(receipt.State)));
        AutomationProperties.SetAutomationId(state, "BundledApprovalReceiptStatus:" + choice.PluginId);
        content.Children.Add(state);
        Expander technical = new()
        {
            Header = PluginChangeReviewCatalog.T("plugins.changeReview.technical"), IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    RepairText(Texts.T("plugins.repair.pluginId", choice.PluginId)),
                    RepairText(Texts.T("plugins.approval.receipt", choice.PluginId,
                        choice.Repair?.NewExecutionRevision ?? choice.Selection?.NewExecutionRevision,
                        Texts.T("plugins.approval.state." + receipt.State)))
                }
            }
        };
        AutomationProperties.SetAutomationId(technical, "BundledApprovalReceiptTechnical:" + choice.PluginId);
        content.Children.Add(technical);
        Border card = RepairCard(content);
        AutomationProperties.SetAutomationId(card, "BundledApprovalReceipt:" + choice.PluginId);
        return card;
    }
}
