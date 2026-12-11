using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    internal const string MoreActionsCommandId = "settings.more";
    private ContextMenu? _settingsMore;
    private CancellationTokenSource? _settingsExportCancellation;
    private CancellationTokenSource? _settingsImportCancellation;
    internal Task SettingsExportTask { get; private set; } = Task.CompletedTask;
    internal Task SettingsImportTask { get; private set; } = Task.CompletedTask;
    public string SettingsMoreLabel => Texts.T("settings.transfer.more");

    private void OnSettingsMoreClick(object? sender, RoutedEventArgs e) => ToggleSettingsMore();

    internal void ToggleSettingsMore()
    {
        Button origin = SettingsMoreButton;
        if (_isClosed || !IsEditable || !origin.IsEffectivelyVisible) return;
        if (PopupToggle.ConsumeActivation(origin)) return;
        Control? previousFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        NavigationMethod openMethod = WorkspaceFocusInput.ForTransfer(previousFocus);
        CloseOpenMenus();
        bool invoked = false;
        // Separate exporting saved settings from importing into draft and the destructive draft reset action.
        var export = new MenuItem { Header = Texts.T("settings.transfer.export"), Icon = CommandBindings.NamedIcon("upload") };
        AutomationProperties.SetAutomationId(export, "settings.transfer.export");
        AutomationProperties.SetName(export, Texts.T("settings.transfer.export"));
        string exportHint = Texts.T("settings.transfer.exportTitle");
        if (_config.UserThemes.Themes.Any(theme => theme.PackageId.HasValue))
            exportHint += " " + Texts.T("settings.transfer.exportThemePacksHint");
        ToolTip.SetTip(export, exportHint);
        AutomationProperties.SetHelpText(export, exportHint);
        export.Click += (_, _) =>
        {
            invoked = true;
            _settingsMore?.Close();
            SettingsExportTask = ExportSavedSettingsAsync();
        };
        var import = new MenuItem { Header = Texts.T("settings.transfer.import"), Icon = CommandBindings.NamedIcon("download-cloud") };
        AutomationProperties.SetAutomationId(import, "settings.transfer.import");
        AutomationProperties.SetName(import, Texts.T("settings.transfer.import"));
        string importHint = Texts.T("settings.transfer.importTitle");
        ToolTip.SetTip(import, importHint);
        AutomationProperties.SetHelpText(import, importHint);
        import.Click += (_, _) =>
        {
            invoked = true;
            _settingsMore?.Close();
            SettingsImportTask = ImportSettingsIntoDraftAsync();
        };
        var resetAll = new MenuItem { Header = ResetAllLabel, Icon = CommandBindings.NamedIcon("rotate-ccw") };
        AutomationProperties.SetAutomationId(resetAll, "settings.reset.all");
        AutomationProperties.SetName(resetAll, ResetAllLabel);
        string resetAllHint = Texts.T("settings.reset.allQuestion");
        ToolTip.SetTip(resetAll, resetAllHint);
        AutomationProperties.SetHelpText(resetAll, resetAllHint);
        resetAll.Click += (_, _) =>
        {
            invoked = true;
            _settingsMore?.Close();
            OpenResetConfirmation(origin, SettingsResetScope.All);
        };
        ContextMenu menu = new() { Placement = PlacementMode.BottomEdgeAlignedRight, Items = { export, import, new Separator(), resetAll } };
        AutomationProperties.SetName(menu, SettingsMoreLabel);
        _settingsMore = menu;
        menu.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!PopupToggle.CanToggleMenuFromKey(menu, e)) return;
            using var context = EffectiveShortcutBindings.EnterKeyContext("settings");
            if (!ShortcutService.Current.Matches(e, MoreActionsCommandId)) return;
            e.Handled = true;
            menu.Close();
        }, RoutingStrategies.Tunnel);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsMore, menu)) _settingsMore = null;
            if (invoked || _isClosed || !IsEffectivelyVisible || !IsEditable || IsKeyboardFocusWithin) return;
            NavigationMethod method = WorkspaceFocusInput.Current;
            if (previousFocus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true }
                && previousFocus.IsAttachedToVisualTree() && this.IsVisualAncestorOf(previousFocus) && previousFocus.Focus(method))
                return;
            if (!origin.Focus(method)) FocusSettingsContent(method);
        };
        PopupToggle.Track(origin, menu);
        menu.Open(origin);
        Dispatcher.UIThread.Post(() => { if (menu.IsOpen) export.Focus(openMethod); }, DispatcherPriority.Loaded);
    }

    private void CloseSettingsMoreMenu()
    {
        ContextMenu? menu = _settingsMore;
        _settingsMore = null;
        menu?.Close();
    }

    internal async Task ExportSavedSettingsAsync(IStorageProvider? storageProvider = null)
    {
        if (_isClosed || !IsEditable) return;
        _settingsExportCancellation = new CancellationTokenSource();
        CancellationToken cancellation = _settingsExportCancellation.Token;
        // Do not clear draft validation or saved/unsaved status merely for exporting (including Cancel).
        try
        {
            IsBusy = true; // synchronously excludes Save/Discard/reset and a second picker
            // This is the confirmed Config, never this editor's uncommitted draft properties.
            Config snapshot = SettingsExportUi.CaptureSavedSnapshot(_config);
            IStorageProvider? provider = storageProvider ?? TopLevel.GetTopLevel(this)?.StorageProvider;
            if (provider == null) throw new NotSupportedException();
            await SettingsExportUi.ExportSnapshotAsync(snapshot, provider, DateTime.Now, cancellation);
        }
        catch (OperationCanceledException) { /* Closing or cancelling a picker is not an export error. */ }
        catch (Exception)
        {
            // A provider exception may contain a profile path. Neither display nor log it.
            if (!_isClosed && !cancellation.IsCancellationRequested)
            {
                ErrorDetails = null;
                SetErrorMessage("settings.transfer.exportFailed");
            }
        }
        finally
        {
            _settingsExportCancellation?.Dispose();
            _settingsExportCancellation = null;
            IsBusy = false;
        }
    }

    internal async Task ImportSettingsIntoDraftAsync(IStorageProvider? storageProvider = null)
    {
        if (_isClosed || !IsEditable) return;
        _settingsImportCancellation = new CancellationTokenSource();
        CancellationToken cancellation = _settingsImportCancellation.Token;
        try
        {
            IsBusy = true;
            IStorageProvider? provider = storageProvider ?? TopLevel.GetTopLevel(this)?.StorageProvider;
            if (provider == null) throw new NotSupportedException();
            byte[]? bytes = await SettingsImportUi.ReadFileAsync(provider, cancellation);
            if (bytes == null || _isClosed || cancellation.IsCancellationRequested) return;

            SettingsImportResult result = SettingsTransfer.TryImport(bytes);
            if (result.IsSuccess)
            {
                LoadPortableSettingsIntoDraft(result.Settings!);
                return;
            }

            ErrorDetails = null;
            SetErrorMessage(result.Error switch
            {
                SettingsImportError.UnsupportedSchema => "settings.transfer.importUnsupported",
                SettingsImportError.OutOfRange => "settings.transfer.importOutOfRange",
                _ => "settings.transfer.importFailed"
            });
        }
        catch (OperationCanceledException) { /* Closing or cancelling a picker is not an import error. */ }
        catch (Exception)
        {
            // A provider exception may contain a file path. Neither display nor log it.
            if (!_isClosed && !cancellation.IsCancellationRequested)
            {
                ErrorDetails = null;
                SetErrorMessage("settings.transfer.importFailed");
            }
        }
        finally
        {
            _settingsImportCancellation?.Dispose();
            _settingsImportCancellation = null;
            IsBusy = false;
        }
    }

    /// <summary>Loads validated portable settings strictly into the unsaved draft without mutating <see cref="_config"/>.</summary>
    internal void LoadPortableSettingsIntoDraft(Config imported)
    {
        ArgumentNullException.ThrowIfNull(imported);
        if (_isClosed) return;
        using IDisposable modifiedBatch = BeginModifiedRefreshBatch();
        _personalAppearanceDraft = imported.PersonalAppearance;
        _importedBooruViewPreferences = imported.ImportedBooruViewPreferences;
        _importedLayoutSettings = imported.ImportedLayoutSettings;
        _importedReadingFontSize = imported.ReadingFontSize;
        _readingFontSizeEdited = false;
        ResetInterfaceDraft(imported);
        ResetReadingMediaDraft(imported);
        ResetDownloadsDraft(imported);
        ResetWorkerBudgetsDraft(imported);
        ResetUpdatesDraft(imported);
        ResetNotificationsDraft(imported);
        ResetBehaviorDraft(imported);
        ShortcutsEditor.ImportDraft(imported.ShortcutBindings);
        ClearFieldErrors();
        ClearGalleryPlaybackError();
        RaisePersonalAppearanceResetAvailability();
        HideDraftResetStatus();
        ErrorDetails = null;
        SetErrorMessage(null);
        SetStatusMessage("settings.transfer.imported");
        SweepGroups();
        UpdateGoToFieldButton();
        NotifyDraftStatusChanged();
    }

    private void RaiseTransferTextsChanged()
    {
        Raise(new[] { nameof(SettingsMoreLabel) });
        // Avoid a stale-language menu while keeping an already open system picker untouched.
        _settingsMore?.Close();
        _settingsMore = null;
    }

    private void EndSettingsTransferLifetime()
    {
        _settingsMore?.Close();
        _settingsMore = null;
        _settingsExportCancellation?.Cancel();
        _settingsExportCancellation?.Dispose();
        _settingsExportCancellation = null;
        _settingsImportCancellation?.Cancel();
        _settingsImportCancellation?.Dispose();
        _settingsImportCancellation = null;
        // A started provider write drains; it never gets abandoned for a close/cancel.
    }
}

