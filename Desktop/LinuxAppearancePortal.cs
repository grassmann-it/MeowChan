using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using Serilog;
using Tmds.DBus.Protocol;

namespace MeowChan.Desktop;

/// <summary>Snapshot of Linux desktop appearance values read via the XDG Settings Portal (UIX-16, opt-in only).</summary>
internal readonly record struct LinuxPortalAppearance(Color? AccentColor, string? GnomeFontName, string? KdeFontName)
{
    internal static readonly LinuxPortalAppearance Empty = new(null, null, null);
}

/// <summary>
/// Opt-in Linux XDG Desktop Settings Portal client for system accent color and desktop UI font (UIX-16).
/// Never connects unless <see cref="Config.UseSystemAccent"/> or <see cref="Config.UseSystemFont"/> is enabled,
/// uses zero polling (event-driven <c>SettingChanged</c> signal on the session bus) and falls back cleanly to
/// bounded config-file reads (<c>kdeglobals</c>) when no portal answers.
/// </summary>
internal sealed class LinuxAppearancePortal : IDisposable
{
    internal const string AppearanceNamespace = "org.freedesktop.appearance";
    internal const string AccentColorKey = "accent-color";
    internal const string GnomeInterfaceNamespace = "org.gnome.desktop.interface";
    internal const string GnomeFontKey = "font-name";
    internal const string KdeGeneralNamespace = "org.kde.kdeglobals.General";
    internal const string KdeFontKey = "font";
    internal const string KdeAccentKey = "AccentColor";
    internal const string KdeSelectionNamespace = "org.kde.kdeglobals.Colors:Selection";
    internal const string KdeSelectionBgKey = "BackgroundNormal";

    private const string PortalDestination = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";
    private const string PortalInterface = "org.freedesktop.portal.Settings";
    private const int MaximumConfigBytes = 64 * 1024;
    private static readonly TimeSpan PortalTimeout = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private readonly Action<LinuxPortalAppearance> _onChanged;
    private readonly bool _readAccent;
    private readonly bool _readFont;
    private CancellationTokenSource? _lifetime = new();
    private DBusConnection? _connection;
    private IDisposable? _subscription;
    private Color? _portalRgbAccent;
    private Color? _gnomeNamedAccent;
    private Color? _kdeAccent;
    private Color? _kdeSelectionAccent;
    private string? _gnomeFont;
    private string? _kdeFont;
    private bool _disposed;

    internal LinuxAppearancePortal(bool readAccent, bool readFont, Action<LinuxPortalAppearance> onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        _readAccent = readAccent;
        _readFont = readFont;
        _onChanged = onChanged;
    }

