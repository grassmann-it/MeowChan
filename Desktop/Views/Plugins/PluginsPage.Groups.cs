using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;

namespace MeowChan;

public partial class PluginsPage
{
    // One plugin can come from several files (candidates), each its own catalog entry. The list shows ONE card per plugin;
    // the detail lists its builds. Selection, drafts, actions and approvals all stay per entry (file): a card only stands for
    // the group, and the entry shown in the detail is the one chosen in the list of builds.
    private string? _filesSignature;
    private string? _olderBuildsGroup;
    private bool _focusFileChoice;

    private ILookup<string, PluginCatalogEntry> _groups = Array.Empty<PluginCatalogEntry>().ToLookup(GroupId, StringComparer.Ordinal);
    private Dictionary<string, PluginCatalogEntry> _entries = new(StringComparer.Ordinal);

    private static string GroupId(PluginCatalogEntry entry) => entry.PluginId is { } id ? "plugin:" + id : "file:" + entry.Key;
    private IEnumerable<PluginCatalogEntry> GroupMembers(PluginCatalogEntry entry) => _groups[GroupId(entry)];
    private string? CardKey(string? key) => key != null && _entries.TryGetValue(key, out var entry) ? GroupId(entry) : null;

    private PluginCatalogEntry Representative(IEnumerable<PluginCatalogEntry> group)
    {
        var enabled = group.Where(Included).ToArray();
        return enabled.FirstOrDefault(member => member.CandidateId != null && member.CandidateId == member.Activation?.StartupCandidateId)
            ?? enabled.FirstOrDefault(member => member.CandidateId != null && member.CandidateId == member.Activation?.Pending?.CandidateId)
            ?? enabled.FirstOrDefault(member => member.CandidateId != null && member.CandidateId == member.Activation?.Active?.CandidateId)
            ?? enabled.FirstOrDefault(member => member.Candidate?.IsPresent == true)
            ?? enabled[0];
    }

    /// <summary>The entry whose lifecycle decides the row and the initial detail view.</summary>
    internal PluginCatalogEntry RepresentativeOrSelf(PluginCatalogEntry entry)
    {
        PluginCatalogEntry[] members = GroupMembers(entry).Where(Included).ToArray();
        return members.Length == 0 ? entry : Representative(members);
    }

    /// <summary>
    /// The short row reason, only when the representative build really asks for a step. A newer file lying next to a running
    /// build is not an alarm; an older candidate alone is even less one. Disabled sources stay quiet (the switch says "off").
    /// </summary>
    private string? RowActionStatus(PluginCatalogEntry entry, PluginEntryPresentation view, out string? details)
    {
        details = null;
        if (entry.Activation?.Enabled == false) return null;
        PluginNextAction next = PluginLifecycleSteps.Create(entry, view).Next;
        if (next is PluginNextAction.None or PluginNextAction.Enable)
        {
            details = PluginAttentionReason(view);
            return details is null ? null : Texts.T("plugins.problem");
        }
        details = LifecycleNextText(next, view);
        return next switch
        {
            PluginNextAction.ReviewRepair or PluginNextAction.ApproveSdkTransition => Texts.T("plugins.list.review"),
            PluginNextAction.SelectBuild => Texts.T("plugins.list.chooseBuild"),
            PluginNextAction.FileMissing or PluginNextAction.FixProblem => Texts.T("plugins.problem"),
            _ => Texts.T("plugins.list.updateRestart")
        };
    }

    private static bool HasProblem(PluginEntryPresentation view) => view.CandidateMissing || view.HasWorkerProblem
        || view.HasSdkMismatch || !string.IsNullOrEmpty(view.CandidateProblem) || !string.IsNullOrEmpty(view.VisibleActivationProblem);

