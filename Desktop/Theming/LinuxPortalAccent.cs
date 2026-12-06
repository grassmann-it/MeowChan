using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Platform;
using Serilog;
using Tmds.DBus.Protocol;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Best-effort reader for the Linux XDG Desktop Portal <c>org.freedesktop.appearance</c> <c>accent-color</c>
/// setting (<c>(ddd)</c> RGB in <c>[0, 1]</c>). Returns <c>null</c> silently whenever no portal, D-Bus session
/// or valid accent color is present; never blocks startup or throws on missing portals.
/// </summary>
internal static class LinuxPortalAccent
{
    internal const string PortalDestination = "org.freedesktop.portal.Desktop";
    internal const string PortalPath = "/org/freedesktop/portal/desktop";
    internal const string PortalInterface = "org.freedesktop.portal.Settings";
    internal const string PortalNamespace = "org.freedesktop.appearance";
    internal const string PortalKey = "accent-color";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(1500);

    internal static Color? FromPlatformSettings(IPlatformSettings? platformSettings)
    {
        if (platformSettings == null) return null;
        try
        {
            Color? accent = platformSettings.GetColorValues().AccentColor1;
            return accent is { A: > 0 } value ? Color.FromRgb(value.R, value.G, value.B) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static async Task<Color?> ResolveSystemAccentAsync(IPlatformSettings? platformSettings, CancellationToken cancellationToken = default) =>
        FromPlatformSettings(platformSettings) ?? await ReadPortalAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

    internal static async Task<Color?> ReadPortalAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(DBusAddress.Session))
            return null;

        try
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(timeout ?? DefaultTimeout);
            using DBusConnection connection = new(DBusAddress.Session);
            Task? pending = null;
            try
            {
                pending = connection.ConnectAsync().AsTask();
                await pending.WaitAsync(linked.Token).ConfigureAwait(false);
                Task<Color?> read = connection.CallMethodAsync(BuildReadOneMessage(connection),
                    static (message, _) => ReadAccentVariant(message), null);
                pending = read;
                return await read.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            finally
            {
                if (pending is { IsCompleted: false } abandoned)
                    OpenActions.Start(() => FinishAbandonedOperationAsync(abandoned), "portal accent cleanup");
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static bool TryFromNormalizedRgb(double red, double green, double blue, out Color color)
    {
        if (double.IsFinite(red) && double.IsFinite(green) && double.IsFinite(blue)
            && red is >= 0 and <= 1 && green is >= 0 and <= 1 && blue is >= 0 and <= 1)
        {
            color = Color.FromRgb(ToByte(red), ToByte(green), ToByte(blue));
            return true;
        }
        color = default;
        return false;
    }

    internal static Color? ReadAccentVariant(Message message)
    {
        var reader = message.GetBodyReader();
        if (reader.ReadSignatureAsString() != "(ddd)") return null;
        reader.AlignStruct();
        double r = reader.ReadDouble();
        double g = reader.ReadDouble();
        double b = reader.ReadDouble();
        return TryFromNormalizedRgb(r, g, b, out Color color) ? color : null;
    }

    internal static async Task FinishAbandonedOperationAsync(Task pending)
    {
        try
        {
            await pending.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Debug(exception, "Portal accent-color D-Bus call ended after timeout or cancellation.");
        }
    }

    private static MessageBuffer BuildReadOneMessage(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: PortalDestination,
            path: PortalPath,
            @interface: PortalInterface,
            member: "ReadOne",
            signature: "ss");
        writer.WriteString(PortalNamespace);
        writer.WriteString(PortalKey);
        return writer.CreateMessage();
    }

    private static byte ToByte(double component) =>
        (byte)Math.Clamp(Math.Round(component * 255.0, MidpointRounding.AwayFromZero), 0, 255);
}
