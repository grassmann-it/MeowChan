using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

internal sealed class ArchiveLocalFileCheckDialog : Window, IDisposable
{
    private readonly ResourceId _scope;
    private readonly Func<IProgress<int>, CancellationToken, Task<ArchiveLocalFileCheckResult>> _check;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TextBlock _scopeLabel = Label("ArchiveLocalFilesScope");
    private readonly TextBlock _status = Label("ArchiveLocalFilesStatus");
    private readonly ProgressBar _progress = new() { Name = "ArchiveLocalFilesProgress", IsIndeterminate = true };
    private readonly StackPanel _issues = new() { Name = "ArchiveLocalFilesIssues", Spacing = 6 };
    private readonly Button _finish = new() { Name = "ArchiveLocalFilesFinish" };
    private ArchiveLocalFileCheckResult? _result;
    private int _threadsChecked;
    private string? _terminalStatus;
    private bool _closed;
    internal Task Drain { get; private set; } = Task.CompletedTask;

    internal ArchiveLocalFileCheckDialog(ResourceId scope,
        Func<IProgress<int>, CancellationToken, Task<ArchiveLocalFileCheckResult>> check)
    {
        _scope = scope;
        _check = check;
        Name = "ArchiveLocalFileCheckDialog";
        DialogWindow.Configure(this, DialogSize.M, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        StackPanel header = new() { Spacing = 8, Children = { _scopeLabel, _progress, _status } };
        DialogWindow.Frame(this, DialogFrame.Build(header, _issues, DialogFooter.Build(_finish)), modal: true);
        DialogEscape.Attach(this);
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
            _result = await _check(progress, _cancellation.Token);
            if (_cancellation.IsCancellationRequested)
            {
                _result = null;
                _terminalStatus = "archive.localCheck.canceled";
            }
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
        _finish.IsEnabled = done || !_cancellation.IsCancellationRequested;
        if (_result is not { } result)
        {
            _status.Text = _terminalStatus is { } terminal ? Texts.T(terminal)
                : _cancellation.IsCancellationRequested ? Texts.T("archive.localCheck.canceling")
                : Texts.T("archive.localCheck.running", _threadsChecked);
            return;
        }

        long problemCount = result.Missing + result.Damaged + result.Unverifiable + result.InTrash;
        _status.Text = problemCount + result.Verified == 0 ? Texts.T("archive.localCheck.empty")
            : Texts.T("archive.localCheck.summary", result.Verified, result.Missing, result.Damaged, result.Unverifiable, result.InTrash);
        _issues.Children.Clear();
        foreach (var issue in result.Issues)
        {
            string label = Texts.T(issue.State switch
            {
                ArchiveLocalFileState.Missing => "archive.localCheck.missing",
                ArchiveLocalFileState.Damaged => "archive.localCheck.damaged",
                ArchiveLocalFileState.InTrash => "archive.localCheck.inTrash",
                _ => "archive.localCheck.unverifiable"
            });
            string detail = issue.Name is { } name ? SafeText(name) : Texts.T("archive.localCheck.location");
            _issues.Children.Add(new TextBlock
            {
                Text = Texts.T("archive.localCheck.issue", ScopeToken(issue.Thread.Thread ?? ""), detail, label),
                TextWrapping = TextWrapping.Wrap
            });
        }
        if (problemCount > result.Issues.Count)
            _issues.Children.Add(new TextBlock
            {
                Text = Texts.T("archive.localCheck.more", problemCount - result.Issues.Count),
                TextWrapping = TextWrapping.Wrap
            });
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
