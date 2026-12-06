using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed class ProfileCopyWindow : Window
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _cancel = new() { Content = Texts.T("action.cancel") };
    private CancellationTokenSource? _running;

    internal ProfileCopyWindow(string title, bool modal = false)
    {
        Title = title;
        DialogWindow.Configure(this, DialogSize.S, modal, heightToContent: true);
        ShowInTaskbar = !modal;
        if (!modal) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AutomationProperties.SetAutomationId(_cancel, "ProfileCopyCancel");
        AutomationProperties.SetAutomationId(_status, "ProfileCopyStatus");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _status.Text = Texts.T("profile.state.checking");
        StackPanel body = new()
        {
            Spacing = 8,
            Children = { _status, _details, new ProgressBar { IsIndeterminate = true } }
        };
        // Without a header the frame already leaves one inset below the title bar: a body margin of its own doubled it to 32.
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(_cancel)), modal);
        DialogEscape.Attach(this);
        Opened += (_, _) => _cancel.Focus();
        _cancel.Click += (_, _) => Close();
        Closing += (_, args) =>
        {
            if (_running is null) return;
            args.Cancel = true;
            if (_running.IsCancellationRequested) return;
            _status.Text = Texts.T("archive.cleanup.status.canceling");
            _details.IsVisible = false;
            _cancel.IsEnabled = false;
            _running.Cancel();
        };
    }

    internal void SetCheckingTitle(string title) => SetTitleAndStatus(title, Texts.T("profile.state.checking"), showDetails: false);

    internal void SetCopyTitle(string title, string status) => SetTitleAndStatus(title, status, showDetails: true);

    private void SetTitleAndStatus(string title, string status, bool showDetails)
    {
        Title = title;
        _status.Text = status;
        _details.IsVisible = showDetails;
        _cancel.Content = Texts.T("action.cancel");
    }

    internal async Task<T> RunAsync<T>(Func<Action<string, long>, CancellationToken, T> work, Func<T, ValueTask>? discardOnCancellation = null)
    {
        using CancellationTokenSource cancel = new();
        _running = cancel;
        try
        {
            T result = await Task.Run(() =>
            {
                Stopwatch refresh = Stopwatch.StartNew();
                void Report(string path, long bytes)
                {
                    if (refresh.ElapsedMilliseconds < 100) return;
                    refresh.Restart();
                    string status = FormatProgressStatus(path, bytes);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_running != cancel || cancel.IsCancellationRequested) return;
                        if (_details.IsVisible) _details.Text = status;
                        else _status.Text = status;
                    });
                }
                return work(Report, cancel.Token);
            });
            if (discardOnCancellation is not null && cancel.IsCancellationRequested)
            {
                await discardOnCancellation(result);
                cancel.Token.ThrowIfCancellationRequested();
            }
            return result;
        }
        finally { _running = null; }
    }

    internal static string FormatProgressStatus(string path, long bytes)
    {
        string name = Path.GetFileName(path);
        return bytes <= 0 ? name : name + " · " + SizeText.Format(bytes);
    }
}
