using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Performance;
using static MeowChan.Desktop.WindowMaterialZones;

namespace MeowChan;

public partial class MainWindow
{
    private WindowMaterialPresentation? _windowMaterial;
    private WindowMaterialX11OpaqueRegion? _materialOpaqueRegion;
    private int _materialVideoSurfaces;
    private bool _materialVideoRestorePending;
    private int _materialPlayingVideos;
    private WindowMaterialPreferences _materialSettings;
    private WindowMaterialPause _materialRecentActivity;
    private long _materialLastActivity;
    private DispatcherTimer? _materialActivityTimer;
    private WindowMaterialScrollTrace? _materialScrollTrace;

    private void InitializeWindowMaterialActivity()
    {
        _materialScrollTrace = WindowMaterialScrollTrace.TryStart();
        AddHandler(ScrollViewer.ScrollChangedEvent, OnWindowMaterialScrollChanged, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void UpdateWindowMaterial()
    {
        if (_isClosing) return;
        var editor = SettingsPageHost.IsVisible ? _settingsEditor : null;
        WindowMaterialPreferences settings = editor?.WindowMaterialDraft ?? WindowMaterialPreferences.FromConfig(_config);
        _materialSettings = settings;
        if (!settings.WantsBackdrop || !settings.PauseDuringActivity) ClearMaterialActivity();
        if (settings.WantsBackdrop)
        {
            if (_windowMaterial == null)
            {
                _windowMaterial = new(this, WorkspaceRoot, RefreshWindowMaterialStatus,
                    new(TitleBar, WorkspaceTitleBarFrame), new(Navigation, WorkspaceNavigation),
                    new(SettingsAndAbout, WorkspacePageBackdrop));
                _materialOpaqueRegion = WindowMaterialX11OpaqueRegion.TryCreate(this, WorkspaceRoot, WorkspacePageBackdrop);
            }
            WindowMaterialZones visible = None;
            if (WorkspaceTitleBarFrame.IsVisible && !TitleBarFloats) visible |= TitleBar;
            if (!FooterCovered && WorkspaceNavigation.IsVisible) visible |= Navigation;
            if (!FooterCovered && editor != null) visible |= SettingsAndAbout;
            _windowMaterial.Update(settings, visible, videoVisible: _materialVideoSurfaces > 0 || _materialVideoRestorePending,
                activityPause: _materialPlayingVideos > 0 ? WindowMaterialPause.Playback : _materialRecentActivity);
        }
        else DisposeWindowMaterialPresentation();
        RefreshWindowMaterialStatus();
    }

    private void OnWindowMaterialScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.OffsetDelta != default && e.Source is ScrollViewer scroll)
            ReportWindowMaterialScroll(scroll, e.OffsetDelta);
    }

    private bool CanPauseMaterialForScroll => _materialSettings.PauseDuringActivity && _windowMaterial is { } material
        && (material.State.Level != WindowTransparencyLevel.None || _materialRecentActivity != WindowMaterialPause.None);

    internal void ReportWindowMaterialScroll(Control source, Vector delta)
    {
        if (_isClosing) return;
        bool pause = CanPauseMaterialForScroll;
        if ((!pause && _materialScrollTrace == null) || !source.IsEffectivelyVisible) return;
        Control host = GalleryHost.IsVisible ? GalleryHost : ReaderHost.IsVisible ? ReaderHost : _selectedPage switch
        {
            WorkspacePage.Media => MediaPageHost,
            WorkspacePage.Archive => ArchivePageHost,
            WorkspacePage.Tagging => TaggingPageHost,
            WorkspacePage.Booru => BooruPageHost,
            _ => WorkspaceBody,
        };
        if (!host.IsVisible || !host.IsVisualAncestorOf(source)) return;

        var levelBefore = _windowMaterial?.WindowLevel ?? WindowTransparencyLevel.None;
        if (pause) ExtendMaterialActivity(WindowMaterialPause.Scrolling);
        _materialScrollTrace?.ObserveScroll(host.Name!, delta, _materialSettings, levelBefore,
            _windowMaterial?.WindowLevel ?? WindowTransparencyLevel.None);
    }

    internal void ChangeWindowMaterialPlaybackCount(bool playing)
    {
        if (playing)
        {
            if (++_materialPlayingVideos == 1) UpdateWindowMaterial();
        }
        else if (--_materialPlayingVideos == 0 && !_isClosing && _materialSettings.PauseDuringActivity
            && _windowMaterial != null)
            ExtendMaterialActivity(WindowMaterialPause.Playback);
    }

    private void ExtendMaterialActivity(WindowMaterialPause activity)
    {
        _materialLastActivity = Stopwatch.GetTimestamp();
        bool changed = _materialRecentActivity != activity;
        _materialRecentActivity = activity;
        if (_materialActivityTimer == null)
        {
            _materialActivityTimer = new DispatcherTimer(DispatcherPriority.Background);
            _materialActivityTimer.Tick += OnMaterialActivityIdle;
        }
        if (!_materialActivityTimer.IsEnabled)
        {
            _materialActivityTimer.Interval = TimeSpan.FromMilliseconds(_materialSettings.RestoreDelayMs);
            _materialActivityTimer.Start();
        }
        if (changed) UpdateWindowMaterial();
    }

    private void OnMaterialActivityIdle(object? sender, EventArgs e)
    {
        _materialActivityTimer!.Stop();
        var remaining = TimeSpan.FromMilliseconds(_materialSettings.RestoreDelayMs) - Stopwatch.GetElapsedTime(_materialLastActivity);
        if (remaining > TimeSpan.Zero)
        {
            _materialActivityTimer.Interval = remaining;
            _materialActivityTimer.Start();
            return;
        }
        _materialRecentActivity = WindowMaterialPause.None;
        UpdateWindowMaterial();
    }

    private void ClearMaterialActivity()
    {
        _materialActivityTimer?.Stop();
        _materialRecentActivity = WindowMaterialPause.None;
    }

    internal void ChangeWindowMaterialVideoCount(bool added)
    {
        if (added)
        {
            if (++_materialVideoSurfaces == 1) UpdateWindowMaterial();
        }
        else if (--_materialVideoSurfaces == 0 && !_isClosing && _windowMaterial != null && !_materialVideoRestorePending)
        {
            // Let the native child detach and coalesce an immediate video-to-video switch.
            _materialVideoRestorePending = true;
            Dispatcher.UIThread.Post(() =>
            {
                _materialVideoRestorePending = false;
                if (_materialVideoSurfaces == 0) UpdateWindowMaterial();
            }, DispatcherPriority.Background);
        }
    }

    private void ReleaseWindowMaterial()
    {
        ClearMaterialActivity();
        if (_materialActivityTimer != null)
        {
            _materialActivityTimer.Tick -= OnMaterialActivityIdle;
            _materialActivityTimer = null;
        }
        RemoveHandler(ScrollViewer.ScrollChangedEvent, OnWindowMaterialScrollChanged);
        _materialScrollTrace?.Dispose();
        _materialScrollTrace = null;
        DisposeWindowMaterialPresentation();
    }

    private void DisposeWindowMaterialPresentation()
    {
        _materialOpaqueRegion?.Dispose();
        _materialOpaqueRegion = null;
        _windowMaterial?.Dispose();
        _windowMaterial = null;
    }

    private void RefreshWindowMaterialStatus()
    {
        if (SettingsPageHost.IsVisible)
            _settingsEditor?.ShowWindowMaterialState(_windowMaterial?.State ?? WindowMaterialState.Opaque,
                _windowMaterial?.Tint ?? default);
        RefreshWindowMaterialPerformance();
    }
}
