using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private DispatcherTimer? _galleryPreferenceTimer;
    private bool? _pendingGalleryContext;
    private int? _pendingGalleryVolume;
    private bool? _desiredGalleryContext;
    private bool? _pendingGalleryThreadDock;
    private bool? _desiredGalleryThreadDock;
    private int? _desiredGalleryVolume;
    private GalleryFitMode? _pendingGalleryFitMode;
    private GalleryFitMode? _desiredGalleryFitMode;
    private (bool Limited, int Percent)? _pendingGalleryFitEnlargement;
    private (bool Limited, int Percent)? _desiredGalleryFitEnlargement;
    private GalleryPlaybackPreferences? _pendingGalleryPlayback;
    private GalleryPlaybackPreferences? _pendingGalleryPlaybackBaseline;
    private GalleryPlaybackPreferences? _desiredGalleryPlayback;
    private GalleryPlaybackPreferences? _presentedGalleryPlayback;
    private Task _galleryPreferenceSave = Task.CompletedTask;
    private Task _galleryPreferenceWrite = Task.CompletedTask;

    private void ApplyGalleryPreferences()
    {
        // A saved zero must discard recent tags immediately, even when the tag panel is closed.
        if (_quickTagRecent is { } recent) QuickTagSettings.ApplyRecentLimit(recent, _config);
        ApplyTaggingPreferences();
        ConfigureGalleryScrubPreview();
        _gallery?.Configure(_desiredGalleryContext ?? _config.GalleryContextOpen, _config.ShowShortcutHelp,
            _config.VideoAutoplay, _config.VideoStartMuted, _desiredGalleryVolume ?? _config.VideoVolume);
        _presentedGalleryPlayback = _desiredGalleryPlayback ?? GalleryPlaybackPreferences.FromConfig(_config);
        _gallery?.ConfigurePlayback(_presentedGalleryPlayback);
        GalleryFitPreferences fit = ReaderSettingsPreferences.Gallery(_config);
        if (_desiredGalleryFitEnlargement is { } enlargement)
            fit = fit with { Limit = enlargement.Limited, MaxUpscalePercent = enlargement.Percent };
        _gallery?.ConfigureFit(fit with { Mode = _desiredGalleryFitMode ?? GalleryFitPreferences.ParseMode(_config.GalleryFitMode) });
        _gallery?.ConfigureZoomLimits(_config.GalleryMaxZoomPercent);
        _gallery?.ConfigureWheelMode(_config.GalleryWheelMode);
        _gallery?.ConfigureBackground(_config.GalleryBackground);
        _gallery?.ConfigureViewerBackdrop(MeowChan.Desktop.Effects.ViewerBackdropSettings.FromConfig(_config));
        if (_gallery != null) _gallery.ControlsIdleHideMs = _config.ControlsIdleHideMs;
        if (_gallery != null) _gallery.VideoSeekStepSeconds = _config.GalleryVideoSeekStepSeconds;
        if (_gallery != null) _gallery.VideoSeekShortSeconds = _config.GalleryVideoSeekShortSeconds;
        if (_gallery != null) _gallery.VideoSeekFarSeconds = _config.GalleryVideoSeekFarSeconds;
        if (_gallery != null) _gallery.VideoVolumeWheelStep = _config.GalleryVideoVolumeWheelStep;
        if (_gallery != null) _gallery.StatusDwellMs = _config.GalleryStatusDwellMs;
        if (_gallery != null) _gallery.PostTagChipLimit = _config.GalleryPostTagChipLimit;
        if (_gallery != null) _gallery.ThreadDockHeight = _config.GalleryThreadDockHeight;
        if (_gallery != null) _gallery.PanelWidth = GalleryPanelWidthPreference();
        if (_gallery != null) _gallery.ThreadDockExpanded = _desiredGalleryThreadDock ?? _config.GalleryThreadDockExpanded;
        _gallery?.ConfigureBottomDock(_config.GetBottomDockLimits(), _config.GalleryMinPictureHeight);
        ConfigureGalleryFilmstrip();
        if (_archivePage != null)
        {
            _archivePage.ReaderPostWidthPreference = _config.ReaderPostWidth;
            ReaderSettingsPreferences.Apply(_archivePage, _config);
            _archivePage.RefreshArchiveDockPresentation();
            _mediaPage?.RefreshMediaDockPolicy();
            _archivePage.ReaderNavigationIdleDelayMs = _config.ControlsIdleHideMs;
            _archivePage.ReaderNavigationMode = _config.ReaderNavigationMode;
            _archivePage.ReaderNavigationShowPosition = _config.ReaderNavigationShowPosition;
        }
    }

    // V2: the width of the gallery side panel is a view preference of the layout profile (ColumnWidths["gallery.panelWidth"]),
    // written with the window's column widths (MainWindow.ViewPreferences.cs) and clamped to the panel's limits when read.
    private double GalleryPanelWidthPreference() =>
        _config.ColumnWidths.TryGetValue(GallerySidePanel.WidthPreferenceKey, out double width)
            ? GallerySidePanel.ClampWidth(width) : Config.GalleryPanelWidthDefault;

    private void QueueGalleryPanelWidth(double width)
    {
        string mode = _config.WorkspaceMode;
        width = GallerySidePanel.ClampWidth(width);
        if (!_pendingColumnWidths.TryGetValue(mode, out Dictionary<string, double>? pending))
            _pendingColumnWidths[mode] = pending = new(StringComparer.Ordinal);
        pending[GallerySidePanel.WidthPreferenceKey] = width;
        _config.GetLayoutProfile(mode).ColumnWidths[GallerySidePanel.WidthPreferenceKey] = width;
        QueueWindowPreferences(); // in fullscreen the draft waits for the next window save or the final flush on close
    }

    private void QueueGalleryPlaybackPreference(GalleryPlaybackPreferences preferences)
    {
        _pendingGalleryPlaybackBaseline ??= _presentedGalleryPlayback ?? GalleryPlaybackPreferences.FromConfig(_config);
        _pendingGalleryPlayback = _desiredGalleryPlayback = _presentedGalleryPlayback = preferences;
        QueueGalleryPreference(null, null);
    }

    private void QueueGalleryFitMode(GalleryFitMode mode)
    {
        _pendingGalleryFitMode = _desiredGalleryFitMode = mode;
        QueueGalleryPreference(null, null);
    }

    private void QueueGalleryFitEnlargement(bool limited, int percent)
    {
        _pendingGalleryFitEnlargement = _desiredGalleryFitEnlargement = (limited, percent);
        QueueGalleryPreference(null, null);
    }

    private void QueueGalleryThreadDock(bool expanded)
    {
        _pendingGalleryThreadDock = _desiredGalleryThreadDock = expanded;
        QueueGalleryPreference(null, null);
    }

    private void OnGalleryActivationChanged(object? sender, EventArgs args) =>
        Dispatcher.UIThread.Post(UpdateGalleryInteractionAvailability, DispatcherPriority.Background);

    private void UpdateGalleryInteractionAvailability()
    {
        if (_isClosing || _gallery == null) return;
        bool activeSurface = IsActive || OwnedWindows.Any(window => window.IsActive && _gallery.OwnsOverlayWindow(window));
        // The second value is the part that is not about the focus: with "Pause when MeowChan loses focus" off, a slideshow runs on while
        // another window has the focus, while minimised or in the tray, but a disabled main window or the reader still stop it.
        _gallery.SetInteractionAvailable(activeSurface && IsEnabled && !_gallerySuspended, IsEnabled && !_gallerySuspended);
    }

    private void QueueGalleryPreference(bool? context, int? volume)
    {
        if (context.HasValue) _pendingGalleryContext = _desiredGalleryContext = context;
        if (volume.HasValue) _pendingGalleryVolume = _desiredGalleryVolume = Math.Clamp(volume.Value, 0, 100);
        _galleryPreferenceTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background,
            (_, _) => { _ = FlushGalleryPreferencesAsync(); });
        _galleryPreferenceTimer.Stop();
        _galleryPreferenceTimer.Start();
    }

    private Task FlushGalleryPreferencesAsync()
    {
        _galleryPreferenceTimer?.Stop();
        bool? context = _pendingGalleryContext;
        bool? threadDock = _pendingGalleryThreadDock;
        BottomDockViewState? bottomDock = _pendingGalleryBottomDock;
        int? volume = _pendingGalleryVolume;
        GalleryFitMode? fitMode = _pendingGalleryFitMode;
        var fitEnlargement = _pendingGalleryFitEnlargement;
        GalleryPlaybackPreferences? playback = _pendingGalleryPlayback;
        GalleryPlaybackPreferences? baseline = _pendingGalleryPlaybackBaseline;
        GalleryLayoutChoice? layoutView = _pendingGalleryLayoutView, layoutTag = _pendingGalleryLayoutTag;
        _pendingGalleryContext = null; _pendingGalleryVolume = null;
        _pendingGalleryThreadDock = null;
        _pendingGalleryBottomDock = null;
        _pendingGalleryFitMode = null;
        _pendingGalleryFitEnlargement = null;
        _pendingGalleryPlayback = null; _pendingGalleryPlaybackBaseline = null;
        _pendingGalleryLayoutView = null; _pendingGalleryLayoutTag = null;
        if (!context.HasValue && !threadDock.HasValue && !bottomDock.HasValue && !volume.HasValue && !fitMode.HasValue && !fitEnlargement.HasValue && playback == null && layoutView == null && layoutTag == null)
        {
            // A later explicit Settings/Close flush may retry a retained failed
            // host draft. Do not permanently chain the earlier faulted observer.
            if (_galleryPreferenceWrite.IsFaulted)
            {
                _galleryPreferenceWrite = _session.FlushPreferencesAsync();
                _galleryPreferenceSave = ObserveGalleryPreferenceWriteAsync(_galleryPreferenceWrite);
            }
            return _galleryPreferenceSave;
        }
        Task write;
        try
        {
            write = _session.SaveViewPreferencesAsync(current =>
            {
                if (context.HasValue) current.GalleryContextOpen = context.Value;
                if (threadDock.HasValue) current.GalleryThreadDockExpanded = threadDock.Value;
                if (bottomDock.HasValue) current.SetBottomDockState(BottomDockViewKind.Gallery, bottomDock.Value);
                if (volume.HasValue) current.VideoVolume = volume.Value;
                if (fitMode.HasValue) current.GalleryFitMode = fitMode.Value.ToString();
                if (fitEnlargement is { } enlargement)
                {
                    current.GalleryFitUpscaleLimited = enlargement.Limited;
                    current.GalleryFitMaxUpscalePercent = enlargement.Percent;
                }
                if (playback != null && baseline != null) playback.ApplyChangesTo(current, baseline);
                ApplyGalleryLayoutChanges(current, layoutView, layoutTag);
            });
        }
        catch (Exception error)
        {
            _pendingGalleryContext ??= context;
            _pendingGalleryThreadDock ??= threadDock;
            _pendingGalleryBottomDock ??= bottomDock;
            _pendingGalleryVolume ??= volume;
            _pendingGalleryFitMode ??= fitMode;
            _pendingGalleryFitEnlargement ??= fitEnlargement;
            _pendingGalleryPlayback ??= playback;
            _pendingGalleryPlaybackBaseline ??= baseline;
            _pendingGalleryLayoutView ??= layoutView;
            _pendingGalleryLayoutTag ??= layoutTag;
            write = Task.FromException(error);
        }
        // A quick change back to the saved value can reuse an already completed write.
        // Confirm that result too, so a desired snapshot cannot mask a later Settings edit.
        bool confirmUnchangedChoice = write.IsCompletedSuccessfully
            && (fitMode.HasValue || fitEnlargement.HasValue || playback != null);
        if (!ReferenceEquals(write, _galleryPreferenceWrite) || confirmUnchangedChoice)
        {
            _galleryPreferenceWrite = write;
            _galleryPreferenceSave = ObserveGalleryPreferenceWriteAsync(write);
        }
        return _galleryPreferenceSave;
    }

    private async Task ObserveGalleryPreferenceWriteAsync(Task write)
    {
        try
        {
            await write;
            // The gallery's volume reaches the Media page's panel (its next player) now, not only after the settings were saved.
            if (!_isClosing) ConfigureMediaPanel();
            if (_pendingGalleryContext == null && _desiredGalleryContext == _config.GalleryContextOpen)
                _desiredGalleryContext = null;
            if (_pendingGalleryThreadDock == null && _desiredGalleryThreadDock == _config.GalleryThreadDockExpanded)
                _desiredGalleryThreadDock = null;
            if (_pendingGalleryBottomDock == null && _desiredGalleryBottomDock == _config.GetBottomDockState(BottomDockViewKind.Gallery))
                _desiredGalleryBottomDock = null;
            if (_pendingGalleryVolume == null && _desiredGalleryVolume == _config.VideoVolume)
                _desiredGalleryVolume = null;
            if (ReferenceEquals(write, _galleryPreferenceWrite) && _pendingGalleryFitMode == null
                && _desiredGalleryFitMode == GalleryFitPreferences.ParseMode(_config.GalleryFitMode))
                _desiredGalleryFitMode = null;
            if (ReferenceEquals(write, _galleryPreferenceWrite) && _pendingGalleryFitEnlargement == null
                && _desiredGalleryFitEnlargement == (_config.GalleryFitUpscaleLimited, _config.GalleryFitMaxUpscalePercent))
            {
                _desiredGalleryFitEnlargement = null;
                if (!_isClosing)
                {
                    if (_archivePage != null) _archivePage.ReaderMediaSidebarFit = ReaderSettingsPreferences.Gallery(_config);
                    _settingsEditor?.RefreshConfirmedGalleryFitEnlargement();
                }
            }
            if (ReferenceEquals(write, _galleryPreferenceWrite) && _pendingGalleryPlayback == null)
                _desiredGalleryPlayback = null;
            if (ReferenceEquals(write, _galleryPreferenceWrite) && !GalleryLayoutPending)
                _desiredGalleryLayout = null;
        }
        catch (Exception error)
        {
            if (!_isClosing) ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", error.Message), NotificationType.Error, context: "gallery", operation: "preferences.gallery");
            // The host retains the failed draft for explicit retry. Keep current live
            // volume/mode/layout intent too: presentation of a persistence failure must
            // never reconfigure a playing/paused medium from the last durable snapshot.
        }
    }
}
