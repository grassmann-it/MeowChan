using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Interfaces;

namespace MeowChan;

public partial class ArchivePage
{
    private DesktopSessionHost? _readerDownloadSession;
    private Button? _readerDownloadButton;
    private TextBlock? _readerDownloadLabel;
    private Border? _readerWatchDot;
    private MenuItem? _readerDownloadNote;
    private long? _readerDownloadMenuWatchId;

    internal Action? MediaReturn { get; set; }
    private string _mediaReturnLabelKey = "nav.media";
    internal string MediaReturnLabel => Texts.T(_mediaReturnLabelKey);

    internal void ShowMediaReturn(bool visible, string labelKey = "nav.media")
    {
        ArchiveMediaReturn.IsVisible = visible;
        UpdateReaderOriginChrome();
        if (_mediaReturnLabelKey == labelKey) return;
        _mediaReturnLabelKey = labelKey;
        ApplyMediaReturnLabel();
    }

    private void ApplyMediaReturnLabel()
    {
        CommandBindings.ApplyLabeled(ArchiveMediaReturn, "media.return", MediaReturnLabel);
        if (ArchiveMediaReturn.Content is IconLabel label) label.LabelGap = WorkspaceMetrics.IconTextGapCompact;
    }

    private Button ReaderOriginButton => ArchiveGalleryReturn.IsVisible ? ArchiveGalleryReturn
        : ArchiveMediaReturn.IsVisible ? ArchiveMediaReturn : ArchiveCloseReader;

    private void UpdateReaderOriginChrome()
    {
        ReaderHeaderBar.UseOriginLayout = _largeReader;
        ReaderHeaderBar.Classes.Set("reader-origin-header", _largeReader);
        ArchiveCloseReader.IsVisible = _largeReader && !ArchiveMediaReturn.IsVisible && !ArchiveGalleryReturn.IsVisible;
    }
    private void OnMediaReturnClick(object? sender, RoutedEventArgs e) => MediaReturn?.Invoke();

    internal static string ReaderHeaderMetadata(int postCount, DateTimeOffset? captured, DateTimeOffset now) =>
        captured is { } time
            ? Texts.Count("archive.reader.header.posts", postCount) + " · " + TimestampText.List(time, now)
            : Texts.T("archive.mediaOnly");

    private void RefreshReaderHeaderMetadata(string viewStatus, DateTimeOffset now)
    {
        string? detail = null;
        if (_thread is { } thread)
        {
            int count = thread.PostCount;
            DateTimeOffset? captured = thread.Summary.LastCapturedAt;
            string source = ReaderSourceLabel(thread.Summary.SourceState);
            string exact = captured is { } timestamp
                ? Texts.Count("archive.captured", count, TimestampText.Detail(timestamp), count)
                : Texts.T("archive.mediaOnly");
            detail = exact + " · " + source + viewStatus;
            if (_largeReader) RefreshLargeReaderPosition();
            else ArchiveReaderStatus.Text = "· " + ReaderHeaderMetadata(count, captured, now) + viewStatus;
        }
        else
        {
            ArchiveReaderStatus.Text = string.Empty;
        }
        ReaderHeaderMetadataLine.IsVisible = detail != null;
        ToolTip.SetTip(ArchiveReaderStatus, detail == null ? null : detail + Environment.NewLine + Texts.T("archive.partial"));
        AutomationProperties.SetHelpText(ArchiveReaderStatus, detail ?? string.Empty);
        RefreshReaderDownloadStatus();
        RefreshReaderWindowThreadTitle();
    }

    private static string ReaderSourceLabel(ThreadSourceState state) => Texts.T(state switch
    {
        ThreadSourceState.Archived => "archive.sourceArchived",
        ThreadSourceState.NotFound => "archive.sourceMissing",
        _ => "archive.sourceActive"
    });

    private void RefreshLargeReaderPosition()
    {
        if (_largeReader) ArchiveReaderStatus.Text = _readerPostId is { } id ? "#" + id : string.Empty;
    }

