using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private bool _taggingChecklistRunning;

    private async Task FinishWithChecklistAsync(string? prefix)
    {
        if (_taggingChecklistRunning || _tagging is not { } walk || _entry is not { } entry
            || _navigationPending || _terminalRetirement) return;

        int index = walk.IndexOf(entry.EntryKey);
        IReadOnlyList<string> checklist = walk.ChecklistOf(index);
        if (checklist.Count == 0)
        {
            await RecordTaggingDecisionAsync(TagQueueState.Done, prefix);
            return;
        }

        _taggingChecklistRunning = true;
        try
        {
            if (ChecklistSatisfied(entry, checklist))
            {
                await RecordTaggingDecisionAsync(TagQueueState.Done, prefix, awaitSave: true);
                return;
            }

            if (TopLevel.GetTopLevel(this) is not Window owner)
            {
                SayTagging(Texts.T("tagging.checklist.unavailable"));
                return;
            }

            GalleryTagPanelController? controller = _tagController;
            bool canApply = controller is { Session: { Ready: true, IsSelection: false } } && controller.Entry.EntryKey == entry.EntryKey
                && AllowsMedia?.Invoke(entry) != false;
            ChecklistChoice? choice = await ChooseChecklistTagAsync(owner, checklist, canApply);
            if (choice == null || !StillCurrent()) return;

            if (choice.Tag is { } tag)
            {
                if (!ReferenceEquals(controller, _tagController) || controller == null || controller.Session.IsSelection
                    || !PrivateTagName.TryCreate(tag, out PrivateTagName? name, out _) || name == null) return;
                PrivateTagStoreSnapshot? snapshot = _taggingOwner?.ReadOwnTags();
                PrivateTagAlias? alias = null;
                PrivateTagDefinition? existing = snapshot?.Resolve(name, out alias);
                TagEntryItem item = new(name.Display, existing?.Name ?? name, existing?.Id, alias);
                await controller.Session.AddEntryAsync(new TagEntry([item], []), controller.WriteToken);
                if (!StillCurrent() || !ChecklistSatisfied(entry, walk.ChecklistOf(index))) return;
            }

            await RecordTaggingDecisionAsync(TagQueueState.Done, prefix, awaitSave: true);
        }
        finally
        {
            _taggingChecklistRunning = false;
            RefreshTaggingStrip();
        }

        bool StillCurrent() => ReferenceEquals(walk, _tagging) && ReferenceEquals(entry, _entry)
            && !_navigationPending && !_terminalRetirement && AllowsMedia?.Invoke(entry) != false
            && walk.StateOf(index) != null;
    }

    private bool ChecklistSatisfied(GalleryEntry entry, IReadOnlyList<string> names)
    {
        if (_taggingOwner is not { } owner || owner.ReadOwnTags() is not { } snapshot
            || owner.SubjectOf(entry, out _) is not { } subject) return false;
        if (subject is MediaTagSubject.Local { Expected: { } expected } local
            && snapshot.ResolveLocal(local.Observation).Target != expected) return false;
        return ChecklistMatches(snapshot, subject, names);
    }

    internal static bool ChecklistMatches(PrivateTagStoreSnapshot snapshot, MediaTagSubject subject, IReadOnlyList<string> names)
    {
        HashSet<TagId> applied = snapshot.TagsOf(subject).Select(tag => tag.Id).ToHashSet();
        return names.Any(name => snapshot.Resolve(name, out _) is { } tag && applied.Contains(tag.Id));
    }

    private sealed record ChecklistChoice(string? Tag);

    private static Task<ChecklistChoice?> ChooseChecklistTagAsync(Window owner, IReadOnlyList<string> names, bool canApply)
    {
        Window dialog = DialogWindow.Create(Texts.T("tagging.checklist.title"), DialogSize.S, modal: true, heightToContent: true);
        TextBlock hint = new()
        {
            Text = Texts.T(canApply ? "tagging.checklist.missing" : "tagging.checklist.unavailable"),
            TextWrapping = TextWrapping.Wrap
        };
        ComboBox suggestions = new() { ItemsSource = names, SelectedIndex = 0, IsEnabled = canApply };
        AutomationProperties.SetName(suggestions, Texts.T("tagging.checklist.suggested"));
        StackPanel body = new() { Spacing = 8, Margin = new Thickness(16, 0, 16, 16) };
        body.Children.Add(hint);
        body.Children.Add(suggestions);

        Button apply = new() { Content = Texts.T("tagging.checklist.apply"), IsEnabled = canApply, Classes = { "primary" } };
        Button bypass = new() { Content = Texts.T("tagging.checklist.bypass") };
        Button cancel = new() { Content = Texts.T("queue.ask.no") };
        apply.Click += (_, _) =>
        {
            if (suggestions.SelectedItem is string tag) dialog.Close(new ChecklistChoice(tag));
        };
        bypass.Click += (_, _) => dialog.Close(new ChecklistChoice(null));
        cancel.Click += (_, _) => dialog.Close(null);
        DialogWindow.Frame(dialog, DialogFrame.Build(null, body, DialogFooter.Build(canApply ? apply : bypass,
            canApply ? new Control[] { cancel, bypass } : new Control[] { cancel })), modal: true);
        DialogEscape.Attach(dialog, close: () => dialog.Close(null));
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog.ShowDialog<ChecklistChoice?>(owner);
    }
}
