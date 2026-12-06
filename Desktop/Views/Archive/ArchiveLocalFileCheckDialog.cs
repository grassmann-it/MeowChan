using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

internal sealed class ArchiveLocalFileCheckDialog : Window, IDisposable
{
    private const int DefaultIssuesPerPage = 50;
    private readonly ResourceId _scope;
    private readonly Func<IProgress<int>, CancellationToken, Task<ArchiveLocalFileCheckResult>> _check;
    private readonly int _issuesPerPage;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TextBlock _scopeLabel = Label("ArchiveLocalFilesScope");
    private readonly TextBlock _status = Label("ArchiveLocalFilesStatus");
    private readonly ProgressBar _progress = new() { Name = "ArchiveLocalFilesProgress", IsIndeterminate = true };
    private readonly StackPanel _issues = new() { Name = "ArchiveLocalFilesIssues", Spacing = WorkspaceMetrics.Space8, Margin = new Thickness(WorkspaceMetrics.SectionInset, 0, WorkspaceMetrics.SectionInset, WorkspaceMetrics.SectionInset) };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("ArchiveLocalFilesEmpty", string.Empty, sentenceName: "ArchiveLocalFilesEmptyText");
    private readonly TextBlock _range = Label("ArchiveLocalFilesRange");
    private readonly ScrollViewer _issueScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly Button _previous = new() { Name = "ArchiveLocalFilesPrevious" };
    private readonly Button _next = new() { Name = "ArchiveLocalFilesNext" };
    private readonly Button _finish = new() { Name = "ArchiveLocalFilesFinish" };
    private ArchiveLocalFileCheckResult? _result;
    private int _threadsChecked;
    private int _issueOffset;
    private string? _terminalStatus;
    private bool _closed;
    internal Task Drain { get; private set; } = Task.CompletedTask;

    internal ArchiveLocalFileCheckDialog(ResourceId scope,
        Func<IProgress<int>, CancellationToken, Task<ArchiveLocalFileCheckResult>> check,
        int issuesPerPage = DefaultIssuesPerPage)
    {
        _scope = scope;
        _check = check;
        _issuesPerPage = Math.Clamp(issuesPerPage, Config.DialogPageLimitMinimum, Config.DialogPageLimitMaximum);
        Name = "ArchiveLocalFileCheckDialog";
        DialogWindow.Configure(this, DialogSize.M, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_range, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_empty.Sentence!, AutomationLiveSetting.Polite);
        IconButtons.WithText(_previous, "chevron-left");
        IconButtons.WithText(_next, "chevron-right");
        // The scope and the page range are quiet meta lines; the check's status stands at the left of the footer (rule 2.1).
        foreach (TextBlock meta in new[] { _scopeLabel, _range }) { meta.Classes.Add("workspace-meta"); meta.Classes.Add("tnum"); }
        StackPanel header = new() { Spacing = WorkspaceMetrics.Space8, Children = { _scopeLabel, _progress, _range } };
        _issueScroll.Content = _issues;
        _empty.IsVisible = false;
        Grid body = new() { Children = { _issueScroll, _empty } };
        Border footer = DialogFooter.Build(_finish, status: _status, leading: new Control[] { _previous, _next });
        DialogWindow.Frame(this, DialogFrame.Build(header, body, footer, fillBody: true), modal: true);
        DialogEscape.Attach(this);
        _previous.Click += (_, _) => MovePage(forward: false);
        _next.Click += (_, _) => MovePage(forward: true);
        _finish.Click += (_, _) =>
        {
            if (_result != null || _terminalStatus != null) Close();
            else CancelCheck();
        };
        Opened += (_, _) =>
        {
            _finish.Focus();
            Drain = CheckAsync();
        };
        Closed += (_, _) => Dispose();
        Texts.Changed += OnLanguageChanged;
        Refresh();
    }

    private static TextBlock Label(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap };

