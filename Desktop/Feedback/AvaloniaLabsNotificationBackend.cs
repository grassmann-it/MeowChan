using System;
using System.Globalization;
using System.IO;
using Avalonia;
using System.Collections.Generic;
using Avalonia.Labs.Notifications;
using Avalonia.Media.Imaging;
using MeowChan.Desktop.Localization;
using Serilog;
using Tmds.DBus.Protocol;

namespace MeowChan.Desktop.Feedback;

/// <summary>
/// Sole integration boundary for the unstable <c>Avalonia.Labs.Notifications</c> package.
/// Linux uses the existing <c>Tmds.DBus.Protocol</c> package via xdg-desktop-portal; Windows (WinRT Toast) and
/// macOS (UNUserNotificationCenter inside the app bundle) use the package's platform implementations.
/// </summary>
internal static class SystemNotificationBootstrap
{
    internal const string WindowsAppUserModelId = "org.meowchan.desktop";
    internal const string LinuxAppId = "MeowChan";
    internal const string DownloadsChannelId = "downloads";
    internal const string ImportsChannelId = "imports";
    internal const string ExportsChannelId = "exports";

    internal static AppBuilder Configure(AppBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        try
        {
            if (OperatingSystem.IsLinux() && string.IsNullOrEmpty(DBusAddress.Session))
            {
                Log.Debug("Skipping native Linux system notifications: no D-Bus session address.");
                return builder;
            }
            // Labs registers channels before Avalonia opens a profile, so use the operating system's UI language.
            Texts.Initialize();
            Texts.SetLanguage(Texts.ResolveCulture(CultureInfo.CurrentUICulture));
            return builder.WithAppNotifications(CreateOptions());
        }
        catch (Exception error)
        {
            Log.Warning(error, "Native system notifications could not be initialized; in-window toast fallback will be used.");
            return builder;
        }
    }

    internal static AppNotificationOptions CreateOptions()
    {
        NotificationChannel[] channels =
        [
            new(DownloadsChannelId, Texts.T("systemNotify.channel.downloads")),
            new(ImportsChannelId, Texts.T("systemNotify.channel.imports")),
            new(ExportsChannelId, Texts.T("systemNotify.channel.exports"))
        ];

        if (OperatingSystem.IsWindows())
        {
            return new AppNotificationOptions
            {
                AppName = "MeowChan",
                AppIcon = ResolveWindowsAppIcon(),
                AppUserModelId = WindowsAppUserModelId,
                Channels = channels,
                ClearOnAppClose = true
            };
        }

        if (OperatingSystem.IsLinux())
        {
            return new AppNotificationOptions
            {
                AppId = LinuxAppId,
                Channels = channels,
                ClearOnAppClose = true
            };
        }

        return new AppNotificationOptions
        {
            Channels = channels,
            ClearOnAppClose = true
        };
    }

    internal static string ChannelIdFor(SystemNotificationKind kind) => kind switch
    {
        SystemNotificationKind.Download => DownloadsChannelId,
        SystemNotificationKind.Import => ImportsChannelId,
        SystemNotificationKind.Export => ExportsChannelId,
        _ => DownloadsChannelId
    };

    private static string? ResolveWindowsAppIcon()
    {
        try
        {
            // The AUMID is registered before a profile is available. Individual toasts resolve the live mascot.
            string path = Path.Combine(ProcessEntry.PayloadDirectory(), "Assets", SystemNotificationIcon.MilaFileName);
            return File.Exists(path) ? path : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>Adapter wrapping <see cref="INativeNotificationManager"/> behind <see cref="ISystemNotificationBackend"/>.</summary>
internal sealed class AvaloniaLabsNotificationBackend : ISystemNotificationBackend
{
    private readonly Func<INativeNotificationManager?> _managerProvider;
    private readonly Func<string, Bitmap?> _loadIcon;
    private readonly Dictionary<string, Bitmap?> _icons = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private INativeNotificationManager? _attachedManager;
    private bool _disposed;

    internal AvaloniaLabsNotificationBackend(
        Func<INativeNotificationManager?>? managerProvider = null,
        Func<string, Bitmap?>? iconLoader = null)
    {
        _managerProvider = managerProvider ?? (static () => NativeNotificationManager.Current);
        _loadIcon = iconLoader ?? LoadBitmap;
        _ = ResolveManager();
    }

    public bool IsAvailable => ResolveManager() != null;

    public event Action<SystemNotificationActivation>? Activated;

    public bool TryShow(SystemNotificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        INativeNotificationManager? manager = ResolveManager();
        if (manager == null) return false;

        INativeNotification? notification = manager.CreateNotification(SystemNotificationBootstrap.ChannelIdFor(request.Kind));
        if (notification == null) return false;

        notification.Title = request.Title;
        notification.Message = request.Message;
        notification.Tag = request.Tag;
        // The mascot is cosmetic: a missing or undecodable picture must never cost the notification itself.
        if (ResolveIcon(request.IconPath) is { } icon) notification.Icon = icon;
        notification.Show();
        return true;
    }

    public void Dispose()
    {
        INativeNotificationManager? previous;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            previous = _attachedManager;
            _attachedManager = null;
        }
        if (previous != null) previous.NotificationCompleted -= OnNotificationCompleted;
        lock (_sync)
        {
            foreach (Bitmap? icon in _icons.Values) icon?.Dispose();
            _icons.Clear();
        }
    }

    private Bitmap? ResolveIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        lock (_sync)
        {
            if (_disposed) return null;
            if (_icons.TryGetValue(path, out Bitmap? cached)) return cached;
            Bitmap? loaded = null;
            try { loaded = _loadIcon(path); }
            catch (Exception error) { Log.Debug(error, "System notification icon {Path} could not be loaded.", path); }
            _icons[path] = loaded;
            return loaded;
        }
    }

    private static Bitmap? LoadBitmap(string path) => File.Exists(path) ? new Bitmap(path) : null;

    private INativeNotificationManager? ResolveManager()
    {
        lock (_sync)
        {
            if (_disposed) return null;
            INativeNotificationManager? current = _managerProvider();
            if (!ReferenceEquals(current, _attachedManager))
            {
                if (_attachedManager != null) _attachedManager.NotificationCompleted -= OnNotificationCompleted;
                _attachedManager = current;
                if (_attachedManager != null) _attachedManager.NotificationCompleted += OnNotificationCompleted;
            }
            return _attachedManager;
        }
    }

    private void OnNotificationCompleted(object? sender, NativeNotificationCompletedEventArgs e)
    {
        bool disposed;
        lock (_sync) disposed = _disposed;
        if (disposed || e.IsCancelled || (!e.IsActivated && string.IsNullOrEmpty(e.ActionTag))) return;
        Activated?.Invoke(new SystemNotificationActivation(e.NotificationTag, e.ActionTag));
    }
}
