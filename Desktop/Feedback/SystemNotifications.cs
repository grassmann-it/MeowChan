using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan.Desktop.Feedback;

/// <summary>Background completion event kinds that can trigger a system notification.</summary>
internal enum SystemNotificationKind
{
    Download,
    Import,
    Export
}

/// <summary>Outcome of evaluating and attempting to deliver one system notification.</summary>
internal enum SystemNotificationDelivery
{
    SuppressedForeground,
    SuppressedDisabled,
    SuppressedQuietHours,
    /// <summary>Accepted and bundled; it is delivered together with later events once the minimum interval has passed.</summary>
    Queued,
    DeliveredNative,
    DeliveredFallback,
    SkippedUnavailable
}

/// <summary>
/// Stable application-owned notification payload; callers never depend on unstable Avalonia.Labs types.
/// Keep Title and Message free of raw local paths, private URLs and thread names because OS notification centers may persist them.
/// Callers report one event per finished operation; the coordinator bundles events, so Title/Message are only shown when
/// an import, export or problem is the sole event of a bundle.
/// </summary>
/// <param name="Units">Items the event produced (saved media, imported files); summed in bundles. Zero when unknown.</param>
/// <param name="IsProblem">A failure or problem case; delivered on its own, throttled lane instead of the completion bundle.</param>
/// <param name="IconPath">Mascot image chosen by the coordinator at delivery time; callers leave it unset.</param>
internal sealed record SystemNotificationRequest(
    SystemNotificationKind Kind,
    string Title,
    string Message,
    string? Tag = null,
    NotificationType FallbackType = NotificationType.Success,
    int Units = 0,
    bool IsProblem = false,
    string? IconPath = null);

/// <summary>User click/activation callback raised by a native notification backend.</summary>
internal sealed record SystemNotificationActivation(string? Tag, string? ActionTag);

/// <summary>
/// Narrow abstraction isolating the unstable Avalonia.Labs.Notifications package behind an owned interface.
/// Implementations must be safe to call on the UI thread and return <c>false</c> when unavailable so callers can
/// fall back to <see cref="WindowNotificationManager"/>.
/// </summary>
internal interface ISystemNotificationBackend : IDisposable
{
    bool IsAvailable { get; }
    event Action<SystemNotificationActivation>? Activated;
    bool TryShow(SystemNotificationRequest request);
}

/// <summary>Immutable snapshot of user-configured system notification rules.</summary>
internal readonly record struct SystemNotificationSettings(
    bool NotifyDownloads,
    bool NotifyImports,
    bool NotifyExports,
    bool OnlyWhenInBackground,
    bool QuietHoursEnabled,
    string QuietHoursStart,
    string QuietHoursEnd,
    int MinIntervalMinutes)
{
    internal const int DefaultMinIntervalMinutes = 10;
    internal const int MinMinIntervalMinutes = 1;
    internal const int MaxMinIntervalMinutes = 120;
    internal const string DefaultQuietHoursStart = "22:00";
    internal const string DefaultQuietHoursEnd = "07:00";

    internal static readonly SystemNotificationSettings Default = new(
        NotifyDownloads: false,
        NotifyImports: false,
        NotifyExports: false,
        OnlyWhenInBackground: true,
        QuietHoursEnabled: false,
        QuietHoursStart: DefaultQuietHoursStart,
        QuietHoursEnd: DefaultQuietHoursEnd,
        MinIntervalMinutes: DefaultMinIntervalMinutes);

    internal static SystemNotificationSettings From(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new(
            NotifyDownloads: config.SystemNotifyDownloads,
            NotifyImports: config.SystemNotifyImports,
            NotifyExports: config.SystemNotifyExports,
            OnlyWhenInBackground: config.SystemNotificationsOnlyWhenInBackground,
            QuietHoursEnabled: config.SystemNotificationQuietHoursEnabled,
            QuietHoursStart: SystemNotificationSchedule.NormalizeTime(config.SystemNotificationQuietHoursStart, DefaultQuietHoursStart),
            QuietHoursEnd: SystemNotificationSchedule.NormalizeTime(config.SystemNotificationQuietHoursEnd, DefaultQuietHoursEnd),
            MinIntervalMinutes: Math.Clamp(config.SystemNotificationsMinIntervalMinutes, MinMinIntervalMinutes, MaxMinIntervalMinutes));
    }

    internal TimeSpan MinInterval => TimeSpan.FromMinutes(Math.Clamp(MinIntervalMinutes, MinMinIntervalMinutes, MaxMinIntervalMinutes));

    internal bool IsEnabled(SystemNotificationKind kind) => kind switch
    {
        SystemNotificationKind.Download => NotifyDownloads,
        SystemNotificationKind.Import => NotifyImports,
        SystemNotificationKind.Export => NotifyExports,
        _ => false
    };
}

