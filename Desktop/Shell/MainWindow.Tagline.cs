using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

/// <summary>
/// The header tagline: "Open-source imageboard downloader — <i>quip</i>", where the quip rotates (<see cref="TaglinePicker"/>, setting "Header
/// tagline") and the text is never cut off. The star column of the header (<c>WorkspaceTaglineHost</c>) reports its width only when it really
/// changes; the whole sentence, the short form "— quip" or nothing is chosen from cached text widths
/// (<see cref="HeaderTaglineFit"/>, <see cref="HeaderTaglineMeasurer"/>). Nothing here runs in a layout pass.
/// </summary>
public partial class MainWindow
{
    private const string TaglineSeparator = " — ";

    private readonly HeaderTaglineMeasurer _taglineMeasurer = new();
    private IDisposable? _taglineColumnSpacing;
    private IReadOnlyList<TaglineEntry> _taglinePool = [];
    private TaglineEntry? _tagline;
    private string _appliedTaglineMode = string.Empty, _appliedTaglineFixedId = string.Empty;
    private bool _taglineStarted, _taglineDisplayed, _taglineHistoryDirty;
    private TaglineHistory _taglineHistory = new();
    private DateOnly? _taglineDay;
    private bool _taglineDailyChoice, _taglineReleasePending, _taglineAwaitingDisplay, _taglineDisplayQueued;
    private DispatcherTimer? _taglineDailyTimer;
    private DispatcherTimer? _taglineHistoryTimer;
    private string _savedTaglineHistory = string.Empty, _savedTaglineVersion = string.Empty;
    private Version? _seenTaglineVersion;
    private Task _taglineHistoryWrite = Task.CompletedTask;
    // Both timed modes share one window timer. It is idle whenever the line cannot be shown.
    private DispatcherTimer? _taglineRotationTimer;
    private long? _lastVisibleTagline;
    private bool _taglineWindowWasUnavailable, _taglineReopenPending;
    internal TimeProvider TaglineClock { get; set; } = TimeProvider.System;

    /// <summary>The form of the tagline currently shown (None while it is hidden or switched off); read by the smokes.</summary>
    internal HeaderTaglineStage TaglineStage { get; private set; } = HeaderTaglineStage.None;

    private static readonly Version? ApplicationVersion = TaglineCatalog.ParseVersion(typeof(MainWindow).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? typeof(MainWindow).Assembly.GetName().Version?.ToString(3));

    private void StartHeaderTagline()
    {
        if (_taglineStarted) return;
        _taglineStarted = true;
        _savedTaglineHistory = _config.HeaderTaglineHistory;
        _taglineHistory = TaglineHistory.Decode(_savedTaglineHistory);
        _savedTaglineVersion = _config.LastTaglineVersion;
        _seenTaglineVersion = TaglineCatalog.ParseVersion(_savedTaglineVersion);
        PropertyChanged += OnTaglineWindowPropertyChanged;
        WorkspaceTaglineHost.SizeChanged += OnTaglineHostSizeChanged;
        WorkspaceTitleBarFrame.PropertyChanged += OnTaglineFramePropertyChanged;
        WorkspaceSubtitle.PropertyChanged += OnTaglineTypographyChanged;
        ScalingChanged += OnTaglineScalingChanged;
        WorkspaceSubtitle.Focusable = true;
        WorkspaceSubtitle.AttachedToVisualTree += OnTaglineAttached;
        WorkspaceSubtitle.DetachedFromVisualTree += OnTaglineDetached;
        if (WorkspaceSubtitle.IsAttachedToVisualTree()) ContextMenuHost.Install(WorkspaceSubtitle, ComposeTaglineMenu);
        ChooseHeaderTagline(atStart: true);
        UpdateHeaderTagline();
        RefreshTaglineRotation();
    }

    private void StopHeaderTagline()
    {
        if (!_taglineStarted) return;
        PropertyChanged -= OnTaglineWindowPropertyChanged;
        WorkspaceTaglineHost.SizeChanged -= OnTaglineHostSizeChanged;
        WorkspaceTitleBarFrame.PropertyChanged -= OnTaglineFramePropertyChanged;
        WorkspaceSubtitle.PropertyChanged -= OnTaglineTypographyChanged;
        ScalingChanged -= OnTaglineScalingChanged;
        StopTaglineRotation();
        _taglineDailyTimer?.Stop();
        _taglineHistoryTimer?.Stop();
        WorkspaceSubtitle.AttachedToVisualTree -= OnTaglineAttached;
        WorkspaceSubtitle.DetachedFromVisualTree -= OnTaglineDetached;
        ContextMenuHost.Uninstall(WorkspaceSubtitle);
        _taglineStarted = false;
        UpdateTaglineColumnSpacing(0);
    }

