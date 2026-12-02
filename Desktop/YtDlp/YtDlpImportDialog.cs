using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Import;
using Serilog;

namespace MeowChan.Desktop;

internal sealed class YtDlpImportDialog : Window
{
    private readonly TextBox _url = new() { Name = "VideoImportUrl", MaxLength = YtDlpVideoUrl.MaximumInputLength };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new();
    private readonly ProgressBar _progressBar = new() { Minimum = 0, Maximum = 100, IsVisible = false };
    private readonly Button _primary = new() { Name = "VideoImportConfirm", Classes = { "primary" }, IsDefault = true };
    private readonly Button _secondary = new() { Name = "VideoImportCancel", Classes = { "subtle" } };
    private readonly Func<string?, IProgress<YtDlpImportProgress>, CancellationToken, Task<ManualImportBatch>> _import;
    private Action? _cancelRun;
    private bool _cancelling;
    private bool _closed;
    private ManualImportBatch? _batch;

    internal YtDlpImportDialog(string targetFolder,
        Func<string?, IProgress<YtDlpImportProgress>, CancellationToken, Task<ManualImportBatch>> import)
    {
        _import = import;
        Name = "YtDlpImportDialog";
        Title = Texts.T("ytdlp.title");
        DialogWindow.Configure(this, DialogSize.M, modal: true, heightToContent: true);
        TextBlock hint = new() { Text = Texts.T("ytdlp.scope"), TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
        TextBlock label = new() { Text = Texts.T("ytdlp.url"), Classes = { "workspace-field-label" } };
        AutomationProperties.SetLabeledBy(_url, label);
        AutomationProperties.SetAutomationId(_url, _url.Name);
        AutomationProperties.SetAutomationId(_primary, _primary.Name);
        AutomationProperties.SetAutomationId(_secondary, _secondary.Name);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        StackPanel body = new()
        {
            Spacing = 8, Margin = new Thickness(16, 0, 16, 16),
            Children =
            {
                label, _url,
                new SelectableTextBlock { Text = Texts.T("ytdlp.target", targetFolder), TextWrapping = TextWrapping.Wrap },
                _status, _progressBar
            }
        };
        _status.IsVisible = false;
        DialogWindow.Frame(this, DialogFrame.Build(hint, body, DialogFooter.Build(_primary, [_secondary]),
            DialogFrame.ErrorStrip(_error)), modal: true, captionName: "YtDlpImportChrome");
        _url.TextChanged += (_, _) => RefreshButtons();
        _primary.Click += async (_, _) =>
        {
            if (_batch != null) Close(_batch);
            else await ImportAsync();
        };
        _secondary.Click += (_, _) => { if (!CancelRun()) Close(); };
        DialogEscape.Attach(this, tryCancelLocal: CancelRun);
        Closing += (_, args) =>
        {
            if (CancelRun() && args.CloseReason == WindowCloseReason.WindowClosing) args.Cancel = true;
        };
        Closed += (_, _) => _closed = true;
        Opened += (_, _) => _url.Focus();
        RefreshButtons();
    }

    internal bool CancelRun()
    {
        if (_cancelRun is not { } cancel) return false;
        if (_cancelling) return true;
        _cancelling = true;
        if (!_closed)
        {
            _status.Text = Texts.T("ytdlp.cancelling");
            _progressBar.IsIndeterminate = true;
            RefreshButtons();
        }
        cancel();
        return true;
    }

    private async Task ImportAsync()
    {
        if (_cancelRun != null || _closed) return;
        _error.Text = string.Empty;
        if (YtDlpVideoUrl.Parse(_url.Text) is not { } url)
        {
            _error.Text = Texts.T("ytdlp.error.url");
            _url.Focus();
            return;
        }

        using CancellationTokenSource cancellation = new();
        Action stop = cancellation.Cancel;
        _cancelRun = stop;
        RefreshButtons();
        _secondary.Focus();
        ShowProgress(new(YtDlpImportStage.Resolving));
        Progress<YtDlpImportProgress> progress = new(value =>
        {
            if (!_closed && !_cancelling && ReferenceEquals(_cancelRun, stop)) ShowProgress(value);
        });
        try
        {
            _batch = await _import(url.AbsoluteUri, progress, cancellation.Token);
            if (_closed) return;
            _url.Text = url.AbsoluteUri;
            _status.Text = Texts.T("ytdlp.imported", _batch.Name);
        }
        catch (OperationCanceledException)
        {
            if (!_closed) _status.Text = Texts.T("ytdlp.cancelled");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug("Video link import failed: {ErrorType}.", error.GetType().Name);
            if (!_closed)
            {
                _status.IsVisible = false;
                _error.Text = ErrorText(error);
            }
        }
        finally
        {
            _cancelRun = null;
            _cancelling = false;
            if (!_closed)
            {
                _progressBar.IsVisible = false;
                RefreshButtons();
                if (_batch != null) _primary.Focus();
                else _url.Focus();
            }
        }
    }

    private void ShowProgress(YtDlpImportProgress progress)
    {
        _status.IsVisible = true;
        _progressBar.IsVisible = true;
        _progressBar.IsIndeterminate = progress.Percent == null;
        if (progress.Percent is { } percent) _progressBar.Value = percent;
        _status.Text = progress.Stage switch
        {
            YtDlpImportStage.Downloading when progress.Percent is { } value =>
                Texts.T("ytdlp.downloading.percent", (value / 100).ToString("P0", Texts.Culture)),
            YtDlpImportStage.Downloading => Texts.T("ytdlp.downloading"),
            YtDlpImportStage.PostProcessing => Texts.T("ytdlp.processing"),
            YtDlpImportStage.Checking => Texts.T("ytdlp.checking"),
            YtDlpImportStage.Importing => Texts.T("ytdlp.importing"),
            _ => Texts.T("ytdlp.resolving")
        };
    }

    private void RefreshButtons()
    {
        bool running = _cancelRun != null;
        _url.IsReadOnly = running || _batch != null;
        _primary.Content = Texts.T(_batch != null ? "import.showBatch" : "ytdlp.start");
        _primary.IsEnabled = !running && !string.IsNullOrWhiteSpace(_url.Text);
        _secondary.Content = Texts.T(running ? "action.cancel" : "action.close");
        _secondary.IsEnabled = !_cancelling;
    }

    private static string ErrorText(Exception error) => error switch
    {
        ManualImportException import => ManualImportSession.MessageText(ManualImportSession.MessageOf(import.Error)),
        DesktopSessionBusyException => Texts.T("import.busy"),
        YtDlpImportException failure => Texts.T(failure.Error switch
        {
            YtDlpImportError.InvalidUrl => "ytdlp.error.url",
            YtDlpImportError.MissingTool => "ytdlp.error.missing",
            YtDlpImportError.ToolStart => "ytdlp.error.start",
            YtDlpImportError.ToolVersion => "ytdlp.error.version",
            YtDlpImportError.MissingFfmpeg => "ytdlp.error.ffmpeg",
            YtDlpImportError.ToolFailed => "ytdlp.error.download",
            YtDlpImportError.NoFinishedVideo => "ytdlp.error.output",
            YtDlpImportError.DestinationChanged => "ytdlp.error.destination",
            YtDlpImportError.DestinationUnconfirmed => Booru.BooruCodes.Key(Booru.BooruCodes.TargetUnconfirmed),
            YtDlpImportError.TooLarge => "ytdlp.error.size",
            _ => "ytdlp.error.import"
        }),
        IOException or UnauthorizedAccessException => Texts.T("ytdlp.error.storage"),
        _ => Texts.T("ytdlp.error.import")
    };
}
