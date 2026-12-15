using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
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
        _taggingChecklistRunning = true;
        try
        {
            if (HasPendingTagDraft(_threadSection?.Input))
            {
                SayTagging(Texts.T("tagging.status.finishDraft"));
                return;
            }
            if (_tagSurface is { } surface && HasPendingTagDraft(surface.Input))
            {
                if (_tagPanelOpen && !surface.Input.IsComposing && _detailsPending)
                {
                    string? draft = surface.Input.DraftText;
                    if (!await WaitForTagTargetAsync() || !StillCurrent() || !_tagPanelOpen
                        || !ReferenceEquals(surface, _tagSurface) || surface.Input.DraftText != draft
                        || HasPendingTagDraft(_threadSection?.Input)) return;
                }
                if (_tagPanelOpen && !surface.Input.IsComposing && surface.Session.Ready)
                {
                    IQuickTagTarget target = surface.Session.Target;
                    if (!await surface.CommitTypedAsync(deferWhenBusy: false) || !StillCurrent() || !ReferenceEquals(surface, _tagSurface)
                        || !ReferenceEquals(target, surface.Session.Target)) return;
                }
                if (HasPendingTagDraft(surface.Input))
                {
                    SayTagging(Texts.T("tagging.status.finishDraft"));
                    return;
                }
            }

            IReadOnlyList<string> checklist = walk.ChecklistOf(index);
            if (checklist.Count == 0)
            {
                await RecordTaggingDecisionAsync(TagQueueState.Done, prefix);
                return;
            }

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

    private static bool HasPendingTagDraft(IdentitySuggestionBox? input) =>
        input != null && (input.IsComposing || !string.IsNullOrWhiteSpace(input.DraftText));

    private bool ChecklistSatisfied(GalleryEntry entry, IReadOnlyList<string> names)
    {
        return _taggingOwner is { } owner
            && TagQueueActions.ChecklistSatisfied(owner.ReadOwnTags(), owner.SubjectOf(entry, out _), names);
    }

    internal sealed record ChecklistChoice(string? Tag);

    internal static Window BuildChecklistDialog(IReadOnlyList<string> names, bool canApply)
    {
        Window dialog = DialogWindow.Create(Texts.T("tagging.checklist.title"), DialogSize.S, modal: true, heightToContent: true);
        TextBlock hint = new()
        {
            Text = Texts.T(canApply ? "tagging.checklist.missing" : "tagging.checklist.unavailable"),
            TextWrapping = TextWrapping.Wrap,
            Classes = { "workspace-help" }
        };
        ComboBox suggestions = new()
        {
            ItemsSource = names,
            SelectedIndex = 0,
            IsEnabled = canApply,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        StackPanel field = DialogSections.Field(Texts.T("tagging.checklist.suggested"), suggestions);
        StackPanel body = new() { Spacing = WorkspaceMetrics.Space12, Children = { hint, field } };

        Button apply = new() { Content = Texts.T("tagging.checklist.apply"), IsEnabled = canApply, Classes = { "primary" } };
        Button bypass = new() { Content = Texts.T("tagging.checklist.bypass") };
        Button cancel = new() { Content = Texts.T("action.cancel") };
        apply.Click += (_, _) =>
        {
            if (suggestions.SelectedItem is string tag) dialog.Close(new ChecklistChoice(tag));
        };
        bypass.Click += (_, _) => dialog.Close(new ChecklistChoice(null));
        cancel.Click += (_, _) => dialog.Close(null);
        Border footer = canApply
            ? DialogFooter.Build(apply, [cancel], leading: [bypass])
            : DialogFooter.Build(bypass, [cancel]);
        DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(body), footer), modal: true);
        DialogEscape.Attach(dialog, close: () => dialog.Close(null));
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog;
    }

    private static Task<ChecklistChoice?> ChooseChecklistTagAsync(Window owner, IReadOnlyList<string> names, bool canApply) =>
        BuildChecklistDialog(names, canApply).ShowDialog<ChecklistChoice?>(owner);
}