/// <summary>Testable save-dialog boundary. No path conversion, persistence, or mutation of the editor draft.</summary>
internal static class SettingsExportUi
{
    // Config.Clone is an editor-baseline operation, not a read-only snapshot: its compatibility
    // getters materialize source profiles and it normalizes/couples otherwise portable values.
    internal static Config CaptureSavedSnapshot(Config saved) => SettingsTransfer.CreatePortableSnapshot(saved);

    internal static FilePickerSaveOptions SaveOptions(DateTime date) => new()
    {
        Title = Texts.T("settings.transfer.exportTitle"),
        SuggestedFileName = "meowchan-settings-" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".json",
        DefaultExtension = "json",
        ShowOverwritePrompt = true,
        FileTypeChoices = new[]
        {
            new FilePickerFileType(Texts.T("settings.transfer.exportFileType")) { Patterns = new[] { "*.json" } }
        }
    };

    // Only the IStorageFile returned by this Save picker authorizes a write/overwrite. Never reopen its path,
    // choose an alternate target or retry a failed provider write. Unsupported save dialogs fail visibly.
    internal static async Task ExportSnapshotAsync(Config snapshot, IStorageProvider provider, DateTime date, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!provider.CanSave) throw new NotSupportedException();
        IStorageFile? file = await provider.SaveFilePickerAsync(SaveOptions(date));
        if (file == null) return;
        await Task.Run(async () =>
        {
            using (file)
            {
                cancellation.ThrowIfCancellationRequested();
                // Finish serialization before opening/truncating the authorized target. All I/O runs off the UI thread.
                byte[] bytes = Encoding.UTF8.GetBytes(SettingsTransfer.Export(snapshot).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                cancellation.ThrowIfCancellationRequested();
                await using Stream stream = await file.OpenWriteAsync().ConfigureAwait(false);
                if (stream.CanSeek) { stream.Position = 0; stream.SetLength(0); }
                // After opening the target, finish and flush even if the editor closes, to avoid cancellation-torn JSON.
                await stream.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
                await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
        // Ensure the delegate takes ownership of (and disposes) the file even if cancellation arrives before it starts.
        }, CancellationToken.None).ConfigureAwait(false);
    }
}

/// <summary>Testable open-dialog boundary. Reads bounded bytes off the UI thread without path conversion or draft mutation.</summary>
internal static class SettingsImportUi
{
    internal static FilePickerOpenOptions OpenOptions() => new()
    {
        Title = Texts.T("settings.transfer.importTitle"),
        AllowMultiple = false,
        FileTypeFilter = new[]
        {
            new FilePickerFileType(Texts.T("settings.transfer.exportFileType")) { Patterns = new[] { "*.json" } }
        }
    };