    internal void Start()
    {
        if (!OperatingSystem.IsLinux() || (!_readAccent && !_readFont)) return;
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed || _lifetime == null) return;
            token = _lifetime.Token;
        }
        OpenActions.Start(() => RunAsync(token), "linux appearance portal");
    }

    private async Task RunAsync(CancellationToken lifetimeToken)
    {
        try
        {
            if (string.IsNullOrEmpty(DBusAddress.Session))
            {
                PublishKdeFileFallback();
                return;
            }
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
            timeout.CancelAfter(PortalTimeout);

            DBusConnection connection;
            lock (_gate)
            {
                if (_disposed) return;
                _connection = new DBusConnection(DBusAddress.Session);
                connection = _connection;
            }

            await connection.ConnectAsync().AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);
            if (_disposed) return;

            if (_readAccent)
            {
                Color? portalRgb = await TryReadPortalRgbAccentAsync(connection, timeout.Token).ConfigureAwait(false);
                Color? gnomeAccent = portalRgb == null ? await TryReadStringSettingAsync(connection, GnomeInterfaceNamespace, AccentColorKey, timeout.Token).ConfigureAwait(false) is { } name && TryParseGnomeAccentName(name, out Color parsed) ? parsed : null : null;
                Color? kdeAccent = portalRgb == null && gnomeAccent == null && await TryReadStringSettingAsync(connection, KdeGeneralNamespace, KdeAccentKey, timeout.Token).ConfigureAwait(false) is { } kdeRaw && TryParseKdeRgb(kdeRaw, out Color parsedKde) ? parsedKde : null;
                Color? kdeSel = portalRgb == null && gnomeAccent == null && kdeAccent == null && await TryReadStringSettingAsync(connection, KdeSelectionNamespace, KdeSelectionBgKey, timeout.Token).ConfigureAwait(false) is { } selRaw && TryParseKdeRgb(selRaw, out Color parsedSel) ? parsedSel : null;
                lock (_gate)
                {
                    _portalRgbAccent = portalRgb;
                    _gnomeNamedAccent = gnomeAccent;
                    _kdeAccent = kdeAccent;
                    _kdeSelectionAccent = kdeSel;
                }
            }

            if (_readFont)
            {
                string? gnomeFont = await TryReadStringSettingAsync(connection, GnomeInterfaceNamespace, GnomeFontKey, timeout.Token).ConfigureAwait(false);
                string? kdeFont = await TryReadStringSettingAsync(connection, KdeGeneralNamespace, KdeFontKey, timeout.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    _gnomeFont = gnomeFont;
                    _kdeFont = kdeFont;
                }
            }

            MatchRule rule = new()
            {
                Type = MessageType.Signal,
                Sender = PortalDestination,
                Path = PortalPath,
                Interface = PortalInterface,
                Member = "SettingChanged",
            };
            IDisposable subscription = await connection.AddMatchAsync<PortalSettingUpdate>(
                rule,
                static (message, _) => ReadSettingChanged(message),
                notification =>
                {
                    if (notification.HasValue) HandleUpdate(notification.Value);
                },
                emitOnCapturedContext: false,
                flags: ObserverFlags.None,
                state: null).AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);

            bool keep;
            lock (_gate)
            {
                keep = !_disposed;
                if (keep) _subscription = subscription;
            }
            if (!keep)
            {
                subscription.Dispose();
                return;
            }

            PublishCurrent();
        }
        catch (OperationCanceledException)
        {
            if (!_disposed) PublishKdeFileFallback();
        }
        catch (Exception exception)
        {
            Log.Debug(exception, "Linux appearance portal unavailable; falling back to local config.");
            if (!_disposed) PublishKdeFileFallback();
        }
    }

    private void PublishKdeFileFallback()
    {
        if (!_readAccent) return;
        if (ReadKdeGlobalsAccent() is { } accent)
        {
            lock (_gate) { _kdeAccent ??= accent; }
            PublishCurrent();
        }
    }

    private void HandleUpdate(PortalSettingUpdate update)
    {
        bool changed = false;
        lock (_gate)
        {
            if (_disposed) return;
            if (_readAccent && update.Namespace == AppearanceNamespace && update.Key == AccentColorKey)
            {
                if (_portalRgbAccent != update.RgbColor) { _portalRgbAccent = update.RgbColor; changed = true; }
            }
            else if (_readAccent && update.Namespace == GnomeInterfaceNamespace && update.Key == AccentColorKey)
            {
                Color? next = update.StringValue != null && TryParseGnomeAccentName(update.StringValue, out Color parsed) ? parsed : null;
                if (_gnomeNamedAccent != next) { _gnomeNamedAccent = next; changed = true; }
            }
            else if (_readAccent && update.Namespace == KdeGeneralNamespace && update.Key == KdeAccentKey)
            {
                Color? next = update.StringValue != null && TryParseKdeRgb(update.StringValue, out Color parsed) ? parsed : null;
                if (_kdeAccent != next) { _kdeAccent = next; changed = true; }
            }
            else if (_readAccent && update.Namespace == KdeSelectionNamespace && update.Key == KdeSelectionBgKey)
            {
                Color? next = update.StringValue != null && TryParseKdeRgb(update.StringValue, out Color parsed) ? parsed : null;
                if (_kdeSelectionAccent != next) { _kdeSelectionAccent = next; changed = true; }
            }
            else if (_readFont && update.Namespace == GnomeInterfaceNamespace && update.Key == GnomeFontKey)
            {
                if (!string.Equals(_gnomeFont, update.StringValue, StringComparison.Ordinal)) { _gnomeFont = update.StringValue; changed = true; }
            }
            else if (_readFont && update.Namespace == KdeGeneralNamespace && update.Key == KdeFontKey)
            {
                if (!string.Equals(_kdeFont, update.StringValue, StringComparison.Ordinal)) { _kdeFont = update.StringValue; changed = true; }
            }
        }
        if (changed) PublishCurrent();
    }

    private void PublishCurrent()
    {
        LinuxPortalAppearance snapshot;
        lock (_gate)
        {
            if (_disposed) return;
            Color? accent = _portalRgbAccent ?? _gnomeNamedAccent ?? _kdeAccent ?? _kdeSelectionAccent;
            snapshot = new(accent, _gnomeFont, _kdeFont);
        }
        if (Dispatcher.UIThread.CheckAccess()) _onChanged(snapshot);
        else Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed) _onChanged(snapshot);
        });
    }

    public void Dispose()
    {
        IDisposable? subscription;
        DBusConnection? connection;
        CancellationTokenSource? lifetime;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            subscription = _subscription;
            _subscription = null;
            connection = _connection;
            _connection = null;
            lifetime = _lifetime;
            _lifetime = null;
        }
        try { lifetime?.Cancel(); } catch (ObjectDisposedException) { }
        lifetime?.Dispose();
        subscription?.Dispose();
        connection?.Dispose();
    }

    private static async Task<Color?> TryReadPortalRgbAccentAsync(DBusConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            return await connection.CallMethodAsync(
                BuildReadOne(connection, AppearanceNamespace, AccentColorKey),
                static (message, _) => ReadRgbVariant(message),
                null).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DBusExceptionBase) { return null; }
    }

    private static async Task<string?> TryReadStringSettingAsync(DBusConnection connection, string ns, string key, CancellationToken cancellationToken)
    {
        try
        {
            return await connection.CallMethodAsync(
                BuildReadOne(connection, ns, key),
                static (message, _) => ReadStringVariant(message),
                null).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DBusExceptionBase) { return null; }
    }

    private static MessageBuffer BuildReadOne(DBusConnection connection, string ns, string key)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: PortalDestination,
            path: PortalPath,
            @interface: PortalInterface,
            member: "ReadOne",
            signature: "ss");
        writer.WriteString(ns);
        writer.WriteString(key);
        return writer.CreateMessage();
    }

    private static Color? ReadRgbVariant(Message message)
    {
        var reader = message.GetBodyReader();
        if (reader.ReadSignatureAsString() != "(ddd)") return null;
        reader.AlignStruct();
        double r = reader.ReadDouble(), g = reader.ReadDouble(), b = reader.ReadDouble();
        return TryParsePortalRgb(r, g, b, out Color color) ? color : null;
    }

    private static string? ReadStringVariant(Message message)
    {
        var reader = message.GetBodyReader();
        return reader.ReadSignatureAsString() == "s" ? reader.ReadString() : null;
    }

    private readonly record struct PortalSettingUpdate(string Namespace, string Key, Color? RgbColor, string? StringValue);

    private static PortalSettingUpdate ReadSettingChanged(Message message)
    {
        var reader = message.GetBodyReader();
        string ns = reader.ReadString();
        string key = reader.ReadString();
        string signature = reader.ReadSignatureAsString();
        if (signature == "(ddd)")
        {
            reader.AlignStruct();
            double r = reader.ReadDouble(), g = reader.ReadDouble(), b = reader.ReadDouble();
            return new(ns, key, TryParsePortalRgb(r, g, b, out Color color) ? color : null, null);
        }
        if (signature == "s") return new(ns, key, null, reader.ReadString());
        return new(ns, key, null, null);
    }

    /// <summary>Converts an XDG portal <c>(ddd)</c> RGB triplet in <c>[0.0, 1.0]</c> to an opaque sRGB color; values outside range mean "unset".</summary>
    internal static bool TryParsePortalRgb(double r, double g, double b, out Color color)
    {
        color = default;
        if (!double.IsFinite(r) || !double.IsFinite(g) || !double.IsFinite(b)
            || r < 0.0 || r > 1.0 || g < 0.0 || g > 1.0 || b < 0.0 || b > 1.0)
            return false;
        color = Color.FromRgb(Channel(r), Channel(g), Channel(b));
        return true;

        static byte Channel(double value) => (byte)Math.Clamp(Math.Round(value * 255.0, MidpointRounding.AwayFromZero), 0, 255);
    }

    /// <summary>Maps GNOME 47+ <c>org.gnome.desktop.interface accent-color</c> enum names to libadwaita's official palette.</summary>
    internal static bool TryParseGnomeAccentName(string? name, out Color color)
    {
        color = name?.Trim().ToLowerInvariant() switch
        {
            "blue" => Color.FromRgb(0x35, 0x84, 0xE4),
            "teal" => Color.FromRgb(0x21, 0x90, 0xA4),
            "green" => Color.FromRgb(0x3A, 0x94, 0x4A),
            "yellow" => Color.FromRgb(0xC8, 0x88, 0x00),
            "orange" => Color.FromRgb(0xED, 0x5B, 0x00),
            "red" => Color.FromRgb(0xE6, 0x2D, 0x42),
            "pink" => Color.FromRgb(0xD5, 0x61, 0x99),
            "purple" => Color.FromRgb(0x91, 0x41, 0xAC),
            "slate" => Color.FromRgb(0x6F, 0x83, 0x96),
            _ => default,
        };
        return color.A != 0;
    }

    /// <summary>Parses a KDE <c>r,g,b</c> triplet (0–255 per channel) from <c>kdeglobals</c>.</summary>
    internal static bool TryParseKdeRgb(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 3
            || !byte.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte r)
            || !byte.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte g)
            || !byte.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte b))
            return false;
        color = Color.FromRgb(r, g, b);
        return true;
    }

    /// <summary>Reads <c>[General] AccentColor</c> (preferred) or <c>[Colors:Selection] BackgroundNormal</c> from kdeglobals lines.</summary>
    internal static bool TryParseKdeGlobalsAccent(IEnumerable<string> lines, out Color color)
    {
        ArgumentNullException.ThrowIfNull(lines);
        string section = string.Empty;
        Color? explicitAccent = null;
        Color? selectionBg = null;
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[' && line[^1] == ']') { section = line; continue; }
            int equals = line.IndexOf('=');
            if (equals <= 0) continue;
            string key = line[..equals].Trim();
            string value = line[(equals + 1)..].Trim();
            if (section == "[General]" && key.Equals(KdeAccentKey, StringComparison.Ordinal) && TryParseKdeRgb(value, out Color parsedAccent))
                explicitAccent = parsedAccent;
            else if (section == "[Colors:Selection]" && key.Equals(KdeSelectionBgKey, StringComparison.Ordinal) && TryParseKdeRgb(value, out Color parsedSelection))
                selectionBg = parsedSelection;
        }
        if (explicitAccent is { } a) { color = a; return true; }
        if (selectionBg is { } s) { color = s; return true; }
        color = default;
        return false;
    }

    /// <summary>Bounded read of <c>$XDG_CONFIG_HOME/kdeglobals</c> for KDE accent fallback when no portal answers.</summary>
    internal static Color? ReadKdeGlobalsAccent(string? path = null)
    {
        try
        {
            path ??= Path.Combine(XdgConfigDirectory(), "kdeglobals");
            string[]? lines = ReadBoundedLines(path, MaximumConfigBytes);
            return lines != null && TryParseKdeGlobalsAccent(lines, out Color color) ? color : null;
        }
        catch (Exception) { return null; }
    }

    internal static string XdgConfigDirectory() =>
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

    internal static string[]? ReadBoundedLines(string path, int maxBytes)
    {
        if (!File.Exists(path)) return null;
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int length = (int)Math.Min(stream.Length, maxBytes);
        byte[] buffer = new byte[length];
        int read = 0;
        while (read < length)
        {
            int chunk = stream.Read(buffer, read, length - read);
            if (chunk <= 0) break;
            read += chunk;
        }
        return Encoding.UTF8.GetString(buffer, 0, read).Split('\n');
    }
}
