using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    // One editor travels with the reader pane. Keep drafts in memory for the lifetime of this page.
    private readonly Dictionary<ResourceId, string> _replyDrafts = new();
    private ResourceId? _replyDraftThread;
    private int _replyDraftRevision;
    private bool _replyDraftCopying;

    private void SwitchReplyDraftThread(ResourceId? thread)
    {
        if (_replyDraftThread == thread) return;
        if (_replyDraftThread is { } previous)
        {
            if (ReaderReplyDraftText.Text is { Length: > 0 } text) _replyDrafts[previous] = text;
            else _replyDrafts.Remove(previous);
        }
        _replyDraftThread = thread;
        HideReplyDraft();
        // Undo is local to the current thread, just like the editor contents.
        ReaderReplyDraftText.IsUndoEnabled = false;
        ReaderReplyDraftText.Text = thread != null && _replyDrafts.Remove(thread, out string? draft) ? draft : string.Empty;
        ReaderReplyDraftText.CaretIndex = ReaderReplyDraftText.Text?.Length ?? 0;
        ReaderReplyDraftText.IsUndoEnabled = true;
    }

    private void ClearReplyDrafts()
    {
        _replyDrafts.Clear();
        _replyDraftThread = null;
        HideReplyDraft();
        ReaderReplyDraftText.IsUndoEnabled = false;
        ReaderReplyDraftText.Text = string.Empty;
    }

    private bool CanOpenReplyDraft(ResourceId thread) => !_ended && !_busy && !IsReaderDialogOpen
        && _thread?.Summary.Id == thread && _replyDraftThread == thread;

    private void AddReplyDraftMenuItems(ContextMenuBuilder menu, ResourceId thread, ArchivePostRow row, string? selection)
    {
        bool CanOpen() => CanOpenReplyDraft(thread);
        bool CanQuote() => CanOpen() && _thread!.FindPostIndex(row.Id) >= 0;

        menu.Section()
            .Item("post.quote-in-draft", Texts.T("reader.replyDraft.quote"), () =>
            {
                if (!CanQuote()) return;
                TextBox editor = ReaderReplyDraftText;
                string draft = editor.Text ?? string.Empty;
                editor.CaretIndex = draft.Length;
                editor.ClearSelection();
                editor.SelectedText = ReplyQuoteSuffix(draft, row.QuoteReference,
                    string.IsNullOrEmpty(selection) ? PostMenuText.Text(row) : selection);
                editor.CaretIndex = editor.Text?.Length ?? 0;
                ReaderReplyDraftPanel.IsVisible = true;
            }, available: CanQuote(), availableWhen: CanQuote, icon: "message-square")
            .Item("post.open-reply-draft", Texts.T("reader.replyDraft.open"), () =>
            {
                if (!CanOpen()) return;
                ReaderReplyDraftPanel.IsVisible = true;
                int revision = _replyDraftRevision;
                // The menu restores its origin on close. Focus the editor after that handoff.
                Dispatcher.UIThread.Post(() =>
                {
                    if (revision == _replyDraftRevision && CanOpen() && ReaderReplyDraftPanel.IsEffectivelyVisible)
                        ReaderReplyDraftText.Focus();
                }, DispatcherPriority.Loaded);
            }, available: CanOpen(), availableWhen: CanOpen, icon: "edit-2");
    }

    private static string ReplyQuoteSuffix(string draft, string reference, string text)
    {
        string separator = draft.Length == 0 || draft.EndsWith("\n\n", StringComparison.Ordinal)
            || draft.EndsWith("\n\r\n", StringComparison.Ordinal) ? string.Empty
            : draft.EndsWith('\n') ? "\n" : "\n\n";
        string quote = string.IsNullOrWhiteSpace(text) ? string.Empty
            : "\n" + string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Select(line => line.Length == 0 ? ">" : "> " + line));
        return separator + reference + quote + "\n\n";
    }

    private void OnReplyDraftTextChanging(object? sender, TextChangingEventArgs e)
    {
        if (ReaderReplyDraftStatus is not { } status || ReaderReplyDraftCopy is not { } copy || sender is not TextBox editor) return;
        status.IsVisible = false;
        copy.IsEnabled = !_replyDraftCopying && !string.IsNullOrWhiteSpace(editor.Text);
    }

    private async void OnCopyReplyDraft(object? sender, RoutedEventArgs e)
    {
        if (_replyDraftCopying || _replyDraftThread is not { } thread || !CanOpenReplyDraft(thread) || !ReaderReplyDraftPanel.IsVisible
            || ReaderReplyDraftText.Text is not { } text || string.IsNullOrWhiteSpace(text)) return;
        e.Handled = true;
        int revision = _replyDraftRevision;
        _replyDraftCopying = true;
        ReaderReplyDraftCopy.IsEnabled = false;
        ReaderReplyDraftStatus.IsVisible = false;
        try
        {
            bool copied = await TryCopyPostTextAsync(text);
            if (_ended || revision != _replyDraftRevision || ReaderReplyDraftText.Text != text) return;
            string key = copied ? "reader.replyDraft.copied" : "post.copy.failed";
            ReaderReplyDraftStatus.Tag = key;
            ReaderReplyDraftStatus.Text = Texts.T(key);
            ReaderReplyDraftStatus.Classes.Set("workspace-error", !copied);
            ReaderReplyDraftStatus.IsVisible = true;
        }
        finally
        {
            _replyDraftCopying = false;
            if (!_ended) ReaderReplyDraftCopy.IsEnabled = !string.IsNullOrWhiteSpace(ReaderReplyDraftText.Text);
        }
    }

    private void HideReplyDraft()
    {
        ++_replyDraftRevision;
        ReaderReplyDraftPanel.IsVisible = false;
        ReaderReplyDraftStatus.IsVisible = false;
    }

    private void OnHideReplyDraft(object? sender, RoutedEventArgs e) => TryDismissReplyDraft(sender);

    internal bool IsReplyDraftSource(object? source) => source is Visual visual
        && (ReferenceEquals(visual, ReaderReplyDraftPanel) || ReaderReplyDraftPanel.IsVisualAncestorOf(visual));

    private bool TryDismissReplyDraft(object? source)
    {
        if (_ended || !ReaderReplyDraftPanel.IsVisible || !IsReplyDraftSource(source)) return false;
        HideReplyDraft();
        FocusSelectedPostOrList();
        return true;
    }
}
