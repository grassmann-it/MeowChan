using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;

namespace MeowChan;

public partial class PluginsPage
{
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

    internal void RefreshPluginAttention(PluginCatalogEntry entry, PluginEntryPresentation presentation)
    {
        string? reason = PluginAttentionReason(presentation);
        bool warning = reason != null || ExceptionalStatus(presentation, entry.Diagnostics.Count > 0) != null;
        TextBlock next = C<TextBlock>("PluginLifecycleNext");
        TextBlock attention = C<TextBlock>("PluginAttention");
        attention.Text = reason ?? (warning && !next.IsVisible ? Texts.T("plugins.step.next.fix") : null);
        attention.IsVisible = attention.Text != null && attention.Text != next.Text;
        var banner = C<WorkspaceBanner>("PluginAttentionBanner");
        banner.Type = warning ? NotificationType.Warning : NotificationType.Information;
        banner.ShowSeverityIcon = warning;
        banner.IsVisible = warning || next.IsVisible;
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

    private static void RenderLifecycleSteps(WrapPanel panel, PluginCatalogEntry entry, PluginEntryPresentation presentation)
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
        string[] spoken = new string[3];
        for (int index = 0; index < 3; index++)
        {
            PluginStepState state = view.Steps[index].State;
            Border chip = (Border)panel.Children[index];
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
            spoken[index] = Texts.T("plugins.step.name", index + 1, 3, names[index], Texts.T(state switch
            {
                PluginStepState.Done => "plugins.step.state.done",
                PluginStepState.Next => "plugins.step.state.next",
                PluginStepState.Problem => "plugins.step.state.problem",
                _ => "plugins.step.state.later"
            }));
            // The text leaf carries the spoken step/state; the drawn icon is not a font character.
            AutomationProperties.SetName(label, spoken[index]);
        }
        AutomationProperties.SetName(panel, Texts.T("plugins.step.group") + ": " + string.Join("; ", spoken));

    }

}