    private (PluginCatalogEntry Entry, PluginEntryPresentation View, string? Status, string? Details, bool Problem) GroupActionStatus(PluginCatalogEntry entry)
    {
        var representative = RepresentativeOrSelf(entry);
        var representativeView = ListPresentation(representative);
        var members = GroupMembers(entry).ToArray();
        bool anyPresent = members.Any(member => member.Candidate?.IsPresent == true);
        // A stale, unreferenced missing build must not make a repaired group look broken.
        foreach (var member in members.Where(Included).OrderByDescending(member => member.Key == representative.Key))
        {
            if (anyPresent && member.Candidate is { IsPresent: false } absent &&
                member.Activation?.UsesCandidateFile(absent.CandidateId) != true) continue;
            var view = member.Key == representative.Key ? representativeView : ListPresentation(member);
            if (!HasProblem(view) && member.Diagnostics.Count == 0) continue;
            string? status = RowActionStatus(member, view, out string? details);
            return (member, view, status ?? Texts.T("plugins.problem"), PluginAttentionReason(view) ?? member.Diagnostics.FirstOrDefault()?.Message ?? details, true);
        }
        string? next = RowActionStatus(representative, representativeView, out string? nextDetails);
        return (representative, representativeView, next, nextDetails, representativeView.NeedsRepairReview ||
            PluginLifecycleSteps.Create(representative, representativeView).Next is PluginNextAction.ApproveSdkTransition);
    }

    /// <summary>
    /// "Builds (n)": the running and startup builds first; other candidates are folded under "Older builds (n)". A row names the
    /// short build hash, version, date and origin instead of repeating the same manifest filename eleven times.
    /// </summary>
    private void RenderFileChoices(PluginCatalogEntry entry)
    {
        PluginCatalogEntry[] members = GroupMembers(entry).Where(Included).ToArray();
        StackPanel panel = C<StackPanel>("PluginFilesPanel");
        panel.IsVisible = members.Length > 1;
        if (members.Length <= 1) { _filesSignature = null; return; }
        // "Older builds" opens collapsed for each plugin group; expanding it is a choice inside one detail, not a page default.
        Expander olderExpander = C<Expander>("PluginOlderBuildsExpander");
        if (_olderBuildsGroup != GroupId(entry)) { _olderBuildsGroup = GroupId(entry); olderExpander.IsExpanded = false; }

        PluginEntryPresentation view = ListPresentation(entry);
        PluginReleaseSnapshot? active = view.Active;
        PluginCatalogEntry? currentMember = active is null ? null : members.FirstOrDefault(member => member.CandidateId == active.CandidateId);
        PluginCatalogEntry startupMember = Representative(members);
        PluginCatalogEntry topMember = currentMember ?? startupMember;
        bool topIsCurrent = currentMember != null;
        string topLabel = BuildRowText(topIsCurrent ? active : view.Pending, topMember, topIsCurrent,
            topMember.CandidateId != null && topMember.CandidateId == topMember.Activation?.StartupCandidateId);
        BuildChoice top = new(topMember.Key, topLabel, topMember.LoaderPath, topMember, topIsCurrent);
        BuildChoice? startup = currentMember != null && !ReferenceEquals(startupMember, currentMember)
            ? new(startupMember.Key, BuildRowText(view.Pending, startupMember, false, true), startupMember.LoaderPath, startupMember, false)
            : null;
        // The startup choice is labelled above; an older build is never the selected file just because it is the page's
        // current detail key, otherwise a clicked older build and the startup row both say "selected".
        BuildChoice[] older = members.Where(member => !ReferenceEquals(member, topMember) && member.Key != startup?.Key)
            .Select(member => new BuildChoice(member.Key, BuildRowText(null, member, false, false), member.LoaderPath, member, false))
            .OrderByDescending(choice => BuildTimestamp(choice.Entry))
            .ThenBy(choice => choice.Label, StringComparer.CurrentCulture)
            .ToArray();

        string signature = Texts.Language + "|" + entry.Key + "|" + top.Key + "|" + topLabel + "|"
            + startup?.Key + "=" + startup?.Label + "|"
            + string.Join("|", older.Select(choice => choice.Key + "=" + choice.Label));
        C<TextBlock>("PluginFilesHeading").Text = Texts.T("plugins.files", members.Length);
        C<TextBlock>("PluginFilesHint").Text = Texts.T("plugins.filesHint");
        C<Expander>("PluginOlderBuildsExpander").IsVisible = older.Length > 0;
        C<TextBlock>("PluginOlderBuildsHeading").Text = Texts.T("plugins.build.older", older.Length);
        if (signature == _filesSignature) return;
        _filesSignature = signature;

        StackPanel choices = C<StackPanel>("PluginFileChoices");
        choices.Children.Clear();
        choices.Children.Add(BuildButton(top));
        if (startup != null) choices.Children.Add(BuildButton(startup));
        StackPanel previous = C<StackPanel>("PluginOlderBuilds");
        previous.Children.Clear();
        foreach (BuildChoice choice in older) previous.Children.Add(BuildButton(choice));

        if (_focusFileChoice && choices.Children.Concat(previous.Children).OfType<Button>()
            .FirstOrDefault(button => (string?)button.Tag == entry.Key) is { } shown)
        {
            _focusFileChoice = false;
            Dispatcher.UIThread.Post(() => { if (!_ended && shown.IsAttachedToVisualTree()) shown.Focus(); }, DispatcherPriority.Loaded);
        }
    }

