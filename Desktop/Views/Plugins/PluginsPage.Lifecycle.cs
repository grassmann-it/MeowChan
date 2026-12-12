using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;

namespace MeowChan;

public partial class PluginsPage
{
    private bool _retryingWorker;

    private async void OnRetryWorkerClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || _retryingWorker || Selected is not { PluginId: { } id } entry
            || _services is not { RetryProductionWorkerAsync: { } retry } services) return;
        if (!IsLiveInventoryReady) { ErrorLocalized("plugins.early.waitLiveInventory"); return; }
        _retryingWorker = true;
        C<Button>("PluginRetryWorker").IsEnabled = false;
        try
        {
            await retry(id);
            if (!_ended && ReferenceEquals(_services, services) && Selected?.Key == entry.Key
                && _errorState?.Key == "plugins.worker.retryFailed") Error(null);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception exception)
        {
            if (!_ended && ReferenceEquals(_services, services) && Selected?.Key == entry.Key)
                ErrorFailure("plugins.worker.retryFailed", exception);
        }
        finally
        {
            _retryingWorker = false;
            if (CanUpdateCatalog()) UpdateLiveStatus();
            C<Button>("PluginRetryWorker").IsEnabled = IsLiveInventoryReady;
        }
    }
    /// <summary>
    /// Installed → Enabled → Active (after restart) as three chips and the one next action as a sentence. A pure display of the
    /// facts the status line and buttons already use: it adds no action, so approval, consent, activation, SDK transition and
    /// migration keep their own buttons and confirmations.
    /// </summary>
    internal void RenderLifecycle(PluginCatalogEntry entry, PluginEntryPresentation presentation)
    {
        RenderLifecycleSteps(C<WrapPanel>("PluginStepChips"), entry, presentation);
        string? next = LifecycleNextText(entry, presentation);
        TextBlock line = C<TextBlock>("PluginLifecycleNext");
        line.Text = next ?? string.Empty;
        line.IsVisible = next != null;
        AutomationProperties.SetName(line, next ?? string.Empty);
    }
    internal static string? LifecycleNextText(PluginCatalogEntry entry, PluginEntryPresentation presentation)
        => LifecycleNextText(PluginLifecycleSteps.Create(entry, presentation).Next, presentation);

    private static string? LifecycleNextText(PluginNextAction next, PluginEntryPresentation presentation)
        => next switch
        {
            PluginNextAction.FileMissing => Texts.T("plugins.step.next.missing", Texts.T("plugins.add")),
            PluginNextAction.FixProblem => Texts.T("plugins.step.next.fix"),
            PluginNextAction.RestartToRegister => Texts.T("plugins.step.next.restart"),
            PluginNextAction.Enable => Texts.T("plugins.step.next.enable", CommandCatalog.Label("plugins.enable")),
            // The running build can still be selected again, but an already scheduled alternative is the next start's build.
            PluginNextAction.SelectBuild or PluginNextAction.SavedChangesApplyAtRestart
                when presentation.IsActiveCandidate && presentation.PendingKind == PluginPendingKind.Build =>
                Texts.T("plugins.step.next.restartSaved"),
            PluginNextAction.SelectBuild => Texts.T("plugins.step.next.select", CommandCatalog.Label("plugins.select-candidate")),
            PluginNextAction.RestartToUse => Texts.T("plugins.step.next.restartSaved"),
            PluginNextAction.ApproveSdkTransition => Texts.T("plugins.step.next.sdk", Texts.T("plugins.sdkTransition.action")),
            // A running build that fails with sdk-mismatch does not wait "because it comes from another folder": name the whole route.
            PluginNextAction.ReviewRepair when presentation.HasSdkMismatch => Texts.T("plugins.step.next.sdkMismatch", Texts.T("plugins.repair.review")),
            PluginNextAction.ReviewRepair => Texts.T("plugins.step.next.review", Texts.T("plugins.repair.review")),
            PluginNextAction.SavedChangesApplyAtRestart => Texts.T("plugins.step.next.saved"),
            _ => null
        };

    /// <summary>
    /// One calm status card replaces the warning banner and the competing step chips: the state first, then the current build with
    /// its short hash, version, date and origin. The next action appears only when the lifecycle names one; a pending update is
    /// information, not an error.
    /// </summary>
    internal void RefreshPluginAttention(PluginCatalogEntry entry, PluginEntryPresentation presentation)
    {
        string? reason = PluginAttentionReason(presentation);
        PluginLifecycleView lifecycle = PluginLifecycleSteps.Create(entry, presentation);
        PluginNextAction next = lifecycle.Next;
        bool problem = HasProblem(presentation) || next is PluginNextAction.FileMissing or PluginNextAction.FixProblem;
        reason ??= entry.Diagnostics.FirstOrDefault()?.Message;
        bool review = next is PluginNextAction.ReviewRepair or PluginNextAction.ApproveSdkTransition;
        bool update = next is PluginNextAction.SelectBuild or PluginNextAction.RestartToUse or PluginNextAction.RestartToRegister
            or PluginNextAction.SavedChangesApplyAtRestart;
        bool needsAttention = problem || review || presentation.NeedsRepairReview;
        bool pendingChange = !needsAttention && (update || presentation.IsConfirmedForNextStart);
        bool calmActive = !needsAttention && !pendingChange && lifecycle.ActiveNow;

        string title;
        if (presentation.HasSdkMismatch) title = Texts.T("plugins.state.sdkMismatch");
        else if (presentation.IsConfirmedForNextStart) title = Texts.T("plugins.state.confirmedNextStart");
        // Repair review is a distinct state, not an error: keep "Review needed" even when the bundled candidate also
        // carries a non-blocking activation problem that would otherwise win as "Action required".
        else if (review || presentation.NeedsRepairReview) title = Texts.T("plugins.status.reviewNeeded");
        else if (problem) title = Texts.T("plugins.problem");
        else if (next == PluginNextAction.SelectBuild) title = Texts.T("plugins.list.chooseBuild");
        else if (next == PluginNextAction.SavedChangesApplyAtRestart && presentation.PendingKind == PluginPendingKind.Configuration)
            title = PluginContentPresentation.DescribePending(PluginPendingKind.Configuration);
        else if (update) title = presentation.Active != null ? Texts.T("plugins.status.updateReady") : Texts.T("plugins.status.restartNeeded");
        else title = PluginContentPresentation.DescribeAvailability(presentation.Availability);

        TextBlock titleBlock = C<TextBlock>("PluginStatusTitle");
        titleBlock.Text = title;
        titleBlock.Classes.Set("workspace-error", needsAttention);
        titleBlock.Classes.Set("workspace-status-success", calmActive);
        TextBlock attention = C<TextBlock>("PluginAttention");
        attention.Text = reason ?? string.Empty;
        attention.IsVisible = !string.IsNullOrEmpty(attention.Text);
        AutomationProperties.SetName(attention, attention.Text);

        TextBlock nextLine = C<TextBlock>("PluginLifecycleNext");
        string? nextText = LifecycleNextText(entry, presentation);
        nextLine.Text = nextText ?? string.Empty;
        nextLine.IsVisible = !string.IsNullOrEmpty(nextText) && nextText != attention.Text;
        AutomationProperties.SetName(nextLine, nextLine.Text);

        Border card = C<Border>("PluginStatusCard");
        card.Classes.Set("plugin-status-error", needsAttention);

        StackPanel iconHost = C<StackPanel>("PluginStatusIconHost");
        iconHost.Children.Clear();
        Control icon = needsAttention
            ? WorkspaceIcons.CreatePath(WorkspaceIcons.SeverityError, inheritForeground: false)
            : pendingChange ? CommandBindings.NamedIcon("download")
            : calmActive ? CommandBindings.NamedIcon("check")
            : CommandBindings.NamedIcon("info");
        icon.Classes.Set("plugin-row-error", needsAttention);
        icon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        iconHost.Children.Add(icon);

        C<TextBlock>("PluginStatusBuild").Text = BuildFactsText(entry, presentation);
        TextBlock workerLine = C<TextBlock>("PluginStatusWorker");
        string? workerSummary = presentation.IsActiveCandidate ? WorkerHostSummaryFor(entry) : null;
        if (presentation.IsActiveCandidate && presentation.Worker is { IsCrashIsolated: true } worker)
        {
            string isolation = Texts.T(PluginWorkerHostPresentation.IsLiveProcess(worker)
                ? "plugins.worker.crashIsolated" : "plugins.worker.crashIsolationPending");
            workerSummary = string.IsNullOrEmpty(workerSummary) ? isolation : workerSummary + " · " + isolation;
        }
        workerLine.Text = workerSummary ?? string.Empty;
        workerLine.IsVisible = !string.IsNullOrEmpty(workerSummary);
        AutomationProperties.SetName(workerLine, workerLine.Text);
        Button retry = C<Button>("PluginRetryWorker");
        retry.Content = Texts.T("action.retry");
        retry.IsVisible = presentation.IsActiveCandidate && presentation.WorkerNeedsIntervention
            && _services?.RetryProductionWorkerAsync != null;
        retry.IsEnabled = !_retryingWorker && IsLiveInventoryReady;
        AutomationProperties.SetName(card, string.Join(" · ", new[] { title, C<TextBlock>("PluginStatusBuild").Text, workerSummary, nextText }
            .Where(part => !string.IsNullOrEmpty(part))));
    }

    internal static void RenderWorkerHostRows(StackPanel panel, System.Collections.Generic.IReadOnlyList<PluginWorkerHostGroup> groups, int sharedLimit)
    {
        panel.Children.Clear();
        if (groups.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = PluginWorkerHostPresentation.DescribeIdlePolicy(sharedLimit),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Classes = { "workspace-help", "plugin-prose" }
            });
            return;
        }
        foreach (PluginWorkerHostGroup group in groups)
        {
            TextBlock row = new()
            {
                Text = PluginWorkerHostPresentation.DescribeOverviewRow(group),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Classes = { "workspace-meta", "plugin-prose" }
            };
            AutomationProperties.SetName(row, row.Text);
            panel.Children.Add(row);
        }
    }

    private void RenderPluginOverviewWorkers()
    {
        System.Collections.Generic.IReadOnlyList<PluginWorkerHostGroup> groups = CurrentWorkerHostGroups();
        int limit = EffectiveSharedPluginsPerWorker;
        string signature = Texts.Language + "|" + limit + "|" + string.Join("|",
            groups.Select(group => group.ProcessId + ":" + group.EffectiveCapacity + ":" + group.IsSharedHost + ":" + string.Join(",", group.MemberLabels)));
        if (signature == _pluginOverviewWorkersSignature) return;
        _pluginOverviewWorkersSignature = signature;
        RenderWorkerHostRows(C<StackPanel>("PluginOverviewWorkers"), groups, limit);
    }

    internal string BuildFactsText(PluginCatalogEntry entry, PluginEntryPresentation presentation)
    {
        bool showActive = presentation.IsActiveCandidate && presentation.Active is not null;
        PluginReleaseSnapshot? release = showActive ? presentation.Active
            : entry.Candidate?.Artifact is not null ? null
            : presentation.Active ?? presentation.Pending;
        MeowChan.PluginHost.Contracts.PluginArtifact? artifact = release?.Artifact
            ?? entry.Candidate?.Artifact
            ?? entry.EditableRelease?.Artifact;
        string? candidateId = release?.CandidateId ?? entry.CandidateId;
        string? version = release?.Description.PluginVersion
            ?? entry.Candidate?.Description?.PluginVersion
            ?? entry.EditableRelease?.Description.PluginVersion;
        string? execution = release?.ExecutionRevision ?? artifact?.ExecutionRevision;
        if (execution == null) return Texts.T("plugins.build.none");
        PluginCatalogEntry? member = BuildEntryMember(entry, candidateId);
        string? path = member?.LoaderPath ?? artifact?.AssemblyPath;
        string date = BuildDateText(path);
        string origin = BuildOriginText(path, artifact, member?.SourcePath);
        string key = showActive || (release is not null && ReferenceEquals(release, presentation.Active))
            ? "plugins.build.currentFacts" : "plugins.build.facts";
        return Texts.T(key, ShortBuild(execution), version ?? Texts.T("plugins.detail.unavailable"), date, origin);
    }

    private PluginCatalogEntry? BuildEntryMember(PluginCatalogEntry entry, string? candidateId) =>
        GroupMembers(entry).FirstOrDefault(item => candidateId != null && item.CandidateId == candidateId)
        ?? (entry.CandidateId == candidateId ? entry : null);

    private static string ShortBuild(string execution) => execution[..Math.Min(10, execution.Length)];

    private string BuildDateText(string? path)
    {
        if (path != null && _fileLastWriteUtc.TryGetValue(path, out DateTimeOffset timestamp))
            return DisplayTime.Exact(timestamp);
        return Texts.T("plugins.build.dateUnknown");
    }

    private string BuildOriginText(string? path, MeowChan.PluginHost.Contracts.PluginArtifact? artifact = null, string? sourcePath = null)
    {
        if (!string.IsNullOrEmpty(artifact?.MarketplacePackageId)) return Texts.T("marketplace.title");
        if (!string.IsNullOrEmpty(sourcePath)) return Texts.T("plugins.build.origin.local");
        string? directory = _services?.PluginDirectory;
        if (path == null || directory == null) return Texts.T("plugins.build.origin.bundled");
        try
        {
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(path);
            return full.StartsWith(root, comparison) ? Texts.T("plugins.build.origin.local") : Texts.T("plugins.build.origin.bundled");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Texts.T("plugins.build.origin.bundled");
        }
    }

    internal static string FilterStatusHint(PluginEntryPresentation presentation, string? attentionText, string? nextText)
    {
        string raw = PluginContentPresentation.DescribeStatusHint(presentation);
        if (raw.Length == 0) return string.Empty;
        var repeated = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(attentionText))
        {
            repeated.Add(attentionText);
            foreach (string line in attentionText.Split('\n', StringSplitOptions.RemoveEmptyEntries)) repeated.Add(line);
            repeated.Add(Texts.T("plugins.problemHint"));
        }
        if (!string.IsNullOrWhiteSpace(nextText)) repeated.Add(nextText);
        return string.Join("\n", raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !repeated.Contains(line)));
    }

    private static string? PluginAttentionReason(PluginEntryPresentation presentation)
    {
        string reasons = string.Join("\n", new[] { presentation.HasSdkMismatch ? PluginContentPresentation.SdkMismatchHint() : null,
            presentation.CandidateProblem, presentation.VisibleActivationProblem,
            presentation.HasWorkerProblem ? presentation.Worker?.FailureMessage : null }
            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal));
        return reasons.Length > 0 ? reasons : null;
    }

    internal (string Reason, PluginNextAction Next) DescribeSourceAttention(PluginCatalogEntry entry)
    {
        entry = RepresentativeOrSelf(entry);
        var presentation = ListPresentation(entry);
        var next = PluginLifecycleSteps.Create(entry, presentation).Next;
        if (presentation.NeedsRepairReview) next = PluginNextAction.ReviewRepair;
        else if (presentation.HasAutomaticSdkTransition) next = PluginNextAction.ApproveSdkTransition;
        else if (next is (PluginNextAction.None or PluginNextAction.Enable) && presentation.PendingKind != PluginPendingKind.None)
            next = PluginNextAction.SavedChangesApplyAtRestart;
        return (AttentionNextText(next, presentation), next);
    }

    private static string AttentionNextText(PluginNextAction next, PluginEntryPresentation presentation) =>
        next is PluginNextAction.None or PluginNextAction.Enable ? PluginAttentionReason(presentation) ?? Texts.T("plugins.step.next.fix")
            : LifecycleNextText(next, presentation) ?? Texts.T("plugins.step.next.fix");

    private static void RenderLifecycleSteps(WrapPanel panel, PluginCatalogEntry entry, PluginEntryPresentation presentation, bool deviationsOnly = false)
    {
        if (panel.Children.Count == 0)
        {
            Border[] chips = new[] { "PluginStepInstalled", "PluginStepEnabled", "PluginStepActive" }
                .Select(name => WorkspaceChips.CreateBadge(name, string.Empty)).ToArray();
            foreach (Border chip in chips) panel.Children.Add(chip);
        }
        PluginLifecycleView view = PluginLifecycleSteps.Create(entry, presentation);
        string[] names = new[]
        {
            Texts.T("plugins.step.installed"), Texts.T("plugins.step.enabled"),
            Texts.T(view.ActiveNow ? "plugins.step.active" : "plugins.step.activeRestart")
        };
        string signature = Texts.Language + "|" + string.Join("|", view.Steps.Select((step, index) => step.State + ":" + names[index]));
        if (panel.Tag as string == signature) return;
        panel.Tag = signature;
        List<string> spoken = new(3);
        for (int index = 0; index < 3; index++)
        {
            PluginStepState state = view.Steps[index].State;
            Border chip = (Border)panel.Children[index];
            chip.IsVisible = !deviationsOnly || state != PluginStepState.Done;
            if (!chip.IsVisible) continue;
            var label = new TextBlock { Text = names[index], Classes = { "chip-label" } };
            var content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4 };
            content.Children.Add(state == PluginStepState.Problem ? WorkspaceIcons.Create(WorkspaceIcons.SeverityWarning)
                : CommandBindings.NamedIcon(state switch { PluginStepState.Done => "check", PluginStepState.Next => "arrow-right", _ => "circle" }));
            content.Children.Add(label);
            chip.Child = content;
            WorkspaceChips.SetTone(chip, state switch
            {
                PluginStepState.Problem => ChipTone.Attention,
                PluginStepState.Later => ChipTone.Neutral,
                _ => ChipTone.Success
            });
            chip.Classes.Set("chip-step-done", state == PluginStepState.Done);
            chip.Classes.Set("chip-step-next", state == PluginStepState.Next);
            string stepName = Texts.T("plugins.step.name", index + 1, 3, names[index], Texts.T(state switch
            {
                PluginStepState.Done => "plugins.step.state.done",
                PluginStepState.Next => "plugins.step.state.next",
                PluginStepState.Problem => "plugins.step.state.problem",
                _ => "plugins.step.state.later"
            }));
            // The text leaf carries the spoken step/state; the drawn icon is not a font character.
            AutomationProperties.SetName(label, stepName);
            spoken.Add(stepName);
        }
        // The plugin status card keeps the steps collapsed. Only Sources shows deviations.
        if (deviationsOnly) panel.IsVisible = spoken.Count > 0;
        AutomationProperties.SetName(panel, Texts.T("plugins.step.group") + ": " + string.Join("; ", spoken));

    }

}