    private void OnLanguageChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed) Refresh();
    });

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _result = null;
        _issues.Children.Clear();
        Texts.Changed -= OnLanguageChanged;
        if (Drain.IsCompleted) _cancellation.Dispose();
        else _cancellation.Cancel();
    }

    private void CancelCheck()
    {
        _cancellation.Cancel();
        _finish.IsEnabled = false;
        _status.Text = Texts.T("archive.localCheck.canceling");
    }

    private async Task CheckAsync()
    {
        try
        {
            var progress = new Progress<int>(count =>
            {
                if (_closed || _result != null || _terminalStatus != null || _cancellation.IsCancellationRequested) return;
                _threadsChecked = count;
                _status.Text = Texts.T("archive.localCheck.running", count);
            });
            ArchiveLocalFileCheckResult result = await _check(progress, _cancellation.Token);
            if (_closed) return;
            if (_cancellation.IsCancellationRequested) _terminalStatus = "archive.localCheck.canceled";
            else _result = result;
        }
        catch (OperationCanceledException) { _terminalStatus = "archive.localCheck.canceled"; }
        catch (Exception error) when (ArchiveLocalFileCheck.IsReadFailure(error) || error is InvalidOperationException)
        { _terminalStatus = "archive.localCheck.unavailable"; }
        finally
        {
            if (_closed) _cancellation.Dispose();
            else Refresh();
        }
    }

    private void Refresh()
    {
        Title = Texts.T("archive.localCheck.title");
        string source = ScopeToken(_scope.Source), board = ScopeToken(_scope.Board);
        _scopeLabel.Text = _scope.Thread is { } thread
            ? Texts.T("archive.localCheck.thread", source, board, ScopeToken(thread))
            : Texts.T("archive.localCheck.board", source, board);
        bool done = _result != null || _terminalStatus != null;
        _progress.IsVisible = !done;
        _finish.Content = Texts.T(done ? "action.close" : "action.cancel");
        // Close is the way out of a finished check (primary); while it runs, Cancel is a plain action.
        if (done) { if (!_finish.Classes.Contains("primary")) _finish.Classes.Add("primary"); }
        else _finish.Classes.Remove("primary");
        AutomationProperties.SetName(_finish, (string)_finish.Content);
        _finish.IsEnabled = done || !_cancellation.IsCancellationRequested;
        if (_result is not { } result)
        {
            _range.IsVisible = _previous.IsVisible = _next.IsVisible = false;
            _empty.IsVisible = false;
            _issueScroll.IsVisible = true;
            _status.IsVisible = true;
            _status.Text = _terminalStatus is { } terminal ? Texts.T(terminal)
                : _cancellation.IsCancellationRequested ? Texts.T("archive.localCheck.canceling")
                : Texts.T("archive.localCheck.running", _threadsChecked);
            return;
        }

        long problemCount = result.Missing + result.Damaged + result.Unverifiable + result.InTrash + result.UnavailableLocations;
        bool nothingRecorded = problemCount + result.Verified == 0;
        _status.Text = nothingRecorded ? Texts.T("archive.localCheck.empty")
            : Texts.T("archive.localCheck.summary", result.Verified, result.Missing,
                result.Damaged, result.Unverifiable, result.InTrash, result.UnavailableLocations);
        _previous.Content = Texts.T("command.pagination.previous");
        _next.Content = Texts.T("command.pagination.next");
        AutomationProperties.SetName(_previous, (string)_previous.Content);
        AutomationProperties.SetName(_next, (string)_next.Content);
        bool noIssues = result.Issues.Count == 0;
        if (noIssues) _empty.Show(nothingRecorded ? Texts.T("archive.localCheck.empty") : _status.Text);
        _empty.IsVisible = noIssues;
        _issueScroll.IsVisible = !noIssues;
        _status.IsVisible = !noIssues;
        ShowIssuePage(result);
    }

    private void MovePage(bool forward)
    {
        if (_closed || _result is not { } result) return;
        if (forward)
        {
            if (_issueOffset >= result.Issues.Count - _issuesPerPage) return;
            _issueOffset += _issuesPerPage;
        }
        else
        {
            if (_issueOffset == 0) return;
            _issueOffset -= _issuesPerPage;
        }

        ShowIssuePage(result);
        _issueScroll.Offset = default;
        if (forward && !_next.IsEnabled) _previous.Focus();
        if (!forward && !_previous.IsEnabled) _next.Focus();
    }

    private void ShowIssuePage(ArchiveLocalFileCheckResult result)
    {
        int count = result.Issues.Count;
        int end = _issueOffset + Math.Min(_issuesPerPage, count - _issueOffset);
        _range.IsVisible = count > _issuesPerPage;
        _range.Text = _range.IsVisible ? Texts.T("archive.localCheck.page", _issueOffset + 1, end, count) : null;
        _previous.IsVisible = _next.IsVisible = _range.IsVisible;
        _previous.IsEnabled = _issueOffset > 0;
        _next.IsEnabled = end < count;
        _issues.Children.Clear();
        for (int i = _issueOffset; i < end; i++)
        {
            ArchiveLocalFileIssue issue = result.Issues[i];
            string label = Texts.T(issue.State switch
            {
                ArchiveLocalFileState.Missing => "archive.localCheck.missing",
                ArchiveLocalFileState.Damaged => "archive.localCheck.damaged",
                ArchiveLocalFileState.InTrash => "archive.localCheck.inTrash",
                ArchiveLocalFileState.DriveUnavailable => "archive.localCheck.driveUnavailable",
                _ => "archive.localCheck.unverifiable"
            });
            string detail = issue.Name is { } name ? SafeText(name) : Texts.T("archive.localCheck.location");
            _issues.Children.Add(new TextBlock
            {
                Text = Texts.T("archive.localCheck.issue", ScopeToken(issue.Thread.Thread ?? ""), detail, label),
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    // Only the archive identity and a manifest leaf enter this UI, never an absolute path or URL.
    private static string ScopeToken(string value) =>
        value.IndexOfAny(['/', '\\', ':', '@']) >= 0 ? Texts.T("archive.localCheck.location") : SafeText(value);

    private static string SafeText(string value)
    {
        int length = Math.Min(value.Length, 200);
        return string.Create(length, value, (output, text) =>
        {
            for (int i = 0; i < output.Length; i++)
                output[i] = char.IsControl(text[i]) || char.GetUnicodeCategory(text[i]) == UnicodeCategory.Format ? '�' : text[i];
        });
    }
}
