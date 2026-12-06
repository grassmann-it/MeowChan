using System;
using Avalonia.Media;
using Avalonia.Platform;

namespace MeowChan.Desktop.Theming;

/// <summary>Tracks the primary system accent on Avalonia's UI-thread color notifications.</summary>
internal sealed class OsAppearanceSignal : IDisposable
{
    private static readonly Color MissingLinuxAccent = new PlatformColorValues().AccentColor1;
    private readonly IPlatformSettings? _platform;
    private readonly bool _linux;
    private bool _disposed;

    internal OsAppearanceSignal(IPlatformSettings? platform, bool linux)
    {
        _platform = platform;
        _linux = linux;
        Accent = ReadAccent(_platform?.GetColorValues(), _linux);
        if (_platform != null) _platform.ColorValuesChanged += OnColorValuesChanged;
    }

    internal Color? Accent { get; private set; }
    internal event Action<Color?>? Changed;

    internal static Color? ReadAccent(PlatformColorValues? values, bool linux)
    {
        if (values?.AccentColor1 is not { A: byte.MaxValue } accent) return null;
        // Avalonia's Linux backend returns its default AccentColor1 when the portal supplied no accent.
        // The API cannot distinguish that sentinel from a portal selecting the exact same RGB value.
        return linux && accent == MissingLinuxAccent ? null : accent;
    }

    private void OnColorValuesChanged(object? sender, PlatformColorValues values)
    {
        if (_disposed) return;
        Color? accent = ReadAccent(values, _linux);
        if (Accent == accent) return;
        Accent = accent;
        Changed?.Invoke(accent);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_platform != null) _platform.ColorValuesChanged -= OnColorValuesChanged;
        Changed = null;
    }
}
