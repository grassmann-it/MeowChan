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

namespace MeowChan;

public partial class PluginsPage
{
    // One plugin can come from several files (candidates), each its own catalog entry. The list shows ONE card per plugin;
    // the detail lists its files. Selection, drafts, actions and approvals all stay per entry (file): a card only stands for
    // the group, and the entry shown in the detail is the one chosen in the list of files.
    private string? _filesSignature;
    private bool _focusFileChoice;

    private ILookup<string, PluginCatalogEntry> _groups = Array.Empty<PluginCatalogEntry>().ToLookup(GroupId, StringComparer.Ordinal);
    private Dictionary<string, PluginCatalogEntry> _entries = new(StringComparer.Ordinal);

    private static string GroupId(PluginCatalogEntry entry) => entry.PluginId is { } id ? "plugin:" + id : "file:" + entry.Key;
    private IEnumerable<PluginCatalogEntry> GroupMembers(PluginCatalogEntry entry) => _groups[GroupId(entry)];
    private string? CardKey(string? key) => key != null && _entries.TryGetValue(key, out var entry) ? GroupId(entry) : null;

    private PluginCatalogEntry Representative(IEnumerable<PluginCatalogEntry> group)
    {
        var enabled = group.Where(Included).ToArray();
        return enabled.FirstOrDefault(member => member.CandidateId != null && member.CandidateId == member.Activation?.SelectedCandidateId)
            ?? enabled.FirstOrDefault(member => member.CandidateId != null && member.CandidateId == member.Activation?.Active?.CandidateId)
            ?? enabled[0];
    }

    private static bool HasProblem(PluginEntryPresentation presentation) => presentation.CandidateMissing || presentation.HasWorkerProblem
        || presentation.HasSdkMismatch || !string.IsNullOrEmpty(presentation.CandidateProblem) || !string.IsNullOrEmpty(presentation.VisibleActivationProblem);

    private bool GroupNeedsAttention(PluginCatalogEntry entry)
    {
        var members = GroupMembers(entry);
        bool anyPresent = members.Any(member => member.Candidate?.IsPresent == true);
        return members.Where(member => !(anyPresent && member.Candidate is { IsPresent: false } && !IsChosen(member)))
            .Any(member => HasProblem(ListPresentation(member)) || member.Diagnostics.Count > 0);
    }

    // The file selected for the next start or the one in use; its absence is a real problem.
    private static bool IsChosen(PluginCatalogEntry member) => member.CandidateId is { } id
        && (member.Activation?.SelectedCandidateId == id || member.Activation?.Active?.CandidateId == id);

    /// <summary>The "Files (n)" part of the detail: shown only when the plugin has several files; choosing one shows that file's details.</summary>
    private void RenderFileChoices(PluginCatalogEntry entry)
    {
        PluginCatalogEntry[] members = GroupMembers(entry).Where(Included).ToArray();
        StackPanel panel = C<StackPanel>("PluginFilesPanel");
        panel.IsVisible = members.Length > 1;
        if (members.Length <= 1) { _filesSignature = null; return; }
        var rows = members.Select(member =>
        {
            PluginEntryPresentation view = ListPresentation(member);
            string file = Path.GetFileName(member.LoaderPath) ?? member.CandidateId ?? member.Key;
            string[] facts = new[]
            {
                view.CandidateVersion is { } version ? Texts.T("plugins.fileVersion", version) : null,
                view.IsActiveCandidate ? Texts.T("plugins.candidate.current") : view.IsSelectedCandidate ? Texts.T("plugins.candidate.selected") : null,
                HasProblem(view) ? Texts.T("plugins.problem") : null,
                _drafts.GetValueOrDefault(member.Key)?.HasDiscardableChanges == true ? Texts.T("plugins.draft") : null
            }.Where(value => value != null).Select(value => value!).ToArray();
            return (member.Key, Label: file + (facts.Length > 0 ? " · " + string.Join(" · ", facts) : string.Empty), Path: member.LoaderPath);
        }).ToArray();
        string signature = Texts.Language + "|" + entry.Key + "|" + string.Join("|", rows.Select(row => row.Key + "=" + row.Label));
        C<TextBlock>("PluginFilesHeading").Text = Texts.T("plugins.files", members.Length);
        C<TextBlock>("PluginFilesHint").Text = Texts.T("plugins.filesHint", MeowChan.Desktop.Commands.CommandCatalog.Label("plugins.select-candidate"));
        if (signature == _filesSignature) return;
        _filesSignature = signature;
        StackPanel choices = C<StackPanel>("PluginFileChoices");
        choices.Children.Clear();
        Button? shown = null;
        foreach (var row in rows)
        {
            bool isShown = row.Key == entry.Key;
            var button = new Button { Content = row.Label, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left, Tag = row.Key };
            if (isShown) { button.Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { MeowChan.Desktop.Commands.CommandBindings.NamedIcon("arrow-right"), new TextBlock { Text = row.Label } } }; button.Classes.Add("primary"); shown = button; }
            ToolTip.SetTip(button, row.Path ?? row.Key);
            AutomationProperties.SetName(button, isShown ? row.Label + " (" + Texts.T("plugins.fileShown") + ")" : row.Label);
            string key = row.Key;
            button.Click += (_, _) => { if (!_busy && key != _selectedKey) { _focusFileChoice = true; Select(key); } };
            choices.Children.Add(button);
        }
        if (_focusFileChoice && shown != null)
        {
            _focusFileChoice = false;
            Dispatcher.UIThread.Post(() => { if (!_ended && shown.IsAttachedToVisualTree()) shown.Focus(); }, DispatcherPriority.Loaded);
        }
    }
}