    private void OnTaglineAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        ContextMenuHost.Install(WorkspaceSubtitle, ComposeTaglineMenu);
        QueueTaglineDisplay(resumeRotation: true);
    }

    private void OnTaglineDetached(object? sender, VisualTreeAttachmentEventArgs e) => _taglineRotationTimer?.Stop();

    private void OnTaglineFramePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (WorkspaceTitleBarFrame.IsVisible) QueueTaglineDisplay(resumeRotation: true);
        else _taglineRotationTimer?.Stop();
    }

    private static DateOnly TaglineToday => DateOnly.FromDateTime(DateTime.Today);

    private bool TaglineWindowVisible => IsVisible && WindowState != WindowState.Minimized;

    private void OnTaglineWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty && e.Property != WindowStateProperty && e.Property != ShowInTaskbarProperty) return;
        if (WindowState == WindowState.Minimized || (!IsVisible && !ShowInTaskbar))
            _taglineWindowWasUnavailable = true;
        else if (TaglineWindowVisible && _taglineWindowWasUnavailable)
        {
            _taglineWindowWasUnavailable = false;
            _taglineReopenPending |= _lastVisibleTagline is { } last
                && TaglinePicker.ShouldRotateOnRestore(_config.HeaderTagline, TaglineClock.GetElapsedTime(last));
        }

        RefreshDailyTagline();
        RefreshTaglineRotation();
        QueueTaglineDisplay();
    }

    // SizeChanged fires only for a real change of the column, so the text is measured (or served from the cache) once per resize step.
    private void OnTaglineHostSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) UpdateHeaderTagline();
    }

    private void OnTaglineScalingChanged(object? sender, EventArgs e) => UpdateHeaderTagline();

    private void OnTaglineTypographyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBlock.FontFamilyProperty || e.Property == TextBlock.FontSizeProperty
            || e.Property == TextBlock.FontStyleProperty || e.Property == TextBlock.FontWeightProperty
            || e.Property == TextBlock.FontStretchProperty || e.Property == TextBlock.FontFeaturesProperty
            || e.Property == TextBlock.LetterSpacingProperty || e.Property == FlowDirectionProperty)
            UpdateHeaderTagline();
    }

    /// <summary>Applies a changed "Header tagline" setting (called after settings are applied); an unchanged setting keeps the quip on screen.</summary>
    private void ApplyHeaderTaglineSetting()
    {
        if (!_taglineStarted) return;
        if (_config.HeaderTagline == _appliedTaglineMode && (_config.HeaderTagline != TaglinePicker.ModeFixed || _config.HeaderTaglineFixedId == _appliedTaglineFixedId))
        {
            // The quip stays; only the minutes of the Interval mode may have changed.
            RefreshTaglineRotation();
            return;
        }
        _taglineReopenPending = false;
        ChooseHeaderTagline(atStart: false);
        UpdateHeaderTagline();
        RefreshTaglineRotation();
    }

    /// <summary>Arms the remaining time since the last visible choice, or advances once when that deadline has passed.</summary>
    private void RefreshTaglineRotation()
    {
        RefreshDailyTaglineTimer();
        if (!_taglineStarted || _isClosing || !TaglinePicker.HasInterval(_config.HeaderTagline))
        {
            StopTaglineRotation();
            return;
        }
        _taglineRotationTimer?.Stop();
        if (_taglineReopenPending || !CanRotateVisibleTagline() || _lastVisibleTagline is not { } last) return;

        int minutes = Math.Clamp(_config.HeaderTaglineIntervalMinutes, Config.HeaderTaglineIntervalMinutesMinimum, Config.HeaderTaglineIntervalMinutesMaximum);
        TimeSpan interval = TimeSpan.FromMinutes(minutes);
        TimeSpan remaining = interval - TaglineClock.GetElapsedTime(last);
        if (remaining <= TimeSpan.Zero)
        {
            if (AdvanceHeaderTagline()) return;
            remaining = interval; // A single eligible quip cannot change. Check again at the regular rate.
        }

        if (_taglineRotationTimer == null)
        {
            _taglineRotationTimer = new DispatcherTimer();
            _taglineRotationTimer.Tick += OnTaglineRotationTick;
        }
        _taglineRotationTimer.Interval = remaining;
        _taglineRotationTimer.Start();
    }

    private bool CanRotateVisibleTagline() => TaglineWindowVisible && !_taglineAwaitingDisplay
        && TaglineStage != HeaderTaglineStage.None && WorkspaceSubtitle.IsEffectivelyVisible
        && WorkspaceSubtitle.IsAttachedToVisualTree();

    private void StopTaglineRotation()
    {
        if (_taglineRotationTimer == null) return;
        _taglineRotationTimer.Stop();
        _taglineRotationTimer.Tick -= OnTaglineRotationTick;
        _taglineRotationTimer = null;
    }

    private void RefreshDailyTaglineTimer()
    {
        if (!_taglineStarted || _isClosing || !TaglineWindowVisible || _config.HeaderTagline != TaglinePicker.ModeDaily)
        {
            _taglineDailyTimer?.Stop();
            return;
        }
        _taglineDailyTimer ??= new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => RefreshDailyTagline());
        if (!_taglineDailyTimer.IsEnabled) _taglineDailyTimer.Start();
    }

    private void RefreshDailyTagline()
    {
        if (!_taglineStarted || _isClosing || !TaglineWindowVisible || _config.HeaderTagline != TaglinePicker.ModeDaily
            || _taglineDay == TaglineToday || _taglineReleasePending) return;
        ChooseHeaderTagline(atStart: false);
        UpdateHeaderTagline();
    }

    private void OnTaglineRotationTick(object? sender, EventArgs e) => RefreshTaglineRotation();

    private bool AdvanceHeaderTagline()
    {
        TaglineEntry? next = TaglinePicker.Rotate(_taglinePool, _tagline?.Id, TaglineToday, Random.Shared, _taglineHistory);
        if (next?.Id == _tagline?.Id) return false;
        SetHeaderTagline(new TaglinePick(next, false), dailyChoice: false);
        UpdateHeaderTagline();
        return true;
    }

    /// <summary>A language change: the same quip in the new language when its pack has it, else a new pick; also the menu texts.</summary>
    private void LocalizeHeaderTagline()
    {
        if (!_taglineStarted) return;
        if (_config.HeaderTagline != TaglinePicker.ModeOff)
        {
            _taglinePool = TaglineCatalog.Available();
            TaglineEntry? same = _tagline == null ? null : _taglinePool.FirstOrDefault(entry => entry.Id == _tagline.Id);
            if (same != null) _tagline = same;
            else ChooseHeaderTagline(atStart: _taglineReleasePending);
        }
        WorkspaceSubtitle.ContextMenu?.Close();
        UpdateHeaderTagline();
    }

    private void ChooseHeaderTagline(bool atStart)
    {
        string mode = _config.HeaderTagline;
        _appliedTaglineMode = mode;
        _appliedTaglineFixedId = _config.HeaderTaglineFixedId;
        // Off costs nothing: no pool, no measurement.
        _taglinePool = mode == TaglinePicker.ModeOff ? [] : TaglineCatalog.Available();
        DateOnly today = TaglineToday;
        _taglineDay = today;
        TaglinePick pick = TaglinePicker.Pick(mode, _config.HeaderTaglineFixedId, _taglinePool, today,
            ApplicationVersion, _seenTaglineVersion, atStart, Random.Shared, _taglineHistory);
        SetHeaderTagline(pick, dailyChoice: mode == TaglinePicker.ModeDaily);
    }

    private void SetHeaderTagline(TaglinePick pick, bool dailyChoice)
    {
        _tagline = pick.Entry;
        _taglineDailyChoice = dailyChoice;
        _taglineReleasePending = pick.ReleaseHighlight;
        _taglineAwaitingDisplay = pick.Entry != null;
    }

    private void QueueTaglineDisplay(bool resumeRotation = false)
    {
        if (_isClosing || _taglineDisplayQueued || (!_taglineAwaitingDisplay && !_taglineReopenPending
            && !(resumeRotation && TaglinePicker.HasInterval(_config.HeaderTagline)))) return;
        _taglineDisplayQueued = true;
        // A resize can change the fit again before layout settles. Count only the visible choice after the UI turn.
        Dispatcher.UIThread.Post(() =>
        {
            _taglineDisplayQueued = false;
            if (!_taglineStarted || _isClosing || !TaglineWindowVisible || TaglineStage == HeaderTaglineStage.None
                || !WorkspaceSubtitle.IsEffectivelyVisible || !WorkspaceSubtitle.IsAttachedToVisualTree()) return;

            if (_taglineReopenPending)
            {
                _taglineReopenPending = false;
                if (!_taglineAwaitingDisplay && AdvanceHeaderTagline()) return;
            }
            if (!_taglineAwaitingDisplay || _tagline is not { } entry)
            {
                // The choice was already counted. Resume from its original visible timestamp.
                RefreshTaglineRotation();
                return;
            }

            DateOnly? dailyDay = _taglineDailyChoice ? TaglineToday : null;
            if (dailyDay is { } currentDay && _taglineDay != currentDay && !_taglineReleasePending)
            {
                RefreshDailyTagline();
                return;
            }

            _taglineAwaitingDisplay = false;
            bool firstDisplay = !_taglineDisplayed;
            _taglineDisplayed = true;
            _lastVisibleTagline = TaglineClock.GetTimestamp();
            RefreshTaglineRotation();
            bool newDailyChoice = dailyDay is { } day && _taglineHistory.DailyId(day) != entry.Id;
            if (dailyDay is { } shownDay) _taglineDay = shownDay;
            bool release = _taglineReleasePending;
            _taglineReleasePending = false;
            if (release) _seenTaglineVersion = ApplicationVersion;

            if (!_taglineHistory.RecordVisible(entry.Id, dailyDay) && !release) return;

            _taglineHistoryDirty = true;
            if (release || newDailyChoice || firstDisplay)
                OpenActions.Start(FlushTaglineHistoryAsync, "tagline.history");
            else
                QueueTaglineHistorySave();
        }, DispatcherPriority.Background);
    }

    private void QueueTaglineHistorySave()
    {
        _taglineHistoryTimer ??= new DispatcherTimer(TimeSpan.FromMinutes(5), DispatcherPriority.Background,
            (_, _) => OpenActions.Start(FlushTaglineHistoryAsync, "tagline.history"));
        if (!_taglineHistoryTimer.IsEnabled) _taglineHistoryTimer.Start();
    }

    internal Task FlushTaglineHistoryAsync()
    {
        _taglineHistoryTimer?.Stop();
        if (!_taglineHistoryDirty && _taglineHistoryWrite.IsCompleted) return _taglineHistoryWrite;
        return _taglineHistoryWrite = SavePendingTaglineHistoryAsync(_taglineHistoryWrite);
    }

    private async Task SavePendingTaglineHistoryAsync(Task previous)
    {
        await previous;
        if (!_taglineHistoryDirty) return;

        _taglineHistoryDirty = false;
        string history = _taglineHistory.Encode();
        string releaseVersion = _seenTaglineVersion?.ToString(3) ?? string.Empty;
        if (history == _savedTaglineHistory && releaseVersion == _savedTaglineVersion) return;

        try
        {
            await _session.SaveViewPreferencesAsync(config =>
            {
                config.HeaderTaglineHistory = history;
                if (TaglineCatalog.ParseVersion(releaseVersion) is { } seen
                    && (TaglineCatalog.ParseVersion(config.LastTaglineVersion) is not { } stored || seen > stored))
                    config.LastTaglineVersion = releaseVersion;
            });
            _savedTaglineHistory = history;
            _savedTaglineVersion = releaseVersion;
        }
        catch (Exception error)
        {
            _taglineHistoryDirty = true;
            if (!_isClosing) QueueTaglineHistorySave();
            Log.Warning(error, "Could not save the header tagline history.");
        }
    }

    /// <summary>Chooses the form from the column width and the cached text widths and shows it. Never measures while the tagline is off or the column has no width yet.</summary>
    private void UpdateHeaderTagline()
    {
        if (!_taglineStarted) return;
        HeaderTaglineStage stage = HeaderTaglineStage.None;
        string full = string.Empty, quipForm = string.Empty;
        double leftInset = 0, fullWidth = 0;
        if (_tagline != null)
        {
            full = Texts.T("shell.tagline.lead") + TaglineSeparator + _tagline.Text;
            quipForm = "— " + _tagline.Text;
            double available = WorkspaceTaglineHost.Bounds.Width;
            if (available > 0)
            {
                double scale = RenderScaling;
                var fullFootprint = _taglineMeasurer.Measure(full, WorkspaceSubtitle, scale);
                var quipFootprint = _taglineMeasurer.Measure(quipForm, WorkspaceSubtitle, scale);
                fullWidth = fullFootprint.Width;
                stage = HeaderTaglineFit.Choose(available, fullWidth, quipFootprint.Width, scale);
                leftInset = stage == HeaderTaglineStage.Full ? fullFootprint.LeftInset : quipFootprint.LeftInset;
            }
        }
        UpdateTaglineColumnSpacing(fullWidth);
        bool changedVisibility = (TaglineStage == HeaderTaglineStage.None) != (stage == HeaderTaglineStage.None);
        TaglineStage = stage;
        if (stage == HeaderTaglineStage.None)
        {
            if (WorkspaceSubtitle.IsVisible) WorkspaceSubtitle.IsVisible = false;
            ToolTip.SetTip(WorkspaceSubtitle, null);
            WorkspaceSubtitle.ContextMenu?.Close();
            if (changedVisibility) RefreshTaglineRotation();
            return;
        }
        string shown = stage == HeaderTaglineStage.Full ? full : quipForm;
        WorkspaceSubtitle.Padding = new Thickness(leftInset, 0, 0, 0);
        if (WorkspaceSubtitle.Text != shown) WorkspaceSubtitle.Text = shown;
        AutomationProperties.SetName(WorkspaceSubtitle, shown);
        // The whole sentence is on screen in the Full form; the short form carries it as a tooltip.
        ToolTip.SetTip(WorkspaceSubtitle, stage == HeaderTaglineStage.Quip ? full : null);
        if (!WorkspaceSubtitle.IsVisible) WorkspaceSubtitle.IsVisible = true;
        if (changedVisibility && !_taglineAwaitingDisplay) RefreshTaglineRotation();
        QueueTaglineDisplay();
    }

    private void UpdateTaglineColumnSpacing(double fullWidth)
    {
        bool needsSpace = false;
        if (fullWidth > 0 && WorkspaceWordmark.IsVisible)
        {
            // The host gets its new width before the parent grid finishes arranging.
            // Add back the current gaps once. ActualWidth on the flanking columns
            // already includes spacing, so subtracting those widths counted it twice.
            int gaps = WorkspaceHeader.ColumnDefinitions.Count - 1;
            double beforeGaps = WorkspaceTaglineHost.Bounds.Width + WorkspaceHeader.ColumnSpacing * gaps;
            double regularRoom = Math.Min(WorkspaceTaglineHost.MaxWidth, beforeGaps - WorkspaceMetrics.Space12 * gaps);
            double compactRoom = Math.Min(WorkspaceTaglineHost.MaxWidth, beforeGaps - WorkspaceMetrics.Space4 * gaps);
            needsSpace = !HeaderTaglineFit.Fits(regularRoom, fullWidth, RenderScaling)
                && HeaderTaglineFit.Fits(compactRoom, fullWidth, RenderScaling);
        }
        if (needsSpace)
        {
            // Keep the work view's spacing as the underlying value for other header layouts.
            _taglineColumnSpacing ??= WorkspaceHeader.SetValue(Grid.ColumnSpacingProperty, WorkspaceMetrics.Space4, BindingPriority.Animation);
        }
        else if (_taglineColumnSpacing != null)
        {
            _taglineColumnSpacing.Dispose();
            _taglineColumnSpacing = null;
        }
    }

    private ContextMenuBuilder ComposeTaglineMenu() => new ContextMenuBuilder()
        .Item("tagline.another", Texts.T("shell.tagline.menuAnother"), () => OnTaglineAnotherClick(null, new RoutedEventArgs()),
            available: TaglinePicker.CanRotate(_taglinePool, _tagline?.Id, TaglineToday), icon: "shuffle")
        .Item("tagline.hide", Texts.T("shell.tagline.menuHide"), () => OnTaglineHideClick(null, new RoutedEventArgs()), icon: "eye-off")
        .Section().Command("navigation.settings", () => NavigateWorkspace(WorkspacePage.Settings), entryId: "tagline.settings",
            showShortcut: false, labelWhen: () => CommandCatalog.Label("navigation.settings"));

    // Only for this session: the setting and the stored quip stay as they are.
    private void OnTaglineAnotherClick(object? sender, RoutedEventArgs e)
    {
        if (AdvanceHeaderTagline()) RefreshTaglineRotation();
    }

    private async void OnTaglineHideClick(object? sender, RoutedEventArgs e)
    {
        string previous = _config.HeaderTagline;
        _config.HeaderTagline = TaglinePicker.ModeOff;
        ApplyHeaderTaglineSetting();
        try { await _session.SaveViewPreferencesAsync(config => config.HeaderTagline = TaglinePicker.ModeOff); }
        catch (Exception error)
        {
            _config.HeaderTagline = previous;
            ApplyHeaderTaglineSetting();
            Log.Warning(error, "Could not save hiding the header tagline.");
            return;
        }
        _settingsEditor?.RefreshConfirmedHeaderTagline();
    }
}
