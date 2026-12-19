using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace MeowChan.Desktop;

internal enum BrowserLinkRegistrationState { NotRegistered, Registered, OtherPath, Unavailable }

internal readonly record struct BrowserLinkRegistrationStatus(BrowserLinkRegistrationState State, bool CanRemove = false);

internal interface IBrowserLinkRegistration
{
    bool CanRegister { get; }
    BrowserLinkRegistrationStatus Read(IReadOnlyList<string> schemes);
    void Register(IReadOnlyList<string> schemes);
    void Remove();
}

internal static class BrowserLinkRegistration
{
    internal static BrowserLinkRegistrationStatus ReadAll(IReadOnlyList<string> schemes, Func<string, BrowserLinkRegistrationState> read, bool canRemove = false)
    {
        BrowserLinkRegistrationState? combined = null;
        foreach (string scheme in schemes)
        {
            BrowserLinkRegistrationState state = read(scheme);
            if (state == BrowserLinkRegistrationState.Unavailable) return new(state, canRemove);
            // A partial registration (including the old meowchan-only setup) must still offer Register.
            combined = combined == null || combined == state ? state : BrowserLinkRegistrationState.OtherPath;
        }
        return new(combined ?? BrowserLinkRegistrationState.NotRegistered, canRemove);
    }

    internal static IBrowserLinkRegistration? Create()
    {
        if (OperatingSystem.IsMacOS()) return new MacBrowserLinkRegistration(Environment.ProcessPath);
        if (OperatingSystem.IsLinux())
        {
            string? executable = LinuxBrowserLinkRegistration.LauncherPath(Environment.GetEnvironmentVariable("APPIMAGE"),
                Environment.ProcessPath);
            return new LinuxBrowserLinkRegistration(executable);
        }
        if (OperatingSystem.IsWindows())
            return new WindowsBrowserLinkRegistration(AppHostPath(Environment.ProcessPath), new CurrentUserSchemeRegistry());
        return null;
    }

    internal static string? AppHostPath(string? path) =>
        path != null && Path.IsPathFullyQualified(path) &&
        !string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase) ? path : null;

    internal static void Change(IBrowserLinkRegistration registration, Action<IBrowserLinkRegistration> change)
    {
        // Different profiles run in separate processes and edit the same OS association.
        using var mutex = new Mutex(false, "MeowChan.BrowserLinkRegistration",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(15)))
                throw new IOException("The browser link registration is busy.");
        }
        catch (AbandonedMutexException) { /* The process exited while holding the mutex. This caller now owns it. */ }
        try { change(registration); }
        finally { mutex.ReleaseMutex(); }
    }
}