/// <summary>Parses and evaluates optional local-time quiet hours (24-hour HH:mm, including overnight spans).</summary>
internal static class SystemNotificationSchedule
{
    internal static bool TryParseTime(string? text, out TimeOnly time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
        int colon = trimmed.IndexOf(':');
        if (colon <= 0 || colon != trimmed.LastIndexOf(':')) return false;
        ReadOnlySpan<char> hourSpan = trimmed[..colon];
        ReadOnlySpan<char> minuteSpan = trimmed[(colon + 1)..];
        if (hourSpan.Length is < 1 or > 2 || minuteSpan.Length != 2) return false;
        if (!IsAsciiDigits(hourSpan) || !IsAsciiDigits(minuteSpan)) return false;
        if (!int.TryParse(hourSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int hour)
            || !int.TryParse(minuteSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int minute))
            return false;
        if (hour is < 0 or > 23 || minute is < 0 or > 59) return false;
        time = new TimeOnly(hour, minute);
        return true;
    }

    internal static string FormatTime(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    internal static string NormalizeTime(string? text, string fallback) =>
        TryParseTime(text, out TimeOnly parsed) ? FormatTime(parsed) : fallback;

    /// <summary>
    /// Whether <paramref name="current"/> falls inside [<paramref name="start"/>, <paramref name="end"/>).
    /// When <paramref name="start"/> is later than <paramref name="end"/> (e.g. 22:00–07:00), the span crosses midnight.
    /// Equal start and end define an empty window (no quiet hours).
    /// </summary>
    internal static bool IsQuietTime(TimeOnly current, TimeOnly start, TimeOnly end)
    {
        if (start == end) return false;
        return start < end
            ? current >= start && current < end
            : current >= start || current < end;
    }

    internal static bool IsQuietNow(SystemNotificationSettings settings, DateTimeOffset localNow)
    {
        if (!settings.QuietHoursEnabled) return false;
        if (!TryParseTime(settings.QuietHoursStart, out TimeOnly start)
            || !TryParseTime(settings.QuietHoursEnd, out TimeOnly end))
            return false;
        return IsQuietTime(TimeOnly.FromDateTime(localNow.DateTime), start, end);
    }

    private static bool IsAsciiDigits(ReadOnlySpan<char> span)
    {
        foreach (char c in span)
            if (c is < '0' or > '9') return false;
        return true;
    }
}

/// <summary>
/// Events waiting for one delivery. Counts per kind, never per thread or file: the composed text carries totals only
/// ("Downloads finished: 5 · Media saved: 312"). A single import, export or problem keeps its own, more specific text.
/// </summary>
internal sealed class SystemNotificationBundle(bool problems)
{
    private static readonly SystemNotificationKind[] Kinds = Enum.GetValues<SystemNotificationKind>();

    private readonly int[] _events = new int[Kinds.Length];
    private readonly long[] _units = new long[Kinds.Length];
    private readonly SystemNotificationRequest?[] _first = new SystemNotificationRequest?[Kinds.Length];

    internal bool IsEmpty => TotalEvents == 0;

    internal int TotalEvents
    {
        get
        {
            int total = 0;
            foreach (int count in _events) total += count;
            return total;
        }
    }

    internal int EventsOf(SystemNotificationKind kind) => _events[(int)kind];

    internal long UnitsOf(SystemNotificationKind kind) => _units[(int)kind];

    internal void Add(SystemNotificationRequest request)
    {
        int index = (int)request.Kind;
        _events[index]++;
        _units[index] += Math.Max(0, request.Units);
        _first[index] ??= request;
    }

    /// <summary>Drops the events of kinds the user has switched off since they were queued.</summary>
    internal void Prune(Func<SystemNotificationKind, bool> isEnabled)
    {
        foreach (SystemNotificationKind kind in Kinds)
        {
            if (isEnabled(kind)) continue;
            int index = (int)kind;
            _events[index] = 0;
            _units[index] = 0;
            _first[index] = null;
        }
    }