    // Only the IStorageFile returned by this Open picker authorizes a read. Never query its Path or Name,
    // reopen a filesystem path, or read past SettingsTransfer.MaxImportBytes + 1 bytes.
    internal static async Task<byte[]?> ReadFileAsync(IStorageProvider provider, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!provider.CanOpen) throw new NotSupportedException();
        IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(OpenOptions());
        if (files.Count == 0) return null;
        return await Task.Run(async () =>
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                await using Stream stream = await files[0].OpenReadAsync().ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                int limit = SettingsTransfer.MaxImportBytes + 1;
                using MemoryStream buffer = new();
                byte[] chunk = new byte[Math.Min(65536, limit)];
                while (buffer.Length < limit)
                {
                    int toRead = Math.Min(chunk.Length, limit - (int)buffer.Length);
                    int read = await stream.ReadAsync(chunk.AsMemory(0, toRead), cancellation).ConfigureAwait(false);
                    if (read == 0) break;
                    buffer.Write(chunk, 0, read);
                }
                return buffer.ToArray();
            }
            finally
            {
                Exception? failure = null;
                foreach (IStorageFile file in files)
                    try { file.Dispose(); } catch (Exception error) { failure ??= error; }
                if (failure != null) throw failure;
            }
        // Ensure the delegate takes ownership of (and disposes) returned files even if cancellation arrives before it starts.
        }, CancellationToken.None).ConfigureAwait(false);
    }
}
