using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.Desktop.Controls;

internal sealed class PostBookmarkPopover : Border, IDisposable
{
    private enum Question { Discard, Remove }

    private readonly DesktopSessionHost _owner;
    private readonly PostBookmarkKey _key;
    private readonly Control _anchor;
    private readonly Control? _returnFocus;
    private readonly NavigationMethod _openMethod;
    private readonly Flyout _flyout;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TextBlock _title = new()
    {
        Classes = { "workspace-panel-title" }, FontWeight = FontWeight.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly PanelCloseButton _close = new("PostBookmarkClose") { TabIndex = 99 };
    private readonly TextBlock _counter = new() { Name = "PostBookmarkCount", Classes = { "workspace-meta" }, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _status = new() { Name = "PostBookmarkStatus", TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
    private readonly ScrollViewer _statusHost;
    private readonly Button _retry = new() { Name = "PostBookmarkRetry" };
    private readonly Button _save = new() { Name = "PostBookmarkSave", Classes = { "primary" } };
    private readonly Button _remove = new() { Name = "PostBookmarkRemove" };
    private readonly Button _keep = new() { Name = "PostBookmarkKeepEditing" };
    private readonly Button _accept = new() { Name = "PostBookmarkConfirm", Classes = { "danger" } };
    private readonly TextBlock _questionText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _editor;
    private readonly StackPanel _questionPanel;

    private long? _revision;
    private string _original = "";
    private string? _statusKey;
    private string? _errorDetail;
    private bool _exists, _orphanDraft, _loading, _writing, _closed, _committed;
    private Question _question;
    private TaskCompletionSource<bool>? _answer;
    private KeyEventArgs? _compositionKey;

    internal PostBookmarkPopover(DesktopSessionHost owner, PostBookmarkKey key, Control anchor, Control? returnFocus)
    {
        _owner = owner;
        _key = key;
        _anchor = anchor;
        _returnFocus = returnFocus;
        _openMethod = WorkspaceFocusInput.ForTransfer(returnFocus ?? anchor);

        Grid header = new() { ColumnDefinitions = new ColumnDefinitions("*,24,Auto"), Children = { _title, _close } };
        Grid.SetColumn(_close, 2);
        _statusHost = new ScrollViewer
        {
            Content = _status, MaxHeight = 88, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_questionText, AutomationLiveSetting.Assertive);
        _editor = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            Children = { Note, _counter, _statusHost, Actions(_save, _remove, _retry) }
        };
        _questionPanel = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            Children = { _questionText, Actions(_accept, _keep) }
        };
        Name = "PostBookmarkFrame";
        Padding = new Thickness(12);
        Child = new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { header, _editor, _questionPanel } };
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Tab && !ReferenceEquals(e, _compositionKey)) e.Handled = true;
        }, RoutingStrategies.Bubble);
        Note.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) Refresh(); };
        _save.Click += (_, _) => OpenActions.Start(SaveAsync, "bookmarks.popover.save");
        _retry.Click += (_, _) => OpenActions.Start(ReloadAsync, "bookmarks.popover.reload");
        _remove.Click += (_, _) => OpenActions.Start(RemoveAsync, "bookmarks.popover.remove");
        _keep.Click += (_, _) => Answer(false);
        _accept.Click += (_, _) => Answer(true);
        _close.Click += (_, _) => OpenActions.Start(RequestCloseAsync, "bookmarks.popover.close");

        _flyout = QuickTagPopover.CreateFlyout(e => ReferenceEquals(e, _compositionKey));
        _flyout.Popup.ShouldUseOverlayLayer = true;
        _flyout.Content = this;
        _flyout.Closing += (_, e) =>
        {
            if (_closed || (!_writing && _answer == null && !Dirty)) return;
            e.Cancel = true;
            if (_answer == null) OpenActions.Start(RequestCloseAsync, "bookmarks.popover.close");
        };
        _flyout.Closed += (_, _) => Dispose();
        _anchor.DetachedFromVisualTree += OnAnchorDetached;
        Texts.Changed += OnLanguageChanged;
        Localize();
        Refresh();
    }

    protected override Type StyleKeyOverride => typeof(Border);
    internal Flyout Flyout => _flyout;
    internal TextBox Note { get; } = new()
    {
        Name = "PostBookmarkNote", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalContentAlignment = VerticalAlignment.Top, MinHeight = 64, MaxHeight = 168, NewLine = "\n"
    };
    internal Task<bool> Result => _result.Task;
    internal event Action? Closed;

    private string Draft => (Note.Text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    private bool Dirty => Draft != _original;
    private bool NeedsReload => _statusKey is "bookmarks.failed" or "bookmarks.conflict";
    private bool CanWrite => !_closed && !_loading && !_writing && _answer == null && _revision.HasValue && !_orphanDraft && !NeedsReload;
    private static bool ValidNote(string draft)
    {
        try { PostBookmarkStore.NormalizeNote(draft); return true; }
        catch (ArgumentException) { return false; }
    }

    private static WrapPanel Actions(Button primary, params Button[] secondary)
    {
        WrapPanel panel = new()
        {
            HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space4
        };
        foreach (Control control in DialogFooter.Order(primary, secondary)) panel.Children.Add(control);
        return panel;
    }

    internal async Task ShowAsync()
    {
        if (_closed || _flyout.IsOpen) return;
        Width = QuickTagPopover.WidthFor(TopLevel.GetTopLevel(_anchor)?.ClientSize.Width ?? 0);
        ScrollViewer.SetVerticalScrollBarVisibility(Note, ScrollBarVisibility.Auto);
        _flyout.ShowAt(_anchor);
        if (!_flyout.IsOpen) { Dispose(); return; }
        FocusEditor();
        await ReloadAsync();
    }

    internal static bool OwnsKeySource(object? source) =>
        source is Visual visual && visual.GetSelfAndVisualAncestors().Any(ancestor => ancestor is PostBookmarkPopover);

    internal void FocusEditor()
    {
        if (!_flyout.IsOpen || _closed) return;
        if (_answer != null) _keep.Focus(_openMethod);
        else if (Note.IsEnabled) Note.Focus(_openMethod);
        else if (_retry.IsVisible && _retry.IsEnabled) _retry.Focus(_openMethod);
        else _close.Focus(_openMethod);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (TextComposition.IsComposing(e.Source))
        {
            _compositionKey = e;
            return;
        }
        _compositionKey = null;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            OpenActions.Start(RequestCloseAsync, "bookmarks.popover.close");
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Shift
            && _answer == null && Note.IsKeyboardFocusWithin && !Note.IsReadOnly)
        {
            e.Handled = true;
            Note.SelectedText = Note.NewLine;
        }
        else if (e.Key == Key.Enter && _answer == null
            && (e.KeyModifiers == KeyModifiers.Control
                || (e.KeyModifiers == KeyModifiers.Meta && ShortcutService.Current.Platform == ShortcutPlatform.MacOS)
                || (e.KeyModifiers == KeyModifiers.None && Note.IsKeyboardFocusWithin)))
        {
            e.Handled = true;
            OpenActions.Start(SaveAsync, "bookmarks.popover.save");
        }
    }

    private async Task ReloadAsync()
    {
        if (_closed || _loading || _writing || _answer != null) return;
        bool retain = Dirty;
        _loading = true;
        try
        {
            SetStatus(null);
            PostBookmarkSnapshot snapshot = await _owner.ReadPostBookmarksAsync(_lifetime.Token);
            if (_closed) return;
            PostBookmark? entry = snapshot.Bookmarks.FirstOrDefault(bookmark => bookmark.Key == _key);
            _orphanDraft = (_exists || _orphanDraft) && entry == null;
            _revision = snapshot.Revision;
            _exists = entry != null;
            _original = entry?.Note ?? "";
            if (!retain) Note.Text = _original;
            SetStatus(_orphanDraft ? "bookmarks.removedDraft" : null);
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) SetStatus("bookmarks.failed", error.Message);
        }
        finally
        {
            _loading = false;
            if (!_closed)
            {
                Refresh();
                if (_close.IsFocused || !IsKeyboardFocusWithin) FocusEditor();
            }
        }
    }

    private Task SaveAsync()
    {
        string draft = Draft;
        return CanWrite && ValidNote(draft)
            ? WriteAsync(token => _owner.SavePostBookmarkAsync(_key, draft, _revision!.Value, _exists, token))
            : Task.CompletedTask;
    }

    private async Task RemoveAsync()
    {
        if (CanWrite && _exists && await AskAsync(Question.Remove) && CanWrite)
            await WriteAsync(token => _owner.RemovePostBookmarkAsync(_key, _revision!.Value, token));
    }

    private async Task WriteAsync(Func<CancellationToken, Task<PostBookmarkSnapshot>> write)
    {
        _writing = true;
        try
        {
            Refresh();
            await write(_lifetime.Token);
            _committed = true;
            Dispose();
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { }
        catch (PostBookmarkConflictException)
        {
            if (!_closed) SetStatus("bookmarks.conflict");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) SetStatus("bookmarks.failed", error.Message);
        }
        finally
        {
            _writing = false;
            if (!_closed) { Refresh(); FocusEditor(); }
        }
    }

    private void SetStatus(string? key, string? detail = null)
    {
        _statusKey = key;
        _errorDetail = detail;
        Refresh();
    }

    private void Refresh()
    {
        string draft = Draft;
        int count = draft.EnumerateRunes().Count();
        bool overflow = count > PostBookmarkStore.MaximumNoteCodepoints;
        bool valid = !overflow && ValidNote(draft);
        _counter.Text = Texts.T("bookmarks.flyout.count", count, PostBookmarkStore.MaximumNoteCodepoints);
        _counter.Classes.Set("workspace-error", overflow);
        string? status = _statusKey ?? (!valid && !overflow ? "bookmarks.invalidNote" : _loading ? "bookmarks.flyout.loading" : null);
        _status.Text = status == null ? "" : _errorDetail == null ? Texts.T(status) : Texts.T(status, _errorDetail);
        _statusHost.IsVisible = status != null;
        _save.IsEnabled = CanWrite && valid;
        _remove.IsVisible = _exists;
        _remove.IsEnabled = CanWrite;
        _retry.IsVisible = NeedsReload;
        _retry.IsEnabled = !_loading && !_writing;
        _close.IsEnabled = !_writing;
        Note.IsEnabled = !_loading && !_writing && _revision.HasValue;
        _editor.IsVisible = _answer == null;
        _questionPanel.IsVisible = _answer != null;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e)); return; }
        if (_closed) return;
        Localize();
        Refresh();
    }

    private void Localize()
    {
        _title.Text = Texts.T("bookmarks.flyout.title", Texts.T("reader.postNumber", _key.Post));
        ToolTip.SetTip(_title, _key.ToString());
        _close.LocalizeWithEscape(Texts.T("action.close"));
        Note.PlaceholderText = Texts.T("bookmarks.flyout.note");
        AutomationProperties.SetName(Note, Note.PlaceholderText);
        ShortcutPlatform platform = ShortcutService.Current.Platform;
        string lineBreak = Texts.T("bookmarks.flyout.lineBreak", new ShortcutGesture("Enter", ["Shift"]).Display(platform));
        ToolTip.SetTip(Note, lineBreak);
        AutomationProperties.SetHelpText(Note, lineBreak);
        _save.Content = Texts.T("bookmarks.flyout.save");
        string enter = new ShortcutGesture("Enter", []).Display(platform);
        string primaryEnter = new ShortcutGesture("Enter", ["Primary"]).Display(platform);
        ToolTip.SetTip(_save, _save.Content + " · " + enter + " / " + primaryEnter);
        _remove.Content = Texts.T("action.remove");
        _retry.Content = Texts.T("bookmarks.retry");
        _keep.Content = Texts.T("bookmarks.keepEditing");
        _questionText.Text = Texts.T(_question == Question.Remove ? "bookmarks.flyout.removeConfirm" : "bookmarks.discard");
        _accept.Content = Texts.T(_question == Question.Remove ? "action.remove" : "bookmarks.discardConfirm");
    }

    private Task<bool> AskAsync(Question question)
    {
        _question = question;
        TaskCompletionSource<bool> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = answer;
        Localize();
        Refresh();
        _keep.Focus(_openMethod);
        return answer.Task;
    }

    private void Answer(bool accepted)
    {
        TaskCompletionSource<bool>? answer = _answer;
        _answer = null;
        Refresh();
        FocusEditor();
        answer?.TrySetResult(accepted);
    }

    internal Task<bool> PrepareToCloseAsync()
    {
        if (_closed) return Task.FromResult(true);
        if (_writing || _answer != null) return Task.FromResult(false);
        return Dirty ? AskAsync(Question.Discard) : Task.FromResult(true);
    }

    private async Task RequestCloseAsync()
    {
        if (_answer != null) { Answer(false); return; }
        if (await PrepareToCloseAsync()) Dispose();
    }

    private void OnAnchorDetached(object? sender, VisualTreeAttachmentEventArgs e) => Dispose();

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        Texts.Changed -= OnLanguageChanged;
        _anchor.DetachedFromVisualTree -= OnAnchorDetached;
        _answer?.TrySetResult(false);
        _lifetime.Cancel();
        _lifetime.Dispose();
        _flyout.Hide();
        if (_returnFocus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } origin && TopLevel.GetTopLevel(origin) != null)
            origin.Focus(WorkspaceFocusInput.Current);
        Closed?.Invoke();
        _result.TrySetResult(_committed);
    }
}
