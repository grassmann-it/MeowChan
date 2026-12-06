using System;
using System.IO;

namespace MeowChan.Desktop.Feedback;

/// <summary>
/// Chooses the mascot picture shown in a system notification: the user's own mascot when one is configured,
/// otherwise Simba (orange cat, light theme) or Mila (grey cat, dark theme), otherwise nothing so the platform
/// shows the application icon it already knows (Linux desktop entry, Windows toast app icon, macOS bundle icon).
/// </summary>
internal static class SystemNotificationIcon
{
    internal const string SimbaFileName = "meowchan.png";
    internal const string MilaFileName = "meowchan-dark.png";

    /// <param name="dark">Whether the effective theme is dark (Mila) or light (Simba).</param>
    /// <param name="customMascotPath">Path of a custom mascot picture, or <c>null</c> when none is chosen.</param>
    /// <param name="assetsDirectory">Directory holding the shipped mascot files next to the application.</param>
    /// <param name="fileExists">Existence check; defaults to the file system.</param>
    internal static string? Resolve(bool dark, string? customMascotPath, string? assetsDirectory, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        if (!string.IsNullOrWhiteSpace(customMascotPath) && Safe(fileExists, customMascotPath))
            return customMascotPath;
        if (string.IsNullOrWhiteSpace(assetsDirectory)) return null;
        string preferred = Path.Combine(assetsDirectory, dark ? MilaFileName : SimbaFileName);
        if (Safe(fileExists, preferred)) return preferred;
        string other = Path.Combine(assetsDirectory, dark ? SimbaFileName : MilaFileName);
        return Safe(fileExists, other) ? other : null;
    }

    private static bool Safe(Func<string, bool> fileExists, string path)
    {
        try { return fileExists(path); }
        catch (Exception) { return false; }
    }
}
