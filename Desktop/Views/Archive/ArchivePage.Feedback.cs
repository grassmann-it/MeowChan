using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    // Display-only channels. Busy, request generations and cancellation remain owned by each operation.
    private readonly Dictionary<string, string> _operationErrors = new(StringComparer.Ordinal);
    // ARCH-DENSE-01: informational messages float over the content, so they expire instead of
    // covering the last rows indefinitely. Errors stay in the in-flow banner until resolved.
    private readonly DispatcherTimer _statusMessageTimer = new();
    private bool _statusMessageExpired;
    private bool _statusOverlayHovered;
    private string _archiveLoadingStatus = string.Empty;
    private StartupCapabilities _startupCapabilities = StartupCapabilities.Initial;
    internal Action? OpenStartupStatus { get; set; }


    internal static TimeSpan StatusMessageDuration(string text) =>
        TimeSpan.FromMilliseconds(Math.Clamp(5000 + 50 * text.Length, 5000, 15000));

    private void InitializeStatusOverlay()
    {
        ArchiveListPane.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty) RefreshArchiveLoadingStatus();
        };
        _statusMessageTimer.Tick += (_, _) => ExpireStatusMessage();
        Border overlay = ArchiveStatusOverlay;
        // Hovering keeps the message (and its tooltip) readable; leaving restarts its time.
        MeowChan.Desktop.TransientHover.Attach(overlay, over =>
        {
            _statusOverlayHovered = over;
            if (over) _statusMessageTimer.Stop();
            else if (!MeowChan.Desktop.TransientHover.WindowUsable(overlay)) ExpireStatusMessage();
            else RestartStatusMessageTimer();
        });
        // A click on the message dismisses it, so it never has to be waited out to reach what it covers.
        overlay.PointerPressed += (_, e) => { e.Handled = true; ExpireStatusMessage(); };
        bool subscribed = false;
        void OnStatusOverlayLayoutUpdated(object? sender, EventArgs e) { if (ArchiveStatusOverlay.IsVisible) PlaceStatusOverlay(); }
        void SubscribeLayout(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
        {
            if (subscribed) return;
            ArchiveSplit.LayoutUpdated += OnStatusOverlayLayoutUpdated;
            subscribed = true;
        }
        void UnsubscribeLayout(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
        {
            if (!subscribed) return;
            ArchiveSplit.LayoutUpdated -= OnStatusOverlayLayoutUpdated;
            subscribed = false;
        }
        ArchiveSplit.AttachedToVisualTree += SubscribeLayout;
        ArchiveSplit.DetachedFromVisualTree += UnsubscribeLayout;
    }

    private void BeginContentFeedback()
    {
        _operationErrors.Remove("content");
        _operationErrors.Remove("reference");
        _operationErrors.Remove("action");
        RenderOperationErrors();
    }
    private void ClearOperationError(string operation)
    {
        _operationErrors.Remove(operation);
        RenderOperationErrors();
    }
    private void OperationMessage(string operation, string text, bool error = false)
    {
        if (_ended) return;
        if (error && !string.IsNullOrWhiteSpace(text)) _operationErrors[operation] = text;
        else if (operation == "media") _operationErrors.Remove(operation);
        else
        {
            ArchiveMessage.Text = text;
            _statusMessageExpired = false;
            RestartStatusMessageTimer();
        }
        RenderOperationErrors();
    }
    private void RenderOperationErrors()
    {
        if (_ended) return;
        ArchiveErrorText.Text = string.Join(Environment.NewLine, _operationErrors.Values);
        ArchiveErrorBanner.IsVisible = _operationErrors.Count != 0;
        // ARCH-DENSE-01: errors stay in layout flow below the boxes and are never auto-hidden.
        // Without an error the status row is empty and the split spans it, so the boxes end
        // at the page margin instead of above an unused spacing.
        ArchiveStatusStrip.IsVisible = ArchiveErrorBanner.IsVisible;
        ArchiveRoot.RowDefinitions[1].Height = ArchiveStatusStrip.IsVisible ? GridLength.Auto : new GridLength(0);
        RefreshStatusLine();
    }
    private void RestartStatusMessageTimer()
    {
        _statusMessageTimer.Stop();
        string text = ArchiveMessage.Text ?? string.Empty;
        if (_ended || _statusMessageExpired || _statusOverlayHovered || string.IsNullOrWhiteSpace(text)) return;
        _statusMessageTimer.Interval = StatusMessageDuration(text);
        _statusMessageTimer.Start();
    }
    // The text stays for later reads; only its overlay presentation ends.
    private void ExpireStatusMessage()
    {
        _statusMessageTimer.Stop();
        if (_ended || string.IsNullOrWhiteSpace(ArchiveMessage.Text)) return;
        _statusMessageExpired = true;
        RefreshStatusLine();
    }
    private void RefreshStatusLine()
    {
        bool show = !_statusMessageExpired && !string.IsNullOrWhiteSpace(ArchiveMessage.Text);
        ArchiveMessage.IsVisible = show;
        ToolTip.SetTip(ArchiveStatusOverlay, show ? ArchiveMessage.Text : null);
        if (show) PlaceStatusOverlay();
        ArchiveStatusOverlay.IsVisible = show;
        if (!show) _statusOverlayHovered = false;
    }

    private void RefreshArchiveLoadingStatus()
    {
        string text = _ended ? string.Empty : _archiveLoadingStatus;
        bool show = text.Length > 0;
        bool useDock = _mediaSidebarShown;
        bool useList = !useDock && ArchiveListPane.IsVisible;
        ArchiveListLoadingStatus.Text = useList ? text : string.Empty;
        ArchiveListLoadingStatus.IsVisible = show && useList;
        ArchiveReaderLoadingStatus.Text = !useDock && !useList ? text : string.Empty;
        ArchiveReaderLoadingStatus.IsVisible = show && !useDock && !useList;
        _mediaSidebar?.ShowDockLoadingStatus(useDock ? text : string.Empty);
    }

    // The overlay floats at the bottom left of the column that shows the reader (side by side)
    // or the stacked list, above that column's docked footer so it leaves its controls clickable.
    private void PlaceStatusOverlay()
    {
        Grid split = ArchiveSplit;
        double bottom = 8;
        Control[] footers = { ArchiveResultsBar, ArchiveMediaFooter, ArchiveReferencesNavigation, ArchiveMediaStampResult, ReaderReplyDraftPanel };
        foreach (Control footer in footers)
        {
            if (!footer.IsEffectivelyVisible || footer.Bounds.Height <= 0 || footer.TranslatePoint(default, split) is not Point top) continue;
            // Only footers in the overlay's column count; a side-by-side list pager is never covered.
            Rect box = new(top, footer.Bounds.Size);
            Rect column = new(split.Bounds.Width - split.ColumnDefinitions[2].ActualWidth, 0, split.ColumnDefinitions[2].ActualWidth, split.Bounds.Height);
            if (!box.Intersects(column)) continue;
            bottom = Math.Max(bottom, split.Bounds.Height - top.Y + 6);
        }
        Thickness margin = new(8, 8, 8, bottom);
        if (ArchiveStatusOverlay.Margin != margin) ArchiveStatusOverlay.Margin = margin;
    }

    void IStartupCapabilityObserver.UpdateStartupCapabilities(StartupCapabilities capabilities)
    {
        if (_startupCapabilities == capabilities) return;
        _startupCapabilities = capabilities;
        UpdateFeedbackVisuals();
    }

    private void OnArchiveStartupStatusClick(object? sender, RoutedEventArgs e) => OpenStartupStatus?.Invoke();

    private void UpdateFeedbackVisuals()
    {
        bool contentLoading = !_ended && (_busy || _archiveListProvisional || _activationPending && !CanRead);
        bool starting = !_ended && !_listLoaded && !_archiveListProvisional && !_startupCapabilities.SessionReady
            && OpenStartupStatus != null && (contentLoading || _startupCapabilities.RecoveryFailed);
        ArchiveStartupState.IsVisible = starting;
        if (starting)
        {
            ArchiveStartupState.IsError = _startupCapabilities.RecoveryFailed;
            ArchiveStartupText.Text = StartupPagePlaceholder.PhaseText(_startupCapabilities);
            StartupPagePlaceholder.ApplyStatusButtonText(ArchiveStartupStatus);
        }
        bool indexLoading = !_ended && (_archiveListProvisional || _archiveIndexListRequest == _contentRequest);
        string content = !starting && (contentLoading || indexLoading)
            ? Texts.T(indexLoading ? "archive.index.updating" : "archive.loading") : string.Empty;
        string media = !_ended && _mediaLoading ? Texts.T("archive.loadingMedia") : string.Empty;
        _archiveLoadingStatus = content.Length == 0 ? media : media.Length == 0 ? content : content + " · " + media;
        RefreshArchiveLoadingStatus();
        if (_ended) _statusMessageTimer.Stop();
        RefreshStatusLine();
    }
    internal Action<string> CaptureActionErrorReporter()
    {
        int request = _contentRequest;
        MeowChan.ResourceId? thread = _selectedThread;
        return text => { if (!_ended && request == _contentRequest && thread == _selectedThread) ShowActionError(text); };
    }
    internal void ShowActionError(string text) => OperationMessage("action", text, true);
}
