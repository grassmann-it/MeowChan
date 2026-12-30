using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private FocusTagTransfer? _focusTagTransfer;
    private GalleryEntry? _focusTagSource;
    private GalleryEntry? _writingTagsFor;
    private bool _refreshAfterTagWrite;
    private readonly Grid _previousTagsRow = new()
    {
        Name = "GalleryFocusPreviousTags", ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8, IsVisible = false
    };
    private readonly TextBlock _previousTags = new()
    {
        Name = "GalleryFocusPreviousTagsList", Classes = { "workspace-help" }, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2
    };
    private readonly Button _copyPreviousTags = new() { Name = "GalleryFocusCopyPreviousTags", Classes = { "gallery-toolbar-action" } };

    private void AddFocusTagTransferRow(Panel content)
    {
        _previousTagsRow.Children.Add(_previousTags);
        Grid.SetColumn(_copyPreviousTags, 1);
        _previousTagsRow.Children.Add(_copyPreviousTags);
        _copyPreviousTags.Click += (_, _) => RequestCopyPreviousFocusTags();
        ToolTip.SetShowOnDisabled(_copyPreviousTags, true);
        content.Children.Add(_previousTagsRow);
    }

    private void TrackFocusTagTransfer(GalleryEntry entry, GalleryEntry? departed = null)
    {
        if (_focusTagTransfer is not { } transfer || _taggingOwner is not { } owner) return;
        transfer.Show(entry.EntryKey, owner.SubjectOf(entry, out _), owner.ReadOwnTags());
        if (transfer.SourceEntry is not { } source)
            _focusTagSource = null;
        else if (departed?.EntryKey == source)
            _focusTagSource = departed;
    }

    private void RestrictFocusTagTransfer(GalleryEntry current, IReadOnlyList<GalleryEntry> entries)
    {
        if (_focusTagTransfer is not { } transfer || _taggingOwner is not { } owner) return;
        transfer.RetainEntries(entries.Select(entry => entry.EntryKey).ToHashSet());
        if (transfer.SourceEntry is { } sourceKey)
        {
            _focusTagSource = entries.FirstOrDefault(entry => entry.EntryKey == sourceKey);
            MediaTagSubject? subject = _focusTagSource is { } source ? owner.SubjectOf(source, out _) : null;
            transfer.RetainSource(subject, owner.ReadOwnTags());
        }
        TrackFocusTagTransfer(current);
    }

    private IReadOnlyList<PrivateTagDefinition> PreviousFocusTags() =>
        _focusTagTransfer is { } transfer && _focusTagSource is { } source && AllowsMedia?.Invoke(source) != false
            ? transfer.Offer(_taggingOwner?.ReadOwnTags()) : [];

    private bool CanCopyFocusTags(GalleryTagPanelController controller) =>
        !_detailsPending && TaggingActionsAvailable && controller.Session.Ready && !controller.Session.IsSelection
        && _entry is { } entry && entry.EntryKey == controller.Entry.EntryKey && AllowsMedia?.Invoke(entry) != false;

    private void RefreshFocusTagTransfer()
    {
        IReadOnlyList<PrivateTagDefinition> offer = PreviousFocusTags();
        bool visible = _taggingSurface != null && offer.Count > 0;
        _previousTagsRow.IsVisible = visible;
        _previousTags.Text = visible
            ? Texts.T("tagging.focus.previousTags", string.Join(", ", offer.Select(tag => tag.Name.Display)))
            : string.Empty;
        ToolTip.SetTip(_previousTags, _previousTags.Text);
        TagCoverage coverage = visible && _tagController is { } controller && CanCopyFocusTags(controller)
            ? controller.Session.Coverage() : TagCoverage.Empty;
        _copyPreviousTags.IsEnabled = coverage.Total == 1
            && offer.Any(tag => coverage.StateOf(tag.Id) != TagToggleState.All);
    }

    private void RequestCopyPreviousFocusTags() =>
        OpenActions.Start(CopyPreviousFocusTagsAsync, "gallery.tagging.copy-previous");

    private async Task CopyPreviousFocusTagsAsync()
    {
        if (_tagController is not { } controller || _taggingSurface is not { } surface
            || _focusTagSource is not { } source || !TaggingActionsAvailable || _writingTagsFor != null) return;
        // A notification from the preceding manual edit can still be refreshing this target.
        CancellationToken writeToken = controller.WriteToken;
        if (_detailsPending && !await WaitForTagTargetAsync()) return;
        if (writeToken.IsCancellationRequested || !ReferenceEquals(surface, _taggingSurface)
            || !ReferenceEquals(source, _focusTagSource) || !CanCopyFocusTags(controller)) return;
        IReadOnlyList<PrivateTagDefinition> offer = PreviousFocusTags();
        if (offer.Count == 0) return;
        TagCoverage coverage = controller.Session.Coverage();
        if (coverage.Total != 1 || !offer.Any(tag => coverage.StateOf(tag.Id) != TagToggleState.All)) return;

        GalleryEntryKey entry = controller.Entry.EntryKey;
        bool returnFocus = _copyPreviousTags.IsKeyboardFocusWithin;
        await HoldTagTargetAsync(async () =>
        {
            controller.Session.Target.Reload();
            await controller.Session.ApplyFocusTagsAsync(offer, writeToken);
        });
        if (writeToken.IsCancellationRequested || !ReferenceEquals(surface, _taggingSurface)
            || !ReferenceEquals(controller, _tagController) || _entry?.EntryKey != entry
            || AllowsMedia?.Invoke(controller.Entry) == false) return;
        if (returnFocus) surface.FocusField();
        RefreshFocusTagTransfer();
    }

    // One action can write several tags (copied tags, the stamp). Its own notifications must not replace the target in between:
    // the rest would stay unwritten and the action would count as unfinished. The refresh runs once, after the action.
    private async Task HoldTagTargetAsync(Func<Task> write)
    {
        if (_writingTagsFor != null || _entry is not { } entry) { await write(); return; }
        _writingTagsFor = entry;
        try { await write(); }
        finally
        {
            bool refresh = _refreshAfterTagWrite && ReferenceEquals(entry, _entry);
            _writingTagsFor = null;
            _refreshAfterTagWrite = false;
            if (refresh) RefreshMediaDetails();
        }
    }

    private void ApplyFocusTagTransferLabels()
    {
        string label = Texts.T("tagging.focus.copyPrevious");
        string help = Texts.T("tagging.focus.copyPreviousHelp");
        CommandBindings.ApplyLabeled(_copyPreviousTags, QuickTagCommands.CopyPrevious, label,
            tip => tip + "\n" + help, keyContext: "gallery");
        AutomationProperties.SetAcceleratorKey(_copyPreviousTags,
            CommandCatalog.ShortcutTooltipDisplay(QuickTagCommands.CopyPrevious, "gallery") ?? string.Empty);
    }
}
