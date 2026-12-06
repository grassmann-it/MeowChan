using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    private readonly ReaderMediaFollowThrottle _inspectorSplitFollow = new();
    private DispatcherTimer _inspectorSplitFollowTimer = null!;
    private DispatcherTimer _inspectorSplitAnnouncementTimer = null!;
    private IReadOnlyList<GalleryEntry> _inspectorSplitEntries = Array.Empty<GalleryEntry>();
    private string? _inspectorSplitPostId;
    private bool _inspectorSplitPaused = true;
    private double _inspectorSplitDragWidth;
    private int _inspectorSplitDragPercent;

    private InspectorSplitMode InspectorReadingLayout =>
        _config.GetLayoutProfile(_config.WorkspaceMode).InspectorSplitModeOverride ?? _config.InspectorSplitMode;

    private void InitializeInspectorSplit(ThumbnailDecodeGate gate)
    {
        InspectorSplitShare.Minimum = Config.InspectorSplitPostsPercentMinimum;
        InspectorSplitShare.Maximum = Config.InspectorSplitPostsPercentMaximum;
        InspectorExcerptLinesInput.Minimum = Config.InspectorExcerptLinesMinimum;
        InspectorExcerptLinesInput.Maximum = Config.InspectorExcerptLinesMaximum;

        _inspectorSplitFollowTimer = new DispatcherTimer(DispatcherPriority.Background);
        _inspectorSplitFollowTimer.Tick += (_, _) => FlushInspectorSplitFollow();
        _inspectorSplitAnnouncementTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ReaderMediaSidebarRules.AnnounceDelayMs) };
        _inspectorSplitAnnouncementTimer.Tick += (_, _) =>
        {
            _inspectorSplitAnnouncementTimer.Stop();
            InspectorSplitAnnouncement.Text = InspectorSplitMedia.ImageCount > 0
                ? Texts.T("detail.postImage", InspectorSplitMedia.CurrentPosition, InspectorSplitMedia.ImageCount) : string.Empty;
        };

        InspectorSplitMedia.FillPane = true;
        InspectorSplitMedia.Focusable = true;
        InspectorSplitMedia.PreviewAllowed = InspectorRecentList.PreviewAllowed;
        InspectorSplitMedia.Configure(gate, InspectorRecentList.PreviewGate,
            () => (double.PositiveInfinity, _config.InspectorMediaStrip), InspectorRecentList.TakePreloaded);
        InspectorSplitMedia.OpenRequested += OpenInspectorSplitGallery;
        InspectorSplitMedia.CurrentChanged += UpdateInspectorSplitPosition;
        InspectorSplitMedia.AddHandler(KeyDownEvent, OnInspectorSplitMediaKey, RoutingStrategies.Tunnel);
        InspectorRecentList.CurrentPostChanged += FollowInspectorSplitPost;
        InspectorRecentList.SplitMediaViewport = () => InspectorSplitMedia.Bounds.Size;
        InspectorRecentList.SplitMediaStep = StepInspectorSplitMedia;
        InspectorRecentList.SplitMediaCurrent = () =>
        {
            FlushInspectorSplitFollow();
            return InspectorSplitMedia.Current;
        };

        InspectorSplitGrip.ResizeStarted = () =>
        {
            _inspectorSplitDragWidth = InspectorRecentPosts.ColumnDefinitions[0].ActualWidth;
            _inspectorSplitDragPercent = _config.InspectorSplitPostsPercent;
        };
        InspectorSplitGrip.ResizeMoved = delta =>
        {
            double width = InspectorPostBody.Bounds.Width - ThreadPreviewRules.SplitGrip;
            if (width <= 0) return;
            SetInspectorSplitPercent((int)Math.Round(100 * (_inspectorSplitDragWidth + delta) / width));
            _inspectorSplitDragPercent = _config.InspectorSplitPostsPercent;
        };
        InspectorSplitGrip.ResizeCompleted = () =>
        {
            SetInspectorSplitPercent(_inspectorSplitDragPercent);
            SaveInspectorSplitPercent();
        };
        InspectorSplitGrip.ResizeKey = ResizeInspectorSplitWithKey;
        InspectorSplitGrip.ResetRequested = () => ResizeInspectorSplitWithKey(Key.Enter);
        InspectorSplitToggle.Click += (_, _) => ToggleInspectorSplit();
        InspectorPostBody.SizeChanged += (_, e) => { if (e.WidthChanged) ApplyInspectorSplit(); };
    }

    private void LocalizeInspectorSplit()
    {
        SetInspectorIcon(InspectorSplitToggle, "columns", "detail.split");
        InspectorSplitGrip.SetText(Texts.T("detail.splitResize"), Texts.T("detail.splitResizeHint"));
        string name = Texts.T("detail.mediaPane");
        AutomationProperties.SetName(InspectorSplitPane, name);
        AutomationProperties.SetName(InspectorSplitMedia, name);
        InspectorSplitEmpty.Text = Texts.T("detail.mediaPaneEmpty");
        UpdateInspectorSplitPosition();
    }

    private void OpenInspectorSplitSettings()
    {
        InspectorSplitModeLabel.Text = Texts.T("detail.splitMode");
        InspectorSplitModeChoice.ItemsSource = new[] { Texts.T("detail.splitAuto"), Texts.T("detail.splitOn"), Texts.T("detail.splitOff") };
        InspectorSplitModeChoice.SelectedIndex = (int)InspectorReadingLayout;
        InspectorSplitShareLabel.Text = Texts.T("detail.splitShare");
        InspectorSplitShare.Value = _config.InspectorSplitPostsPercent;
        InspectorExcerptLinesLabel.Text = Texts.T("detail.excerptLines");
        InspectorExcerptLinesInput.Value = _config.InspectorExcerptLines;
    }

    private void ApplyInspectorSplit()
    {
        if (_inspectorSplitFollowTimer == null) return;
        double width = InspectorPostBody.Bounds.Width;
        InspectorSplitMode mode = InspectorReadingLayout;
        bool available = InspectorPostBody.IsVisible && !InspectorHidesMedia;
        bool split = available && ThreadPreviewRules.Split(mode, width);
        InspectorSplitToggle.IsVisible = available && ThreadPreviewRules.Split(InspectorSplitMode.On, width);
        InspectorSplitToggle.IsChecked = split;

        ColumnDefinitions columns = InspectorRecentPosts.ColumnDefinitions;
        columns[0].MinWidth = split ? ThreadPreviewRules.SplitPostsMinimum : 0;
        columns[2].MinWidth = split ? ThreadPreviewRules.SplitMediaMinimum : 0;
        columns[0].Width = split ? new GridLength(_config.InspectorSplitPostsPercent, GridUnitType.Star) : GridLength.Star;
        columns[1].Width = new GridLength(split ? ThreadPreviewRules.SplitGrip : 0);
        columns[2].Width = split ? new GridLength(100 - _config.InspectorSplitPostsPercent, GridUnitType.Star) : new GridLength(0);
        bool focusedMedia = available && InspectorSplitMedia.IsKeyboardFocusWithin;
        InspectorSplitGrip.IsVisible = InspectorSplitPane.IsVisible = split;
        if (!split)
        {
            SetInspectorSplitPaused(true);
            if (available && InspectorRecentList.SplitMode) ClearInspectorSplitMedia();
        }
        InspectorRecentList.SplitMode = split;
        InspectorRecentList.SetExcerptLines(_config.InspectorExcerptLines);
        if (split)
        {
            InspectorSplitMedia.SetMaximumPreviewPixels(_config.SidebarPreviewMaximumPixels);
            InspectorSplitMedia.RefreshStripLimit();
        }
        if (split && !InspectorRecentList.DecodePaused && CanShowInspectorPreviews()) SetInspectorSplitPaused(false);
        if (!split && focusedMedia) InspectorRecentList.FocusPosts();
    }

    private void ToggleInspectorSplit()
    {
        string profile = _config.WorkspaceMode;
        InspectorSplitMode mode = InspectorReadingLayout == InspectorSplitMode.On ? InspectorSplitMode.Off : InspectorSplitMode.On;
        _config.GetLayoutProfile(profile).InspectorSplitModeOverride = mode;
        ApplyInspectorSplit();
        if (!InspectorSplitToggle.IsEffectivelyVisible) FocusInspectorPreviewTabs();
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.GetLayoutProfile(profile).InspectorSplitModeOverride = mode),
            "inspector.split-mode");
    }

    private void SetInspectorSplitPercent(int percent)
    {
        _config.InspectorSplitPostsPercent = percent;
        ApplyInspectorSplit();
    }

    private void SaveInspectorSplitPercent()
    {
        int percent = _config.InspectorSplitPostsPercent;
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.InspectorSplitPostsPercent = percent), "inspector.split-width");
    }

    private bool ResizeInspectorSplitWithKey(Key key)
    {
        int percent = key switch
        {
            Key.Left => _config.InspectorSplitPostsPercent - 2,
            Key.Right => _config.InspectorSplitPostsPercent + 2,
            Key.Home => Config.InspectorSplitPostsPercentMinimum,
            Key.End => Config.InspectorSplitPostsPercentMaximum,
            Key.Enter => Config.InspectorSplitPostsPercentDefault,
            _ => -1
        };
        if (percent < 0) return false;
        SetInspectorSplitPercent(percent);
        SaveInspectorSplitPercent();
        return true;
    }

    private void FollowInspectorSplitPost(InspectorRecentPost? post, IReadOnlyList<GalleryEntry> entries)
    {
        if (ReferenceEquals(entries, _inspectorSplitEntries) && post?.Id == _inspectorSplitPostId) return;
        bool cleared = entries.Count == 0 && post?.Id == _inspectorSplitPostId;
        _inspectorSplitPostId = post?.Id;
        _inspectorSplitEntries = entries;
        if (_inspectorSplitPaused) return;
        if (post == null || cleared)
        {
            _inspectorSplitFollow.Reset();
            _inspectorSplitFollowTimer.Stop();
            RenderInspectorSplitMedia();
            return;
        }
        long now = Environment.TickCount64;
        _inspectorSplitFollowTimer.Stop();
        if (_inspectorSplitFollow.Request(now)) RenderInspectorSplitMedia();
        else
        {
            _inspectorSplitFollowTimer.Interval = TimeSpan.FromMilliseconds(_inspectorSplitFollow.Remaining(now));
            _inspectorSplitFollowTimer.Start();
        }
    }

    private void FlushInspectorSplitFollow()
    {
        _inspectorSplitFollowTimer.Stop();
        if (!_inspectorSplitPaused && _inspectorSplitFollow.Tick(Environment.TickCount64)) RenderInspectorSplitMedia();
    }

    private void RenderInspectorSplitMedia()
    {
        if (_inspectorSplitEntries.Count > 0) InspectorSplitMedia.SetEntries(_inspectorSplitEntries);
        else InspectorSplitMedia.Release();
        InspectorSplitEmpty.IsVisible = _inspectorSplitPostId != null && InspectorSplitMedia.ImageCount == 0;
        UpdateInspectorSplitPosition();
        InspectorRecentList.PreloadAfterSplitFollow();
    }

    private void UpdateInspectorSplitPosition()
    {
        InspectorSplitPosition.Text = InspectorSplitMedia.ImageCount > 0
            ? $"{InspectorSplitMedia.CurrentPosition} / {InspectorSplitMedia.ImageCount}" : string.Empty;
        _inspectorSplitAnnouncementTimer?.Stop();
        if (!_inspectorSplitPaused && InspectorSplitMedia.ImageCount > 0) _inspectorSplitAnnouncementTimer?.Start();
        else InspectorSplitAnnouncement.Text = string.Empty;
    }

    private void SetInspectorSplitPaused(bool paused)
    {
        if (_inspectorSplitPaused == paused) return;
        _inspectorSplitPaused = paused;
        _inspectorSplitFollowTimer.Stop();
        _inspectorSplitFollow.Reset();
        if (paused)
        {
            InspectorSplitMedia.SetDecodePaused(true);
            UpdateInspectorSplitPosition();
        }
        else
        {
            RenderInspectorSplitMedia();
            InspectorSplitMedia.SetDecodePaused(false);
        }
    }

    private void ClearInspectorSplitMedia()
    {
        if (_inspectorSplitFollowTimer == null) return;
        _inspectorSplitFollowTimer.Stop();
        _inspectorSplitFollow.Reset();
        _inspectorSplitEntries = Array.Empty<GalleryEntry>();
        InspectorSplitMedia.Release();
        InspectorSplitEmpty.IsVisible = _inspectorSplitPostId != null;
        UpdateInspectorSplitPosition();
    }

    private bool StepInspectorSplitMedia(int delta)
    {
        FlushInspectorSplitFollow();
        return InspectorSplitMedia.Step(delta);
    }

    private void OpenInspectorSplitGallery(GalleryEntry entry) =>
        OpenActions.Start(() => OpenInspectorGalleryAsync(entry, InspectorSplitMedia), "inspector.post-gallery");

    private void OnInspectorSplitMediaKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift)
        {
            e.Handled = InspectorRecentList.FocusPosts();
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                StepInspectorSplitMedia(e.Key == Key.Right ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Space:
            case Key.Enter:
                FlushInspectorSplitFollow();
                if (InspectorSplitMedia.Current is { } entry) OpenInspectorSplitGallery(entry);
                e.Handled = true;
                break;
            case Key.Tab:
                e.Handled = FocusInspectorPreviewTabs();
                break;
        }
    }
}
