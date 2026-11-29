using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private readonly record struct InspectorMediaStamp(long Watch, ResourceId Thread, string Directory, DateTimeOffset? Capture, int Saved, int Transferred);
    private static readonly TimeSpan InspectorMediaDebounce = TimeSpan.FromMilliseconds(175);
    private InspectorMediaStamp? _inspectorMediaStamp;
    private CancellationTokenSource? _inspectorMediaRead;
    private GalleryEntry[] _inspectorMediaEntries = Array.Empty<GalleryEntry>();
    private bool _inspectorMediaExpanded = true;
    private bool _inspectorShortWindow;
    private bool _inspectorMediaNeedsRead;
    private int _inspectorMediaVisit;
    private string? _inspectorMediaNoticeKey;

    private Control? _inspectorMediaDown, _inspectorMediaRight;

    private void InitializeInspectorMedia()
    {
        _inspectorMediaDown = CommandBindings.NamedIcon("chevron-down", 12);
        _inspectorMediaRight = CommandBindings.NamedIcon("chevron-right", 12);
        InspectorMediaGrid.UseDecodeGate(_archivePage?.ListThumbnailGate ?? new ThumbnailDecodeGate(ThumbnailDecodeGate.ArchiveSlots));
        InspectorMediaGrid.OpenRequested += OpenInspectorTile;
        InspectorTileCount.Minimum = Config.InspectorTileCountMinimum;
        InspectorTileCount.Maximum = Config.InspectorTileCountMaximum;
        InspectorTileSize.Minimum = Config.InspectorTileSizeMinimum;
        InspectorTileSize.Maximum = Config.InspectorTileSizeMaximum;
        InspectorTileSize.Increment = 4;
        InspectorMediaSkeleton.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel());
        InspectorMediaSkeleton.ItemTemplate = new FuncDataTemplate<int>((size, _) =>
            new Border { Classes = { "inspector-preview-tile" }, Width = size, Height = size, Margin = new Avalonia.Thickness(0, 0, 4, 4) });
    }

    private void LocalizeInspectorMedia()
    {
        SetInspectorIcon(InspectorMediaSettings, "sliders", "detail.previewSettings");
        InspectorMediaShowAll.Content = Texts.T("detail.showAll");
        ToolTip.SetTip(InspectorMediaShowAll, Texts.T("detail.showAll"));
        AutomationProperties.SetName(InspectorMediaGrid, Texts.T("detail.media"));
        InspectorMediaNotice.Text = _inspectorMediaNoticeKey == null ? string.Empty : Texts.T(_inspectorMediaNoticeKey);
        InspectorMediaGrid.RefreshTileNames();
        RefreshInspectorMediaHeading();
    }

    private void RefreshInspectorMediaHeading()
    {
        string label = _inspectorMediaEntries.Length == 0 ? Texts.T("detail.media") : Texts.T("detail.mediaCount", _inspectorMediaEntries.Length);
        string description = Texts.T(_inspectorMediaExpanded ? "detail.previewCollapse" : "detail.previewExpand");
        InspectorMediaHeading.Text = label;
        InspectorMediaChevron.Content = _inspectorMediaExpanded ? _inspectorMediaDown : _inspectorMediaRight;
        InspectorMediaToggle.IsChecked = _inspectorMediaExpanded;
        SetInspectorControlText(InspectorMediaToggle, label + " · " + description, description);
    }

    private void ApplyInspectorHeight(bool shortWindow)
    {
        SizeInspectorSummary();
        if (_inspectorShortWindow == shortWindow) return;
        _inspectorShortWindow = shortWindow;
        _inspectorMediaExpanded = !shortWindow;
        if (WorkspaceInspector.IsVisible) RefreshWorkspaceInspector();
    }

    private void SizeInspectorSummary()
    {
        double height = WorkspaceInspector.Bounds.Height;
        if (height > 0)
            InspectorSummaryScroll.MaxHeight = Math.Max(96, height - (InspectorMediaBody.IsVisible ? 208 : InspectorMediaHeader.IsVisible ? 158 : 112));
    }

    private void OnInspectorMediaToggleClick(object? sender, RoutedEventArgs e)
    {
        _inspectorMediaExpanded = InspectorMediaToggle.IsChecked == true;
        RefreshWorkspaceInspector();
    }

    private void OnInspectorMediaSettingsOpening(object? sender, EventArgs e)
    {
        InspectorTileCountLabel.Text = Texts.T("detail.tileCount");
        InspectorTileSizeLabel.Text = Texts.T("detail.tileSize");
        InspectorMediaApply.Content = Texts.T("settings.save");
        InspectorTileCount.Value = _config.InspectorTileCount;
        InspectorTileSize.Value = _config.InspectorTileSize;
    }

    private async void OnInspectorMediaSettingsSave(object? sender, RoutedEventArgs e)
    {
        if (InspectorTileCount.Value is not decimal count || InspectorTileSize.Value is not decimal size
            || count != decimal.Truncate(count) || size != decimal.Truncate(size) || !InspectorMediaApply.IsEnabled) return;
        InspectorMediaApply.IsEnabled = false;
        try
        {
            await _session.SaveViewPreferencesAsync(config =>
            {
                config.InspectorTileCount = (int)count;
                config.InspectorTileSize = (int)size;
            });
            if (_isClosing) return;
            InspectorMediaSettings.Flyout?.Hide();
            RefreshWorkspaceInspector();
        }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.preview-settings")) { }
        finally { InspectorMediaApply.IsEnabled = true; }
    }

    private bool CanShowInspectorMedia() => _workspaceInitialized && !_isClosing && !_galleryCoversWorkspace
        && WorkspaceInspector.IsVisible && _selectedPage == WorkspacePage.Downloads;

    private void RefreshInspectorMedia(ThreadRow? row)
    {
        InspectorMediaHeader.IsVisible = row != null;
        InspectorMediaBody.IsVisible = row != null && _inspectorMediaExpanded;
        SizeInspectorSummary();
        if (row == null || !CanShowInspectorMedia())
        {
            ClearInspectorMedia();
            return;
        }
        InspectorMediaShowAll.IsEnabled = _restoreCompleted && !WorkspaceCommandBusy && !_selectionCommandRunning;
        InspectorMediaGrid.SetTileSize(_config.InspectorTileSize);
        if (_inspectorMediaStamp is { } previous && previous.Watch != row.WatchId) ClearInspectorMedia();
        bool paused = !_inspectorMediaExpanded;
        InspectorMediaGrid.SetDecodePaused(paused);
        if (paused)
        {
            if (_inspectorMediaRead != null) _inspectorMediaNeedsRead = true;
            CancelInspectorMediaRead();
            RefreshInspectorMediaHeading();
            return;
        }

        ThreadSnapshot snapshot = row.Snapshot;
        InspectorMediaStamp stamp = new(row.WatchId, snapshot.Id, snapshot.DownloadDirectory,
            snapshot.Content?.LastCapturedAt, row.CompletedMedia, snapshot.CompletedMedia);
        if (_inspectorMediaStamp == stamp && !_inspectorMediaNeedsRead)
        {
            if (_inspectorMediaRead == null) ApplyInspectorMediaEntries();
            return;
        }
        bool sameWatch = _inspectorMediaStamp?.Watch == stamp.Watch;
        if (!sameWatch) ClearInspectorMedia();
        else CancelInspectorMediaRead();
        _inspectorMediaStamp = stamp;
        _inspectorMediaNeedsRead = false;
        if (_inspectorMediaEntries.Length == 0)
        {
            InspectorMediaSkeleton.ItemsSource = Enumerable.Repeat(_config.InspectorTileSize, 3).ToArray();
            SetInspectorMediaNotice("detail.previewLoading");
        }
        _inspectorMediaRead = new CancellationTokenSource();
        _ = LoadInspectorMediaAsync(stamp, _inspectorMediaRead.Token);
    }

    private async Task LoadInspectorMediaAsync(InspectorMediaStamp stamp, CancellationToken token)
    {
        try
        {
            await Task.Delay(InspectorMediaDebounce, token);
            GalleryEntry[] entries = await Task.Run(async () =>
            {
                if (BooruMediaIdentity.IsBooruThread(stamp.Thread) && ReadLocalGalleryBoundary()?.Allows(stamp.Thread) == false)
                    return Array.Empty<GalleryEntry>();
                await using ArchiveReader reader = await _session.OpenArchiveReaderAsync(token).ConfigureAwait(false);
                ArchivedThreadView? thread = await reader.ReadThreadAsync(stamp.Thread, token).ConfigureAwait(false);
                if (thread == null) return Array.Empty<GalleryEntry>();

                List<MediaAssetSnapshot> manifests = new();
                foreach (string directory in thread.MediaDirectories)
                    manifests.Add(await MediaAssetReader.OpenAsync(directory, token).ConfigureAwait(false));
                token.ThrowIfCancellationRequested();
                GalleryThreadResult result = GallerySelection.Build(thread, manifests, includeOtherMedia: true);
                if (result.Warnings.Count > 0 && result.Entries.Count == 0)
                    throw new IOException(result.Warnings[0]);
                return result.Entries.Where(entry => entry.Kind is SavedMediaKind.Image or SavedMediaKind.Video).ToArray();
            }, token);
            if (token.IsCancellationRequested || !CanShowInspectorMedia()) return;
            CancelInspectorMediaRead();
            // The catalog may have changed while the archive reader was on a worker.
            _inspectorMediaEntries = entries.Length > 0 && !AllowsLocalGalleryEntry(entries[0]) ? Array.Empty<GalleryEntry>() : entries;
            _inspectorAppliedTileCount = -1;
            ApplyInspectorMediaEntries();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (token.IsCancellationRequested || !CanShowInspectorMedia()) return;
            CancelInspectorMediaRead();
            Serilog.Log.Warning(error, "Could not read Downloads media previews for watch {Watch}.", stamp.Watch);
            SetInspectorMediaNotice("detail.previewError");
        }
    }

    private int _inspectorAppliedTileCount = -1;

    private void ApplyInspectorMediaEntries()
    {
        int tileCount = Math.Min(_config.InspectorTileCount, _inspectorMediaEntries.Length);
        if (_inspectorAppliedTileCount != tileCount || _inspectorMediaNoticeKey == "detail.previewLoading")
        {
            _inspectorAppliedTileCount = tileCount;
            InspectorMediaGrid.SetEntries(_inspectorMediaEntries, tileCount);
            SetInspectorMediaNotice(tileCount == 0 ? "detail.previewEmpty" : null);
            RefreshInspectorMediaHeading();
        }
    }

    private void SetInspectorMediaNotice(string? key)
    {
        _inspectorMediaNoticeKey = key;
        InspectorMediaGrid.IsVisible = _inspectorMediaEntries.Length > 0;
        InspectorMediaSkeleton.IsVisible = key == "detail.previewLoading";
        InspectorMediaNotice.IsVisible = key != null;
        InspectorMediaNotice.Text = key == null ? string.Empty : Texts.T(key);
    }

    private void CancelInspectorMediaRead()
    {
        if (_inspectorMediaRead == null) return;
        _inspectorMediaRead.Cancel();
        _inspectorMediaRead.Dispose();
        _inspectorMediaRead = null;
    }

    private void ClearInspectorMedia()
    {
        if (_inspectorMediaStamp == null && _inspectorMediaRead == null && _inspectorMediaEntries.Length == 0
            && _inspectorMediaNoticeKey == null) return;
        CancelInspectorMediaRead();
        _inspectorMediaStamp = null;
        ++_inspectorMediaVisit;
        _inspectorMediaNeedsRead = false;
        _inspectorMediaEntries = Array.Empty<GalleryEntry>();
        _inspectorAppliedTileCount = -1;
        InspectorMediaGrid.ClearEntries();
        SetInspectorMediaNotice(null);
        RefreshInspectorMediaHeading();
    }

    private void PauseInspectorForGallery(bool covers)
    {
        if (covers)
        {
            InspectorMediaGrid.SetDecodePaused(true);
            if (_inspectorMediaRead != null) _inspectorMediaNeedsRead = true;
            CancelInspectorMediaRead();
        }
        else if (CanShowInspectorMedia()) RefreshWorkspaceInspector();
    }

    private void RefreshInspectorContentBoundary()
    {
        if (_inspectorMediaStamp is not { } stamp || !BooruMediaIdentity.IsBooruThread(stamp.Thread)) return;
        ClearInspectorMedia();
        if (CanShowInspectorMedia()) RefreshWorkspaceInspector();
    }

    private async void OpenInspectorTile(GalleryEntry entry, ListBoxItem origin)
    {
        InspectorMediaStamp? stamp = _inspectorMediaStamp;
        int visit = _inspectorMediaVisit;
        bool Current() => visit == _inspectorMediaVisit && stamp != null && CanShowInspectorMedia() && !RowCommandBusy
            && DownloadsTabs.SelectedIndex == 0 && SelectedThreads().Length == 1
            && LeadThread?.WatchId == stamp.Value.Watch && _inspectorMediaExpanded
            && _inspectorMediaEntries.Any(candidate => candidate.EntryKey == entry.EntryKey);
        if (!Current()) return;
        try { await OpenMediaGalleryAsync(_inspectorMediaEntries, entry.EntryKey, origin, stillRequested: Current); }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.preview-gallery")) { }
    }
}
