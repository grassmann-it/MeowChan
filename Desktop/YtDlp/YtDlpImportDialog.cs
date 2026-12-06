using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Import;
using Serilog;

namespace MeowChan.Desktop;

internal sealed class YtDlpImportDialog : Window
{
    internal const string UrlPlaceholder = "https://www.youtube.com/watch?v=…";
    internal const string StatusName = "VideoImportStatus";
    internal const string ProgressName = "VideoImportProgress";
    internal const string MissingToolName = "VideoImportMissingTool";
    internal const string ChooseToolName = "VideoImportChooseTool";

    private enum StatusKind { None, Progress, Cancelling, Imported, Cancelled }

    private readonly string _targetFolder;
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
    private readonly TextBlock _missingToolText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _chooseTool = new() { Name = ChooseToolName, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Border _missingToolHost = new() { Name = MissingToolName, Classes = { "workspace-status", "workspace-status-warning" }, IsVisible = false };
    private readonly TextBlock _label = new() { Classes = { "workspace-field-label" } };
    private readonly TextBox _url = new() { Name = "VideoImportUrl", MaxLength = YtDlpVideoUrl.MaximumInputLength, PlaceholderText = UrlPlaceholder };
    private readonly Button _paste = new() { Name = "VideoImportPaste", VerticalAlignment = VerticalAlignment.Center };
    private readonly SelectableTextBlock _target = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } };
    // Reserves one status line and the progress bar height so heightToContent never jumps when import starts or ends.
    private readonly TextBlock _statusReserve = new()
    {
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Opacity = 0,
        IsHitTestVisible = false
    };
    private readonly TextBlock _status = new() { Name = StatusName, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Grid _statusRow = new();
    private readonly TextBlock _error = new();
    private readonly ProgressBar _progressBar = new()
    {
        Name = ProgressName,
        Minimum = 0,
        Maximum = 100,
        Opacity = 0,
        IsHitTestVisible = false
    };
    private readonly StackPanel _statusPanel = new() { Spacing = WorkspaceMetrics.Space4 };
    private readonly Button _primary = new() { Name = "VideoImportConfirm", Classes = { "primary" }, IsDefault = true };
    private readonly Button _secondary = new() { Name = "VideoImportCancel", Classes = { "subtle" } };
    private readonly Func<string?, IProgress<YtDlpImportProgress>, CancellationToken, Task<ManualImportBatch>> _import;
    private readonly Func<Task<string?>>? _readClipboard;
    private readonly Func<string?>? _resolveExecutable;
    private readonly Func<string, Task>? _saveExecutablePath;
    private readonly Func<Task<string?>>? _pickExecutable;
    private Action? _cancelRun;
    private bool _cancelling;
    private bool _pasting;
    private bool _toolMissing;
    private bool _pickingTool;
    private int _toolCheckGeneration;
    private int _pasteVersion;
    private int _urlRevision;
    private bool _closed;
    private ManualImportBatch? _batch;
    private StatusKind _statusKind;
    private YtDlpImportProgress? _lastProgress;
    private Func<string>? _errorSource;

    internal YtDlpImportDialog(string targetFolder,
        Func<string?, IProgress<YtDlpImportProgress>, CancellationToken, Task<ManualImportBatch>> import,
        Func<Task<string?>>? readClipboard = null,
        Func<string?>? resolveExecutable = null,
        Func<string, Task>? saveExecutablePath = null,
        Func<Task<string?>>? pickExecutable = null)
    {
        _targetFolder = targetFolder;
        _import = import;
        _readClipboard = readClipboard;
        _resolveExecutable = resolveExecutable;
        _saveExecutablePath = saveExecutablePath;
        _pickExecutable = pickExecutable;
        Name = "YtDlpImportDialog";
        DialogWindow.Configure(this, DialogSize.M, modal: true, heightToContent: true);
        AutomationProperties.SetLabeledBy(_url, _label);
        AutomationProperties.SetAutomationId(_url, _url.Name);
        AutomationProperties.SetAutomationId(_paste, _paste.Name);
        AutomationProperties.SetAutomationId(_primary, _primary.Name);
        AutomationProperties.SetAutomationId(_secondary, _secondary.Name);
        AutomationProperties.SetAutomationId(_status, _status.Name);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAccessibilityView(_statusReserve, AccessibilityView.Raw);
        AutomationProperties.SetAutomationId(_progressBar, _progressBar.Name);
        AutomationProperties.SetAccessibilityView(_progressBar, AccessibilityView.Raw);
        AutomationProperties.SetAutomationId(_missingToolHost, MissingToolName);
        AutomationProperties.SetAutomationId(_chooseTool, ChooseToolName);
        AutomationProperties.SetLiveSetting(_missingToolText, AutomationLiveSetting.Polite);
        IconButtons.WithText(_chooseTool, "folder");
        ToolTip.SetShowOnDisabled(_primary, true);

        _missingToolHost.Child = new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { _missingToolText, _chooseTool } };

        Grid urlRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        urlRow.Children.Add(_url);
        urlRow.Children.Add(_paste);
        Grid.SetColumn(_paste, 1);

        StackPanel urlField = new() { Spacing = WorkspaceMetrics.Space4, Children = { _label, urlRow } };
        StackPanel body = new()
        {
            Spacing = WorkspaceMetrics.Space12,
            Children = { _missingToolHost, urlField, _target }
        };

        _statusRow.Children.Add(_statusReserve);
        _statusRow.Children.Add(_status);
        _statusPanel.Children.Add(_statusRow);
        _statusPanel.Children.Add(_progressBar);
        DialogWindow.Frame(this, DialogFrame.Build(_hint, DialogFrame.Body(body),
            DialogFooter.Build(_primary, [_secondary], _statusPanel, statusAbove: true),
            DialogFrame.ErrorStrip(_error)), modal: true, captionName: "YtDlpImportChrome");

        _url.TextChanged += (_, _) => { _urlRevision++; RefreshButtons(); };
        _paste.Click += async (_, _) => await PasteUrlAsync();
        _chooseTool.Click += async (_, _) => await ChooseToolAsync();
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
        Closed += (_, _) =>
        {
            Volatile.Write(ref _closed, true);
            Texts.Changed -= OnLanguageChanged;
        };
        Opened += (_, _) =>
        {
            if (!Volatile.Read(ref _closed))
            {
                Texts.Changed -= OnLanguageChanged;
                Texts.Changed += OnLanguageChanged;
                ApplyTexts();
                OpenActions.Start(CheckToolAvailabilityAsync, "ytdlp.check-tool");
            }
            _url.Focus();
        };
        ApplyTexts();
    }

    internal bool CancelRun()
    {
        if (_cancelRun is not { } cancel) return false;
        if (_cancelling) return true;
        _cancelling = true;
        if (!Volatile.Read(ref _closed))
        {
            _statusKind = StatusKind.Cancelling;
            SetProgressActive(true);
            _progressBar.IsIndeterminate = true;
            RefreshStatusText();
            RefreshButtons();
        }
        cancel();
        return true;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _closed)) return;
        if (Dispatcher.UIThread.CheckAccess()) ApplyTexts();
        else Dispatcher.UIThread.Post(ApplyTexts);
    }

    private void ApplyTexts()
    {
        if (Volatile.Read(ref _closed)) return;
        Title = Texts.T("ytdlp.title");
        _hint.Text = Texts.T("ytdlp.scope");
        _missingToolText.Text = Texts.T("ytdlp.missingBanner");
        _chooseTool.Content = Texts.T("ytdlp.chooseTool");
        AutomationProperties.SetName(_chooseTool, Texts.T("ytdlp.chooseTool"));
        _label.Text = Texts.T("ytdlp.url");
        _target.Text = Texts.T("ytdlp.target", _targetFolder);
        _statusReserve.Text = Texts.T("ytdlp.resolving");
        IconButtons.Apply(_paste, "clipboard", Texts.T("clipboard.title"));
        RefreshStatusText();
        _error.Text = _errorSource == null ? string.Empty : _errorSource();
        RefreshButtons();
    }

    private async Task CheckToolAvailabilityAsync()
    {
        if (_resolveExecutable is not { } resolve || Volatile.Read(ref _closed)) return;
        int generation = ++_toolCheckGeneration;
        string? found;
        try
        {
            found = await Task.Run(resolve);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug("yt-dlp availability check failed: {ErrorType}.", error.GetType().Name);
            found = null;
        }
        if (Volatile.Read(ref _closed) || generation != _toolCheckGeneration) return;
        _toolMissing = string.IsNullOrWhiteSpace(found);
        _missingToolHost.IsVisible = _toolMissing;
        RefreshButtons();
    }

    private async Task<(bool Cancelled, string? Path)> PickExecutablePathAsync()
    {
        if (_pickExecutable != null)
        {
            string? picked = await _pickExecutable();
            return (picked is null, picked);
        }
        if (!StorageProvider.CanOpen) return (true, null);
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Texts.T("ytdlp.chooseTool.title"),
            AllowMultiple = false
        });
        try
        {
            if (files.Count == 0) return (true, null);
            return (false, files[0].TryGetLocalPath());
        }
        finally
        {
            foreach (IStorageFile file in files) file.Dispose();
        }
    }

    private async Task ChooseToolAsync()
    {
        if (_pickingTool || _cancelRun != null || _batch != null || Volatile.Read(ref _closed)) return;
        _pickingTool = true;
        RefreshButtons();
        try
        {
            bool cancelled;
            string? chosen;
            try
            {
                (cancelled, chosen) = await PickExecutablePathAsync();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Log.Debug("yt-dlp executable picker failed: {ErrorType}.", error.GetType().Name);
                if (!Volatile.Read(ref _closed))
                {
                    SetError(() => Texts.T("ytdlp.error.storage"));
                    _chooseTool.Focus();
                }
                return;
            }
            if (Volatile.Read(ref _closed) || _cancelRun != null || _batch != null) return;
            if (cancelled)
            {
                _chooseTool.Focus();
                return;
            }
            if (!YtDlpDownload.IsUsableExecutable(chosen))
            {
                SetError(() => Texts.T("ytdlp.error.invalidPath"));
                _chooseTool.Focus();
                return;
            }
            string fullPath = Path.GetFullPath(chosen!.Trim());
            if (_saveExecutablePath != null)
            {
                try
                {
                    await _saveExecutablePath(fullPath);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Log.Debug("yt-dlp executable path save failed: {ErrorType}.", error.GetType().Name);
                    if (!Volatile.Read(ref _closed))
                    {
                        SetError(() => Texts.T("ytdlp.error.storage"));
                        _chooseTool.Focus();
                    }
                    return;
                }
            }
            if (Volatile.Read(ref _closed) || _cancelRun != null || _batch != null) return;
            _toolCheckGeneration++;
            _toolMissing = false;
            _missingToolHost.IsVisible = false;
            ClearError();
            RefreshButtons();
            _url.Focus();
        }
        finally
        {
            _pickingTool = false;
            if (!Volatile.Read(ref _closed)) RefreshButtons();
        }
    }

    private async Task<string?> ReadClipboardTextAsync()
    {
        if (_readClipboard != null) return await _readClipboard();
        IClipboard? clipboard = Clipboard;
        return clipboard == null ? null : await clipboard.TryGetTextAsync();
    }

    private async Task PasteUrlAsync()
    {
        if (_pasting || _cancelRun != null || _batch != null || Volatile.Read(ref _closed)) return;
        _pasting = true;
        int pasteVersion = ++_pasteVersion;
        int urlRevision = _urlRevision;
        RefreshButtons();
        try
        {
            string? raw;
            try
            {
                raw = await ReadClipboardTextAsync();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Log.Debug("Video link clipboard read failed: {ErrorType}.", error.GetType().Name);
                if (!Volatile.Read(ref _closed) && pasteVersion == _pasteVersion && urlRevision == _urlRevision
                    && _cancelRun == null && _batch == null)
                {
                    SetError(() => Texts.T("clipboard.readFailed"));
                    _url.Focus();
                }
                return;
            }
            if (Volatile.Read(ref _closed) || pasteVersion != _pasteVersion || urlRevision != _urlRevision
                || _cancelRun != null || _batch != null) return;
            string trimmed = (raw ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                SetError(() => Texts.T("clipboard.empty"));
                _url.Focus();
                return;
            }
            if (trimmed.Length > YtDlpVideoUrl.MaximumInputLength)
                trimmed = trimmed[..YtDlpVideoUrl.MaximumInputLength];
            ClearError();
            _url.Text = trimmed;
            _url.CaretIndex = trimmed.Length;
            RefreshButtons();
            _url.Focus();
        }
        finally
        {
            _pasting = false;
            if (!Volatile.Read(ref _closed)) RefreshButtons();
        }
    }

    private async Task ImportAsync()
    {
        if (_cancelRun != null || Volatile.Read(ref _closed)) return;
        ClearError();
        if (YtDlpVideoUrl.Parse(_url.Text) is not { } url)
        {
            SetError(() => Texts.T("ytdlp.error.url"));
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
            if (!Volatile.Read(ref _closed) && !_cancelling && ReferenceEquals(_cancelRun, stop)) ShowProgress(value);
        });
        try
        {
            _batch = await _import(url.AbsoluteUri, progress, cancellation.Token);
            if (Volatile.Read(ref _closed)) return;
            _url.Text = url.AbsoluteUri;
            _statusKind = StatusKind.Imported;
            RefreshStatusText();
        }
        catch (OperationCanceledException)
        {
            if (!Volatile.Read(ref _closed))
            {
                _statusKind = StatusKind.Cancelled;
                RefreshStatusText();
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug("Video link import failed: {ErrorType}.", error.GetType().Name);
            if (!Volatile.Read(ref _closed))
            {
                _statusKind = StatusKind.None;
                _lastProgress = null;
                SetProgressActive(false);
                RefreshStatusText();
                if (error is YtDlpImportException { Error: YtDlpImportError.MissingTool } && _saveExecutablePath != null)
                {
                    _toolCheckGeneration++;
                    _toolMissing = true;
                    _missingToolHost.IsVisible = true;
                }
                SetError(() => ErrorText(error));
            }
        }
        finally
        {
            _cancelRun = null;
            _cancelling = false;
            if (!Volatile.Read(ref _closed))
            {
                SetProgressActive(false);
                RefreshStatusText();
                RefreshButtons();
                if (_batch != null) _primary.Focus();
                else if (_toolMissing && _chooseTool.IsVisible) _chooseTool.Focus();
                else _url.Focus();
            }
        }
    }

    private void ShowProgress(YtDlpImportProgress progress)
    {
        _statusKind = StatusKind.Progress;
        _lastProgress = progress;
        SetProgressActive(true);
        _progressBar.IsIndeterminate = progress.Percent == null;
        if (progress.Percent is { } percent) _progressBar.Value = percent;
        RefreshStatusText();
    }

    private void SetProgressActive(bool active)
    {
        _progressBar.Opacity = active ? 1 : 0;
        if (!active)
        {
            _progressBar.IsIndeterminate = false;
            _progressBar.Value = 0;
        }
        AutomationProperties.SetAccessibilityView(_progressBar, active ? AccessibilityView.Default : AccessibilityView.Raw);
    }

    private void RefreshStatusText()
    {
        string? text = _statusKind switch
        {
            StatusKind.Progress when _lastProgress is { } progress => FormatProgress(progress),
            StatusKind.Cancelling => Texts.T("ytdlp.cancelling"),
            StatusKind.Imported when _batch is { } batch => Texts.T("ytdlp.imported", batch.Name),
            StatusKind.Cancelled => Texts.T("ytdlp.cancelled"),
            _ => null
        };
        _status.Text = text ?? string.Empty;
        _status.IsVisible = text != null;
    }

    private static string FormatProgress(YtDlpImportProgress progress) => progress.Stage switch
    {
        YtDlpImportStage.Downloading when progress.Percent is { } value =>
            Texts.T("ytdlp.downloading.percent", (value / 100).ToString("P0", Texts.Culture)),
        YtDlpImportStage.Downloading => Texts.T("ytdlp.downloading"),
        YtDlpImportStage.PostProcessing => Texts.T("ytdlp.processing"),
        YtDlpImportStage.Checking => Texts.T("ytdlp.checking"),
        YtDlpImportStage.Importing => Texts.T("ytdlp.importing"),
        _ => Texts.T("ytdlp.resolving")
    };

    private void SetError(Func<string> source)
    {
        _errorSource = source;
        _error.Text = source();
    }

    private void ClearError()
    {
        _errorSource = null;
        _error.Text = string.Empty;
    }

    private void RefreshButtons()
    {
        bool running = _cancelRun != null;
        bool locked = running || _batch != null;
        _url.IsReadOnly = locked;
        _paste.IsEnabled = !locked && !_pasting;
        _chooseTool.IsVisible = _saveExecutablePath != null;
        _chooseTool.IsEnabled = !locked && !_pickingTool && _saveExecutablePath != null;
        _primary.Content = Texts.T(_batch != null ? "import.showBatch" : "ytdlp.start");
        bool canRun = _batch != null || (!_toolMissing && !string.IsNullOrWhiteSpace(_url.Text));
        _primary.IsEnabled = !running && canRun;
        ToolTip.SetTip(_primary,
            running || _batch != null ? null
            : _toolMissing ? Texts.T("ytdlp.missingBanner")
            : string.IsNullOrWhiteSpace(_url.Text) ? Texts.T("ytdlp.error.url")
            : null);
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
