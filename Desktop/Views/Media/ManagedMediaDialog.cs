using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Lifecycle;
using Microsoft.Data.Sqlite;
using SkiaSharp;

namespace MeowChan.Desktop;

internal sealed class ManagedMediaDialog : Window
{
    private readonly DesktopSessionHost _host;
    private readonly Guid? _initialSelection;
    private readonly TabControl _tabs = new() { Name = "ManagedMediaTabs" };
    private readonly TabItem _imagesTab;
    private readonly TabItem _trashTab;
    private readonly ListBox _images = MediaList("ManagedMediaImages", "media.managed.list");
    private readonly ListBox _trash = MediaList("ManagedMediaTrash", "media.managed.trashList");
    private readonly WorkspaceEmptyState _emptyImages = Empty("ManagedMediaImagesEmpty", "media.managed.empty");
    private readonly WorkspaceEmptyState _emptyTrash = Empty("ManagedMediaTrashEmpty", "media.managed.emptyTrash");
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _error = new() { Name = "ManagedMediaError", TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _imageActions = new() { Name = "ManagedMediaImageActions", Classes = { "workspace-tool-group" } };
    private readonly WrapPanel _trashActions = new() { Name = "ManagedMediaTrashActions", Classes = { "workspace-tool-group" } };
    private readonly WrapPanel _retryBar = new() { Name = "ManagedMediaRetryBar", Classes = { "workspace-tool-group" }, IsVisible = false };
    private bool _languageSubscribed;
    private readonly Button _import = IconButtons.WithText(ActionButton("ManagedMediaImport", "media.managed.import"), "download-cloud");
    private readonly Button _open = IconButtons.WithText(ActionButton("ManagedMediaOpen", "media.managed.view"), "image");
    private readonly Button _export = IconButtons.WithText(ActionButton("ManagedMediaExport", "media.managed.export"), "upload");
    private readonly Button _park = IconButtons.WithText(ActionButton("ManagedMediaPark", "media.managed.park"), "archive");
    private readonly Button _restore = IconButtons.WithText(ActionButton("ManagedMediaRestore", "media.managed.restore"), "rotate-ccw");
    private readonly Button _purge = IconButtons.WithText(ActionButton("ManagedMediaPurge", "media.managed.purge"), "x-circle");
    private readonly Button _purgeAll = IconButtons.WithText(ActionButton("ManagedMediaEmptyTrash", "media.managed.purgeAll"), "x-circle");
    private readonly Button _compress = IconButtons.WithText(ActionButton("ManagedMediaCompress", "media.managed.compress"), "minimize");
    private readonly Button _close = ActionButton("ManagedMediaClose", "action.close");
    private readonly Button _stop = ActionButton("ManagedMediaStop", "action.cancel");
    private readonly Button _retry = IconButtons.WithText(ActionButton("ManagedMediaReload", "action.retry"), "refresh-cw");
    private readonly Button _legacyTrash = ActionButton("OpenLegacyTrash", "legacyTrash.title");
    private bool _busy;
    private bool _loaded;
    private bool _closed;
    private bool _showingPreview;
    private Key? _previewOpeningKey;
    private Action? _cancel;
    private Func<string?>? _stoppedSummary;

    internal IStorageProvider? StorageProviderForTests { get; set; }
    internal Func<int, CancellationToken, Task>? BeforeBatchStepForTests { get; set; }

    private IStorageProvider Files => StorageProviderForTests ?? StorageProvider;

    private bool InTrash => _tabs.SelectedIndex == 1;
    private ListBox CurrentList => InTrash ? _trash : _images;
    private ManagedMediaEntry? Selected => CurrentList.SelectedItem as ManagedMediaEntry;

    private readonly IReadOnlySet<Guid>? _matchingImages;

    internal ManagedMediaDialog(DesktopSessionHost host, Func<Window, Task> openLegacyTrash, Guid? selection = null,
        IReadOnlySet<Guid>? matching = null)
    {
        _host = host;
        _initialSelection = selection;
        _matchingImages = matching;
        Title = Texts.T("media.managed.open");
        DialogWindow.Configure(this, DialogSize.L, modal: true);
        AutomationProperties.SetAutomationId(this, "ManagedMediaDialog");
        AutomationProperties.SetAutomationId(_tabs, _tabs.Name);
        AutomationProperties.SetName(_tabs, Title);
        AutomationProperties.SetAutomationId(_status, "ManagedMediaStatus");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        foreach (Button action in new[] { _import, _open, _export, _compress, _park }) _imageActions.Children.Add(action);
        foreach (Button action in new[] { _restore, _purge, _purgeAll }) _trashActions.Children.Add(action);
        _retryBar.Children.Add(_retry);
        AutomationProperties.SetAutomationId(_error, _error.Name!);
        // The list actions sit directly above the list they act on; the footer keeps only the trash entry, the status and Stop/Close.
        _imagesTab = Tab("ManagedMediaImagesTab", "media.managed.open", _imageActions, _images, _emptyImages);
        _trashTab = Tab("ManagedMediaTrashTab", "media.managed.trash", _trashActions, _trash, _emptyTrash);
        _tabs.Items.Add(_imagesTab);
        if (_matchingImages == null) _tabs.Items.Add(_trashTab);
        _tabs.SelectedIndex = 0;
        _purge.Classes.Add("danger");
        _purgeAll.Classes.Add("danger");
        ToolTip.SetTip(_compress, Texts.T("media.managed.compressHint"));
        ToolTip.SetTip(_export, Texts.T("media.managed.exportHint"));
        Border footer = DialogFooter.Build(_close, [_stop], _status, statusAbove: true, leading: [_legacyTrash]);
        Grid body = new() { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = WorkspaceMetrics.Space8 };
        body.Children.Add(_retryBar);
        Grid.SetRow(_tabs, 1);
        body.Children.Add(_tabs);
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body), footer, DialogFrame.ErrorStrip(_error), fillBody: true), modal: true);

        _tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, _tabs)) UpdateActions(); };
        _images.SelectionChanged += (_, _) => UpdateActions();
        _trash.SelectionChanged += (_, _) => UpdateActions();
        // Take Enter before ListBoxItem consumes it. The trash list has no preview action.
        _images.AddHandler(KeyDownEvent, OnImagesKeyDown, RoutingStrategies.Tunnel);
        AttachPreviewOpeningKeyGuard(this);
        Deactivated += (_, _) => { if (!_showingPreview) _previewOpeningKey = null; };
        _import.Click += (_, _) => { if (_import.IsEnabled) Start(ImportAsync); };
        _open.Click += (_, _) => WithSelection(_open, OpenImageAsync);
        _export.Click += (_, _) => WithSelection(_export, ExportAsync);
        _park.Click += (_, _) => WithSelection(_park, (entry, token) => TransferAsync(entry, restore: false, token));
        _restore.Click += (_, _) => WithSelection(_restore, (entry, token) => TransferAsync(entry, restore: true, token));
        _compress.Click += (_, _) => WithSelection(_compress, CompressAsync);
        _purge.Click += (_, _) => WithSelection(_purge, (entry, token) => PurgeAsync([entry], all: false, token));
        _purgeAll.Click += (_, _) =>
        {
            if (_purgeAll.IsEnabled) Start(token => PurgeAsync(_trash.Items.OfType<ManagedMediaEntry>().ToArray(), all: true, token));
        };
        _legacyTrash.Click += (_, _) => { if (_legacyTrash.IsEnabled) Start(_ => openLegacyTrash(this)); };
        _retry.Click += (_, _) => { if (_retry.IsEnabled) Start(token => ReloadAsync(token, _initialSelection), Texts.T("media.managed.loading")); };
        _close.Click += (_, _) => Close();
        _stop.Click += (_, _) => CancelOperation();
        Closing += (_, e) => { if (CancelOperation() && e.CloseReason == WindowCloseReason.WindowClosing) e.Cancel = true; };
        Texts.Changed += OnLanguageChanged;
        _languageSubscribed = true;
        Closed += (_, _) =>
        {
            if (_languageSubscribed) { Texts.Changed -= OnLanguageChanged; _languageSubscribed = false; }
            _closed = true;
        };
        DialogEscape.Attach(this, tryCancelLocal: CancelOperation);
        Opened += (_, _) => Start(token => ReloadAsync(token, _initialSelection), Texts.T("media.managed.loading"));
        UpdateActions();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        Title = Texts.T("media.managed.open");
        AutomationProperties.SetName(this, Title);
        AutomationProperties.SetName(_tabs, Title);
        AutomationProperties.SetName(_images, Texts.T("media.managed.list"));
        AutomationProperties.SetName(_trash, Texts.T("media.managed.trashList"));
        _emptyImages.Show(Texts.T(_matchingImages == null ? "media.managed.empty" : "media.filter.noMatch"));
        _emptyTrash.Show(Texts.T("media.managed.emptyTrash"));
        ToolTip.SetTip(_compress, Texts.T("media.managed.compressHint"));
        ToolTip.SetTip(_export, Texts.T("media.managed.exportHint"));
        foreach ((Button button, string key) in new[]
        {
            (_import, "media.managed.import"), (_open, "media.managed.view"), (_export, "media.managed.export"),
            (_park, "media.managed.park"), (_restore, "media.managed.restore"), (_purge, "media.managed.purge"),
            (_purgeAll, "media.managed.purgeAll"), (_compress, "media.managed.compress"), (_close, "action.close"),
            (_stop, "action.cancel"), (_retry, "action.retry"), (_legacyTrash, "legacyTrash.title")
        })
        {
            string label = Texts.T(key);
            button.Content = label;
            AutomationProperties.SetName(button, label);
        }
        UpdateTabHeaders();
    });

    private static Button ActionButton(string id, string key)
    {
        string name = Texts.T(key);
        Button button = new() { Name = id, Content = name };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static WorkspaceEmptyState Empty(string id, string key)
    {
        WorkspaceEmptyState state = WorkspaceEmptyState.Create(id, Texts.T(key), sentenceName: id + "Text");
        state.IsVisible = false;
        return state;
    }

    private static TabItem Tab(string id, string key, Control actions, ListBox list, Control empty)
    {
        string name = Texts.T(key);
        Grid.SetRow(list, 1);
        Grid.SetRow(empty, 1);
        Grid content = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = WorkspaceMetrics.Space8,
            Margin = new Thickness(0, WorkspaceMetrics.Space8, 0, 0), Children = { actions, list, empty }
        };
        TabItem tab = new() { Name = id, Header = name, Content = content };
        AutomationProperties.SetAutomationId(tab, id);
        AutomationProperties.SetName(tab, name);
        return tab;
    }

    private static ListBox MediaList(string id, string key)
    {
        ListBox list = new() { Name = id, IsVisible = false };
        AutomationProperties.SetAutomationId(list, id);
        AutomationProperties.SetName(list, Texts.T(key));
        list.ItemTemplate = new FuncDataTemplate<ManagedMediaEntry>((entry, _) =>
        {
            if (entry is null) return null;
            string details = EntryDetails(entry);
            StackPanel row = new()
            {
                Margin = new Thickness(WorkspaceMetrics.Space4),
                Spacing = WorkspaceMetrics.Space4,
                Children =
                {
                    new TextBlock { Text = entry.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = details, Classes = { "workspace-meta" } }
                }
            };
            ToolTip.SetTip(row, entry.DisplayName);
            return row;
        });
        list.ContainerPrepared += (_, args) =>
        {
            if (list.Items[args.Index] is ManagedMediaEntry entry)
                AutomationProperties.SetName(args.Container, entry.DisplayName + " · " + EntryDetails(entry));
        };
        return list;
    }

    private static string EntryDetails(ManagedMediaEntry entry) => entry.IsCompressed
        ? Texts.T("media.managed.rowCompressed", entry.MediaType, Bytes(entry.StoredLength), Bytes(entry.OriginalLength))
        : Texts.T("media.managed.row", entry.MediaType, Bytes(entry.StoredLength));

    private void UpdateActions()
    {
        bool ready = _loaded && !_busy;
        bool trash = InTrash;
        ManagedMediaEntry? entry = Selected;
        _tabs.IsEnabled = !_busy;
        _imageActions.IsVisible = !trash;
        _trashActions.IsVisible = trash;
        _import.IsVisible = !trash && _matchingImages == null;
        _open.IsVisible = _export.IsVisible = _park.IsVisible = _compress.IsVisible = !trash;
        _restore.IsVisible = _purge.IsVisible = _purgeAll.IsVisible = trash;
        _import.IsEnabled = ready && _import.IsVisible && Files.CanOpen;
        _open.IsEnabled = _park.IsEnabled = ready && entry is { IsTrashed: false };
        _export.IsEnabled = _open.IsEnabled && Files.CanSave;
        _compress.IsEnabled = _open.IsEnabled && entry is { IsCompressed: false, MediaType: "image/bmp" };
        _restore.IsEnabled = _purge.IsEnabled = ready && entry is { IsTrashed: true };
        _purgeAll.IsEnabled = ready && trash && _trash.ItemCount != 0;
        _close.IsEnabled = !_busy;
        _legacyTrash.IsVisible = trash;
        _legacyTrash.IsEnabled = !_busy;
        _retry.IsVisible = _retry.IsEnabled = !_busy && !_loaded;
        _retryBar.IsVisible = _retry.IsVisible;
        _stop.IsVisible = _busy;
        _stop.IsEnabled = _busy;
    }

    private void ReportError(string message)
    {
        if (_closed) return;
        _status.Text = null;
        _status.IsVisible = false;
        _error.Text = message;
    }

    private void Report(string? message)
    {
        if (_closed) return;
        _error.Text = null;
        _status.Text = message;
        _status.IsVisible = !string.IsNullOrEmpty(message);
    }

    private void WithSelection(Button action, Func<ManagedMediaEntry, CancellationToken, Task> run)
    {
        if (action.IsEnabled && Selected is { } entry) Start(token => run(entry, token));
    }

    private void OnImagesKeyDown(object? sender, KeyEventArgs e)
    {
        if (!ItemActivation.IsPrimaryKey(e) || _closed || _busy || !_loaded || InTrash) return;
        if (e.Source is not Control { IsFocused: true }) return;
        ManagedMediaEntry? entry = e.Source switch
        {
            ListBoxItem { DataContext: ManagedMediaEntry row } item
                when ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), _images)
                    && _images.IndexFromContainer(item) >= 0 => row,
            _ when ReferenceEquals(e.Source, _images) => Selected,
            _ => null
        };
        if (entry is not { IsTrashed: false }) return;
        e.Handled = true;
        _previewOpeningKey = e.Key;
        if (!ReferenceEquals(_images.SelectedItem, entry)) _images.SelectedItem = entry;
        WithSelection(_open, OpenImageAsync);
    }

    // The opening press must not click Stop or Close when focus moves to them.
    private void AttachPreviewOpeningKeyGuard(Window window)
    {
        window.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == _previewOpeningKey && e.KeyModifiers == KeyModifiers.None) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        window.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key != _previewOpeningKey) return;
            _previewOpeningKey = null;
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void Start(Func<CancellationToken, Task> operation, string? progress = null) =>
        OpenActions.Start(() => RunAsync(operation, progress), "media.managed.action");

    private async Task RunAsync(Func<CancellationToken, Task> operation, string? progress)
    {
        if (_closed || _busy) return;
        using CancellationTokenSource cancellation = new();
        _busy = true;
        _cancel = cancellation.Cancel;
        _stoppedSummary = null;
        UpdateActions();
        _stop.Focus();
        Report(progress);
        try { await operation(cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_closed && _loaded) await ReloadAfterFailureAsync();
            Report(_stoppedSummary?.Invoke() ?? Texts.T("media.managed.stopped"));
        }
        catch (Exception error) when (IsOperationFailure(error))
        {
            if (!_closed && _loaded) await ReloadAfterFailureAsync();
            ReportError(Texts.T("media.managed.failed", error.Message));
        }
        finally
        {
            _stoppedSummary = null;
            _cancel = null;
            _busy = false;
            if (!_closed)
            {
                UpdateActions();
                FocusCurrentView();
            }
        }
    }

    private static string StoppedSummary(string completed, string? failures) =>
        Texts.T("media.managed.stoppedSummary", failures is null ? completed : completed + " " + failures);

    private void FocusCurrentView()
    {
        ListBox list = CurrentList;
        if (_loaded && list.SelectedItem is ManagedMediaEntry row)
        {
            list.ScrollIntoView(row);
            if (list.ContainerFromItem(row) is Control container && container.Focus(NavigationMethod.Tab)) return;
            if (list.Focus(NavigationMethod.Tab))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && !_busy && ReferenceEquals(CurrentList.SelectedItem, row) && list.IsFocused
                        && list.ContainerFromItem(row) is Control realized) realized.Focus(NavigationMethod.Tab);
                }, DispatcherPriority.Loaded);
                return;
            }
        }
        if (_import.IsEffectivelyVisible && _import.IsEnabled && _import.Focus(NavigationMethod.Tab)) return;
        if (_retry.IsEffectivelyVisible && _retry.IsEnabled && _retry.Focus(NavigationMethod.Tab)) return;
        _close.Focus(NavigationMethod.Tab);
    }

    internal static bool IsOperationFailure(Exception error) =>
        error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or SqliteException;

    private bool CancelOperation()
    {
        if (_cancel is not { } cancel) return false;
        cancel();
        return true;
    }

    internal static string TabHeader(string title, int? count) =>
        count is int value ? $"{title} ({value.ToString("N0", Texts.Culture)})" : title;

    private void UpdateTabHeaders()
    {
        SetTabHeader(_imagesTab, "media.managed.open", _loaded ? _images.ItemCount : null);
        SetTabHeader(_trashTab, "media.managed.trash", _loaded ? _trash.ItemCount : null);

        static void SetTabHeader(TabItem tab, string key, int? count)
        {
            string text = TabHeader(Texts.T(key), count);
            tab.Header = text;
            AutomationProperties.SetName(tab, text);
        }
    }

    private async Task ReloadAfterFailureAsync()
    {
        try { await ReloadAsync(CancellationToken.None); }
        catch (Exception error) when (IsOperationFailure(error))
        {
            _loaded = false;
            UpdateTabHeaders();
        }
    }

    private async Task ReloadAsync(CancellationToken token, Guid? select = null)
    {
        IReadOnlyList<ManagedMediaEntry> images = await _host.ListManagedImagesAsync(false, token);
        IReadOnlyList<ManagedMediaEntry> trash = _matchingImages == null ? await _host.ListManagedImagesAsync(true, token) : [];
        if (_closed) return;
        if (_matchingImages != null) images = images.Where(entry => _matchingImages.Contains(entry.Id)).ToArray();
        _emptyImages.Show(Texts.T(_matchingImages == null ? "media.managed.empty" : "media.filter.noMatch"));
        Replace(_images, _emptyImages, images, select);
        Replace(_trash, _emptyTrash, trash, null);
        _loaded = true;
        UpdateTabHeaders();

        static void Replace(ListBox list, Control empty, IReadOnlyList<ManagedMediaEntry> entries, Guid? desired)
        {
            Guid? key = desired ?? (list.SelectedItem as ManagedMediaEntry)?.Id;
            int previousIndex = Math.Max(0, list.SelectedIndex);
            list.ItemsSource = entries;
            list.SelectedItem = entries.FirstOrDefault(entry => entry.Id == key);
            if (list.SelectedIndex < 0 && entries.Count > 0) list.SelectedIndex = Math.Min(previousIndex, entries.Count - 1);
            list.IsVisible = entries.Count > 0;
            empty.IsVisible = !list.IsVisible;
        }
    }

    private async Task ImportAsync(CancellationToken token)
    {
        IReadOnlyList<IStorageFile> files = await Files.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Texts.T("media.managed.import"), AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType(Texts.T("media.managed.imageFiles")) { Patterns = ["*.bmp", "*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif"] }]
        });
        int imported = 0, failed = 0;
        Guid? last = null;
        string? failure = null;
        try
        {
            if (files.Count == 0) return;
            _stoppedSummary = () => StoppedSummary(Texts.Count("media.managed.imported", imported),
                failed == 0 ? null : Texts.Count("media.managed.importFailures", failed, failed, failure!));
            for (int i = 0; i < files.Count; i++)
            {
                if (BeforeBatchStepForTests is { } step) await step(i, token);
                token.ThrowIfCancellationRequested();
                Report(Texts.T("media.managed.importProgress", i + 1, files.Count));
                try
                {
                    last = (await _host.ImportManagedImageAsync(files[i], token)).Id;
                    imported++;
                }
                catch (Exception error) when (IsOperationFailure(error)) { failed++; failure ??= error.Message; }
            }
        }
        finally { foreach (IStorageFile file in files) file.Dispose(); }
        await ReloadAsync(token, last);
        Report(Texts.Count("media.managed.imported", imported)
            + (failed == 0 ? string.Empty : " " + Texts.Count("media.managed.importFailures", failed, failed, failure!)));
    }

    private async Task OpenImageAsync(ManagedMediaEntry entry, CancellationToken token)
    {
        await using Stream original = await _host.OpenManagedImageAsync(entry, token);
        using Bitmap bitmap = await Task.Run(() => DecodePreview(original, token), token);
        token.ThrowIfCancellationRequested();
        Window preview = DialogWindow.Create(entry.DisplayName, DialogSize.L, modal: true);
        AutomationProperties.SetAutomationId(preview, "ManagedMediaPreview");
        Image image = new() { Source = bitmap, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(image, entry.DisplayName);
        AutomationProperties.SetAutomationId(image, "ManagedMediaPreviewImage");
        Button close = ActionButton("ManagedMediaPreviewClose", "action.close");
        close.Click += (_, _) => preview.Close();
        preview.Opened += (_, _) => close.Focus(NavigationMethod.Tab);
        DialogWindow.Frame(preview, DialogFrame.Build(null, image, DialogFooter.Build(close), fillBody: true), modal: true);
        DialogEscape.Attach(preview);
        AttachPreviewOpeningKeyGuard(preview);
        preview.Deactivated += (_, _) => _previewOpeningKey = null;
        _showingPreview = true;
        try { await preview.ShowDialog(this); }
        finally
        {
            _showingPreview = false;
            image.Source = null;
        }
    }

    private static Bitmap DecodePreview(Stream original, CancellationToken token)
    {
        using SKManagedStream input = new(original, disposeManagedStream: false);
        using SKCodec? codec = SKCodec.Create(input);
        if (codec is null) throw new InvalidDataException(Texts.T("media.managed.imageUnsupported"));
        PixelSize source = ImageOrientation.DisplaySize(codec);
        if (source.Width <= 0 || source.Height <= 0 || (long)source.Width * source.Height > ImageOrientation.MaximumPixels)
            throw new InvalidDataException(Texts.T("media.managed.imageUnsupported"));
        double scale = Math.Min(1, 1200d / Math.Max(source.Width, source.Height));
        token.ThrowIfCancellationRequested();
        return ImageOrientation.DecodeScaled(codec, new(Math.Max(1, (int)Math.Round(source.Width * scale)),
            Math.Max(1, (int)Math.Round(source.Height * scale))));
    }

    private async Task ExportAsync(ManagedMediaEntry entry, CancellationToken token)
    {
        using IStorageFile? destination = await Files.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Texts.T("media.managed.export"), SuggestedFileName = entry.DisplayName
        });
        if (destination is null) return;
        token.ThrowIfCancellationRequested();
        await _host.ExportManagedImageAsync(entry, destination, token);
        Report(Texts.T("media.managed.exported", entry.DisplayName));
    }

    private async Task TransferAsync(ManagedMediaEntry entry, bool restore, CancellationToken token)
    {
        if (restore) await _host.RestoreManagedImageAsync(entry, token);
        else await _host.MoveManagedImageToTrashAsync(entry, token);
        await ReloadAsync(token, restore ? entry.Id : null);
        Report(Texts.T(restore ? "media.managed.restored" : "media.managed.parked", entry.DisplayName));
    }

    private async Task PurgeAsync(ManagedMediaEntry[] entries, bool all, CancellationToken token)
    {
        string action = Texts.T(all ? "media.managed.purgeAll" : "media.managed.purge");
        string message = all ? Texts.T("media.managed.purgeAllAsk", entries.Length) : Texts.T("media.managed.purgeAsk", entries[0].DisplayName);
        if (!await DialogPrompt.ConfirmAsync(this, Texts.T("media.managed.trash"), message, action, Texts.T("action.cancel"),
            automationId: "ManagedMediaPurgeConfirm")) return;
        int done = 0, failed = 0;
        long? change = 0;
        string? failure = null;
        _stoppedSummary = () => StoppedSummary(Texts.Count("media.managed.purged", done),
            failed == 0 ? null : Texts.Count("media.managed.purgeFailures", failed, failed, failure!));
        token.ThrowIfCancellationRequested();
        for (int i = 0; i < entries.Length; i++)
        {
            if (BeforeBatchStepForTests is { } step) await step(i, token);
            token.ThrowIfCancellationRequested();
            try
            {
                change += DatabaseSavings(await _host.PurgeManagedImageAsync(entries[i], token));
                done++;
            }
            catch (Exception error) when (IsOperationFailure(error)) { failed++; failure ??= error.Message; }
        }
        await ReloadAsync(token);
        Report(Texts.Count("media.managed.purged", done) + (done == 0 ? string.Empty : " " + DatabaseResult(change))
            + (failed == 0 ? string.Empty : " " + Texts.Count("media.managed.purgeFailures", failed, failed, failure!)));
    }

    private async Task CompressAsync(ManagedMediaEntry entry, CancellationToken token)
    {
        Report(Texts.T("media.managed.compressChecking", entry.DisplayName));
        ManagedMediaCompressionPreview preview = await _host.PreviewManagedImageCompressionAsync(entry, token);
        if (!preview.CanCompress)
        {
            Report(Texts.T("media.managed.compressNoGain"));
            return;
        }
        string summary = Texts.T("media.managed.compressAsk", entry.DisplayName, Bytes(preview.OriginalLength),
            Bytes(preview.CompressedLength), Bytes(preview.EstimatedNetSavings), Bytes(preview.TemporaryBytes));
        if (!await DialogPrompt.ConfirmAsync(this, Texts.T("media.managed.compressApply"), summary,
            Texts.T("media.managed.compressApply"), Texts.T("action.cancel"), danger: false, automationId: "ManagedMediaCompressConfirm"))
        {
            Report(null);
            return;
        }
        token.ThrowIfCancellationRequested();
        ManagedMediaChange result = await _host.CompressManagedImageAsync(entry, token);
        ManagedMediaEntry compressed = result.Entry ?? throw new InvalidDataException();
        await ReloadAsync(token, compressed.Id);
        Report(Texts.T("media.managed.compressed", entry.DisplayName, Bytes(entry.StoredLength), Bytes(compressed.StoredLength))
            + " " + DatabaseResult(DatabaseSavings(result)));
    }

    private static long? DatabaseSavings(ManagedMediaChange change) => change.DatabaseBytesBefore - change.DatabaseBytesAfter;

    private static string DatabaseResult(long? change) => change switch
    {
        > 0 => Texts.T("media.managed.dbSaved", Bytes(change.Value)),
        < 0 => Texts.T("media.managed.dbGrew", Bytes(-change.Value)),
        0 => Texts.T("media.managed.dbSame"),
        _ => Texts.T("media.managed.dbUnknown")
    };

    internal static string FormatSize(long bytes) => SizeText.Format(bytes);

    private static string Bytes(long bytes) => FormatSize(bytes);
}
