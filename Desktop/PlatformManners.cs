using System;

namespace MeowChan.Desktop;

/// <summary>Which side of the action row the primary button takes (design direction 06.12.2026, section 4).</summary>
internal enum DialogButtonOrder
{
    /// <summary>[Cancel] [Primary]: macOS, GNOME and every other Linux desktop.</summary>
    PrimaryRight,

    /// <summary>[Primary] [Cancel]: Windows and KDE.</summary>
    PrimaryLeft
}

/// <summary>
/// Platform manners that live in code, not in the theme: how a dialog orders its buttons. The table is pure
/// (<see cref="ResolveDialogButtonOrder"/>) so tests check every platform on any machine; <see cref="CurrentDialogButtonOrder"/>
/// reads the running system once per call and honours <see cref="Override"/> for tests.
/// </summary>
internal static class PlatformManners
{
    private static DialogButtonOrder? _override;

    /// <summary>The order for a platform: macOS primary right-most, Windows primary left of Cancel, KDE like Windows, GNOME and the rest like macOS.</summary>
    /// <param name="xdgCurrentDesktop">The <c>XDG_CURRENT_DESKTOP</c> value, a colon separated list (e.g. <c>ubuntu:KDE</c>); only read on Linux.</param>
    internal static DialogButtonOrder ResolveDialogButtonOrder(bool isWindows, bool isMacOS, string? xdgCurrentDesktop)
    {
        if (isMacOS) return DialogButtonOrder.PrimaryRight;
        if (isWindows) return DialogButtonOrder.PrimaryLeft;
        return IsKde(xdgCurrentDesktop) ? DialogButtonOrder.PrimaryLeft : DialogButtonOrder.PrimaryRight;
    }

    /// <summary>Whether a <c>XDG_CURRENT_DESKTOP</c> list names KDE as one of its colon separated tokens (case-insensitive).</summary>
    private static bool IsKde(string? xdgCurrentDesktop)
    {
        if (string.IsNullOrWhiteSpace(xdgCurrentDesktop)) return false;
        foreach (string token in xdgCurrentDesktop.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (token.Equals("KDE", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The order of the running system, or the test override.</summary>
    internal static DialogButtonOrder CurrentDialogButtonOrder =>
        _override ?? ResolveDialogButtonOrder(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(),
            Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"));

    /// <summary>Sets the process-wide default order for test assemblies without allocating a disposable scope.</summary>
    internal static void PinForTests(DialogButtonOrder order) => _override = order;

    /// <summary>
    /// Forces <see cref="CurrentDialogButtonOrder"/> until the scope is disposed. For tests only; the tests that use it belong to the
    /// <c>Avalonia global state</c> collection because the override is process-wide.
    /// </summary>
    internal static IDisposable Override(DialogButtonOrder order)
    {
        DialogButtonOrder? previous = _override;
        _override = order;
        return new Scope(previous);
    }

    private sealed class Scope(DialogButtonOrder? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _override = previous;
        }
    }
}
