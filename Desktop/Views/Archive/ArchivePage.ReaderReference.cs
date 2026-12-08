using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private const double ReaderReferenceWideWidth = 760;
    private (ResourceId Thread, string Post)? _readerReference;
    private CapturedPost? _readerReferencePost;
    private string? _readerReferenceLanguage;
    private bool _showCompactReaderReference;
    private DeferredLayoutUpdate? _readerReferenceLayoutUpdate;

    private void AddReaderReferenceMenuItem(ContextMenuBuilder menu, ResourceId thread, ArchivePostRow row)
    {
        if (row.IsStub || row.IsDeleted) return;

        var target = (Thread: thread, Post: row.Id);
        bool pinned = _readerReference == target;
        bool CanPin() => CanUsePostBody(thread, row);
        menu.Section().Item("post.pin-reference", Texts.T(pinned ? "reader.reference.unpin" : "reader.reference.pin"), () =>
        {
            if (!CanPin()) return;
            if (_readerReference == target)
            {
                ClearReaderReference();
                return;
            }
            _readerReference = target;
            _readerReferencePost = null;
            ReaderReferenceScroll.Offset = default;
            ValidateReaderReference();
        }, available: CanPin(), availableWhen: CanPin, icon: pinned ? "x" : "columns");
    }

    private void ValidateReaderReference()
    {
        if (_readerReference is not { } target) return;
        // The ordinary reload temporarily removes the view before installing its replacement.
        if (_thread == null && _busy && _selectedThread == target.Thread) return;
        if (_thread is not { } current || current.Summary.Id != target.Thread)
        {
            ClearReaderReference();
            return;
        }

        int index = current.FindPostIndex(target.Post);
        if (index < 0 || current.Posts[index].IsDeleted)
        {
            ClearReaderReference();
            return;
        }
        if (_postFilter.IsActive(target.Thread) && !_revealedPosts.Contains(target.Post))
        {
            ReaderPostVerdict? verdict = _postFilter.VerdictOf(current, target.Post);
            if (verdict == null)
            {
                HideReaderReferenceContent();
                return;
            }
            if (verdict.Value.Visibility != ReaderPostVisibility.Shown)
            {
                ClearReaderReference();
                return;
            }
        }
        CapturedPost post = current.Posts[index];
        ReaderReferenceTitle.Text = Texts.T("reader.reference.title", PostMenuText.Number(post.PostId));
        bool changedPost = !ReferenceEquals(_readerReferencePost, post);
        if (changedPost || _readerReferenceLanguage != Texts.Language)
        {
            _readerReferencePost = post;
            _readerReferenceLanguage = Texts.Language;
            var (text, marks) = ArchiveText.PlainTextWithMarks(post.Html);
            ArchiveQuoteRow[] quotes = ArchiveQuoteParser.Parse(current.Summary.Id, current.Summary.Url, post, text)
                .Select(quote => new ArchiveQuoteRow(quote) { IsDead = ArchiveQuoteRow.IsUnavailable(current, quote) }).ToArray();
            if (text.Length > ReaderBodyFormatting.DisplayTextLimit)
                text = text[..ReaderBodyFormatting.DisplayTextLimit] + "\n\n" + Texts.T("archive.displayLimit");
            ReaderReferenceSubject.Text = post.Subject;
            ReaderReferenceSubject.IsVisible = !string.IsNullOrWhiteSpace(post.Subject);
            if (changedPost) ReaderReferenceBody.SpoilersRevealed = false;
            ReaderReferenceBody.Document = ReaderBodyFormatting.Format(text, quotes, marks, " " + Texts.T("reader.quoteNotCaptured"));
            ReaderReferenceEmpty.IsVisible = string.IsNullOrWhiteSpace(text) && !ReaderReferenceSubject.IsVisible;
        }
        LayoutReaderReference();
    }

    private void ClearReaderReference()
    {
        if (_readerReference == null) return;
        _readerReference = null;
        _showCompactReaderReference = false;
        HideReaderReferenceContent();
    }

    private void HideReaderReferenceContent()
    {
        object? focused = TopLevel.GetTopLevel(ReaderReferenceLayout)?.FocusManager?.GetFocusedElement();
        bool restoreFocus = IsReaderReferenceSource(focused);
        _readerReferencePost = null;
        _readerReferenceLanguage = null;
        ReaderReferenceBody.Document = null;
        ReaderReferenceSubject.Text = null;
        LayoutReaderReference();
        if (restoreFocus && !_ended && _thread != null && !IsReaderDialogOpen)
            FocusSelectedPostOrList();
    }

    private void LayoutReaderReference()
    {
        if (ReaderReferencePane is not { } pane) return;
        bool pinned = _readerReferencePost != null;
        bool wide = pinned && ReaderReferenceLayout.Bounds.Width >= ReaderReferenceWideWidth;
        object? focused = TopLevel.GetTopLevel(ReaderReferenceLayout)?.FocusManager?.GetFocusedElement();
        if (wide) _showCompactReaderReference = false;
        else if (pinned && !IsReaderDialogOpen && Grid.GetColumn(pane) == 1
            && IsReaderReferencePaneSource(focused)) _showCompactReaderReference = true;
        bool compact = pinned && !wide && _showCompactReaderReference;
        ReaderReferenceLayout.ColumnDefinitions[1].Width = wide
            ? new GridLength(Math.Clamp(ReaderReferenceLayout.Bounds.Width * 0.34, 260, 400)) : new GridLength(0);
        ReaderReferenceLayout.ColumnSpacing = wide ? WorkspaceMetrics.Space8 : 0;
        Grid.SetColumn(pane, wide ? 1 : 0);
        pane.IsVisible = wide || compact;
        ReaderPostSurface.IsEnabled = !compact;
        ReaderReferenceToggle.IsVisible = pinned && !wide;
        string key = compact ? "reader.reference.thread" : "reader.reference.show";
        ReaderReferenceToggle.Tag = key;
        ReaderReferenceToggle.Content = Texts.T(key);
        if (wide && ReferenceEquals(focused, ReaderReferenceToggle)) ReaderReferenceClose.Focus();
    }

    private bool IsReaderReferenceSource(object? source) =>
        ReferenceEquals(source, ReaderReferenceToggle) || IsReaderReferencePaneSource(source);

    private bool IsReaderReferencePaneSource(object? source) => source is Visual visual
        && (ReferenceEquals(visual, ReaderReferencePane) || ReaderReferencePane.IsVisualAncestorOf(visual));

    private void OnReaderReferenceSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            (_readerReferenceLayoutUpdate ??= new(() =>
            {
                if (!_ended) LayoutReaderReference();
            })).Request();
    }

    private void OnReaderReferenceToggle(object? sender, RoutedEventArgs e)
    {
        if (_ended || IsReaderDialogOpen || _readerReferencePost == null) return;
        _showCompactReaderReference = !_showCompactReaderReference;
        LayoutReaderReference();
    }

    private bool TryDismissCompactReaderReference(object? source)
    {
        if (_ended || !_showCompactReaderReference || !IsReaderReferenceSource(source)) return false;
        _showCompactReaderReference = false;
        LayoutReaderReference();
        ReaderReferenceToggle.Focus();
        return true;
    }

    private void OnReaderReferenceClose(object? sender, RoutedEventArgs e) => ClearReaderReference();
}
