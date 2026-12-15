using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

internal sealed class DownloadLinkCollectionWindow : Window, IDisposable
{
    private static readonly ShortcutGesture ReviewGesture = ShortcutGesture.Parse("Primary+Enter");
    private readonly DownloadLinkCollection _collection = new();
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<DownloadLinkResolution?[]>> _classify;
    private readonly Func<Task<string?>> _readClipboard;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TextBox _draft = new() { AcceptsReturn = true, MinHeight = 66, MaxHeight = 120, TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _list = new();
    private readonly CheckBox _group = new();
    private readonly Button _review = new();
    private readonly Button _paste = new();
    private readonly Button _submit = new() { Classes = { "primary" } };
    private readonly Button _cancel = new();
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new();
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("DownloadsLinkCollectionEmpty", string.Empty,
        sentenceName: "DownloadsLinkCollectionEmptyText");
#pragma warning disable CA2213 // CollectAsync owns this source in a using; the window borrows it for cancellation.
    private CancellationTokenSource? _reviewRun;
#pragma warning restore CA2213
    private bool _closed, _disposed;
    private string? _errorKey;
    private object? _errorArgument;
    private IDataTransfer? _dragTransfer;
    private DroppedContent? _dragContent;

    internal DownloadLinkCollectionWindow(string? draft,
        Func<IReadOnlyList<string>, CancellationToken, Task<DownloadLinkResolution?[]>> classify,
        Func<Task<string?>> readClipboard)
    {
        _classify = classify;
        _readClipboard = readClipboard;
        _draft.Text = draft;
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        AutomationProperties.SetAutomationId(this, "DownloadsLinkCollection");
        AutomationProperties.SetAutomationId(_draft, "DownloadsLinkCollectionDraft");
        AutomationProperties.SetAutomationId(_list, "DownloadsLinkCollectionRows");
        AutomationProperties.SetAutomationId(_review, "DownloadsLinkCollectionReview");
        AutomationProperties.SetAutomationId(_paste, "DownloadsLinkCollectionClipboard");
        AutomationProperties.SetAutomationId(_submit, "DownloadsLinkCollectionSubmit");
        AutomationProperties.SetAutomationId(_cancel, "DownloadsLinkCollectionCancel");
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
        ToolTip.SetShowOnDisabled(_review, true);
        ToolTip.SetShowOnDisabled(_submit, true);
        _list.ItemTemplate = new FuncDataTemplate<DownloadLinkReviewRow>((row, _) => row == null ? null : PresentRow(row));
        // The draft and its toolbar are one compact section in the first row of a filling body: the ~220 dip of a fixed
        // header used to squeeze the result list.
        var input = DialogSections.Section(null, new StackPanel
        {
            Spacing = 8,
            Children = { _draft, new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _review, _paste, _group } } }
        });
        _empty.IsHitTestVisible = false;
        var listArea = new Grid { Children = { _list, _empty } };
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8 };
        body.Children.Add(input);
        Grid.SetRow(listArea, 1);
        body.Children.Add(listArea);
        DialogWindow.Frame(this, DialogFrame.Build(DialogSections.Subtitle(_hint), DialogFrame.Body(body),
            DialogFooter.Build(_submit, [_cancel], _summary, statusAbove: true), DialogFrame.ErrorStrip(_error), fillBody: true), modal: true);
        DialogEscape.Attach(this, tryCancelLocal: CancelReview);
        DragDrop.SetAllowDrop(_list, true);
        DragDrop.AddDragOverHandler(_list, OnDragOver);
        DragDrop.AddDropHandler(_list, OnDrop);
        DragDrop.AddDragLeaveHandler(_list, (_, _) => EndDrag());
        _draft.TextChanged += (_, _) => RefreshActions();
        _draft.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!IsReviewShortcut(e) || TextComposition.IsComposing(e.Source)) return;
            // TextChanged may still be queued after a paste. Resolve availability from the
            // current draft instead of trusting a possibly stale disabled button.
            RefreshActions();
            e.Handled = true;
            if (_review.IsEnabled && _reviewRun == null)
                OpenActions.Start(() => CollectAsync(() => Task.FromResult(_draft.Text), DownloadLinkOrigin.Editor),
                    "downloads.collectLinks.review");
        }, RoutingStrategies.Tunnel);
        _group.IsCheckedChanged += (_, _) => RefreshRows();
        _review.Click += async (_, _) => await CollectAsync(() => Task.FromResult(_draft.Text), DownloadLinkOrigin.Editor);
        _paste.Click += async (_, _) => await CollectAsync(_readClipboard, DownloadLinkOrigin.Clipboard);
        _cancel.Click += (_, _) => { if (!CancelReview()) Close(); };
        _submit.Click += (_, _) =>
        {
            if (_reviewRun != null || !string.IsNullOrWhiteSpace(_draft.Text)) return;
            string[] selected = _collection.SelectedEntries();
            if (selected.Length > 0) Close(selected);
        };
        Opened += async (_, _) =>
        {
            _draft.Focus();
            if (!string.IsNullOrWhiteSpace(_draft.Text))
                await CollectAsync(() => Task.FromResult(_draft.Text), DownloadLinkOrigin.Editor);
        };
        Closed += (_, _) =>
        {
            _closed = true;
            if (!_disposed) _lifetime.Cancel();
            EndDrag();
        };
        Texts.Changed += OnLanguageChanged;
        Localize();
    }

    private bool CancelReview()
    {
        if (_reviewRun is not { } run) return false;
        if (!run.IsCancellationRequested)
        {
            run.Cancel();
            if (!_closed) RefreshActions();
        }
        return true;
    }

    private async Task CollectAsync(Func<Task<string?>> read, DownloadLinkOrigin origin)
    {
        if (_reviewRun != null || _closed) return;
        using var run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = run.Token;
        _reviewRun = run;
        SetError(null);
        RefreshActions();
        bool readingClipboard = origin == DownloadLinkOrigin.Clipboard;
        try
        {
            string? text = await WaitForReadAsync(read(), token);
            token.ThrowIfCancellationRequested();
            readingClipboard = false;
            if (string.IsNullOrWhiteSpace(text))
            {
                if (origin == DownloadLinkOrigin.Clipboard) SetError("clipboard.empty");
                return;
            }
            await _collection.CollectAsync(text, origin, _classify, token);
            if (_closed) return;
            if (origin == DownloadLinkOrigin.Editor && _draft.Text == text) _draft.Text = string.Empty;
            RefreshRows();
        }
        catch (Exception error)
        {
            if (!_closed && !token.IsCancellationRequested)
            {
                if (readingClipboard) SetError("clipboard.readFailed");
                else SetError("downloads.collectLinks.failed", error.Message);
            }
        }
        finally
        {
            _reviewRun = null;
            if (!_closed) RefreshActions();
        }
    }

    private static async Task<string?> WaitForReadAsync(Task<string?> read, CancellationToken token)
    {
        try { return await read.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The native clipboard read cannot be canceled; observe any late fault without holding the dialog open.
            _ = read.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (_reviewRun == null && !ReferenceEquals(_dragTransfer, e.DataTransfer))
        {
            _dragTransfer = e.DataTransfer;
            try { _dragContent = DroppedLinks.Read(e.DataTransfer); }
            catch (Exception) { _dragContent = null; }
        }
        e.DragEffects = _reviewRun == null && _dragContent?.Kind == DroppedContentKind.Links
            ? DroppedLinks.AcceptedEffect(e.DragEffects) : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        // Read while the platform still owns the transfer.
        OnDragOver(sender, e);
        string? text = _dragContent?.Text;
        EndDrag();
        if (e.DragEffects != DragDropEffects.None && text != null)
            OpenActions.Start(() => CollectAsync(() => Task.FromResult<string?>(text), DownloadLinkOrigin.Drop), "downloads.collectLinks.drop");
    }

    private void EndDrag()
    {
        _dragTransfer = null;
        _dragContent = null;
    }

    private Control PresentRow(DownloadLinkReviewRow row)
    {
        string origin = Texts.T(row.Origin switch
        {
            DownloadLinkOrigin.Clipboard => "clipboard.title",
            DownloadLinkOrigin.Drop => "downloads.collectLinks.drop",
            _ => "downloads.collectLinks.editor"
        });
        string location = Texts.T("downloads.collectLinks.line", row.Number, origin, row.Line);
        string? status = row.State switch
        {
            DownloadLinkState.Invalid => Texts.T("downloads.collectLinks.invalid"),
            DownloadLinkState.Unsupported => Texts.T("downloads.collectLinks.unsupported"),
            DownloadLinkState.Duplicate => Texts.T("downloads.collectLinks.duplicate", row.FirstOccurrence),
            DownloadLinkState.SourceDisabled => Texts.T("downloads.collectLinks.disabledSource"),
            DownloadLinkState.AlreadyWatching => Texts.T("admission.alreadyPresent"),
            DownloadLinkState.ArchiveOncePending => Texts.T("admission.archiveOncePending"),
            _ => null
        };
        DownloadLinkTarget? target = row.Target;
        string? destination = target == null ? null : target.Source + (target.Board == null ? string.Empty : $" /{target.Board}/");
        var address = new SelectableTextBlock { Text = row.Entry, TextWrapping = TextWrapping.Wrap };
        var rowBody = new StackPanel { Spacing = 4, Children = { address } };
        if (target?.Title is { Length: > 0 } title) rowBody.Children.Add(Wrap(title));
        rowBody.Children.Add(Wrap(string.Join(" · ", new[] { location, status, destination }.Where(value => value != null))));

        if (row.State != DownloadLinkState.Ready) return rowBody;
        var choose = new CheckBox { IsChecked = row.Selected, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(choose, row.Entry);
        AutomationProperties.SetHelpText(choose, location);
        choose.IsCheckedChanged += (_, _) =>
        {
            row.Selected = choose.IsChecked == true;
            RefreshActions();
        };
        var controls = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8,
            Children = { choose, rowBody } };
        Grid.SetColumn(rowBody, 1);
        return controls;
    }

    private static TextBlock Wrap(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    internal static bool IsReviewShortcut(KeyEventArgs e, ShortcutPlatform? platform = null)
    {
        KeyModifiers primary = (platform ?? EffectiveShortcutBindings.CurrentPlatform) == ShortcutPlatform.MacOS
            ? KeyModifiers.Meta : KeyModifiers.Control;
        return !e.Handled && e.Key is Key.Enter or Key.Return && e.KeyModifiers == primary;
    }

    internal static string ReviewShortcutDisplay(ShortcutPlatform? platform = null) =>
        ReviewGesture.Display(platform ?? EffectiveShortcutBindings.CurrentPlatform);

    private void RefreshRows()
    {
        IEnumerable<DownloadLinkReviewRow> rows = _collection.Rows;
        if (_group.IsChecked == true)
            rows = rows.GroupBy(row => (row.Target?.Source, row.Target?.Board)).SelectMany(group => group);
        DownloadLinkReviewRow[] items = rows.ToArray();
        _list.ItemsSource = items;
        _empty.IsVisible = items.Length == 0;
    }

    private void RefreshActions()
    {
        bool hasDraft = !string.IsNullOrWhiteSpace(_draft.Text);
        int selected = _collection.Rows.Count(row => row.Selected);
        bool busy = _reviewRun != null;
        bool stopping = _reviewRun?.IsCancellationRequested == true;
        _draft.IsReadOnly = busy;
        _review.IsEnabled = !busy && hasDraft;
        _paste.IsEnabled = !busy;
        _submit.IsEnabled = !busy && !hasDraft && selected != 0;
        string? submitTip = _submit.IsEnabled ? null
            : busy ? Texts.T(stopping ? "downloads.collectLinks.stopping" : "downloads.collectLinks.checking")
            : Texts.T("downloads.collectLinks.hint");
        ToolTip.SetTip(_submit, submitTip);
        AutomationProperties.SetHelpText(_submit, submitTip ?? string.Empty);
        _cancel.Content = Texts.T(busy ? "downloads.collectLinks.stop" : "action.cancel");
        _cancel.IsEnabled = !stopping;
        _summary.Text = busy ? Texts.T(stopping ? "downloads.collectLinks.stopping" : "downloads.collectLinks.checking")
            : Texts.T("downloads.collectLinks.count", selected, _collection.Rows.Count);
    }

    private void SetError(string? key, object? argument = null)
    {
        _errorKey = key;
        _errorArgument = argument;
        _error.Text = key == null ? null : argument == null ? Texts.T(key) : Texts.T(key, argument);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed) Localize();
    });

    private void Localize()
    {
        Title = Texts.T("downloads.collectLinks.menu");
        string hint = Texts.T("downloads.collectLinks.hint");
        _hint.Text = hint;
        _empty.Show(hint);
        _group.Content = Texts.T("downloads.collectLinks.group");
        string reviewLabel = Texts.T("downloads.collectLinks.review");
        string reviewTip = reviewLabel + " · " + ReviewShortcutDisplay();
        _review.Content = reviewLabel;
        ToolTip.SetTip(_review, reviewTip);
        AutomationProperties.SetHelpText(_review, reviewTip);
        IconButtons.WithText(_review, CommandCatalog.Get("input.focus-url").Icon);
        _paste.Content = Texts.T("downloads.collectLinks.clipboard");
        IconButtons.WithText(_paste, CommandCatalog.Get("watch.import-clipboard").Icon);
        _submit.Content = Texts.T("downloads.collectLinks.submit");
        AutomationProperties.SetName(_draft, Texts.T("downloads.collectLinks.editor"));
        AutomationProperties.SetName(_list, Title);
        SetError(_errorKey, _errorArgument);
        RefreshRows();
        RefreshActions();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Texts.Changed -= OnLanguageChanged;
        _lifetime.Dispose();
    }
}
