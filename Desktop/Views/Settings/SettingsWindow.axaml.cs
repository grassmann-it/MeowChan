using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// Compatibility host for the shared editor; the main shell hosts the editor directly.
public partial class SettingsWindow : Window
{
    public SettingsEditor Editor { get; }
    public SettingsWindow() : this(new Config()) { }
    public SettingsWindow(Config config, Func<Config, Task>? applySettings = null)
    {
        InitializeComponent();
        WindowChrome.Apply(this);
        // Modals plan MD3: the XL step (size, centring, screen fit) from the dialog factory; a modeless window keeps minimize.
        DialogWindow.Configure(this, DialogSize.XL, modal: false);
        AppCaption.Attach(this);
        ThemeLogo.Follow(this);
        Editor = new SettingsEditor(config, applySettings, closeOnDiscard: true);
        Editor.WindowMaterialDraftChanged += UpdateWindowMaterial;
        EditorHost.Content = Editor;
        DataContext = Editor;
        Editor.Saved += OnFinished;
        Editor.Cancelled += OnFinished;
        DialogEscape.Attach(this, isBusy: () => Editor.IsBusy);
        WindowsShellBorderColor.Apply(this, config);
        UpdateWindowMaterial();
    }

    private WindowMaterialPresentation? _windowMaterial;

    private void UpdateWindowMaterial()
    {
        WindowMaterialPreferences settings = Editor.WindowMaterialDraft;
        if (settings.WantsBackdrop)
        {
            _windowMaterial ??= new(this, SettingsWindowRoot, RefreshWindowMaterialStatus,
                new(WindowMaterialZones.TitleBar, AppCaption.MaterialFrame), new(WindowMaterialZones.SettingsAndAbout, SettingsWindowBody));
            var visible = WindowMaterialZones.SettingsAndAbout | (AppCaption.IsVisible ? WindowMaterialZones.TitleBar : WindowMaterialZones.None);
            _windowMaterial.Update(settings, visible);
        }
        else
        {
            _windowMaterial?.Dispose();
            _windowMaterial = null;
        }
        RefreshWindowMaterialStatus();
    }

    private void RefreshWindowMaterialStatus() => Editor.ShowWindowMaterialState(_windowMaterial?.State ?? WindowMaterialState.Opaque, _windowMaterial?.Tint ?? default);

    private bool _asking;
    private bool _allowClose;

    private async Task AskAsync()
    {
        try
        {
            if (!IsVisible) return;
            bool discard = await DialogPrompt.ConfirmAsync(this, Title ?? string.Empty, Texts.T("settings.discardQuestion"),
                Texts.T("dialog.discardChanges"), Texts.T("dialog.keepEditing"));
            if (discard && !Editor.IsBusy) CloseWithoutAsking();
        }
        finally { _asking = false; }
    }

    private void OnFinished(object? sender, EventArgs e) => CloseWithoutAsking();

    internal void CloseWithoutAsking()
    {
        _allowClose = true;
        try { Close(); }
        finally { _allowClose = false; }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.CloseReason != WindowCloseReason.WindowClosing) return;
        if (Editor.IsBusy) { e.Cancel = true; return; }
        if (_allowClose) return;
        if (_asking) { e.Cancel = true; return; }
        if (!IsVisible || !Editor.HasUnsavedChanges) return;
        e.Cancel = true;
        _asking = true;
        Dispatcher.UIThread.Post(() => OpenActions.Start(AskAsync, "settings.discard"));
    }
    protected override void OnClosed(EventArgs e)
    {
        _windowMaterial?.Dispose();
        Editor.WindowMaterialDraftChanged -= UpdateWindowMaterial;
        Editor.Saved -= OnFinished;
        Editor.Cancelled -= OnFinished;
        Editor.EndLifetime();
        base.OnClosed(e);
    }
}