    internal SystemNotificationRequest? Compose()
    {
        int total = TotalEvents;
        if (total == 0) return null;
        SystemNotificationKind firstKind = Kinds[0];
        foreach (SystemNotificationKind kind in Kinds)
        {
            if (_events[(int)kind] == 0) continue;
            firstKind = kind;
            break;
        }

        if (total == 1 && (problems || firstKind != SystemNotificationKind.Download))
            return _first[(int)firstKind];

        if (problems)
        {
            return new SystemNotificationRequest(firstKind,
                Texts.T("systemNotify.problem.title"),
                Texts.T("systemNotify.problem.count", total),
                Tag: "problem:bundle",
                FallbackType: NotificationType.Error,
                IsProblem: true);
        }

        List<string> parts = [];
        int kindsPresent = 0;
        string title = string.Empty;
        foreach (SystemNotificationKind kind in Kinds)
        {
            int events = _events[(int)kind];
            if (events == 0) continue;
            kindsPresent++;
            long units = _units[(int)kind];
            switch (kind)
            {
                case SystemNotificationKind.Download:
                    title = Texts.T("systemNotify.download.title");
                    parts.Add(Texts.T("systemNotify.bundle.downloads", events));
                    if (units > 0) parts.Add(Texts.T("systemNotify.bundle.downloadMedia", units));
                    break;
                case SystemNotificationKind.Import:
                    title = Texts.T("systemNotify.import.title");
                    parts.Add(Texts.T("systemNotify.bundle.imports", events));
                    if (units > 0) parts.Add(Texts.T("systemNotify.bundle.importFiles", units));
                    break;
                case SystemNotificationKind.Export:
                    title = Texts.T("systemNotify.export.title");
                    parts.Add(Texts.T("systemNotify.bundle.exports", events));
                    break;
            }
        }
        if (kindsPresent > 1) title = Texts.T("systemNotify.bundle.title");
        return new SystemNotificationRequest(firstKind, title, string.Join(" · ", parts), Tag: "bundle");
    }
}

/// <summary>
/// Coordinates background-only system notifications: foreground suppression (optional), per-event toggles, optional
/// quiet hours, bundling of completions into one digest, a minimum interval between deliveries, native OS delivery via
/// <see cref="ISystemNotificationBackend"/> with the mascot icon, and automatic fallback to the existing
/// <see cref="WindowNotificationManager"/>. Completions and problems are two lanes with independent intervals, so a
/// failure is never held back by a completion digest, yet a burst of failures is still throttled and bundled.
/// </summary>
internal sealed class SystemNotificationCoordinator : IDisposable
{
    private sealed class Lane(bool problems)
    {
        internal SystemNotificationBundle Pending = new(problems);
        internal DateTimeOffset? LastDeliveredUtc;
        internal ITimer? Timer;
        internal bool Problems { get; } = problems;
    }

    private readonly ISystemNotificationBackend? _backend;
    private readonly Func<SystemNotificationSettings> _readSettings;
    private readonly Func<bool> _isInForeground;
    private readonly Func<SystemNotificationRequest, bool> _showFallback;
    private readonly TimeProvider _clock;
    private readonly Func<string?>? _resolveIconPath;
    private readonly Action<Action> _runOnUi;
    private readonly Lane _completions = new(problems: false);
    private readonly Lane _problems = new(problems: true);
    private readonly object _sync = new();
    private bool _disposed;

    internal SystemNotificationCoordinator(
        Func<SystemNotificationSettings> readSettings,
        Func<bool> isInForeground,
        Func<SystemNotificationRequest, bool> showFallback,
        TimeProvider? clock = null,
        Func<string?>? resolveIconPath = null,
        Action<Action>? runOnUi = null)
    {
        _readSettings = readSettings ?? throw new ArgumentNullException(nameof(readSettings));
        _isInForeground = isInForeground ?? throw new ArgumentNullException(nameof(isInForeground));
        _showFallback = showFallback ?? throw new ArgumentNullException(nameof(showFallback));
        _clock = clock ?? TimeProvider.System;
        _resolveIconPath = resolveIconPath;
        _runOnUi = runOnUi ?? (static action => action());
        _backend = new AvaloniaLabsNotificationBackend();
        _backend.Activated += OnBackendActivated;
    }

    internal SystemNotificationCoordinator(
        ISystemNotificationBackend? backend,
        Func<SystemNotificationSettings> readSettings,
        Func<bool> isInForeground,
        Func<SystemNotificationRequest, bool> showFallback,
        TimeProvider? clock = null,
        Func<string?>? resolveIconPath = null,
        Action<Action>? runOnUi = null)
    {
        _backend = backend;
        _readSettings = readSettings ?? throw new ArgumentNullException(nameof(readSettings));
        _isInForeground = isInForeground ?? throw new ArgumentNullException(nameof(isInForeground));
        _showFallback = showFallback ?? throw new ArgumentNullException(nameof(showFallback));
        _clock = clock ?? TimeProvider.System;
        _resolveIconPath = resolveIconPath;
        _runOnUi = runOnUi ?? (static action => action());
        if (_backend != null) _backend.Activated += OnBackendActivated;
    }

    internal event Action<SystemNotificationActivation>? Activated;

    internal bool IsNativeAvailable => !_disposed && _backend?.IsAvailable == true;

    /// <summary>Number of events accepted but not yet delivered (both lanes).</summary>
    internal int PendingEvents
    {
        get
        {
            lock (_sync) return _completions.Pending.TotalEvents + _problems.Pending.TotalEvents;
        }
    }

