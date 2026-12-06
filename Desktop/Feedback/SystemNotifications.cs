using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Controls.Notifications;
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
    SuppressedRateLimit,
    DeliveredNative,
    DeliveredFallback,
    SkippedUnavailable
}

/// <summary>
/// Stable application-owned notification payload; callers never depend on unstable Avalonia.Labs types.
/// Keep Title and Message free of raw local paths or private URLs because OS notification centers may persist them.
/// </summary>
internal sealed record SystemNotificationRequest(
    SystemNotificationKind Kind,
    string Title,
    string Message,
    string? Tag = null,
    NotificationType FallbackType = NotificationType.Success);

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
    bool QuietHoursEnabled,
    string QuietHoursStart,
    string QuietHoursEnd,
    int MaxPerMinute)
{
    internal const int DefaultMaxPerMinute = 5;
    internal const int MinMaxPerMinute = 1;
    internal const int MaxMaxPerMinute = 60;
    internal const string DefaultQuietHoursStart = "22:00";
    internal const string DefaultQuietHoursEnd = "07:00";

    internal static readonly SystemNotificationSettings Default = new(
        NotifyDownloads: true,
        NotifyImports: true,
        NotifyExports: true,
        QuietHoursEnabled: false,
        QuietHoursStart: DefaultQuietHoursStart,
        QuietHoursEnd: DefaultQuietHoursEnd,
        MaxPerMinute: DefaultMaxPerMinute);

    internal static SystemNotificationSettings From(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new(
            NotifyDownloads: config.SystemNotifyDownloads,
            NotifyImports: config.SystemNotifyImports,
            NotifyExports: config.SystemNotifyExports,
            QuietHoursEnabled: config.SystemNotificationQuietHoursEnabled,
            QuietHoursStart: SystemNotificationSchedule.NormalizeTime(config.SystemNotificationQuietHoursStart, DefaultQuietHoursStart),
            QuietHoursEnd: SystemNotificationSchedule.NormalizeTime(config.SystemNotificationQuietHoursEnd, DefaultQuietHoursEnd),
            MaxPerMinute: Math.Clamp(config.SystemNotificationsMaxPerMinute, MinMaxPerMinute, MaxMaxPerMinute));
    }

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

/// <summary>Rolling 60-second rate limiter capping notifications per minute.</summary>
internal sealed class SystemNotificationRateLimiter
{
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _clock;
    private readonly List<DateTimeOffset> _deliveredUtc = new();

    internal SystemNotificationRateLimiter(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    internal int RecentCount
    {
        get
        {
            Prune(_clock.GetUtcNow());
            return _deliveredUtc.Count;
        }
    }

    internal bool TryReserve(int maxPerMinute, out DateTimeOffset stamp)
    {
        int limit = Math.Clamp(maxPerMinute, SystemNotificationSettings.MinMaxPerMinute, SystemNotificationSettings.MaxMaxPerMinute);
        DateTimeOffset now = _clock.GetUtcNow();
        Prune(now);
        if (_deliveredUtc.Count >= limit)
        {
            stamp = default;
            return false;
        }
        _deliveredUtc.Add(now);
        stamp = now;
        return true;
    }

    internal void Release(DateTimeOffset stamp)
    {
        for (int index = _deliveredUtc.Count - 1; index >= 0; index--)
        {
            if (_deliveredUtc[index] == stamp)
            {
                _deliveredUtc.RemoveAt(index);
                return;
            }
        }
    }

    private void Prune(DateTimeOffset now)
    {
        DateTimeOffset cutoff = now - Window;
        _deliveredUtc.RemoveAll(timestamp => timestamp <= cutoff || timestamp > now);
    }
}

/// <summary>
/// Coordinates background-only system notifications: foreground suppression, per-event toggles, optional quiet hours,
/// per-minute rate limiting, native OS delivery via <see cref="ISystemNotificationBackend"/>, and automatic fallback
/// to the existing <see cref="WindowNotificationManager"/>.
/// </summary>
internal sealed class SystemNotificationCoordinator : IDisposable
{
    private readonly ISystemNotificationBackend? _backend;
    private readonly Func<SystemNotificationSettings> _readSettings;
    private readonly Func<bool> _isInForeground;
    private readonly Func<SystemNotificationRequest, bool> _showFallback;
    private readonly TimeProvider _clock;
    private readonly SystemNotificationRateLimiter _rateLimiter;
    private readonly object _sync = new();
    private bool _disposed;

    internal SystemNotificationCoordinator(
        Func<SystemNotificationSettings> readSettings,
        Func<bool> isInForeground,
        Func<SystemNotificationRequest, bool> showFallback,
        TimeProvider? clock = null)
    {
        _readSettings = readSettings ?? throw new ArgumentNullException(nameof(readSettings));
        _isInForeground = isInForeground ?? throw new ArgumentNullException(nameof(isInForeground));
        _showFallback = showFallback ?? throw new ArgumentNullException(nameof(showFallback));
        _clock = clock ?? TimeProvider.System;
        _rateLimiter = new SystemNotificationRateLimiter(_clock);
        _backend = new AvaloniaLabsNotificationBackend();
        _backend.Activated += OnBackendActivated;
    }

    internal SystemNotificationCoordinator(
        ISystemNotificationBackend? backend,
        Func<SystemNotificationSettings> readSettings,
        Func<bool> isInForeground,
        Func<SystemNotificationRequest, bool> showFallback,
        TimeProvider? clock = null)
    {
        _backend = backend;
        _readSettings = readSettings ?? throw new ArgumentNullException(nameof(readSettings));
        _isInForeground = isInForeground ?? throw new ArgumentNullException(nameof(isInForeground));
        _showFallback = showFallback ?? throw new ArgumentNullException(nameof(showFallback));
        _clock = clock ?? TimeProvider.System;
        _rateLimiter = new SystemNotificationRateLimiter(_clock);
        if (_backend != null) _backend.Activated += OnBackendActivated;
    }

    internal event Action<SystemNotificationActivation>? Activated;

    internal bool IsNativeAvailable => !_disposed && _backend?.IsAvailable == true;

    internal SystemNotificationDelivery Notify(SystemNotificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title) && string.IsNullOrWhiteSpace(request.Message))
            return SystemNotificationDelivery.SkippedUnavailable;
        lock (_sync)
        {
            if (_disposed) return SystemNotificationDelivery.SkippedUnavailable;
        }
        if (_isInForeground())
            return SystemNotificationDelivery.SuppressedForeground;

        SystemNotificationSettings settings = _readSettings();
        if (!settings.IsEnabled(request.Kind))
            return SystemNotificationDelivery.SuppressedDisabled;

        if (SystemNotificationSchedule.IsQuietNow(settings, _clock.GetLocalNow()))
            return SystemNotificationDelivery.SuppressedQuietHours;

        DateTimeOffset reservation;
        lock (_sync)
        {
            if (_disposed) return SystemNotificationDelivery.SkippedUnavailable;
            if (!_rateLimiter.TryReserve(settings.MaxPerMinute, out reservation))
            {
                Log.Debug("System notification suppressed by per-minute rate limit ({Limit}/min) for {Kind}.",
                    settings.MaxPerMinute, request.Kind);
                return SystemNotificationDelivery.SuppressedRateLimit;
            }
        }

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

        lock (_sync) _rateLimiter.Release(reservation);
        return SystemNotificationDelivery.SkippedUnavailable;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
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
