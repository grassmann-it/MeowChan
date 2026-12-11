using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using System;
using System.Threading.Tasks;

namespace MeowChan.Desktop;

/// <summary>Keeps profile and initialization failures visible even when MainWindow cannot be created.</summary>
public sealed class StartupErrorWindow : Window
{
    private readonly WindowChromeBar _caption;
    private readonly Border _errorPanel;
    private readonly SelectableTextBlock _detail;
    private readonly Button _copyButton;
    private readonly Button _exitButton;
    private readonly Button _openProfileButton;
    private readonly Button _openLogButton;
    private readonly Func<string, Task> _openFolder;
    private readonly string? _profileDirectory;
    private readonly string? _logDirectory;
    private bool _folderActionInProgress;
    private readonly TextBlock _copyStatus;
    private readonly Func<IClipboard?> _getClipboard;
    private string? _copyStatusKey;
    private bool _copyInProgress;
    private bool _closed;

    public StartupErrorWindow(string message) : this(message, null) { }

    internal StartupErrorWindow(string message, Func<IClipboard?>? getClipboard) : this(message, getClipboard, null, null) { }

    internal StartupErrorWindow(string message, Func<IClipboard?>? getClipboard, string? profileDirectory, string? logDirectory,
        Func<string, Task>? openFolder = null)
    {
        _profileDirectory = profileDirectory;
        _logDirectory = logDirectory;
        _openFolder = openFolder ?? ExternalLauncher.OpenAsync;
        _getClipboard = getClipboard ?? (() => Clipboard);
        // Can open before MainWindow applies the saved theme; the variant in effect now decides.
        ThemeLogo.Follow(this);
        // Modals plan MD3: ownerless and modeless (the error must stay reachable from the taskbar), on the S step.
        DialogWindow.Configure(this, DialogSize.S, modal: false);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");

        _detail = new SelectableTextBlock
        {
            Name = "StartupErrorMessage",
            Text = message,
            TextWrapping = TextWrapping.Wrap
        };
        _detail.Classes.Add("workspace-error");
        // The failure is the window's whole subject, so it is the scrolling body rather than
        // a capped local strip; heading and exit stay fixed around it. It is an error surface, not a plain section.
        WorkspaceEmptyState error = new()
        {
            Name = "StartupErrorState", IsError = true, DeferMascot = true,
            Children = { _detail }
        };
        _errorPanel = new Border
        {
            [!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody"),
            Child = error
        };
        _errorPanel.Classes.Add("workspace-error");
        _copyButton = new Button { Name = "StartupErrorCopy" };
        IconButtons.WithText(_copyButton, "copy");
        _copyButton.Click += CopyMessage;
        _openProfileButton = new Button { Name = "StartupErrorOpenProfile", IsVisible = !string.IsNullOrWhiteSpace(profileDirectory) };
        _openProfileButton.Click += (_, _) => OpenFolder(_profileDirectory);
        _openLogButton = new Button { Name = "StartupErrorOpenLogs", IsVisible = !string.IsNullOrWhiteSpace(logDirectory) };
        _openLogButton.Click += (_, _) => OpenFolder(_logDirectory);
        _exitButton = new Button { Name = "StartupErrorExit" };
        _exitButton.Classes.Add("primary");
        _exitButton.Click += (_, _) => Close();
        _copyStatus = new TextBlock { Name = "StartupErrorCopyStatus", TextWrapping = TextWrapping.Wrap, IsVisible = false };
        AutomationProperties.SetLiveSetting(_copyStatus, AutomationLiveSetting.Polite);
        // No owner: keeps minimize so the error stays reachable from the taskbar. The title stands in the title bar only.
        _caption = DialogWindow.Frame(this, DialogFrame.Build(header: null, _errorPanel,
            DialogFooter.Build(_exitButton, [_copyButton, _openProfileButton, _openLogButton], _copyStatus)), modal: false);
        DialogEscape.Attach(this);

        // Texts has built-in English before Initialize, including for profile startup failures.
        ApplyTexts();
        Opened += OnOpened;
        Closed += (_, _) => EndLifetime();
    }

    public override void Show()
    {
        try { base.Show(); }
        catch
        {
            EndLifetime();
            throw;
        }
    }

    private void EndLifetime()
    {
        if (_closed) return;
        _closed = true;
        Opened -= OnOpened;
        Texts.Changed -= OnTextsChanged;
        _caption.Detach();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        Texts.Changed += OnTextsChanged;
        ApplyTexts();
        _exitButton.Focus();
    }

    private void ApplyTexts()
    {
        Title = Texts.T("startup.title");
        _copyButton.Content = Texts.T("command.feedback.copy-text");
        _exitButton.Content = Texts.T("action.exit");
        // The title stands in the title bar only, so the region that carries the failure is named after it;
        // the failure text itself keeps the name of its own text.
        AutomationProperties.SetName(_errorPanel, Title);
        AutomationProperties.SetName(_copyButton, Texts.T("command.feedback.copy-text"));
        AutomationProperties.SetName(_exitButton, Texts.T("action.exit"));
        _openProfileButton.Content = Texts.T("startup.openProfileFolder");
        AutomationProperties.SetName(_openProfileButton, Texts.T("startup.openProfileFolder"));
        _openLogButton.Content = Texts.T("diagnostics.openLogFolder");
        AutomationProperties.SetName(_openLogButton, Texts.T("diagnostics.openLogFolder"));
        ApplyCopyStatus();
    }

    private async void OpenFolder(string? path)
    {
        if (_folderActionInProgress || _closed || string.IsNullOrWhiteSpace(path)) return;
        _folderActionInProgress = true;
        string? result = null;
        try
        {
            await _openFolder(path);
        }
        catch (Exception)
        {
            // The launcher can fail (no handler, missing folder). Keep the dialog usable.
            result = "startup.openFolderFailed";
        }
        finally
        {
            _folderActionInProgress = false;
            if (!_closed)
            {
                _copyStatusKey = result;
                ApplyCopyStatus();
            }
        }
    }

    private async void CopyMessage(object? sender, RoutedEventArgs e)
    {
        if (_copyInProgress || _closed) return;
        _copyInProgress = true;
        _copyStatusKey = null;
        ApplyCopyStatus();

        string result = "ctxmenu.copyFailed";
        try
        {
            if (_getClipboard() is { } clipboard)
            {
                await clipboard.SetTextAsync(_detail.Text);
                result = "startup.messageCopied";
            }
        }
        catch (Exception)
        {
            // Clipboard access can fail before or during the write. Keep the dialog usable for a retry.
        }
        finally
        {
            _copyInProgress = false;
            if (!_closed)
            {
                _copyStatusKey = result;
                ApplyCopyStatus();
            }
        }
    }

    private void ApplyCopyStatus()
    {
        _copyStatus.Classes.Set("workspace-error", _copyStatusKey is "ctxmenu.copyFailed" or "startup.openFolderFailed");
        _copyStatus.IsVisible = _copyStatusKey != null;
        _copyStatus.Text = _copyStatusKey is { } key ? Texts.T(key) : null;
    }

    private void OnTextsChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed)
                ApplyTexts();
        });
    }
}