    internal SystemNotificationDelivery Notify(SystemNotificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title) && string.IsNullOrWhiteSpace(request.Message))
            return SystemNotificationDelivery.SkippedUnavailable;
        lock (_sync)
        {
            if (_disposed) return SystemNotificationDelivery.SkippedUnavailable;
        }

        SystemNotificationSettings settings = _readSettings();
        if (settings.OnlyWhenInBackground && _isInForeground())
            return SystemNotificationDelivery.SuppressedForeground;
        if (!settings.IsEnabled(request.Kind))
            return SystemNotificationDelivery.SuppressedDisabled;
        if (SystemNotificationSchedule.IsQuietNow(settings, _clock.GetLocalNow()))
            return SystemNotificationDelivery.SuppressedQuietHours;

        Lane lane = request.IsProblem ? _problems : _completions;
        lock (_sync)
        {
            if (_disposed) return SystemNotificationDelivery.SkippedUnavailable;
            lane.Pending.Add(request);
            TimeSpan wait = RemainingWait(lane, settings);
            if (wait > TimeSpan.Zero)
            {
                ArmTimer(lane, wait);
                return SystemNotificationDelivery.Queued;
            }
        }
        return Flush(lane, settings);
    }

    private TimeSpan RemainingWait(Lane lane, SystemNotificationSettings settings)
    {
        if (lane.LastDeliveredUtc is not { } last) return TimeSpan.Zero;
        TimeSpan remaining = last + settings.MinInterval - _clock.GetUtcNow();
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private void ArmTimer(Lane lane, TimeSpan due)
    {
        if (lane.Timer != null) return;
        lane.Timer = _clock.CreateTimer(_ => _runOnUi(() => OnTimer(lane)), null, due, Timeout.InfiniteTimeSpan);
    }

    private void OnTimer(Lane lane)
    {
        lock (_sync)
        {
            if (_disposed) return;
            lane.Timer?.Dispose();
            lane.Timer = null;
        }
        SystemNotificationSettings settings = _readSettings();
        // The user may have returned to the window, silenced a kind or entered quiet hours while events waited:
        // those events are dropped rather than announced late.
        bool suppressed = (settings.OnlyWhenInBackground && _isInForeground())
            || SystemNotificationSchedule.IsQuietNow(settings, _clock.GetLocalNow());
        lock (_sync)
        {
            if (suppressed) lane.Pending = new SystemNotificationBundle(lane.Problems);
            else lane.Pending.Prune(settings.IsEnabled);
            if (lane.Pending.IsEmpty) return;
        }
        Flush(lane, settings);
    }

    private SystemNotificationDelivery Flush(Lane lane, SystemNotificationSettings settings)
    {
        SystemNotificationRequest? composed;
        DateTimeOffset? previousDelivery;
        DateTimeOffset stamp = _clock.GetUtcNow();
        lock (_sync)
        {
            if (_disposed) return SystemNotificationDelivery.SkippedUnavailable;
            composed = lane.Pending.Compose();
            lane.Pending = new SystemNotificationBundle(lane.Problems);
            lane.Timer?.Dispose();
            lane.Timer = null;
            previousDelivery = lane.LastDeliveredUtc;
            if (composed != null) lane.LastDeliveredUtc = stamp;
        }
        if (composed == null) return SystemNotificationDelivery.SkippedUnavailable;

        SystemNotificationRequest request = composed with { IconPath = ResolveIconPath() };
        if (_backend is { } backend)
        {
            try
            {
                if (backend.IsAvailable && backend.TryShow(request))
                    return SystemNotificationDelivery.DeliveredNative;
            }
            catch (Exception error)
            {
                Log.Warning(error, "Native system notification failed for {Kind}; falling back to WindowNotificationManager.",
                    request.Kind);
            }
        }

        try
        {
            if (_showFallback(request))
                return SystemNotificationDelivery.DeliveredFallback;
        }
        catch (Exception error)
        {
            Log.Warning(error, "Fallback window notification failed for {Kind}.", request.Kind);
        }

        // Nothing was shown, so it must not hold back the next attempt.
        lock (_sync) lane.LastDeliveredUtc = previousDelivery;
        return SystemNotificationDelivery.SkippedUnavailable;
    }

    private string? ResolveIconPath()
    {
        if (_resolveIconPath == null) return null;
        try { return _resolveIconPath(); }
        catch (Exception error)
        {
            Log.Debug(error, "System notification icon could not be resolved.");
            return null;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (Lane lane in new[] { _completions, _problems })
            {
                lane.Timer?.Dispose();
                lane.Timer = null;
            }
        }
        if (_backend != null)
        {
            _backend.Activated -= OnBackendActivated;
            _backend.Dispose();
        }
    }

    private void OnBackendActivated(SystemNotificationActivation activation)
    {
        bool disposed;
        lock (_sync) disposed = _disposed;
        if (!disposed) Activated?.Invoke(activation);
    }
}