    private sealed record BuildChoice(string Key, string Label, string? Path, PluginCatalogEntry Entry, bool IsCurrent);

    private Button BuildButton(BuildChoice choice)
    {
        var content = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        if (choice.IsCurrent) content.Children.Add(MeowChan.Desktop.Commands.CommandBindings.NamedIcon("check"));
        else if (choice.Entry.Key == _selectedKey) content.Children.Add(MeowChan.Desktop.Commands.CommandBindings.NamedIcon("arrow-right"));
        var label = new TextBlock { Text = choice.Label, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        var button = new Button { Content = content, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left, Tag = choice.Key };
        string buildHelp = choice.Path ?? choice.Key;
        ToolTip.SetTip(button, buildHelp);
        AutomationProperties.SetName(button, choice.Label);
        AutomationProperties.SetHelpText(button, buildHelp);
        string key = choice.Key;
        button.Click += (_, _) => { if (!_busy && key != _selectedKey) { _focusFileChoice = true; Select(key); } };
        return button;
    }

    private string BuildRowText(PluginReleaseSnapshot? release, PluginCatalogEntry? member, bool current, bool selected)
    {
        if (release?.CandidateId != member?.CandidateId) release = null;
        var artifact = release?.Artifact ?? member?.Candidate?.Artifact ?? member?.EditableRelease?.Artifact;
        string? version = release?.Description.PluginVersion ?? member?.Candidate?.Description?.PluginVersion
            ?? member?.EditableRelease?.Description.PluginVersion;
        string? execution = artifact?.ExecutionRevision;
        string? path = member?.LoaderPath ?? artifact?.AssemblyPath;
        string facts = execution is null ? Texts.T("plugins.build.none")
            : Texts.T("plugins.build.facts", ShortBuild(execution), version ?? Texts.T("plugins.detail.unavailable"),
                BuildDateText(path), BuildOriginText(path));
        string? state = current ? Texts.T("plugins.candidate.current") : selected ? Texts.T("plugins.candidate.selected") : null;
        return state is null ? facts : state + " · " + facts;
    }

    private DateTime BuildTimestamp(PluginCatalogEntry entry)
    {
        string? path = entry.LoaderPath ?? entry.Candidate?.Artifact?.AssemblyPath ?? entry.EditableRelease?.Artifact.AssemblyPath;
        try { if (path != null && File.Exists(path)) return File.GetLastWriteTime(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return DateTime.MinValue;
    }
}