    private void InitializeReaderDownloadStatus()
    {
        TextBlock label = new() { TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        label.Classes.Add("tnum");
        Border dot = new() { Classes = { "reader-origin-watch-dot" }, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
        _readerWatchDot = dot;
        StackPanel status = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4, Children = { dot, label } };
        Button button = new()
        {
            Content = WorkspaceIcons.WithFlyoutChevron(status, compact: true),
            Classes = { "reader-origin-watch" },
            Margin = new Thickness(WorkspaceMetrics.Space4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false
        };
        PopupToggle.Prepare(button, "ReaderDownloadStatus");
        button.Focusable = true;
        button.Click += OnReaderDownloadStatusClick;
        ReaderHeaderMetadataLine.Children.Insert(0, button);
        DockPanel.SetDock(button, Dock.Right);
        _readerDownloadButton = button;
        _readerDownloadLabel = label;

        ArchiveReaderPane.AttachedToVisualTree += (_, _) =>
        {
            if (_ended || TopLevel.GetTopLevel(ArchiveReaderPane) is not MainWindow owner) return;
            _readerDownloadSession = owner.SessionHost;
            _readerDownloadSession.ProjectionPublished += OnProjectionPublished;
            RefreshReaderDownloadStatus();
        };
        ArchiveReaderPane.DetachedFromVisualTree += (_, _) => Detach();
        _lifetime.Token.Register(Detach);

        void OnProjectionPublished() => Dispatcher.UIThread.Post(RefreshReaderDownloadStatus, DispatcherPriority.Background);

        void Detach()
        {
            if (_readerDownloadSession != null) _readerDownloadSession.ProjectionPublished -= OnProjectionPublished;
            _readerDownloadSession = null;
            button.IsVisible = false;
            CloseReaderDownloadMenu();
        }
    }

    private DesktopThreadEntry? ReadReaderDownloadWatch(out bool paused)
    {
        DesktopSessionProjection? projection = _readerDownloadSession?.Projection;
        paused = projection?.IsPaused == true;
        return !_ended && _thread?.Summary.Id is { } id
            ? projection?.View.Threads.FirstOrDefault(entry => entry.Snapshot.Id == id)
            : null;
    }

    private void RefreshReaderDownloadStatus()
    {
        if (_readerDownloadButton is not { } button || _readerDownloadLabel is not { } label) return;
        DesktopThreadEntry? watch = ReadReaderDownloadWatch(out bool paused);
        bool hasSource = _largeReader && _thread != null;
        button.IsVisible = watch != null || hasSource;
        button.IsHitTestVisible = button.Focusable = watch != null;
        if (_readerWatchDot is { } dot)
        {
            dot.IsVisible = _largeReader;
            dot.Classes.Set("paused", paused);
            dot.Classes.Set("neutral", watch == null);
        }
        if (_readerDownloadMenuWatchId != null && _readerDownloadMenuWatchId != watch?.WatchId) CloseReaderDownloadMenu();
        if (watch == null)
        {
            if (hasSource && _thread is { } thread)
            {
                label.Text = ReaderSourceLabel(thread.Summary.SourceState);
                AutomationProperties.SetName(button, label.Text);
                ToolTip.SetTip(button, null);
            }
            return;
        }

        ThreadSnapshot snapshot = watch.Snapshot;
        string progress = Texts.T("reader.download.progress", snapshot.Work?.SavedMedia ?? snapshot.CompletedMedia,
            snapshot.Work?.ActiveMediaCount ?? snapshot.SelectedMedia);
        string status = Texts.T(paused ? "downloads.early.paused" : "work.watching");
        string visible = _largeReader ? status : progress;
        if (label.Text != visible) label.Text = visible;
        string name = _largeReader ? status + " · " + progress : progress;
        if (AutomationProperties.GetName(button) != name) AutomationProperties.SetName(button, name);
        if (!Equals(ToolTip.GetTip(button), progress)) ToolTip.SetTip(button, progress);
        if (_readerDownloadNote is not { Header: TextBlock note } item) return;
        string last = TimestampText.Detail(snapshot.LastCheckAtUtc) ?? Texts.T("readerThreadInfo.fact.never");
        string? next = ThreadRow.FormatNextCheck(snapshot, paused, DateTimeOffset.UtcNow).Length > 0
            ? TimestampText.Detail(snapshot.NextCheckAtUtc) : null;
        string details = string.Join(Environment.NewLine, progress, Texts.T("detail.infoLastCheck") + " · " + last,
            Texts.T("detail.infoNextCheck") + " · " + (next ?? "—"));
        if (note.Text == details) return;
        note.Text = details;
        AutomationProperties.SetName(item, details);
        ToolTip.SetTip(item, details);
    }

    private bool CloseReaderDownloadMenu() => _readerDownloadButton is { } button && PopupToggle.Close(button);

    private void OnReaderDownloadStatusClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || PopupToggle.ConsumeActivation(button) || !ThreadMenuReady
            || ReadReaderDownloadWatch(out _) is not { } watch) return;

        CloseReaderThreadMenu();
        MenuItem note = MediaMenuBuilder.Note(string.Empty);
        _readerDownloadNote = note;
        _readerDownloadMenuWatchId = watch.WatchId;
        ContextMenu menu = new()
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            ItemsSource = new Control[] { note, new Separator() }.Concat(BuildReaderDownloadMenuItems(watch)).ToArray()
        };
        AutomationProperties.SetName(menu, Texts.T("detail.infoDownloadStatus"));
        RefreshReaderDownloadStatus();
        button.ContextMenu = menu;
        PopupToggle.Track(button, menu);
        menu.Closed += (_, _) =>
        {
            _readerDownloadNote = null;
            _readerDownloadMenuWatchId = null;
            if (ReferenceEquals(button.ContextMenu, menu)) button.ContextMenu = null;
            ReturnFocusFromToolbarPopup(button, ReaderToolbar, ArchiveReaderPane, () => FocusReaderThreadMenu(button));
        };
        menu.Open(button);
    }
}
