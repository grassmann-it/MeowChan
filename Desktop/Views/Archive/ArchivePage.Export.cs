using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Persistence;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private bool _exportRunning;
    private bool _exportFinalizing;
    private bool _exportPicking;
    private bool _exportLoading;
    private bool _exportPickerOpen;
    private CancellationTokenSource? _exportLookupCancellation;
    private CancellationTokenSource? _exportCancellation;
    private ResourceId? _exportThread;
    private int _exportRequest;
    private string _exportNewDestination = string.Empty;
    private bool _exportNewIncludeMedia = true;
    private (string Destination, Guid ExportId, int Generation, bool IncludeMedia)? _exportMediaSource;
    private string? _exportLegacyMarkerOnlyDestination;
    internal Func<string, Task>? OpenExportFolder { get; set; }
    internal Func<CancellationToken, Task>? ExportInspectionCompletedForTests { get; set; }
    internal Action<SystemNotificationRequest>? BackgroundNotification { get; set; }
    internal Func<string, ResourceId, CancellationToken, Task<IReadOnlyList<ArchiveLegacyExportCandidate>>>? FindLegacyExportCandidatesAsync { get; set; }
    internal ExportHistoryStore? ExportHistory { get; set; }
    internal ArchiveHtmlExportResult? LastExport { get; private set; }
    internal bool IsExportRunning => _exportRunning;
    private sealed record PreviousExport(string Destination, DateTimeOffset Date, ArchiveExportInspection? Inspection)
    {
        public override string ToString() => (Inspection?.Metadata.AdoptedLegacy == true ? Texts.T("export.associatedDate") + " " : string.Empty) + TimestampText.Detail(Date) + " · " + Destination + (Inspection == null ? " · " + Texts.T("export.missing") : string.Empty);
    }
    // Reuse the runtime gate and existing dialog request/lifetime; CanRead is passive only.
    private bool ExportRequestIsCurrent(int request) => _available && !_ended
        && !_lifetime.IsCancellationRequested && request == _exportRequest;
    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        ResourceId? id = (IsThreadListVisible ? ArchiveLead?.Summary.Id : null) ?? _selectedThread ?? _thread?.Summary.Id;
        if (id != null) await OpenExportForThreadAsync(id, sender as Control);
    }
    internal string LastExportDirectoryPreference { get; set; } = string.Empty;
    internal Func<string, Task>? SaveExportDirectory { get; set; }
    /// <summary>The filename template setting, read when an original export starts (empty or absent: the current naming).</summary>
    internal Func<string>? ExportFilenameTemplate { get; set; }
    private async Task RememberExportDirectoryAsync(string directory)
    {
        if (SaveExportDirectory != null) await SaveExportDirectory(directory);
        LastExportDirectoryPreference = directory;
    }
    internal Task OpenExportForThreadAsync(ResourceId id, Control? origin) => OpenExportCoreAsync(id, origin, null, null);
    // switching: a scope change inside the open dialog (same origin and return); resolvedResults: the
    // all-results entry hands over its resolved targets. Only a fresh entry starts a new session.
    private async Task OpenExportCoreAsync(ResourceId id, Control? origin, ResourceId[]? members, Action? onClosed,
        bool allResults = false, bool resolvedResults = false, bool switching = false, bool offerResults = false,
        ExportFormat format = ExportFormat.Html)
    {
        if (!_available || _ended || _lifetime.IsCancellationRequested || _busy || IsFilenameSearchOpen
            || _urlTextExportBusy || IsArchiveCleanupOpen || _openReader == null) return;
        EnsureExportDialog();
        if (ArchiveExportDialog.IsVisible && !resolvedResults && !switching) { Control<Button>("ArchiveExportClose").Focus(); return; }
        if (!switching && !resolvedResults) BeginExportSession(members ?? new[] { id }, offerResults, format);
        _exportPrimaryClose = false;
        int request = ++_exportRequest;
        _exportThread = id; _exportOrigin = origin; LastExport = null;
        _exportLegacyMarkerOnlyDestination = null;
        _exportAllResults = allResults; _exportResolving = false;
        _exportMembers = members; _exportClosed = onClosed; LastCollectionExport = null;
        _exportLookupCancellation?.Cancel();
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _exportLookupCancellation = cancellation;
        Control<TextBox>("ArchiveExportDestination").IsEnabled = true;
        _exportNewDestination = string.Empty;
        Control<TextBox>("ArchiveExportDestination").Text = string.Empty;
        _exportLoading = true;
        _exportThreadTitle = IsCollectionExport ? null : TitleForThreadNotice(id);
        UpdateExportSummary();
        Control<ComboBox>("ArchiveExportHistory").ItemsSource = Array.Empty<PreviousExport>();
        Control<ComboBox>("ArchiveExportLegacy").ItemsSource = Array.Empty<string>();
        Control<RadioButton>("ArchiveExportNew").IsChecked = true;
        Control<CheckBox>("ArchiveExportBackup").IsChecked = false;
        ExportStatus(string.Empty);
        ExportError(string.Empty);
        ShowExportDialog();
        UpdateExportMode(); if (!switching) FocusExportEntry();
        try
        {
            string destination = await Task.Run(() =>
            {
                string parent = LastExportDirectoryPreference;
                if (!Directory.Exists(parent)) parent = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!Directory.Exists(parent)) parent = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return FreshSelectedExportDestination(parent, id);
            });
            if (!ExportRequestIsCurrent(request)) return;
            _exportNewDestination = destination;
            Control<TextBox>("ArchiveExportDestination").Text = destination;
            if (!IsCollectionExport && _exportThreadTitle == ThreadTitlePresentation.Display(id, null)
                && _archiveThreadTitles is { } titles && ArchiveTitleOptions() is { } options)
            {
                string? title = await titles.ReadAsync(id, revision: null, options, cancellation.Token);
                if (!ExportRequestIsCurrent(request) || cancellation.IsCancellationRequested) return;
                if (title != null && options == ArchiveTitleOptions())
                {
                    _exportThreadTitle = title;
                    UpdateExportSummary();
                }
            }
            await ReloadSelectedExportHistoryAsync(id, request);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) { if (ExportRequestIsCurrent(request)) ExportError(exception.Message); }
        finally
        {
            if (ReferenceEquals(_exportLookupCancellation, cancellation)) _exportLookupCancellation = null;
            if (request == _exportRequest) _exportLoading = false;
            if (!_ended)
            {
                UpdateExportActions();
                if (ExportRequestIsCurrent(request) && ArchiveExportDialog.IsVisible && !switching)
                    FocusExportEntry();
            }
        }
    }
    private async Task ReloadExportHistoryAsync(ResourceId id, int request, CancellationToken? operationToken = null)
    {
        if (ExportHistory == null) return;
        string? selectedDestination = SelectedExport?.Destination;
        try
        {
            CancellationToken lookup = operationToken ?? _exportLookupCancellation?.Token ?? _lifetime.Token;
            var entries = await Task.Run(() => ExportHistory.ListVerifiedAsync(id, lookup), lookup);
            if (!ExportRequestIsCurrent(request) || lookup.IsCancellationRequested || !ArchiveExportDialog.IsVisible) return;
            PreviousExport[] choices = entries.OrderBy(item => item.Inspection == null).Select(item => new PreviousExport(item.Entry.Destination, item.Entry.ExportedAt, item.Inspection)).ToArray();
            Control<ComboBox>("ArchiveExportHistory").ItemsSource = choices;
            int selected = Array.FindIndex(choices, item => item.Destination == selectedDestination);
            Control<ComboBox>("ArchiveExportHistory").SelectedIndex = selected >= 0 ? selected : choices.Length > 0 ? 0 : -1;
            UpdateExportMode();
        }
        catch (OperationCanceledException) when (operationToken?.IsCancellationRequested == true) { }
        catch (Exception exception)
        {
            if (ExportRequestIsCurrent(request))
                ExportError(HistoryError(exception.Message));
        }
    }
    internal static string FreshExportDestination(string parent, ResourceId id)
    {
        string identity = id.Source + "-" + id.Board + "-" + id.Thread;
        string safe = new(identity.Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' ? character : '_').Take(120).ToArray());
        string stem = Path.Combine(parent, "meowchan-" + safe + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        string candidate = stem;
        for (int suffix = 2; Directory.Exists(candidate) || File.Exists(candidate); suffix++) candidate = stem + "-" + suffix;
        return candidate;
    }
    private PreviousExport? SelectedExport => Control<ComboBox>("ArchiveExportHistory").SelectedItem as PreviousExport;
    private bool UpdatingExport => Control<RadioButton>("ArchiveExportUpdate").IsChecked == true;
    private void UpdateExportMode()
    {
        if (_exportCard == null) return;
        bool updating = UpdatingExport;
        TextBox target = Control<TextBox>("ArchiveExportDestination");
        if (updating && SelectedExportDestination != null)
        {
            if (target.IsEnabled) _exportNewDestination = target.Text ?? _exportNewDestination;
            target.Text = SelectedExportDestination;
        }
        else if (!target.IsEnabled && !_exportRunning) target.Text = _exportNewDestination;
        UpdateExportMediaSelection();
        UpdateExportActions();
    }
    private void UpdateExportMediaSelection()
    {
        CheckBox media = Control<CheckBox>("ArchiveExportMedia");
        if (!UpdatingExport)
        {
            if (_exportMediaSource != null)
            {
                _exportMediaSource = null;
                media.IsChecked = _exportNewIncludeMedia;
            }
            return;
        }

        if (SelectedExportDestination is not string destination) return;
        ArchiveExportMetadata? thread = SelectedExport?.Inspection?.Metadata;
        ArchiveCollectionExportMetadata? collection = SelectedCollectionExport?.Inspection?.Metadata;
        if ((thread?.ExportId ?? collection?.ExportId) is not Guid exportId ||
            (thread?.Generation ?? collection?.Generation) is not int generation) return;
        bool includeMedia = (thread?.Options ?? collection?.Options)?.IncludeMedia == true;
        var source = (destination, exportId, generation, includeMedia);
        // A history refresh for the same export must not undo an explicit checkbox edit.
        if (_exportMediaSource == source) return;
        if (_exportMediaSource == null) _exportNewIncludeMedia = media.IsChecked == true;
        _exportMediaSource = source;
        media.IsChecked = includeMedia;
    }
    private async void OnExportBrowse(object? sender, RoutedEventArgs e) => await PickExportFolderAsync(false);
    private async void OnExportAssociate(object? sender, RoutedEventArgs e) => await PickExportFolderAsync(true);
    private async Task PickExportFolderAsync(bool associate)
    {
        if (!_available || _ended || _lifetime.IsCancellationRequested || _exportRunning || _exportPicking || _exportLoading || _exportThread == null) return;
        ResourceId id = _exportThread; int request = _exportRequest;
        _exportPicking = true; UpdateExportActions();
        try
        {
            IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage == null || !storage.CanPickFolder) { ExportError(ArchiveExportStatusText.Localized("settings.pickerUnavailable")); return; }
            _exportPickerOpen = true;
            IReadOnlyList<IStorageFolder> folders;
            try { folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Texts.T(associate ? "export.associate" : "archive.exportBrowse"), AllowMultiple = false }); }
            finally { _exportPickerOpen = false; }
            try
            {
                if (!ExportRequestIsCurrent(request) || folders.Count == 0) return;
                string? parent = folders[0].TryGetLocalPath();
                if (parent == null) { ExportError(ArchiveExportStatusText.Localized("settings.pickerLocalOnly")); return; }
                await RememberExportDirectoryAsync(parent);
                if (!ExportRequestIsCurrent(request)) return;
                if (associate && HasSelectedExportHistory)
                {
                    if (IsCollectionExport) await Task.Run(() => CollectionExportHistory!.AssociateAsync(parent, _exportMembers!, _lifetime.Token));
                    else await Task.Run(() => ExportHistory!.AssociateAsync(parent, id, _lifetime.Token));
                    if (!ExportRequestIsCurrent(request)) return;
                    await ReloadSelectedExportHistoryAsync(id, request);
                }
                else
                {
                    string destination = await Task.Run(() => FreshSelectedExportDestination(parent, id));
                    if (!ExportRequestIsCurrent(request)) return;
                    _exportNewDestination = destination;
                    Control<TextBox>("ArchiveExportDestination").Text = destination;
                }
            }
            finally { foreach (IStorageFolder folder in folders) folder.Dispose(); }
        }
        catch (InvalidDataException exception) when (exception.Message == ExportHistoryLimits.LimitError)
        {
            if (ExportRequestIsCurrent(request)) ExportError(HistoryError(exception.Message, writing: true));
        }
        catch (Exception exception) { if (ExportRequestIsCurrent(request)) ExportError(exception.Message); }
        finally { if (request == _exportRequest) { _exportPicking = false; if (!_ended) UpdateExportActions(); } }
    }
    private async void OnExportStart(object? sender, RoutedEventArgs e)
    {
        if (!_available || _ended || _lifetime.IsCancellationRequested || _exportRunning || _exportPicking || _exportLoading || _exportThread == null || _openReader == null) return;
        if (_exportFormat == ExportFormat.LinkList) { await StartLinkListReviewAsync(); return; }
        _exportPrimaryClose = false;
        if (IsCollectionExport) { await StartCollectionExportAsync(); return; }
        ResourceId id = _exportThread;
        int request = _exportRequest;
        string destination = Control<TextBox>("ArchiveExportDestination").Text ?? string.Empty;
        ArchiveHtmlExportOptions options = new(Control<CheckBox>("ArchiveExportMedia").IsChecked == true)
        {
            Language = Texts.Language
        };
        bool updating = UpdatingExport;
        PreviousExport? previous = SelectedExport;
        bool preserve = Control<CheckBox>("ArchiveExportBackup").IsChecked == true;
        if (updating && (previous?.Inspection == null || !preserve)) { ExportStatus(ArchiveExportStatusText.Localized("export.confirm")); return; }
        _exportRunning = true; LastExport = null;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _exportCancellation = cancellation; ExportError(string.Empty); UpdateExportActions(); UpdateActions(); ExportStatus(ArchiveExportStatusText.Localized("archive.exportWorking"));
        try
        {
            await using ArchiveReader reader = await Task.Run(() => _openReader(cancellation.Token));
            if (!ExportRequestIsCurrent(request) || !ReferenceEquals(_exportCancellation, cancellation) || cancellation.IsCancellationRequested) return;
            Progress<ArchiveHtmlExportProgress> progress = new(value =>
            {
                if (ExportRequestIsCurrent(request) && ReferenceEquals(_exportCancellation, cancellation)
                    && !cancellation.IsCancellationRequested && !_exportFinalizing)
                    ExportStatus(ArchiveExportStatusText.Localized(value.Phase == ArchiveHtmlExportPhase.ReadingMedia ? "archive.exportReading" : "archive.exportProgress", value.PostsWritten, value.FilesCopied));
            });
            ArchiveHtmlExportResult result = await Task.Run(() => updating
                ? ArchiveHtmlExporter.UpdateAsync(reader, id, destination, previous!.Inspection!.Metadata.ExportId, previous.Inspection.Metadata.Generation, options, preserve, progress, cancellation.Token, expectedObservedFingerprint: previous.Inspection.ObservedFingerprint)
                : ArchiveHtmlExporter.ExportAsync(reader, id, destination, options, progress, cancellation.Token));
            // A returned result is already published; a late Cancel must not discard it.
            if (!ExportRequestIsCurrent(request) || !ReferenceEquals(_exportCancellation, cancellation)) return;
            LastExport = result;
            _exportFinalizing = true;
            ExportStatus(ArchiveExportStatusText.SingleResult(result));
            UpdateExportActions();
            if (ExportHistory != null)
            {
                try
                {
                    ArchiveExportOperationResult recorded = await Task.Run(() => ExportHistory.RecordPublishedAsync(result));
                    if (!ExportRequestIsCurrent(request)) return;
                    if (!recorded.HistoryRecorded) ExportError(HistoryError(recorded.HistoryError, writing: true));
                    else await ReloadExportHistoryAsync(id, request);
                }
                catch (Exception exception) { if (ExportRequestIsCurrent(request)) ExportError(HistoryError(exception.Message, writing: true)); }
            }
            if (ExportRequestIsCurrent(request))
            {
                MarkExportSucceeded();
                BackgroundNotification?.Invoke(new SystemNotificationRequest(
                    SystemNotificationKind.Export,
                    Texts.T("systemNotify.export.title"),
                    Texts.T("systemNotify.export.htmlBody", result.PostCount, result.FileCount),
                    Tag: "export:html"));
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { if (ExportRequestIsCurrent(request)) ExportStatus(ArchiveExportStatusText.Localized("archive.exportCancelled")); }
        catch (Exception exception)
        {
            if (ExportRequestIsCurrent(request) && ReferenceEquals(_exportCancellation, cancellation))
            {
                if (cancellation.IsCancellationRequested) { ExportStatus(ArchiveExportStatusText.Localized("archive.exportCancelled")); return; }
                // The failure replaces the progress line: "Preparing export…" must not stay under the error.
                ExportStatus(string.Empty);
                ExportError(ArchiveExportStatusText.Failed(exception.Message));
                // An unsuccessful replacement can leave the old generation unavailable or
                // restored elsewhere. Never keep offering the pre-attempt inspection.
                if (updating)
                {
                    ComboBox history = Control<ComboBox>("ArchiveExportHistory");
                    if (history.ItemsSource is PreviousExport[] choices)
                    {
                        int selected = history.SelectedIndex;
                        history.ItemsSource = choices.Select(item => item with { Inspection = null }).ToArray();
                        history.SelectedIndex = selected;
                    }
                    await ReloadExportHistoryAsync(id, request);
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_exportCancellation, cancellation))
            {
                _exportCancellation = null; _exportRunning = false; _exportFinalizing = false;
                if (!_ended) { UpdateExportActions(); UpdateActions(); }
            }
        }
    }
    private void UpdateExportActions()
    {
        if (_exportCard == null) return;
        Control<Ursa.Controls.LoadingIcon>("ArchiveExportLoading").IsLoading = Control<Ursa.Controls.LoadingIcon>("ArchiveExportLoading").IsVisible = _exportRunning || _exportPicking || _exportLoading || _exportResolving;
        bool ready = ExportRequestIsCurrent(_exportRequest) && !_exportRunning && !_exportPicking && !_exportLoading && !_exportResolving && _exportThread != null;
        Control<Button>("ArchiveExportStart").IsEnabled = ready;
        Control<Button>("ArchiveExportBrowse").IsEnabled = ready && !UpdatingExport;
        Control<Button>("ArchiveExportAssociate").IsEnabled = ready && HasSelectedExportHistory;
        Control<Button>("ArchiveExportLegacyFind").IsEnabled = ready;
        ComboBox legacy = Control<ComboBox>("ArchiveExportLegacy");
        legacy.IsEnabled = ready;
        legacy.IsVisible = legacy.ItemCount > 0;
        Button legacyAssociate = Control<Button>("ArchiveExportLegacyAssociate");
        legacyAssociate.IsVisible = legacy.IsVisible;
        legacyAssociate.IsEnabled = ready && legacy.SelectedItem != null && ExportHistory != null;
        Control<Button>("ArchiveExportPrevious").IsEnabled = ready && HasSelectedExportInspection;
        bool known = SelectedExportDestination != null;
        Control<ComboBox>("ArchiveExportHistory").IsVisible = known;
        Control<TextBlock>("ArchiveExportHistoryLabel").IsVisible = known;
        Control<Button>("ArchiveExportPrevious").IsVisible = known;
        Control<Button>("ArchiveExportAssociate").IsVisible = known;
        Control<RadioButton>("ArchiveExportNew").IsVisible = known;
        Control<RadioButton>("ArchiveExportUpdate").IsVisible = known;
        Control<ComboBox>("ArchiveExportHistory").IsEnabled = ready;
        Control<RadioButton>("ArchiveExportNew").IsEnabled = ready;
        Control<RadioButton>("ArchiveExportUpdate").IsEnabled = ready && HasSelectedExportInspection;
        Control<TextBox>("ArchiveExportDestination").IsEnabled = ready && !UpdatingExport;
        Control<CheckBox>("ArchiveExportMedia").IsEnabled = ready;
        Control<CheckBox>("ArchiveExportBackup").IsEnabled = ready;
        Control<CheckBox>("ArchiveExportBackup").IsVisible = UpdatingExport;
        Control<Button>("ArchiveExportOpen").IsEnabled = ready && PublishedExportDirectory != null;
        Control<Button>("ArchiveExportClose").IsEnabled = !_exportFinalizing;
        Control<Button>("ArchiveExportHeaderClose").IsEnabled = !_exportFinalizing;
        Control<Control>("ArchiveExportLegacySection").IsVisible = !IsCollectionExport;
        ApplyExportFormat();
        LocalizeExport();
    }
    private void OnExportClose(object? sender, RoutedEventArgs e)
    {
        if (_exportFinalizing) return;
        if (_exportRunning) { _exportCancellation?.Cancel(); ExportStatus(ArchiveExportStatusText.Localized("archive.exportCancelling")); return; }
        if (_exportPicking)
        {
            if (!_exportPickerOpen && _exportLookupCancellation is { } lookup) { lookup.Cancel(); ExportStatus(ArchiveExportStatusText.Localized("archive.exportCancelling")); }
            return;
        }
        _exportLookupCancellation?.Cancel();
        ++_exportRequest; _exportLoading = false; _exportResolving = false; ArchiveExportDialog.IsVisible = false;
        EndExportDialog();
        UpdateActions();
        Action? closed = _exportClosed; _exportClosed = null;
        if (closed != null) closed(); else RestoreExportCloseFocus();
    }
    private void RestoreExportCloseFocus()
    {
        Control? fallback = ActionOriginFocusTarget(_exportOrigin);
        Control? preferred = ExportWorkItemFocusTarget();
        if (preferred is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && preferred.Focus())
            return;
        fallback?.Focus();
    }
    private Control? ExportWorkItemFocusTarget()
    {
        if (_exportOrigin is not { } origin) return null;
        if (ReferenceEquals(origin, ArchivePageMenu) || ReferenceEquals(origin, ArchiveResultActions.More))
            return ActionOriginFocusTarget(ArchiveResultsExport);
        if (ReferenceEquals(origin, ArchiveReaderPageMenu))
            return ActionOriginFocusTarget(ArchiveListPane.IsVisible ? ArchiveResultsExport : ExportArchiveButton);
        if (ReferenceEquals(origin, ReaderToolbar.More))
            return ActionOriginFocusTarget(ExportArchiveButton);
        return null;
    }
    private async void OnExportOpen(object? sender, RoutedEventArgs e)
    { if (ExportRequestIsCurrent(_exportRequest) && !_exportRunning && !_exportPicking && !_exportLoading && PublishedExportDirectory is string destination) await TryOpenExportFolderAsync(destination); }
    private void OnExportPrevious(object? sender, RoutedEventArgs e)
    {
        if (!ExportRequestIsCurrent(_exportRequest)) return;
        if (IsCollectionExport) { OpenActions.Start(OpenPreviousCollectionExportAsync, "archive.export.previous"); return; }
        if (_exportRunning || _exportPicking || _exportLoading || SelectedExport == null || _exportThread == null) return;
        PreviousExport previous = SelectedExport;
        if (previous.Inspection == null) return;
        ArchiveExportInspection expected = previous.Inspection;
        string destination = previous.Destination; ResourceId id = _exportThread;
        OpenActions.Start(() => InspectAndOpenExportAsync(async token =>
        {
            ArchiveExportInspection current = await ArchiveHtmlExporter.InspectAsync(destination, id, token);
            return current.Metadata.ExportId == expected.Metadata.ExportId && current.Metadata.Generation == expected.Metadata.Generation
                ? destination : null;
        }), "archive.export.previous");
    }
    private async Task InspectAndOpenExportAsync(Func<CancellationToken, Task<string?>> inspect)
    {
        int request = _exportRequest;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = cancellation.Token;
        _exportLookupCancellation = cancellation;
        _exportPicking = true; UpdateExportActions();
        try
        {
            string? destination = await Task.Run(() => inspect(token), token);
            if (ExportInspectionCompletedForTests is { } completed) await completed(token);
            token.ThrowIfCancellationRequested();
            if (!ExportRequestIsCurrent(request)) return;
            if (destination == null)
            {
                ExportError(ArchiveExportStatusText.Localized("export.openFailed",
                    ArchiveExportStatusText.Localized("export.changed")));
                return;
            }
            await OpenExportFolderAsync(destination);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { if (ExportRequestIsCurrent(request)) ExportStatus(ArchiveExportStatusText.Localized("archive.exportCancelled")); }
        catch (Exception exception) { if (ExportRequestIsCurrent(request)) ExportError(ArchiveExportStatusText.Localized("export.openFailed", exception.Message)); }
        finally { FinishExportLookup(cancellation); }
    }
    private void FinishExportLookup(CancellationTokenSource cancellation)
    {
        if (!ReferenceEquals(_exportLookupCancellation, cancellation)) return;
        _exportLookupCancellation = null;
        _exportPicking = false;
        if (!_ended) UpdateExportActions();
    }
    private async void OnExportLegacyFind(object? sender, RoutedEventArgs e)
    {
        if (!ExportRequestIsCurrent(_exportRequest) || _exportRunning || _exportPicking || _exportLoading || _exportThread == null) return;
        ResourceId id = _exportThread; int request = _exportRequest;
        string target = Control<TextBox>("ArchiveExportDestination").Text ?? string.Empty;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken lookup = cancellation.Token;
        _exportLookupCancellation = cancellation;
        _exportPicking = true; UpdateExportActions();
        try
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(target))!;
            var candidates = FindLegacyExportCandidatesAsync is { } find
                ? await find(parent, id, lookup)
                : await Task.Run(() => ArchiveExportLegacy.FindCandidates(parent, id, lookup), lookup);
            lookup.ThrowIfCancellationRequested();
            if (!ExportRequestIsCurrent(request)) return;
            Control<ComboBox>("ArchiveExportLegacy").ItemsSource = candidates.Select(candidate => candidate.Directory).ToArray();
            Control<ComboBox>("ArchiveExportLegacy").SelectedIndex = candidates.Count > 0 ? 0 : -1;
            ExportStatus(candidates.Count == 0 ? ArchiveExportStatusText.Localized("export.legacyNone") : ArchiveExportStatusText.Counted("export.legacyFound", candidates.Count));
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        { if (ExportRequestIsCurrent(request)) ExportStatus(ArchiveExportStatusText.Localized("archive.exportCancelled")); }
        catch (Exception exception) { if (ExportRequestIsCurrent(request)) ExportError(exception.Message); }
        finally { FinishExportLookup(cancellation); }
    }
    private async void OnExportLegacyAssociate(object? sender, RoutedEventArgs e)
    {
        if (!ExportRequestIsCurrent(_exportRequest) || _exportRunning || _exportPicking || _exportLoading || _exportResolving ||
            _exportThread == null || ExportHistory is not { } history || _openReader is not { } openReader ||
            Control<ComboBox>("ArchiveExportLegacy").SelectedItem is not string destination) return;
        ResourceId id = _exportThread; int request = _exportRequest;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = cancellation.Token;
        _exportCancellation = cancellation;
        _exportRunning = true;
        ExportError(string.Empty);
        ExportStatus(ArchiveExportStatusText.Localized("archive.exportWorking"));
        UpdateExportActions();
        UpdateActions();
        bool markerCommitted = _exportLegacyMarkerOnlyDestination == destination;
        try
        {
            if (!markerCommitted)
            {
                await using ArchiveReader reader = await Task.Run(() => openReader(token), token);
                if (!ExportRequestIsCurrent(request)) return;
                await Task.Run(() => ArchiveExportLegacy.AdoptAsync(reader, id, destination, token), token);
                markerCommitted = true;
                if (ExportRequestIsCurrent(request)) _exportLegacyMarkerOnlyDestination = destination;
            }
            if (!ExportRequestIsCurrent(request)) return;
            await Task.Run(() => history.AssociateAsync(destination, id, token), token);
            if (!ExportRequestIsCurrent(request)) return;
            _exportLegacyMarkerOnlyDestination = null;
            await ReloadExportHistoryAsync(id, request, token);
            if (ExportRequestIsCurrent(request)) ExportStatus(ArchiveExportStatusText.Localized("export.legacyAssociated"));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (ExportRequestIsCurrent(request))
                ExportStatus(ArchiveExportStatusText.Localized(markerCommitted ? "export.legacyHistoryCancelled" : "archive.exportCancelled"));
        }
        catch (Exception exception)
        {
            if (!ExportRequestIsCurrent(request)) return;
            if (markerCommitted)
            {
                ExportStatus(ArchiveExportStatusText.Localized("export.legacyMarked"));
                ExportError(HistoryError(exception.Message, writing: true));
            }
            else
            {
                ExportStatus(string.Empty);
                ExportError(ArchiveExportStatusText.Failed(exception.Message));
            }
        }
        finally
        {
            _exportCancellation = null;
            _exportRunning = false;
            if (!_ended) { UpdateExportActions(); UpdateActions(); }
        }
    }
    private static ArchiveExportStatusText HistoryError(string? error, bool writing = false) => error == ExportHistoryLimits.LimitError
        ? ArchiveExportStatusText.Localized(writing ? "export.historyWriteLimit" : "export.historyLimit")
        : ArchiveExportStatusText.Localized("export.historyError", error);
    private Task OpenExportFolderAsync(string destination)
    {
        if (OpenExportFolder != null) return OpenExportFolder(destination);
        _openFolder?.Invoke(destination);
        return Task.CompletedTask;
    }
    private async Task TryOpenExportFolderAsync(string destination)
    {
        if (!ExportRequestIsCurrent(_exportRequest)) return;
        int request = _exportRequest;
        _exportPicking = true; UpdateExportActions();
        try { await OpenExportFolderAsync(destination); }
        catch (Exception exception) { if (ExportRequestIsCurrent(request)) ExportError(ArchiveExportStatusText.Localized("export.openFailed", exception.Message)); }
        finally { if (request == _exportRequest) { _exportPicking = false; if (!_ended) UpdateExportActions(); } }
    }
    private void OnExportKeyDown(object? sender, KeyEventArgs e)
    { if (e.Handled || MeowChan.Desktop.Commands.ShortcutService.IsCapturing) return;
      // Escape is the overlay policy (OverlayFrame): the same close as the cross and the footer button, which cancels a running export.
      if (MeowChan.Desktop.Controls.OverlayFrame.TryHandleEscape(e, () => OnExportClose(sender, e))) return;
      // Enter in the destination box is the keyboard form of the primary button: "Export", or
      // "Close" right after a success until the destination is edited again.
      if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && e.Source is TextBox { Name: "ArchiveExportDestination" }
          && _exportCard != null && _exportPrimaryClose && !_exportRunning)
      { e.Handled = true; OnExportClose(sender, e); }
      else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && e.Source is TextBox { Name: "ArchiveExportDestination" }
          && _exportCard != null && Control<Button>("ArchiveExportStart").IsEnabled)
      { e.Handled = true; OnExportStart(sender, e); }
      else if (_exportCard != null) MeowChan.Desktop.Commands.CommandBindings.RouteVisibleActions(_exportCard, e); }
}
